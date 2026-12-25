using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
namespace ViviConnect;
record VpnProfile(string Name,string Path) { public override string ToString()=>Name; }
static class VpnClients {
    static readonly string[] Roots = new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}.Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static bool ValidPath(string? path) {
        try{return !string.IsNullOrWhiteSpace(path)&&System.IO.Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&System.IO.Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path);}catch{return false;}
    }
    public static bool SamePath(string? a,string? b){
        if(string.IsNullOrEmpty(a)||string.IsNullOrEmpty(b))return string.IsNullOrEmpty(a)&&string.IsNullOrEmpty(b);
        try{return System.IO.Path.GetFullPath(a).Equals(System.IO.Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    public static bool IsHide(string? p)=>!string.IsNullOrEmpty(p)&&System.IO.Path.GetFileName(p).Equals("hidemy.name VPN 3.0.exe",StringComparison.OrdinalIgnoreCase);
    public static bool IsAmnezia(string? p)=>!string.IsNullOrEmpty(p)&&System.IO.Path.GetFileName(p).Equals("AmneziaVPN.exe",StringComparison.OrdinalIgnoreCase);
    public static bool IsFixnet(string? p)=>!string.IsNullOrEmpty(p)&&System.IO.Path.GetFileName(p).Equals("fixnet.exe",StringComparison.OrdinalIgnoreCase);
    public static VpnProfile Profile(string p){
        string name=IsHide(p)?"hidemy.name":IsAmnezia(p)?"AmneziaVPN":IsFixnet(p)?"Fixnet":System.IO.Path.GetFileNameWithoutExtension(p);
        if(!IsHide(p)&&!IsAmnezia(p)&&!IsFixnet(p))name+=" · профиль";
        return new(name,p);
    }
    public static List<VpnProfile> Discover(IEnumerable<string> custom){
        var result=new List<VpnProfile>();
        void Add(string p){if(ValidPath(p)&&!result.Any(x=>SamePath(x.Path,p)))result.Add(Profile(p));}
        foreach(var r in Roots){Add(System.IO.Path.Combine(r,"hidemy.name VPN 3.0","hidemy.name VPN 3.0.exe"));Add(System.IO.Path.Combine(r,"AmneziaVPN","AmneziaVPN.exe"));Add(System.IO.Path.Combine(r,"Fixnet","fixnet.exe"));}
        foreach(var p in custom)if(p!=null)Add(p);
        return result;
    }
    public static bool OwnsAdapter(string? client,string name) =>
        IsHide(client)&&(name.Equals("hidemy.name VPN",StringComparison.OrdinalIgnoreCase)||name.Equals("hidemy.name_VPN",StringComparison.OrdinalIgnoreCase)) ||
        IsAmnezia(client)&&name.Equals("AmneziaVPN",StringComparison.OrdinalIgnoreCase);
    public static bool LooksLikeTunnel(string name,string description){
        if(name.Contains("Radmin",StringComparison.OrdinalIgnoreCase)||description.Contains("Radmin",StringComparison.OrdinalIgnoreCase))return false;
        if(name.Contains("--",StringComparison.Ordinal)||name.Contains("-WFP ",StringComparison.OrdinalIgnoreCase))return false;
        var combined=name+" "+description;
        return combined.Contains("FixNet",StringComparison.OrdinalIgnoreCase)||combined.Contains("WireGuard",StringComparison.OrdinalIgnoreCase)||combined.Contains("Wintun",StringComparison.OrdinalIgnoreCase)||combined.Contains("TAP-Windows",StringComparison.OrdinalIgnoreCase)||combined.Contains("OpenVPN",StringComparison.OrdinalIgnoreCase)||combined.Contains("AmneziaVPN",StringComparison.OrdinalIgnoreCase)||combined.Contains("hidemy.name",StringComparison.OrdinalIgnoreCase)||combined.Contains("NordLynx",StringComparison.OrdinalIgnoreCase)||combined.Contains("Tailscale",StringComparison.OrdinalIgnoreCase)||combined.Contains("ProtonVPN",StringComparison.OrdinalIgnoreCase);
    }
    public static string[] ActiveTunnels(){
        try{
            return NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && (LooksLikeTunnel(n.Name,n.Description) || n.NetworkInterfaceType==NetworkInterfaceType.Ppp)).Select(n=>n.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }catch{return ["Не удалось проверить адаптеры"];}
    }
    public static bool SelfTest()=>OwnsAdapter(@"C:\Program Files\AmneziaVPN\AmneziaVPN.exe","AmneziaVPN")&&!OwnsAdapter(@"C:\Program Files\hidemy.name VPN 3.0\hidemy.name VPN 3.0.exe","AmneziaVPN")&&LooksLikeTunnel("AmneziaVPN","WireGuard Tunnel")&&!LooksLikeTunnel("Radmin VPN","Famatech Radmin VPN Ethernet Adapter")&&LooksLikeTunnel("Fixnet","Wintun tunnel")&&IsFixnet(@"C:\Program Files\Fixnet\fixnet.exe")&&!ValidPath(@"\\server\app.exe")&&!ValidPath("relative.exe");
}
