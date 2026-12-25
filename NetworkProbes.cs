using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace ViviConnect;

enum ProbeKind { Https, Image, Tls, Ping }
record Probe(string Name,Uri Url,ProbeKind Kind=ProbeKind.Https);
record Check(bool Success,long Ms,string Detail);
record Score(string File,Check[] Checks){
    public int CriticalPassed=>Checks.Take(4).Count(c=>c.Success);
    public int AuxiliaryPassed=>Checks.Skip(4).Count(c=>c.Success);
    public bool CriticalAll=>Checks.Length>=4&&CriticalPassed==4;
    public int Passed=>Checks.Count(c=>c.Success);
    public long Time=>Checks.Take(4).Where(c=>c.Success).Sum(c=>c.Ms);
    public bool All=>Checks.Length==8&&Passed==8;
}
static class NetworkProbes {
    // All scored endpoints are limited to Discord and YouTube. The first
    // four are the fast critical checks; the remaining four distinguish ties.
    public static readonly Probe[] Scored=[
        new("Discord Gateway",new("https://gateway.discord.gg"),ProbeKind.Tls),
        new("Discord CDN",new("https://cdn.discordapp.com/embed/avatars/0.png"),ProbeKind.Image),
        new("YouTube Web",new("https://www.youtube.com/")),
        new("YouTube Video TLS",new("https://redirector.googlevideo.com"),ProbeKind.Tls),
        new("Discord Main",new("https://discord.com/")),
        new("Discord Updates",new("https://updates.discord.com"),ProbeKind.Tls),
        new("YouTube Short",new("https://youtu.be/")),
        new("YouTube Image",new("https://i.ytimg.com/vi/jNQXAC9IVRw/hqdefault.jpg"),ProbeKind.Image)
    ];
    public static readonly Probe[] Diagnostic=[
        new("Google Main",new("https://www.google.com/")),
        new("Google Gstatic",new("https://www.gstatic.com"),ProbeKind.Tls),
        new("Cloudflare Web",new("https://www.cloudflare.com/")),
        new("Cloudflare CDN",new("https://cdnjs.cloudflare.com"),ProbeKind.Tls),
        new("Cloudflare DNS 1",new("https://1.1.1.1"),ProbeKind.Ping),
        new("Cloudflare DNS 2",new("https://1.0.0.1"),ProbeKind.Ping),
        new("Google DNS 1",new("https://8.8.8.8"),ProbeKind.Ping),
        new("Google DNS 2",new("https://8.8.4.4"),ProbeKind.Ping)
    ];
    internal static bool HttpSuccess(Probe p,int status,Uri? location,string? media){
        if(p.Kind==ProbeKind.Image)return status is >=200 and <300&&media?.StartsWith("image/",StringComparison.OrdinalIgnoreCase)==true;
        if(status is >=200 and <300)return true;
        if(status is <300 or >=400||location==null)return false;
        var dest=location.IsAbsoluteUri?location:new Uri(p.Url,location);
        if(dest.Scheme!="https")return false;
        if(dest.Host.Equals(p.Url.Host,StringComparison.OrdinalIgnoreCase))return true;
        if(p.Name.StartsWith("YouTube",StringComparison.Ordinal))
            return dest.Host is "www.youtube.com" or "youtube.com" or "consent.youtube.com" or "consent.google.com";
        if(p.Name.StartsWith("Discord",StringComparison.Ordinal))return dest.Host is "discord.com" or "www.discord.com";
        return p.Name.StartsWith("Google",StringComparison.Ordinal)?dest.Host is "google.com" or "www.google.com" or "consent.google.com":
            p.Name.StartsWith("Cloudflare",StringComparison.Ordinal)&&dest.Host is "cloudflare.com" or "www.cloudflare.com";
    }
    static async Task<Check[]> RunAll(Probe[] probes,TimeSpan timeout,CancellationToken cancel){
        using var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,ConnectTimeout=timeout,AutomaticDecompression=DecompressionMethods.All};
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");
        async Task<Check> Run(Probe p){
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);deadline.CancelAfter(timeout);var ct=deadline.Token;var sw=Stopwatch.StartNew();
            try{
                if(p.Kind==ProbeKind.Tls){
                    using var socket=new TcpClient();
                    await socket.ConnectAsync(p.Url.Host,443,ct);
                    using var tls=new SslStream(socket.GetStream(),false);
                    // Standard certificate validation; no bypass of TLS warnings.
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=p.Url.Host,EnabledSslProtocols=SslProtocols.None},ct);
                    return new(tls.IsAuthenticated,sw.ElapsedMilliseconds,"TLS "+tls.SslProtocol);
                }
                if(p.Kind==ProbeKind.Ping){
                    using var ping=new Ping();
                    var reply=await ping.SendPingAsync(p.Url.Host,Math.Min(1200,(int)timeout.TotalMilliseconds)).WaitAsync(ct);
                    return new(reply.Status==IPStatus.Success,reply.Status==IPStatus.Success?reply.RoundtripTime:sw.ElapsedMilliseconds,reply.Status.ToString());
                }
                using var response=await client.GetAsync(p.Url,HttpCompletionOption.ResponseHeadersRead,ct);
                return new(HttpSuccess(p,(int)response.StatusCode,response.Headers.Location,response.Content.Headers.ContentType?.MediaType),sw.ElapsedMilliseconds,"HTTP "+(int)response.StatusCode);
            }catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception e){return new(false,sw.ElapsedMilliseconds,e is OperationCanceledException?"Timeout":e.GetType().Name);}
        }
        return await Task.WhenAll(probes.Select(Run));
    }
    public static async Task<Score> Test(string file,bool quick,CancellationToken cancel,TimeSpan? timeout=null)=>
        new(file,await RunAll(quick?Scored.Take(4).ToArray():Scored,timeout??(quick?TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(6)),cancel));
    public static Task<Check[]> Diagnose(CancellationToken ct,bool quick=false)=>
        RunAll(quick?Diagnostic.Take(4).ToArray():Diagnostic,quick?TimeSpan.FromSeconds(3):TimeSpan.FromSeconds(5),ct);
    public static bool Online(Check[] diagnostics)=>diagnostics.Take(4).Any(x=>x.Success);
    public static bool SelfTest(){
        if(Scored.Length!=8||Diagnostic.Length!=8||Scored.Any(p=>p.Name.Contains("Telegram",StringComparison.OrdinalIgnoreCase)))return false;
        if(Scored[0].Kind!=ProbeKind.Tls||Scored[3].Kind!=ProbeKind.Tls||Scored[1].Kind!=ProbeKind.Image)return false;
        if(!HttpSuccess(Scored[2],302,new Uri("https://consent.youtube.com/"),null)||HttpSuccess(Scored[2],302,new Uri("https://example.com/"),null))return false;
        if(HttpSuccess(Scored[1],200,null,"text/html")||!HttpSuccess(Scored[1],200,null,"image/png"))return false;
        Check[] pingOnly=[new(false,0,""),new(false,0,""),new(false,0,""),new(false,0,""),new(true,20,"")];
        return !Online(pingOnly)&&Online([new(true,20,"")]);
    }
}
