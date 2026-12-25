using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace ViviConnect;
record FilterState(string Game,string IPset,string Youtube) {
    public bool On=>Game=="all"&&IPset=="any";
    public bool Off=>Game=="disabled"&&IPset=="none";
}
sealed class ZapretTuning {
    const string OfficialList="https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/ipset-service.txt";
    const string None="203.0.113.113/32";
    static readonly byte[] Empty=[];
    readonly string game,ipset,backup,youtube;
    readonly bool modern;
    public string[] YoutubeModes {get;}
    public bool GameSupported {get;}
    public ZapretTuning(string folder){
        if(!Core.IsInstall(folder))throw new InvalidOperationException("Сначала выбери установленный Zapret.");
        string service=Path.Combine(folder,"service.bat");
        if(!File.Exists(service)||new FileInfo(service).Length>1024*1024)throw new InvalidOperationException("Не найден поддерживаемый service.bat.");
        string script=File.ReadAllText(service);
        modern=script.Contains("echo mode=%GameFilterMode%",StringComparison.OrdinalIgnoreCase);
        GameSupported=script.Contains(@"utils\game_filter.enabled",StringComparison.OrdinalIgnoreCase)
            &&script.Contains(@"lists\ipset-all.txt",StringComparison.OrdinalIgnoreCase)
            &&script.Contains(OfficialList,StringComparison.Ordinal)
            &&script.Contains(None,StringComparison.Ordinal)
            &&(modern||script.Contains("echo all>",StringComparison.OrdinalIgnoreCase));
        YoutubeModes=script.Contains(@"utils\youtube_ws.enabled",StringComparison.OrdinalIgnoreCase)
            ?Regex.Matches(script,@"(?im)^\s*call\s+:youtube_ws_mode\s+([a-z][a-z0-9-]{0,40})(?=\s|$)").Select(m=>m.Groups[1].Value.ToLowerInvariant()).Distinct().ToArray():[];
        game=SafePath(folder,"utils","game_filter.enabled");
        ipset=SafePath(folder,"lists","ipset-all.txt");
        backup=SafePath(folder,"lists","ipset-all.txt.backup");
        youtube=SafePath(folder,"utils","youtube_ws.enabled");
    }
    static string SafePath(string folder,string sub,string name){
        var dir=Path.Combine(folder,sub);
        if(!Directory.Exists(dir))throw new InvalidOperationException("В выбранной версии Zapret отсутствует "+sub+".");
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Папка настроек является ссылкой.");
        var file=Path.Combine(dir,name);
        RequireLocal(file);return file;
    }
    static void RequireLocal(string f){
        if(File.Exists(f)&&(File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Файл настроек является ссылкой: "+Path.GetFileName(f));
    }
    static string ReadFlag(string f)=>File.Exists(f)&&new FileInfo(f).Length<8192?File.ReadAllText(f):"";
    static string Field(string s,string key)=>Regex.Match(s,@"(?im)^"+key+@"=([^\r\n]*)").Groups[1].Value.Trim().ToLowerInvariant();
    string GameMode(string text){
        if(!modern)return text.Trim().ToLowerInvariant();
        string mode=Field(text,"mode");if(mode.Length>0)return mode;
        return text.Split('\n').Select(x=>x.Trim().ToLowerInvariant()).FirstOrDefault(x=>x is "all" or "tcp" or "udp")??"disabled";
    }
    static byte[] Bytes(string s)=>new UTF8Encoding(false).GetBytes(s);
    static string IPsetMode(byte[] content){
        string s=Encoding.UTF8.GetString(content).Trim('\uFEFF',' ','\r','\n','\t');
        return s.Length==0?"any":s.Split('\n').Any(x=>x.Trim()==None)?"none":"loaded";
    }
    public FilterState Read(){
        string gm=GameMode(ReadFlag(game));
        if(gm is not ("all" or "tcp" or "udp"))gm="disabled";
        string ip=File.Exists(ipset)?IPsetMode(File.ReadAllBytes(ipset)):"unknown";
        string yt=File.Exists(youtube)?Field(ReadFlag(youtube),"mode"):"ws-disorder";
        if(!YoutubeModes.Contains(yt))yt=YoutubeModes.Contains("disabled")?"disabled":"unknown";
        return new(gm,ip,yt);
    }
    static string Range(string value){
        if(value.Length>256)return "1024-65535";
        foreach(string range in value.Split(',')){
            string[] p=range.Split('-');
            if(p.Length>2||!int.TryParse(p[0],out int lo)||lo<1||lo>65535)return "1024-65535";
            if(p.Length==2&&(!int.TryParse(p[1],out int hi)||hi<lo||hi>65535))return "1024-65535";
        }
        return value;
    }
    byte[]? GameBytes(bool on){
        if(!modern)return on?Bytes("all\r\n"):null;
        var old=ReadFlag(game);
        return Bytes("mode="+(on?"all":"disabled")+"\r\ntcp="+Range(Field(old,"tcp"))+"\r\nudp="+Range(Field(old,"udp"))+"\r\n");
    }
    internal static bool ValidList(byte[] bytes){
        if(bytes.Length==0||bytes.Length>16*1024*1024)return false;
        int valid=0;
        foreach(var line in Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Split('\n')){
            string s=line.Trim();
            if(s.Length==0||s.StartsWith('#'))continue;
            string[] p=s.Split('/');
            if(p.Length>2||!IPAddress.TryParse(p[0],out var ip))return false;
            if(p.Length==2&&(!int.TryParse(p[1],out int bits)||bits<0||bits>ip.GetAddressBytes().Length*8))return false;
            valid++;
        }
        return valid>=2 && IPsetMode(bytes)=="loaded";
    }
    static void WriteAtomic(string path,byte[]? content){
        RequireLocal(path);
        if(content==null){if(File.Exists(path))File.Delete(path);return;}
        string temp=path+".netduet-"+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(temp,content);File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static void Commit(params (string Path,byte[]? Data)[] changes){
        var originals=changes.Select(c=>{RequireLocal(c.Path);return(c.Path,Data:File.Exists(c.Path)?File.ReadAllBytes(c.Path):null);}).ToArray();
        int applied=0;
        try{foreach(var c in changes){WriteAtomic(c.Path,c.Data);applied++;}}
        catch(Exception original){
            List<Exception> errors=[original];
            for(int i=applied-1;i>=0;i--)try{WriteAtomic(originals[i].Path,originals[i].Data);}catch(Exception e){errors.Add(e);}
            if(errors.Count>1)throw new IOException("Не удалось полностью восстановить настройки после ошибки записи.",new AggregateException(errors));
            throw;
        }
    }
    internal void ApplyGame(bool on,byte[]? downloaded){
        if(!GameSupported)throw new InvalidOperationException("Game Filter недоступен для этой версии Zapret.");
        if(on){
            if(downloaded==null||!ValidList(downloaded))throw new InvalidOperationException("Список IPSet не прошёл проверку, настройки не изменены.");
            Commit((backup,downloaded),(ipset,Empty),(game,GameBytes(true)));
        }else{
            byte[]? current=File.Exists(ipset)?File.ReadAllBytes(ipset):null;
            if(current!=null&&IPsetMode(current)=="loaded")
                Commit((backup,current),(ipset,Bytes(None+"\r\n")),(game,GameBytes(false)));
            else Commit((ipset,Bytes(None+"\r\n")),(game,GameBytes(false)));
        }
        var actual=Read();if(on?!actual.On:!actual.Off)throw new IOException("Не удалось подтвердить состояние Game Filter.");
    }
    public async Task SetGame(bool on,CancellationToken ct){
        if(!GameSupported)throw new InvalidOperationException("Game Filter недоступен для этой версии Zapret.");
        byte[]? data=null;
        if(on){
            using var overall=CancellationTokenSource.CreateLinkedTokenSource(ct);overall.CancelAfter(TimeSpan.FromSeconds(45));
            using var handler=new HttpClientHandler{AllowAutoRedirect=false};
            using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(35)};
            using var res=await client.GetAsync(OfficialList,HttpCompletionOption.ResponseHeadersRead,overall.Token);
            res.EnsureSuccessStatusCode();
            if(res.Content.Headers.ContentLength>16*1024*1024)throw new IOException("Список IPSet слишком большой.");
            using var stream=await res.Content.ReadAsStreamAsync(overall.Token);using var output=new MemoryStream();
            byte[] buffer=new byte[32768];int n;
            while((n=await stream.ReadAsync(buffer,overall.Token))>0){if(output.Length+n>16*1024*1024)throw new IOException("Список IPSet слишком большой.");await output.WriteAsync(buffer.AsMemory(0,n),overall.Token);}
            data=output.ToArray();
        }
        ct.ThrowIfCancellationRequested();ApplyGame(on,data);
    }
    public void SetYoutube(string mode){
        if(!YoutubeModes.Contains(mode))throw new InvalidOperationException("Стратегия YouTube WS недоступна в этой версии.");
        Commit((youtube,Bytes("mode="+mode+"\r\n")));
        if(Read().Youtube!=mode)throw new IOException("Не удалось подтвердить YouTube WS.");
    }
    public static bool SelfTest(){
        string folder=Path.Combine(Path.GetTempPath(),"Vivi-NCC-filter-test-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(Path.Combine(folder,"utils"));Directory.CreateDirectory(Path.Combine(folder,"lists"));Directory.CreateDirectory(Path.Combine(folder,"bin"));
            File.WriteAllText(Path.Combine(folder,"bin","winws2.exe"),"fixture");File.WriteAllText(Path.Combine(folder,"general.bat"),"fixture");
            string service=Path.Combine(folder,"service.bat");
            string script="set gameFlagFile=%~dp0utils\\game_filter.enabled\r\nset listFile=%~dp0lists\\ipset-all.txt\r\nset url="+OfficialList+"\r\necho "+None+"\r\n";
            File.WriteAllText(service,script+"echo mode=%GameFilterMode%\r\nset YoutubeWSFile=%~dp0utils\\youtube_ws.enabled\r\ncall :youtube_ws_mode disabled\r\ncall :youtube_ws_mode ws-disorder\r\ncall :youtube_ws_mode ws-fake\r\ncall :youtube_ws_mode ws-disorder2\r\n");
            var t=new ZapretTuning(folder);var data=Bytes("1.1.1.0/24\r\n2001:db8::/32\r\n");
            File.WriteAllText(t.game,"mode=tcp\r\ntcp=2000-4000\r\nudp=1024-65535\r\n");
            t.ApplyGame(true,data);if(!t.Read().On||!File.ReadAllBytes(t.backup).SequenceEqual(data)||!File.ReadAllText(t.game).Contains("tcp=2000-4000"))return false;
            t.SetYoutube("ws-fake");if(t.Read().Youtube!="ws-fake"||t.YoutubeModes.Length!=4)return false;
            try{t.ApplyGame(true,Bytes("<html>error</html>"));return false;}catch(InvalidOperationException){}
            if(!t.Read().On||!File.ReadAllBytes(t.backup).SequenceEqual(data))return false;
            t.ApplyGame(false,null);if(!t.Read().Off||!File.ReadAllBytes(t.backup).SequenceEqual(data))return false;
            File.WriteAllText(service,script+"echo all>%gameFlagFile%\r\n");
            t=new ZapretTuning(folder);t.ApplyGame(true,data);if(!t.Read().On||t.YoutubeModes.Length!=0)return false;
            t.ApplyGame(false,null);return t.Read().Off&&!File.Exists(t.game)&&File.ReadAllBytes(t.backup).SequenceEqual(data);
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }
}
