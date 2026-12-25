using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ViviConnect;

record ProfileEvidence(string Key,string File,int Critical,int Auxiliary,long Latency,int Successes,int Failures,DateTime LastProbe,DateTime? LastGood);
sealed class AdaptiveHistory {
    readonly string path;readonly object gate=new();
    readonly List<ProfileEvidence> entries;
    public AdaptiveHistory(string? file=null){
        path=file??Path.Combine(Preferences.DirectoryPath,"zapret-history.json");
        entries=Read(path)??Read(path+".backup")??[];
    }
    static List<ProfileEvidence>? Read(string path){
        try{
            if(!File.Exists(path)||new FileInfo(path).Length>2*1024*1024)return null;
            return JsonSerializer.Deserialize<List<ProfileEvidence>>(File.ReadAllText(path))?.Where(e=>e!=null&&e.Key!=null&&e.Key.Length==64&&e.File!=null&&Path.GetFileName(e.File)==e.File&&e.Critical is >=0 and <=4&&e.Auxiliary is >=0 and <=4).Take(512).ToList();
        }catch{return null;}
    }
    public static string? Key(string folder){
        try{
            if(!Core.IsInstall(folder))return null;
            bool IsPhysicalRoute(NetworkInterface n){
                if(n.OperationalStatus!=OperationalStatus.Up||(n.NetworkInterfaceType!=NetworkInterfaceType.Ethernet&&n.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211&&n.NetworkInterfaceType!=NetworkInterfaceType.GigabitEthernet))return false;
                string d=n.Name+" "+n.Description;
                return !VpnClients.LooksLikeTunnel(n.Name,n.Description)&&!new[]{"virtual","hyper-v","vmware","virtualbox","radmin","zerotier","tailscale"}.Any(s=>d.Contains(s,StringComparison.OrdinalIgnoreCase));
            }
            var networks=new List<string>();
            foreach(var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsPhysicalRoute)){
                var ip=n.GetIPProperties();
                var gateways=ip.GatewayAddresses.Select(x=>x.Address).Where(x=>!x.Equals(IPAddress.Any)&&!x.Equals(IPAddress.IPv6Any)&&!IPAddress.IsLoopback(x)).Select(x=>x.ToString()).OrderBy(x=>x).ToArray();
                if(gateways.Length==0)continue;
                networks.Add(n.Id+"|"+string.Join(",",gateways)+"|"+string.Join(",",ip.DnsAddresses.Select(x=>x.ToString()).OrderBy(x=>x)));
            }
            if(networks.Count==0)return null;
            // Keep only a local hash; no SSID, addresses, or adapter IDs in the history.
            var sb=new StringBuilder("vivi-probes-v1\n"+Path.GetFullPath(folder).ToUpperInvariant()+"\n"+string.Join("\n",networks.OrderBy(x=>x,StringComparer.Ordinal)));
            void FileVersion(string relative){
                string f=Path.Combine(folder,relative);var info=new FileInfo(f);
                sb.Append('\n').Append(relative.ToUpperInvariant()).Append(':').Append(info.Exists?info.Length+"@"+info.LastWriteTimeUtc.Ticks:"missing");
            }
            foreach(var f in new[]{"bin/winws.exe","bin/winws2.exe","service.bat","utils/game_filter.enabled","utils/youtube_ws.enabled","lists/ipset-all.txt","lists/list-general-user.txt","lists/list-exclude-user.txt","lists/ipset-exclude-user.txt"})FileVersion(f);
            foreach(var f in Core.Strategies(folder))FileVersion(f);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }catch{return null;}
    }
    public string[] Candidates(string? key,IEnumerable<string> available){
        if(key==null)return [];
        var valid=available.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock(gate)return entries.Where(e=>e.Key==key&&e.LastGood!=null&&valid.Contains(e.File))
            .OrderByDescending(e=>e.Critical==4).ThenByDescending(e=>e.Auxiliary)
            .ThenByDescending(e=>(e.Successes+1d)/(e.Successes+e.Failures+2d))
            .ThenBy(e=>e.Latency<=0?long.MaxValue:e.Latency).ThenByDescending(e=>e.LastGood)
            .Select(e=>e.File).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
    }
    public void Record(string key,IEnumerable<Score> scores){
        if(key.Length!=64)return;
        lock(gate){
            var before=entries.ToList();var now=DateTime.UtcNow;
            try{
                foreach(var s in scores){
                    if(s.Checks.Length<4||string.IsNullOrEmpty(s.File)||Path.GetFileName(s.File)!=s.File)continue;
                    var old=entries.FirstOrDefault(e=>e.Key==key&&e.File.Equals(s.File,StringComparison.OrdinalIgnoreCase));
                    if(old!=null)entries.Remove(old);
                    entries.Add(new(key,s.File,s.CriticalPassed,s.Checks.Length>=8?s.AuxiliaryPassed:old?.Auxiliary??0,
                        s.CriticalAll?s.Time:old?.Latency??0,
                        Math.Min(10000,(old?.Successes??0)+(s.CriticalAll?1:0)),
                        Math.Min(10000,(old?.Failures??0)+(s.CriticalAll?0:1)),now,s.CriticalAll?now:old?.LastGood));
                }
                entries.Sort((a,b)=>b.LastProbe.CompareTo(a.LastProbe));if(entries.Count>512)entries.RemoveRange(512,entries.Count-512);
                Save();
            }catch{entries.Clear();entries.AddRange(before);throw;}
        }
    }
    void Save(){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            var json=JsonSerializer.SerializeToUtf8Bytes(entries,new JsonSerializerOptions{WriteIndented=true});
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){fs.Write(json);fs.Flush(true);}
            if(File.Exists(path))File.Replace(temp,path,path+".backup",true);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static Score Fake(string name,int critical,int aux,long latency=50)=>new(name,Enumerable.Range(0,8).Select(i=>new Check(i<4?i<critical:i-4<aux,latency,"fixture")).ToArray());
    internal static async Task<bool> SelfTest(){
        string dir=Path.Combine(Path.GetTempPath(),"Vivi-NCC-history-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            var h=new AdaptiveHistory(Path.Combine(dir,"history.json"));string key=new('A',64),second=new('B',64);
            h.Record(key,[Fake("slow.bat",4,4,100),Fake("fast.bat",4,4,20),Fake("partial.bat",3,4,1)]);
            h.Record(second,[Fake("other.bat",4,4)]);
            h=new AdaptiveHistory(Path.Combine(dir,"history.json"));
            if(!h.Candidates(key,["slow.bat","fast.bat","partial.bat","other.bat"]).SequenceEqual(["fast.bat","slow.bat"]))return false;
            if(!h.Candidates(second,["other.bat","fast.bat"]).SequenceEqual(["other.bat"]))return false;
            h.Record(key,[Fake("fast.bat",2,4)]);
            if(h.Candidates(key,["fast.bat","slow.bat"]).FirstOrDefault()!="slow.bat")return false;
            var attempts=new List<string>();
            var chosen=await AdaptiveSelection.FirstWorking(["fast.bat","slow.bat","other.bat"],()=>true,(file,_)=>{attempts.Add(file);return Task.FromResult(file=="slow.bat");},CancellationToken.None);
            if(chosen!="slow.bat"||!attempts.SequenceEqual(["fast.bat","slow.bat"]))return false;
            attempts.Clear();chosen=await AdaptiveSelection.FirstWorking(["a","b"],()=>attempts.Count==0,(file,_)=>{attempts.Add(file);return Task.FromResult(false);},CancellationToken.None);
            if(chosen!=null||attempts.Count!=1)return false;
            attempts.Clear();chosen=await AdaptiveSelection.FirstWorking(["a","b"],()=>false,(file,_)=>{attempts.Add(file);return Task.FromResult(true);},CancellationToken.None);
            if(chosen!=null||attempts.Count!=0)return false; // VPN/network guard refuses any launch
            attempts.Clear();chosen=await AdaptiveSelection.FirstWorking(["a","b"],()=>attempts.Count==0,(file,_)=>{attempts.Add(file);return Task.FromResult(true);},CancellationToken.None);
            if(chosen!=null||attempts.Count!=1)return false; // route changed after a probe
            var fail=new FailureGate();var t=DateTime.UtcNow;
            if(fail.Observe("net",false,false,t)||fail.Observe("net",false,true,t)||!fail.Observe("net",false,true,t.AddSeconds(35)))return false;
            if(fail.Observe("net",false,true,t.AddSeconds(70))||fail.Observe("net",false,true,t.AddSeconds(100)))return false;
            if(fail.Observe("newnet",false,true,t.AddMinutes(4))||fail.Observe("newnet",true,true,t.AddMinutes(5)))return false;
            return true;
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
static class AdaptiveSelection {
    public static async Task<string?> FirstWorking(IEnumerable<string> candidates,Func<bool> safe,Func<string,CancellationToken,Task<bool>> tryOne,CancellationToken ct){
        foreach(var file in candidates.Distinct(StringComparer.OrdinalIgnoreCase)){
            ct.ThrowIfCancellationRequested();if(!safe())return null;
            if(await tryOne(file,ct))return safe()?file:null;
        }
        return null;
    }
}
sealed class FailureGate {
    string lastKey="";int failures;DateTime lastSwitch=DateTime.MinValue;
    public void Reset(){lastKey="";failures=0;}
    public bool Observe(string key,bool healthy,bool internetOnline,DateTime now){
        if(lastKey!=key){lastKey=key;failures=0;}
        if(healthy||!internetOnline){failures=0;return false;}
        failures++;
        if(failures<2||now-lastSwitch<TimeSpan.FromMinutes(2))return false;
        failures=0;lastSwitch=now;return true;
    }
}
