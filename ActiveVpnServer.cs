using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace ViviConnect;

// Read only the provider's explicit connection events. Do not retain or print other log lines.
record ActiveServer(int Id,string Name,string Protocol);
sealed class ActiveVpnServer {
    readonly object gate=new();
    string? path;
    long offset;
    byte[] remainder=[];
    ActiveServer? pending,confirmed;
    Dictionary<int,ActiveServer> servers=new();
    static readonly Regex ConnectEvent=new(@"\|\s*(?:Start connecting to VPN|Connecting to VPN)\.\s*(?<id>\d{1,8})\.\s*Server:\s*(?<name>[\p{L}\p{N}\s,./()'’\-]{1,140}?)\.\s*Protocol:\s*(?<protocol>[a-zA-Z0-9_-]{1,24})(?:\.\s*Obf:\s*(?<obf>[a-zA-Z0-9_-]{1,24}))?",RegexOptions.CultureInvariant);
    static readonly Regex ActiveEvent=new(@"\|\s*Kept\s+(?<id>\d{1,8})\s+as the optimal server: the active VPN session uses it\.",RegexOptions.CultureInvariant);
    public void Observe(string line){
        var start=ConnectEvent.Match(line);
        if(start.Success&&int.TryParse(start.Groups["id"].Value,out int id)){
            string protocol=start.Groups["protocol"].Value;string obf=start.Groups["obf"].Value;protocol=protocol.ToLowerInvariant() switch {"wg"=>obf.StartsWith("awg",StringComparison.OrdinalIgnoreCase)?"AmneziaWG":"WireGuard","xray"=>"Xray/VLESS","openvpn"=>"OpenVPN",_=>protocol};
            pending=new(id,start.Groups["name"].Value.Trim(),protocol);
            servers[id]=pending;
            if(servers.Count>100)servers.Remove(servers.Keys.First());
            // Do not display a newly selected/attempted endpoint before success.
            confirmed=null;return;
        }
        var active=ActiveEvent.Match(line);
        if(active.Success&&int.TryParse(active.Groups["id"].Value,out int activeId)){
            if(servers.TryGetValue(activeId,out var server)){confirmed=server;pending=null;}
            else {confirmed=null;pending=null;}
            return;
        }
        if(line.Contains("| Finish checking network status. Current status: Connected",StringComparison.Ordinal)){
            if(pending!=null){confirmed=pending;pending=null;}
        }else if(line.Contains("| Finish checking network status. Current status: Disconnected",StringComparison.Ordinal)||
                 line.Contains("| Start disconnecting",StringComparison.OrdinalIgnoreCase)||
                 line.Contains("| Failed to connect",StringComparison.OrdinalIgnoreCase)){
            pending=null;confirmed=null;
        }
    }
    public ActiveServer? Confirmed=>confirmed;
    void Reset(string file){path=file;offset=0;remainder=[];pending=null;confirmed=null;servers.Clear();}
    public ActiveServer? Read(string file){lock(gate){try{
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(path!=file||stream.Length<offset)Reset(file);
        bool first=offset==0;
        const int maxTail=4*1024*1024;
        if(stream.Length-offset>maxTail){Reset(file);offset=stream.Length-maxTail;first=true;}
        if(stream.Length==offset)return confirmed;
        stream.Position=offset;
        int count=(int)Math.Min(stream.Length-offset,maxTail);
        byte[] buffer=new byte[count];int read=0;
        while(read<count){int got=stream.Read(buffer,read,count-read);if(got==0)break;read+=got;}
        offset+=read;
        byte[] combined=new byte[remainder.Length+read];Buffer.BlockCopy(remainder,0,combined,0,remainder.Length);Buffer.BlockCopy(buffer,0,combined,remainder.Length,read);
        int last=Array.LastIndexOf(combined,(byte)'\n');if(last<0){remainder=combined.Length<65536?combined:[];return confirmed;}
        int begin=first&&stream.Position-read>0?Array.IndexOf(combined,(byte)'\n')+1:0;
        if(begin<=last){string complete=Encoding.UTF8.GetString(combined,begin,last-begin+1);foreach(string line in complete.Split('\n'))Observe(line.TrimEnd('\r'));}
        remainder=combined[(last+1)..];if(remainder.Length>65536)remainder=[];
        return confirmed;
    }catch(IOException){return confirmed;}catch(UnauthorizedAccessException){return null;}}}
}
