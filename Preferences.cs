using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ViviConnect;
class Preferences {
    public string Folder {get;set;} = "";
    public string Strategy {get;set;} = "";
    public string VpnPath {get;set;} = "";
    public List<string> CustomVpns {get;set;} = []; public bool VpnChoiceExplicit {get;set;}
    public List<LearnedVpn> LearnedVpns {get;set;} = []; public int BackgroundMode {get;set;} = 2; public Guid BackgroundDesktop {get;set;} public bool AllowCombined {get;set;} = true;
    public int SmartMode {get;set;} = 1;
    static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    public static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Vivi Connect NCC");
    internal const string SettingsName="settings-current.json",ProfilesName="learned-vpns.json";
    public static string FilePath=>Path.Combine(DirectoryPath,SettingsName);
        // On the first real launch read the old app's local profiles without changing them.
    public static Preferences Load()=>LoadWithLegacy(DirectoryPath,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Vivi Connect"));
    internal static Preferences LoadWithLegacy(string current,string legacy){
        if(File.Exists(Path.Combine(current,SettingsName))||File.Exists(Path.Combine(current,SettingsName+".backup"))||File.Exists(Path.Combine(current,ProfilesName))||File.Exists(Path.Combine(current,ProfilesName+".backup"))||!Directory.Exists(legacy))return LoadFrom(current);
        return LoadFrom(legacy);
    }
    static T? Read<T>(string file) where T:class {
        try{if(!File.Exists(file)||new FileInfo(file).Length>8*1024*1024)return null;return JsonSerializer.Deserialize<T>(File.ReadAllText(file));}catch{return null;}
    }
    static bool ValidControl(VpnControl? c)=>c!=null&&c.Name!=null&&c.Id!=null&&c.Class!=null&&(c.Name.Length>0||c.Id.Length>0)&&c.Type>0;
    internal static bool ValidProfile(LearnedVpn? p){
        if(p==null||!ValidControl(p.Connect)||!ValidControl(p.Disconnect)||p.Adapters==null||p.Adapters.Any(x=>x==null))return false;
        try{return !string.IsNullOrWhiteSpace(p.Path)&&Path.IsPathFullyQualified(p.Path)&&!p.Path.StartsWith(@"\\")&&Path.GetExtension(p.Path).Equals(".exe",StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    static void AddProfiles(List<LearnedVpn> dest,IEnumerable<LearnedVpn>? profiles) {
        if(profiles==null)return;
        foreach(var item in profiles)if(ValidProfile(item)&&!dest.Any(x=>VpnClients.SamePath(x.Path,item.Path)))dest.Add(item);
    }
    internal static Preferences LoadFrom(string dir){
        string stable=Path.Combine(dir,SettingsName),profileFile=Path.Combine(dir,ProfilesName);
        var stablePrefs=Read<Preferences>(stable)??Read<Preferences>(stable+".backup");
        var old=new List<(string Path,Preferences Value,DateTime Modified)>();
        try{
            if(Directory.Exists(dir))foreach(var path in Directory.EnumerateFiles(dir,"settings*.json")){
                string name=Path.GetFileName(path);
                if(name==SettingsName||!(name=="settings.json"||System.Text.RegularExpressions.Regex.IsMatch(name,@"^settings-\d+(?:\.\d+)+\.json$")))continue;
                var value=Read<Preferences>(path);if(value!=null)old.Add((path,value,File.GetLastWriteTimeUtc(path)));
            }
        }catch{}
        var legacy=old.OrderByDescending(x=>x.Modified).ThenByDescending(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray();
        var p=stablePrefs??legacy.FirstOrDefault().Value??new();
        if(stablePrefs==null&&legacy.Length>0){
            string name=Path.GetFileName(legacy[0].Path);
            if(name is "settings.json" or "settings-1.4.json" or "settings-1.4.1.json"){p.AllowCombined=true;if(p.BackgroundMode==1)p.BackgroundMode=2;}
        }
        var profiles=new List<LearnedVpn>();
        AddProfiles(profiles,Read<List<LearnedVpn>>(profileFile));
        AddProfiles(profiles,Read<List<LearnedVpn>>(profileFile+".backup"));
        AddProfiles(profiles,p.LearnedVpns);
        if(stablePrefs!=null)AddProfiles(profiles,Read<Preferences>(stable+".backup")?.LearnedVpns);
        foreach(var value in legacy)AddProfiles(profiles,value.Value.LearnedVpns);
        p.LearnedVpns=profiles;p.CustomVpns=(p.CustomVpns??[]).Where(x=>!string.IsNullOrWhiteSpace(x)).ToList();
        foreach(var learned in profiles)if(!p.CustomVpns.Any(x=>VpnClients.SamePath(x,learned.Path)))p.CustomVpns.Add(learned.Path);
        p.Folder??="";p.Strategy??="";p.VpnPath??="";p.BackgroundMode=Math.Clamp(p.BackgroundMode,0,2);p.SmartMode=Math.Clamp(p.SmartMode,0,2);
        // Keep any previously learned selected executable instead of switching on boot.
        if(profiles.Any(x=>VpnClients.SamePath(x.Path,p.VpnPath)))p.VpnChoiceExplicit=true;
        return p;
    }
    internal LearnedVpn? FindLearned(string path)=>(LearnedVpns??[]).FirstOrDefault(x=>ValidProfile(x)&&VpnClients.SamePath(x.Path,path));
    public void Save()=>SaveTo(DirectoryPath);
    internal void SaveTo(string dir){
        Directory.CreateDirectory(dir);
        var profiles=new List<LearnedVpn>();AddProfiles(profiles,LearnedVpns);
        // Separate durable profile file is saved first, independently of UI settings.
        AtomicJson(Path.Combine(dir,ProfilesName),profiles);
        AtomicJson(Path.Combine(dir,SettingsName),this);
    }
    static void AtomicJson<T>(string path,T value){
        string json=JsonSerializer.Serialize(value,JsonOptions);
        if(File.Exists(path))try{if(File.ReadAllText(path)==json)return;}catch{}
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            byte[] data=new UTF8Encoding(false).GetBytes(json);
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(data);stream.Flush(true);}
            if(File.Exists(path))File.Replace(temp,path,path+".backup",true);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal void Remember(LearnedVpn profile){
        if(!ValidProfile(profile))throw new InvalidOperationException("Профиль обучения неполный.");
        LearnedVpns??=[];LearnedVpns.RemoveAll(x=>VpnClients.SamePath(x.Path,profile.Path));LearnedVpns.Add(profile);
        VpnPath=profile.Path;VpnChoiceExplicit=true;
        if(!CustomVpns.Any(x=>VpnClients.SamePath(x,profile.Path)))CustomVpns.Add(profile.Path);
    }
    internal static bool SelfTest(){
        string dir=Path.Combine(Path.GetTempPath(),"Vivi-NCC-prefs-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            var control=new VpnControl("Connect","",50000,"",false);
            var disconnect=control with{Name="Disconnect"};
            LearnedVpn a=new(@"C:\Vivi-NCC-fixture\first.exe",control,disconnect,["Fixture tunnel"]);
            LearnedVpn b=new(@"C:\Vivi-NCC-fixture\second.exe",control,disconnect,[]);
            var oldA=new Preferences{VpnPath=a.Path,LearnedVpns=[a]};
            File.WriteAllText(Path.Combine(dir,"settings-1.4.3.json"),JsonSerializer.Serialize(oldA));
            var oldB=new Preferences{VpnPath=b.Path,LearnedVpns=[b]};
            File.WriteAllText(Path.Combine(dir,"settings-1.4.4.json"),JsonSerializer.Serialize(oldB));
            File.SetLastWriteTimeUtc(Path.Combine(dir,"settings-1.4.4.json"),DateTime.UtcNow.AddSeconds(3));
            File.WriteAllText(Path.Combine(dir,"settings-1.4.2.json"),"{broken");
            var p=LoadFrom(dir);
            if(p.FindLearned(a.Path)==null||p.FindLearned(b.Path)==null||p.VpnPath!=b.Path||!p.VpnChoiceExplicit)return false;
            p.SaveTo(dir);p.Remember(b with{Connect=control with{Id="stable"}});p.SaveTo(dir);
            if(LoadFrom(dir).FindLearned(b.Path)?.Connect.Id!="stable")return false;
            // Relaunch the same executable in a separate process with only the test directory.
            string exe=Environment.ProcessPath??throw new InvalidOperationException("Missing executable");
            var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
            if(Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase))psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"Vivi Connect.dll"));
            psi.ArgumentList.Add("--selftest-reload-prefs");psi.ArgumentList.Add(dir);
            using var child=Process.Start(psi)??throw new InvalidOperationException("Could not launch reload test");
            if(!child.WaitForExit(15000)){child.Kill();return false;}if(child.ExitCode!=0)return false;
            File.WriteAllText(Path.Combine(dir,SettingsName),"{broken");
            var recovered=LoadFrom(dir);
            if(recovered.FindLearned(a.Path)==null||recovered.FindLearned(b.Path)?.Connect.Id!="stable")return false;
            var clean=Path.Combine(dir,"new-brand");var absent=Path.Combine(dir,"missing");
            var fresh=LoadWithLegacy(clean,absent);
            if(fresh.LearnedVpns.Count!=0||fresh.Folder!=""||fresh.VpnPath!=""||Directory.Exists(clean))return false;
            var before=File.ReadAllText(Path.Combine(dir,ProfilesName));
            var moved=LoadWithLegacy(clean,dir);
            if(moved.FindLearned(a.Path)==null||moved.FindLearned(b.Path)?.Connect.Id!="stable"||Directory.Exists(clean))return false;
            moved.Remember(a);moved.SaveTo(clean);
            if(LoadWithLegacy(clean,dir).VpnPath!=a.Path||File.ReadAllText(Path.Combine(dir,ProfilesName))!=before)return false;
            return true;
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
    internal static bool ReloadTest(string dir){
        var p=LoadFrom(dir);
        return p.FindLearned(@"C:\Vivi-NCC-fixture\first.exe")!=null&&p.FindLearned(@"C:\Vivi-NCC-fixture\second.exe")?.Connect.Id=="stable"&&p.VpnPath==@"C:\Vivi-NCC-fixture\second.exe"&&p.VpnChoiceExplicit;
    }
}
