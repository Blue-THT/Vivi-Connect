using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Threading;
using F = System.Windows.Forms;
using D = System.Drawing;
using System.Security.Principal;

namespace ViviConnect;

enum VpnState { Unknown, Off, On }
static class Core {
    public static string ZapretRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"zapret");
    public static string[] Installations() {
        if (!Directory.Exists(ZapretRoot)) return [];
        return Directory.EnumerateDirectories(ZapretRoot).Append(ZapretRoot).Where(IsInstall)
            .OrderByDescending(p=>VersionOf(Path.GetFileName(p))).ThenByDescending(p=>p).ToArray();
    }
    public static Version VersionOf(string name) {
        var m=System.Text.RegularExpressions.Regex.Match(name,@"\d+\.\d+\.\d+");
        return m.Success && Version.TryParse(m.Value,out var v)?v:new Version(0,0);
    }
    public static bool IsInstall(string path) {
        try { return Directory.Exists(path) &&
          (File.Exists(Path.Combine(path,"bin","winws2.exe")) || File.Exists(Path.Combine(path,"bin","winws.exe"))) &&
          Directory.EnumerateFiles(path,"general*.bat").Any(); } catch{return false;}
    }
    public static string[] Strategies(string path) => IsInstall(path)
        ? Directory.EnumerateFiles(path,"general*.bat",SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OfType<string>()
          .OrderBy(n=>n.Equals("general.bat",StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray() : [];
    public static bool IsInside(string path,string folder) {
        string prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))+Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }
    public static string ValidateStrategy(string folder,string file) {
        if (!IsInstall(folder) || !Strategies(folder).Contains(file,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Выберите BAT из списка установленного Zapret.");
        string p=Path.GetFullPath(Path.Combine(folder,file));
        if (!IsInside(p,folder) || p.IndexOfAny(['%','!','^','"','&','|','<','>'])>=0) throw new InvalidOperationException("Неподдерживаемый путь к BAT-файлу.");
        return p;
    }
    public static VpnState StateFromButtons(IEnumerable<string> names) {
        var list=names.Select(n=>n.Trim()).ToArray();
        bool on=list.Any(n=>n is "Отключиться" or "Disconnect");
        bool off=list.Any(n=>n is "Подключиться" or "Connect");
        return on==off?VpnState.Unknown:on?VpnState.On:VpnState.Off;
    }
    public static readonly Probe[] Probes=NetworkProbes.Scored;
    public static Task<Score> Test(string file,CancellationToken cancel)=>NetworkProbes.Test(file,false,cancel);
}

static class VisualVpn {
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int L,T,R,B;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    record Word(string Text,double X,double Y,double W,double H);
    internal record Match(VpnState State,int X,int Y,int L,int T,int R,int B,string Server);
    const string Script="""
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null=[Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
$null=[Windows.Storage.Streams.IRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
$null=[Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null=[Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null=[Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
$null=[Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType=WindowsRuntime]
$null=[Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime]
$asTask=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
function Wait-Result($operation,[Type]$resultType) {
    $task=$asTask.MakeGenericMethod($resultType).Invoke($null,@($operation))
    $task.GetAwaiter().GetResult()
}
$file=Wait-Result ([Windows.Storage.StorageFile]::GetFileFromPathAsync($env:VIVI_NCC_OCR_IMAGE)) ([Windows.Storage.StorageFile])
$stream=Wait-Result ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
try {
    $decoder=Wait-Result ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $bitmap=Wait-Result ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    $language=[Windows.Globalization.Language]::new('ru')
    $engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language)
    if($null -eq $engine){$engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()}
    if($null -eq $engine){throw 'Windows OCR is unavailable'}
    $result=Wait-Result ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
    $items=@(foreach($line in $result.Lines){foreach($word in $line.Words){[PSCustomObject]@{Text=$word.Text;X=$word.BoundingRect.X;Y=$word.BoundingRect.Y;W=$word.BoundingRect.Width;H=$word.BoundingRect.Height}}})
    ConvertTo-Json -InputObject $items -Compress
}finally{$stream.Dispose()}
""";
    public static async Task<Match?> Inspect(IntPtr handle,bool requireForeground,CancellationToken token) {
        if(handle==IntPtr.Zero||!GetWindowRect(handle,out var r))return null;
        if(requireForeground&&GetForegroundWindow()!=handle)return null;
        int w=r.R-r.L,h=r.B-r.T;
        if(w<500||h<400||w>3000||h>2000)return null;
        string image=Path.Combine(Path.GetTempPath(),"Vivi-NCC-"+Guid.NewGuid().ToString("N")+".png");
        try {
            using(var bmp=new D.Bitmap(w,h)){
                using(var gfx=D.Graphics.FromImage(bmp)){
                    if(GetForegroundWindow()==handle)gfx.CopyFromScreen(r.L,r.T,0,0,new D.Size(w,h));
                    else{
                        IntPtr dc=gfx.GetHdc();try{if(!PrintWindow(handle,dc,2))return null;}finally{gfx.ReleaseHdc(dc);}
                    }
                }
                bmp.Save(image,D.Imaging.ImageFormat.Png);
            }
            var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"System32\WindowsPowerShell\v1.0\powershell.exe")){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8};
            foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command",Script})psi.ArgumentList.Add(a);
            psi.Environment["VIVI_NCC_OCR_IMAGE"]=image;
            using var proc=Process.Start(psi)??throw new InvalidOperationException("Не удалось запустить Windows OCR.");
            string json;
            var result=proc.StandardOutput.ReadToEndAsync(token);var error=proc.StandardError.ReadToEndAsync(token);
            try{await proc.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(15),token);json=await result;}
            catch{try{if(!proc.HasExited)proc.Kill();}catch{}throw;}
            if(proc.ExitCode!=0)throw new InvalidOperationException("Windows OCR не смог распознать окно VPN: "+(await error).Trim());
            var words=JsonSerializer.Deserialize<Word[]>(json.Trim(),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??[];
            string Normalize(string s)=>s.Trim().ToLowerInvariant();
            VpnState FromWord(string s)=>Normalize(s) switch{"отключиться" or "disconnect"=>VpnState.On,"подключиться" or "connect"=>VpnState.Off,_=>VpnState.Unknown};
            var candidates=words.Where(x=>x.X+x.W/2>w*.47 && x.Y+x.H/2>h*.55 && FromWord(x.Text)!=VpnState.Unknown).ToArray();
            if(candidates.Length!=1)return null;
            var button=candidates[0];
            string server=FromWord(button.Text)==VpnState.On?ServerFromWords(words,w,h):"";
            // Only click a positively recognized, unique control in the expected half of the VPN window.
            return new(FromWord(button.Text),r.L+(int)(button.X+button.W/2),r.T+(int)(button.Y+button.H/2),r.L,r.T,r.R,r.B,server);
        }finally{try{if(File.Exists(image))File.Delete(image);}catch{}}
    }
    static string ServerFromWords(Word[] words,int width,int height) {
        var right=words.Where(x=>x.X+x.W/2>width*.49).OrderBy(x=>x.Y+x.H/2).ToList();
        var rows=new List<List<Word>>();
        foreach(var x in right){
            double cy=x.Y+x.H/2;
            var row=rows.LastOrDefault();
            if(row==null||Math.Abs(cy-(row[0].Y+row[0].H/2))>Math.Max(5,x.H*.55)){row=[];rows.Add(row);}
            row.Add(x);
        }
        foreach(var row in rows.Where(a=>a[0].Y<height*.30&&a[0].Y>height*.04)){
            var line=string.Join(" ",row.OrderBy(x=>x.X).Select(x=>x.Text));
            var m=System.Text.RegularExpressions.Regex.Match(line,@"\b(?:\d{1,3}\s*\.\s*){3}\d{1,3}\b");
            if(m.Success&&IPAddress.TryParse(m.Value.Replace(" ",""),out var ip)){
                string name=line[..m.Index].Trim(' ','·','-','•',':','|');
                if(name.Length>1)return name+"  ·  "+ip;
            }
        }
        foreach(var row in rows.Where(a=>a[0].Y>height*.60&&a[0].Y<height*.86)){
            string line=string.Join(" ",row.OrderBy(x=>x.X).Select(x=>x.Text));
            if(line.Contains("сервер",StringComparison.OrdinalIgnoreCase)&&line.Contains(','))return line;
        }
        return "";
    }
    public static void Click(IntPtr handle,Match selector) {
        if(GetForegroundWindow()!=handle||!GetWindowRect(handle,out var r)||r.L!=selector.L||r.T!=selector.T||r.R!=selector.R||r.B!=selector.B)
            throw new InvalidOperationException("Окно VPN было перемещено или потеряло фокус. Повтори действие.");
        var previous=F.Cursor.Position;
        if(!SetCursorPos(selector.X,selector.Y))throw new InvalidOperationException("Не удалось выбрать распознанную кнопку VPN.");
        mouse_event(0x0002,0,0,0,UIntPtr.Zero);mouse_event(0x0004,0,0,0,UIntPtr.Zero);
        SetCursorPos(previous.X,previous.Y);
    }
}

sealed class Integration {
    readonly Preferences p;
    readonly Action<string> log;
    volatile VpnState visual=VpnState.Unknown;
    IntPtr cachedVpnWindow;
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,System.Text.StringBuilder text,int max);
    delegate bool WindowEnum(IntPtr h,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowEnum proc,IntPtr l);
    AutomationElement? Remember(AutomationElement w){try{var h=(IntPtr)w.Current.NativeWindowHandle;if(h==IntPtr.Zero||!WindowMatches(h))return null;cachedVpnWindow=h;return w;}catch{return null;}}
    bool WindowMatches(IntPtr h){if(h==IntPtr.Zero||!IsWindow(h))return false;GetWindowThreadProcessId(h,out uint pid);return pid!=0&&VpnLearning.Belongs((int)pid,p.VpnPath);}
    AutomationElement? FindNativeWindow(int pid){
        var hits=new List<IntPtr>();EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out uint owner);if(owner==(uint)pid&&IsWindowVisible(h)){var t=new System.Text.StringBuilder(256);if(GetWindowText(h,t,t.Capacity)>0&&t.ToString().Contains(Path.GetFileNameWithoutExtension(p.VpnPath).Replace(" 3.0",""),StringComparison.OrdinalIgnoreCase))hits.Add(h);}return true;},IntPtr.Zero);
        if(hits.Count!=1)return null;try{return Remember(AutomationElement.FromHandle(hits[0]));}catch{return null;}
    }
    public string ServerInfo {get;private set;}="";
    readonly ActiveVpnServer activeServer=new();
    public ActiveServer? CurrentServer() {
        if(!VpnClients.IsHide(p.VpnPath)||VpnStatus()!=VpnState.On)return null;
        string? dir=Path.GetDirectoryName(p.VpnPath);
        if(dir==null)return null;
        return activeServer.Read(Path.Combine(dir,"Logs.log"));
    }
    public Integration(Preferences preferences,Action<string> write){p=preferences;log=write;}
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int n);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    static string? Image(Process p){try{return p.MainModule?.FileName;}catch{return null;}}
    Process[] VpnProcesses() {
        if(!VpnClients.ValidPath(p.VpnPath))return [];
        var found=new List<Process>();
        foreach(var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(p.VpnPath))){
            var image=Image(proc);
            if(image!=null && VpnClients.SamePath(image,p.VpnPath))found.Add(proc);
            else proc.Dispose();
        }
        return found.ToArray();
    }
    public LearnedVpn? Learned => p.FindLearned(p.VpnPath);
    bool OwnsAdapter(string n)=>VpnClients.OwnsAdapter(p.VpnPath,n)||(Learned?.Owns(n)??false);
    public string? OtherTunnel() => VpnClients.ActiveTunnels().FirstOrDefault(n=>!OwnsAdapter(n));
    public bool CanAutomate => Learned!=null||VpnClients.IsHide(p.VpnPath)||VpnClients.IsAmnezia(p.VpnPath);
    volatile bool vpnManuallyOpen;
    readonly Dictionary<IntPtr,DateTime> lastMoveAttempt=new();
    readonly HashSet<int> missingZapretWindow=new();
    void PutManaged(IntPtr handle,string label,bool automatic){
        if(handle==IntPtr.Zero||p.BackgroundMode==0||!BackgroundWindows.Visible(handle))return;
        if(p.BackgroundMode==2&&p.BackgroundDesktop!=Guid.Empty&&BackgroundWindows.DesktopOf(handle)==p.BackgroundDesktop)return;
        if(automatic&&lastMoveAttempt.TryGetValue(handle,out var last)&&DateTime.UtcNow-last<TimeSpan.FromSeconds(15))return;
        lastMoveAttempt[handle]=DateTime.UtcNow;
        BackgroundWindows.PutAway(handle,p.BackgroundMode,p.BackgroundDesktop,s=>log(label+": "+s));
    }
    public void BackgroundVpn()=>MoveVpnWindows(false);
    void MoveVpnWindows(bool automatic){
        if(!automatic)vpnManuallyOpen=false;
        if(!CanAutomate||p.BackgroundMode==0||(automatic&&vpnManuallyOpen))return;
        foreach(var proc in VpnProcesses()){
            using(proc){
                try{
                    var handles=BackgroundWindows.WindowsForPid(proc.Id).Append(proc.MainWindowHandle).Distinct().Where(WindowMatches);
                    foreach(var h in handles)PutManaged(h,"VPN",automatic);
                }catch{}
            }
        }
    }
    public void BackgroundZapret()=>MoveZapretWindows(false);
    void MoveZapretWindows(bool automatic){
        if(p.BackgroundMode==0||!Core.IsInstall(p.Folder))return;
        var strategies=Core.Strategies(p.Folder);
        foreach(var proc in ZapretProcesses()){using(proc){try{
            var path=Image(proc);
            if(path==null||!Core.IsInside(path,Path.Combine(p.Folder,"bin")))continue;
            var h=proc.MainWindowHandle;
            if(!BackgroundWindows.Visible(h))h=BackgroundWindows.FindZapretConsole(proc.Id,strategies);
            if(h==IntPtr.Zero){
                if(missingZapretWindow.Add(proc.Id))log("Zapret: отдельное видимое окно не найдено. Повторим обнаружение; чужие вкладки терминала не перемещаются.");
            }else{missingZapretWindow.Remove(proc.Id);PutManaged(h,"Zapret",automatic);}
        }catch(Exception e){if(missingZapretWindow.Add(proc.Id))log("Zapret: не удалось определить окно: "+e.Message);}}}
    }
    public void AutoBackground(){
        if(p.BackgroundMode!=2||p.BackgroundDesktop==Guid.Empty)return;
        MoveVpnWindows(true);MoveZapretWindows(true);
    }
    public void InspectWindowTargets(){
        var target=p.BackgroundDesktop;
        Console.WriteLine("Background mode="+p.BackgroundMode+"; target="+target);
        foreach(var proc in VpnProcesses())using(proc){
            foreach(var h in BackgroundWindows.WindowsForPid(proc.Id).Append(proc.MainWindowHandle).Distinct().Where(WindowMatches))
                Console.WriteLine("VPN hwnd="+h+" desktop="+BackgroundWindows.DesktopOf(h)+" visible="+BackgroundWindows.Visible(h));
        }
        foreach(var proc in ZapretProcesses())using(proc){
            var path=Image(proc);if(path==null||!Core.IsInside(path,Path.Combine(p.Folder,"bin")))continue;
            var h=BackgroundWindows.FindZapretConsole(proc.Id,Core.Strategies(p.Folder));
            Console.WriteLine("Zapret pid="+proc.Id+" hwnd="+h+" desktop="+BackgroundWindows.DesktopOf(h));
        }
    }
    public void OpenVpnClient(){
        vpnManuallyOpen=true;
        if(!VpnClients.ValidPath(p.VpnPath))throw new InvalidOperationException("Сначала выбери установленный VPN.");
        var h=WindowHandle();
        if(h!=IntPtr.Zero){if(p.BackgroundMode==2){var current=BackgroundWindows.CurrentDesktop();if(current==Guid.Empty||(BackgroundWindows.DesktopOf(h)!=current&&!BackgroundWindows.Move(h,current)))throw new InvalidOperationException("Не удалось вернуть окно VPN на текущий рабочий стол.");}ShowWindow(h,9);SetForegroundWindow(h);return;}
        Process.Start(new ProcessStartInfo(p.VpnPath){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(p.VpnPath)!})?.Dispose();
    }
    public async Task OpenVpnForTraining(Guid desktop){
        if(desktop==Guid.Empty||BackgroundWindows.CurrentDesktop()!=desktop)throw new InvalidOperationException("Вернись на рабочий стол, где открыт мастер обучения.");
        if(!VpnClients.ValidPath(p.VpnPath))throw new InvalidOperationException("Выбранный VPN не найден.");
        vpnManuallyOpen=true;
        var h=WindowHandle();
        if(h==IntPtr.Zero){
            if(!ClientRunning())using(Process.Start(new ProcessStartInfo(p.VpnPath){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(p.VpnPath)!,WindowStyle=ProcessWindowStyle.Normal})){}
            for(int i=0;i<30&&h==IntPtr.Zero;i++){await Task.Delay(350);h=WindowHandle();}
        }
        if(h==IntPtr.Zero||!WindowMatches(h))throw new InvalidOperationException("Открой главное окно выбранного VPN через его значок; мастер не будет переключать рабочий стол.");
        if(BackgroundWindows.CurrentDesktop()!=desktop)throw new InvalidOperationException("Вернись к мастеру обучения.");
        if(BackgroundWindows.DesktopOf(h)!=desktop&&!BackgroundWindows.Move(h,desktop))throw new InvalidOperationException("Не удалось перенести окно VPN на стол мастера.");
        if(BackgroundWindows.CurrentDesktop()!=desktop||BackgroundWindows.DesktopOf(h)!=desktop)throw new InvalidOperationException("Окно VPN не на столе мастера обучения.");
        ShowWindow(h,9);SetForegroundWindow(h);
    }
    public void ResetVpn(){
        visual=VpnState.Unknown;ServerInfo="";cachedVpnWindow=IntPtr.Zero;vpnManuallyOpen=false;lastMoveAttempt.Clear();
    }
    AutomationElement? VpnWindow() {
        if(WindowMatches(cachedVpnWindow)){try{return AutomationElement.FromHandle(cachedVpnWindow);}catch{}}else cachedVpnWindow=IntPtr.Zero;
        foreach(var proc in VpnProcesses()) {
            using(proc) {
                try {
                    var ws=AutomationElement.RootElement.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ProcessIdProperty,proc.Id));
                    foreach(AutomationElement w in ws) {
                        if(w.Current.Name.Contains(Path.GetFileNameWithoutExtension(p.VpnPath).Replace(" 3.0",""),StringComparison.OrdinalIgnoreCase)
                           && w.Current.ControlType==ControlType.Window){var remembered=Remember(w);if(remembered!=null)return remembered;}
                    }
                    if(proc.MainWindowHandle!=IntPtr.Zero){var remembered=Remember(AutomationElement.FromHandle(proc.MainWindowHandle));if(remembered!=null)return remembered;}
                    var native=FindNativeWindow(proc.Id);if(native!=null)return native;
                }catch{}
            }
        }
        return null;
    }
    static string ButtonName(AutomationElement button) {
        try {
            var name=button.Current.Name.Trim();
            if(name.Length>0) return name;
            var texts=button.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
            foreach(AutomationElement t in texts) {
                var v=t.Current.Name.Trim();
                if(v is "Отключиться" or "Disconnect" or "Подключиться" or "Connect") return v;
            }
        } catch{}
        return "";
    }
    static AutomationElement[] Buttons(AutomationElement w) {
        try{return w.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)).Cast<AutomationElement>().ToArray();}catch{return [];}
    }
    VpnState AccessibleStatus() {
        var window=VpnWindow();
        if(window is null) return VpnState.Unknown;
        if(Learned is LearnedVpn profile)return VpnLearning.State(window,profile,AdapterUp());
        return Core.StateFromButtons(Buttons(window).Where(b=>{try{return b.Current.IsEnabled;}catch{return false;}}).Select(ButtonName));
    }
    bool AdapterUp() {
        try{return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n=>
            OwnsAdapter(n.Name)&&
            n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up);}catch{return false;}
    }
    bool ClientRunning(){var ps=VpnProcesses();try{return ps.Length>0;}finally{foreach(var x in ps)x.Dispose();}}
    public VpnState VpnStatus() {
        if(AdapterUp())return VpnState.On; if(!CanAutomate)return VpnState.Unknown;
        var status=AccessibleStatus();
        if(status!=VpnState.Unknown)return status;
        if(!ClientRunning())return VpnClients.IsHide(p.VpnPath)&&Learned==null?VpnState.Off:VpnState.Unknown;
        return visual==VpnState.Off?VpnState.Off:VpnState.Unknown;
    }
    IntPtr WindowHandle() {
        if(WindowMatches(cachedVpnWindow))return cachedVpnWindow;
        try{
            foreach(var proc in VpnProcesses())using(proc){
                var candidates=BackgroundWindows.WindowsForPid(proc.Id);
                if(WindowMatches(proc.MainWindowHandle))return cachedVpnWindow=proc.MainWindowHandle;
                if(candidates.Length==1&&WindowMatches(candidates[0]))return cachedVpnWindow=candidates[0];
            }
            return (IntPtr)(VpnWindow()?.Current.NativeWindowHandle??0);
        }catch{return IntPtr.Zero;}
    }
    // Automation may cause a client to activate itself. Keep its window on the
    // user's current desktop, minimized, before invoking any controls.
    async Task<AutomationElement?> BringForAutomation(CancellationToken token){
        var h=WindowHandle();
        if(h==IntPtr.Zero)return null;
        var current=BackgroundWindows.CurrentDesktop();
        if(current==Guid.Empty)return null;
        if(p.BackgroundMode==2){
            if(!BackgroundWindows.BringMinimized(h,current)){
                log("Не удалось безопасно подготовить окно VPN без смены рабочего стола.");
                return null;
            }
            await Task.Delay(350,token);
        }else if(BackgroundWindows.DesktopOf(h)!=current)return null;
        if(BackgroundWindows.CurrentDesktop()!=current||BackgroundWindows.DesktopOf(h)!=current)return null;
        try{return VpnWindow();}catch{return null;}
    }
    async Task<AutomationElement?> LaunchForAutomation(CancellationToken token){
        // Launch a new client only, never raise an existing off-desktop window
        // via its single-instance executable.
        if(ClientRunning())return await BringForAutomation(token);
        using var proc=Process.Start(new ProcessStartInfo(p.VpnPath){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(p.VpnPath)!,WindowStyle=p.BackgroundMode>0?ProcessWindowStyle.Minimized:ProcessWindowStyle.Normal});
        for(int i=0;i<30&&WindowHandle()==IntPtr.Zero;i++)await Task.Delay(500,token);
        return await BringForAutomation(token);
    }
    async Task<AutomationElement?> ExposeIfNeeded(CancellationToken token){
        var h=WindowHandle();
        if(h==IntPtr.Zero)return null;
        var current=BackgroundWindows.CurrentDesktop();
        if(current==Guid.Empty)return null;
        if(BackgroundWindows.DesktopOf(h)!=current){
            if(p.BackgroundMode!=2||!BackgroundWindows.BringMinimized(h,current))return null;
        }
        if(!BackgroundWindows.RestoreWithoutActivation(h))return null;
        await Task.Delay(300,token);
        if(BackgroundWindows.CurrentDesktop()!=current||BackgroundWindows.DesktopOf(h)!=current)return null;
        return VpnWindow();
    }
    bool SafeControlWindow(){
        var h=WindowHandle();var current=BackgroundWindows.CurrentDesktop();
        return h!=IntPtr.Zero&&current!=Guid.Empty&&BackgroundWindows.DesktopOf(h)==current&&WindowMatches(h);
    }
    public async Task<VpnState> InspectVisual(bool foreground,CancellationToken token){
        if(!VpnClients.IsHide(p.VpnPath))return AccessibleStatus(); var m=await VisualVpn.Inspect(WindowHandle(),foreground,token);
        if(m is null)return VpnState.Unknown;
        visual=m.State;if(m.State==VpnState.On&&m.Server.Length>0)ServerInfo=m.Server;else if(m.State==VpnState.Off)ServerInfo="";return m.State;
    }
    public async Task<VpnState> ResolveVpnState(CancellationToken token) {
        if(!VpnClients.ValidPath(p.VpnPath)) throw new InvalidOperationException("Выбранный VPN-клиент не найден."); if(!CanAutomate)return VpnState.Unknown;
        if(AdapterUp())return VpnState.On; var initial=AccessibleStatus();
        if(initial!=VpnState.Unknown)return initial;
        if(!ClientRunning()&&!AdapterUp()&&VpnClients.IsHide(p.VpnPath)&&Learned==null){visual=VpnState.Off;return VpnState.Off;}
        var w=ClientRunning()?await BringForAutomation(token):await LaunchForAutomation(token);
        if(w!=null&&SafeControlWindow()){
            var hiddenStatus=AccessibleStatus();if(hiddenStatus!=VpnState.Unknown)return hiddenStatus;
        }
        w=await ExposeIfNeeded(token);
        if(w==null||!SafeControlWindow())return VpnState.Unknown;
        for(int i=0;i<3 && AccessibleStatus()==VpnState.Unknown;i++) await Task.Delay(300,token);
        var v=AccessibleStatus();
        if(v!=VpnState.Unknown)return v;
        return Learned!=null?VpnState.Unknown:await InspectVisual(false,token);
    }
    public async Task EnsureVpn(bool turnOn,CancellationToken token){
        try{await EnsureVpnCore(turnOn,token);}
        finally{if(p.BackgroundMode>0)BackgroundVpn();}
    }
    async Task EnsureVpnCore(bool turnOn,CancellationToken token) {
        if(!CanAutomate)throw new InvalidOperationException("Этим VPN нужно управлять в его собственном окне.");
        var other=OtherTunnel();
        if(other!=null)throw new InvalidOperationException("Обнаружен другой активный туннель: "+other+". Не запускай два VPN одновременно. Отключи его вручную.");
        var expected=turnOn?VpnState.On:VpnState.Off;
        var state=await ResolveVpnState(token);
        if(state==expected){if(expected==VpnState.Off&&AdapterUp())throw new InvalidOperationException("VPN всё ещё активен по состоянию адаптера.");if(expected==VpnState.Off)ServerInfo="";return;}
        var w=ClientRunning()?await BringForAutomation(token):turnOn?await LaunchForAutomation(token):null;
        if(w==null)w=await ExposeIfNeeded(token);
        if(w is null || state==VpnState.Unknown||!SafeControlWindow()) throw new InvalidOperationException(
            "Не удалось уверенно определить состояние VPN. Открой главное окно выбранного VPN и "+(turnOn?"подключись":"отключись")+", затем повтори действие или настрой обучение. Zapret не будет запущен при неизвестном состоянии VPN.");
        if(Learned is LearnedVpn learned){
            // Use the learned control in the background when accessible. Restore only if necessary.
            var control=turnOn?learned.Connect:learned.Disconnect;
            if(VpnLearning.Find(w,control).Length!=1)w=await BringForAutomation(token);
            if(VpnLearning.Find(w,control).Length!=1){log("Клиенту нужен доступ к видимому окну.");w=await ExposeIfNeeded(token);}
            if(w==null||!SafeControlWindow()||VpnStatus()!=state||OtherTunnel()!=null)throw new InvalidOperationException("Состояние клиента изменилось или окно не на текущем столе. Повтори действие.");
            VpnLearning.Invoke(w,control,p.VpnPath);
            for(int i=0;i<30;i++){
                await Task.Delay(1000,token);
                var seen=VpnStatus();
                if(seen==expected && (expected==VpnState.On?(learned.Adapters.Length==0||AdapterUp()):!AdapterUp()) && OtherTunnel()==null){log("VPN: "+(turnOn?"подключён":"отключён")+" (обученный профиль)");return;}
            }
            throw new InvalidOperationException("VPN не подтвердил переключение. Открой клиент или переобучи профиль.");
        }
        AutomationElement[] Candidates(AutomationElement? win)=>win==null?[]:Buttons(win).Where(b=>{try{return b.Current.IsEnabled && (turnOn?ButtonName(b) is "Подключиться" or "Connect":ButtonName(b) is "Отключиться" or "Disconnect");}catch{return false;}}).ToArray();
        var candidates=Candidates(w);
        if(candidates.Length!=1){w=await BringForAutomation(token);candidates=Candidates(w);}
        if(candidates.Length!=1){w=await ExposeIfNeeded(token);candidates=Candidates(w);}
        bool usedVisual=false;
        if(candidates.Length==1 && SafeControlWindow()&&VpnStatus()==state&&OtherTunnel()==null&&candidates[0].TryGetCurrentPattern(InvokePattern.Pattern,out object pat)) ((InvokePattern)pat).Invoke();
        else{
            if(!VpnClients.IsHide(p.VpnPath))throw new InvalidOperationException("Кнопка клиента недоступна. Открой главное окно VPN или обучи профиль в настройках.");
            if(OtherTunnel()!=null||VpnStatus()!=state)throw new InvalidOperationException("Состояние VPN изменилось. Повтори действие.");
            if(p.BackgroundMode>0||!SafeControlWindow())throw new InvalidOperationException("Этот клиент требует видимого окна для распознавания кнопки. Обучи его через настройки или открой вручную. Рабочий стол не переключаем.");
            var h=WindowHandle();
            var button=await VisualVpn.Inspect(h,false,token);
            if(button is null||button.State!=state||OtherTunnel()!=null||(state==VpnState.Off&&AdapterUp()))throw new InvalidOperationException("Не удалось надёжно распознать кнопку VPN. Открой главное окно VPN, не перекрывай его и повтори.");
            VisualVpn.Click(h,button);usedVisual=true;visual=VpnState.Unknown;
        }
        for(int i=0;i<15;i++) {
            await Task.Delay(1200,token);
            VpnState seen=usedVisual?await InspectVisual(false,token):AccessibleStatus(); if(VpnClients.IsAmnezia(p.VpnPath)&&AdapterUp())seen=VpnState.On;
            if(seen==expected && (expected==VpnState.On ? AdapterUp() || (!usedVisual&&!VpnClients.IsAmnezia(p.VpnPath)) : !AdapterUp())){if(!turnOn)ServerInfo="";log("VPN: "+(turnOn?"подключён":"отключён")+(turnOn&&ServerInfo.Length>0?" — "+ServerInfo:""));return;}
        }
        throw new InvalidOperationException("VPN не подтвердил переключение за 30 секунд. Проверь клиент.");
    }
    Process[] ZapretProcesses() => new[]{"winws","winws2"}.SelectMany(Process.GetProcessesByName).ToArray();
    record ManagedIdentity(int Pid,long Started);
    record ManagedLaunch(string Folder,string File,ManagedIdentity[] Processes);
    volatile ManagedLaunch? managedZapret;
    static ManagedIdentity? Identity(Process proc){try{return new(proc.Id,proc.StartTime.ToUniversalTime().Ticks);}catch{return null;}}
    public bool ManagedZapretAlive(string folder,string file){
        var launch=managedZapret;if(launch==null||!VpnClients.SamePath(folder,launch.Folder)||!file.Equals(launch.File,StringComparison.OrdinalIgnoreCase))return false;
        var ps=ZapretProcesses();
        try{return ps.Length>0&&ps.Length==launch.Processes.Length&&ps.All(x=>Identity(x) is ManagedIdentity id&&launch.Processes.Contains(id)&&Image(x) is string exe&&Core.IsInside(exe,Path.Combine(folder,"bin")));}
        finally{foreach(var x in ps)x.Dispose();}
    }
    public async Task StopManagedZapret(CancellationToken token){
        var launch=managedZapret;
        if(launch==null||!ManagedZapretAlive(launch.Folder,launch.File))throw new InvalidOperationException("Не удалось подтвердить, что Zapret запущен именно Vivi Connect. Чужой процесс оставлен без изменений.");
        var ps=ZapretProcesses();
        try{
            if(ps.Length!=launch.Processes.Length||ps.Any(x=>Identity(x) is not ManagedIdentity id||!launch.Processes.Contains(id)))throw new InvalidOperationException("Состав процессов Zapret изменился; автопереключение отменено.");
            foreach(var proc in ps){if(!proc.HasExited){proc.Kill();await proc.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);}}
        }finally{foreach(var x in ps)x.Dispose();}
        managedZapret=null;
        if(ProcessStatus()!="не запущен")throw new InvalidOperationException("Обнаружен другой процесс Zapret; автоматический запуск отменён.");
    }
    bool OwnZapret(string? file) => file is not null && (Core.IsInside(file,Core.ZapretRoot) || (!string.IsNullOrWhiteSpace(p.Folder)&&Core.IsInside(file,p.Folder)));
    public string ProcessStatus() {
        var ps=ZapretProcesses();
        try {return ps.Length==0?"не запущен":ps.All(x=>OwnZapret(Image(x)))?"запущен":"обнаружен другой процесс";} finally{foreach(var x in ps)x.Dispose();}
    }
    public async Task StopZapret(CancellationToken token) {
        var ps=ZapretProcesses();
        try {
            if(ps.Any(x=>!OwnZapret(Image(x)))) throw new InvalidOperationException("Найден неизвестный winws-процесс. Останови его вручную, чтобы не завершить чужой процесс.");
            foreach(var proc in ps){if(!proc.HasExited) {proc.Kill(); await proc.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);}}
        } finally{foreach(var x in ps)x.Dispose();}
        await Task.Delay(500,token);
        if(ProcessStatus()!="не запущен")throw new InvalidOperationException("Zapret снова запустился как служба. Останови его через service.bat, затем повтори.");
        managedZapret=null;
    }
    public static bool ZapretAllowed(bool combined,bool isolate,bool other,bool active,VpnState state,bool manualConfirmedOff)=>
        (combined&&!isolate)||(!other&&!active&&(manualConfirmedOff||state==VpnState.Off));
    public async Task StartZapret(string file,CancellationToken token,bool manualConfirmedOff=false,bool isolate=false,bool strictManaged=false) {
        string batch=Core.ValidateStrategy(p.Folder,file);
        if(!ZapretAllowed(p.AllowCombined,isolate,OtherTunnel()!=null,VpnClients.ActiveTunnels().Any(),VpnStatus(),manualConfirmedOff))
            throw new InvalidOperationException("VPN не подтверждён как отключённый.");
        if(strictManaged){
            if(ProcessStatus()!="не запущен")await StopManagedZapret(token);
            if(ProcessStatus()!="не запущен")throw new InvalidOperationException("Обнаружен посторонний процесс Zapret.");
        }else if(ProcessStatus()!="не запущен")await StopZapret(token);
        managedZapret=null;
        if(isolate&&VpnClients.ActiveTunnels().Length!=0)throw new InvalidOperationException("Во время подбора появился VPN. Автоматический запуск отменён.");
        var started=DateTime.UtcNow;
        var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")){
            WorkingDirectory=p.Folder,Arguments="/d /c call \""+batch+"\"",UseShellExecute=false,CreateNoWindow=true
        };
        // Full test and automatic retries must not spawn update checks for each BAT.
        if(isolate)psi.Environment["NO_UPDATE_CHECK"]="1";
        using var cmd=Process.Start(psi)??throw new InvalidOperationException("Не удалось запустить BAT.");
        try { for(int i=0;i<24;i++) {
            await Task.Delay(500,token);
            var active=ZapretProcesses();
            try { if(active.Any(x=>{var path=Image(x);return path!=null && Core.IsInside(path,Path.Combine(p.Folder,"bin"));})){
                    var verified=active.Select(Identity).Where(x=>x!=null&&x.Started>=started.AddSeconds(-1).Ticks).Cast<ManagedIdentity>().ToArray();
                    if(verified.Length==active.Length&&active.All(x=>Image(x) is string image&&Core.IsInside(image,Path.Combine(p.Folder,"bin"))))
                        managedZapret=new(p.Folder,file,verified);
                    log("Запущен "+file);BackgroundZapret();if(!isolate&&p.BackgroundMode==2){await Task.Delay(400,token);MoveZapretWindows(true);}return;
                } } finally{foreach(var proc in active)proc.Dispose();}
            if(cmd.HasExited && cmd.ExitCode!=0) throw new InvalidOperationException("BAT завершился с кодом "+cmd.ExitCode);
        }
        throw new InvalidOperationException("BAT не запустил winws. Проверь права или сам BAT-файл.");
        }catch {try{if(!cmd.HasExited){cmd.Kill(entireProcessTree:true);await cmd.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));}}catch{}throw;}
    }
}
static class Program {
    [STAThread] public static void Main(string[] args) {

        if(args.Contains("--selftest-reload-prefs")){
            int at=Array.IndexOf(args,"--selftest-reload-prefs");Environment.ExitCode=at+1<args.Length&&Preferences.ReloadTest(args[at+1])?0:8;return;
        }

        if(args.Contains("--inspect-saved-profiles")){var prefs=Preferences.Load();Console.WriteLine("Saved profiles: "+prefs.LearnedVpns.Count+"; selected="+Path.GetFileName(prefs.VpnPath)+"; trained="+(prefs.FindLearned(prefs.VpnPath)!=null));foreach(var item in prefs.LearnedVpns)Console.WriteLine("Trained: "+Path.GetFileName(item.Path));return;}
        if(args.Contains("--inspect-fixnet-learning")){var profile=VpnClients.Discover([]).FirstOrDefault(x=>VpnClients.IsFixnet(x.Path));Environment.ExitCode=profile!=null&&VpnLearning.InspectFixnet(profile.Path,Console.WriteLine)?0:9;return;}
        if(args.Contains("--selftest-console")){LearningTests.TestConsole();return;}
        if(args.Contains("--inspect-window-targets")){var prefs=Preferences.Load();new Integration(prefs,Console.WriteLine).InspectWindowTargets();return;}
        if(args.Contains("--inspect-filters")){
            foreach(var dir in Core.Installations())try{var t=new ZapretTuning(dir);var f=t.Read();Console.WriteLine(Path.GetFileName(dir)+": game="+f.Game+"/"+f.IPset+", supported="+t.GameSupported+", youtube="+f.Youtube+", choices="+string.Join(",",t.YoutubeModes));}catch(Exception e){Console.WriteLine(Path.GetFileName(dir)+": "+e.Message);}
            return;
        }
        if(args.Contains("--inspect-desktops")){var ds=BackgroundWindows.Desktops();Console.WriteLine("Desktop count: "+ds.Length);foreach(var d in ds)Console.WriteLine(d.Number);return;}
        if(args.Contains("--fixture-focus-vpn")){LearningTests.Fixture(true);return;}
        if(args.Contains("--fixture-vpn")){LearningTests.Fixture();return;}


        if(args.Contains("--selftest-learning")){LearningTests.Run();return;}
        if(args.Contains("--selftest-desktops")){LearningTests.TestDesktops();return;}
        if(args.Contains("--inspect-clients")){
            var prefs=Preferences.Load();var profiles=VpnClients.Discover(prefs.CustomVpns??[]);
            foreach(var profile in profiles){
                prefs.VpnPath=profile.Path;var i=new Integration(prefs,_=>{});
                Console.WriteLine(profile.Name+": "+i.VpnStatus()+"; other="+(i.OtherTunnel()??"none"));
            }
            Console.WriteLine("Active tunnel count: "+VpnClients.ActiveTunnels().Length);
            return;
        }
        if(args.Contains("--inspect-server")){
            var prefs=Preferences.Load();var i=new Integration(prefs,Console.WriteLine);
            Console.WriteLine("VPN="+i.VpnStatus());Console.WriteLine("Server="+i.CurrentServer()?.Name);return;
        }
        if(args.Contains("--inspect-vpn")){
            var p=Preferences.Load();var i=new Integration(p,Console.WriteLine);
            Console.WriteLine("VPN="+i.VpnStatus());Console.WriteLine("Zapret="+i.ProcessStatus());return;
        }
        if(args.Contains("--inspect-ocr")){
            var prefs=Preferences.Load();var i=new Integration(prefs,Console.WriteLine);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            Console.WriteLine("OCR="+i.InspectVisual(false,timeout.Token).GetAwaiter().GetResult());Console.WriteLine("Server="+i.ServerInfo);return;
        }
        if(args.Contains("--smoketest-ui")){
            F.Application.SetHighDpiMode(F.HighDpiMode.PerMonitorV2);using var ui=new MainForm(testMode:true);ui.Show();var watch=Stopwatch.StartNew();while(watch.ElapsedMilliseconds<1800){F.Application.DoEvents();Thread.Sleep(30);}using var bmp=new D.Bitmap(ui.ClientSize.Width,ui.ClientSize.Height);ui.DrawToBitmap(bmp,new D.Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save(Path.Combine(AppContext.BaseDirectory,"preview.png"),D.Imaging.ImageFormat.Png);ui.OpenSettingsForTest();F.Application.DoEvents();using var settingsBmp=new D.Bitmap(ui.ClientSize.Width,ui.ClientSize.Height);ui.DrawToBitmap(settingsBmp,new D.Rectangle(0,0,settingsBmp.Width,settingsBmp.Height));settingsBmp.Save(Path.Combine(AppContext.BaseDirectory,"preview-settings.png"),D.Imaging.ImageFormat.Png);using var wizard=new TeachVpnForm(@"C:\Program Files\Fixnet\fixnet.exe",()=>Task.CompletedTask);wizard.Show();F.Application.DoEvents();using var wz=new D.Bitmap(wizard.ClientSize.Width,wizard.ClientSize.Height);wizard.DrawToBitmap(wz,new D.Rectangle(0,0,wz.Width,wz.Height));wz.Save(Path.Combine(AppContext.BaseDirectory,"preview-teaching.png"),D.Imaging.ImageFormat.Png);using var ranking=new StrategyPicker([AdaptiveHistory.Fake("general (ALT13).bat",4,2,85),AdaptiveHistory.Fake("general (ALT9).bat",3,4,50)],1,true);ranking.Show();F.Application.DoEvents();using var rb=new D.Bitmap(ranking.ClientSize.Width,ranking.ClientSize.Height);ranking.DrawToBitmap(rb,new D.Rectangle(0,0,rb.Width,rb.Height));rb.Save(Path.Combine(AppContext.BaseDirectory,"preview-ranking.png"),D.Imaging.ImageFormat.Png);Console.WriteLine("UI created: "+ui.Text+"; handle="+ui.IsHandleCreated);return;
        }
        if(args.Contains("--selftest-selector")){
            using var selector=new DarkVpnSelector{Width=274,Height=34};
            selector.Items.Add("AmneziaVPN");selector.Items.Add("hidemy.name");int changes=0;selector.SelectedIndexChanged+=(_,_)=>changes++;
            selector.SelectedIndex=0;selector.SelectedIndex=1;using var menu=selector.MakeMenu();
            if(selector.SelectedItem?.ToString()!="hidemy.name"||changes!=2||menu.Items.Count!=2||menu.Items[1].Text?.StartsWith("✓")!=true)Environment.Exit(4);
            Console.WriteLine("Selector: OK");return;
        }
        if(args.Contains("--selftest")){
            var dirs=Core.Installations();
            if(
                new Preferences().AllowCombined!=true || new Preferences().BackgroundMode!=2 || !BackgroundWindows.TestTargetSelection() || !Preferences.SelfTest() || !StrategyRanking.SelfTest() || !ZapretTuning.SelfTest() || !NetworkProbes.SelfTest() || !AdaptiveHistory.SelfTest().GetAwaiter().GetResult() || Core.Probes.Length!=8 || Core.Probes.Any(pr=>!(pr.Name.StartsWith("Discord")||pr.Name.StartsWith("YouTube"))) || Core.StateFromButtons(["Отключиться"])!=VpnState.On ||
                Core.StateFromButtons(["Подключиться"])!=VpnState.Off ||
                Core.StateFromButtons(["Подключиться","Отключиться"])!=VpnState.Unknown ||
                Core.IsInside(Path.Combine(Path.GetTempPath(),"test","..","outside.bat"),Path.Combine(Path.GetTempPath(),"test")) || !VpnClients.SelfTest() ||
                 !Integration.ZapretAllowed(true,false,true,true,VpnState.On,false) ||
                 Integration.ZapretAllowed(false,false,false,true,VpnState.On,false) ||
                 Integration.ZapretAllowed(true,true,false,true,VpnState.On,false) ||
                 !Integration.ZapretAllowed(false,false,false,false,VpnState.Off,false)) Environment.Exit(2);
            foreach(string d in dirs) Console.WriteLine($"{Path.GetFileName(d)}: {Core.Strategies(d).Length}");
            try {Core.ValidateStrategy(dirs.FirstOrDefault()??Path.GetTempPath(),"../bad.bat");Environment.Exit(3);}catch(InvalidOperationException){}
            Console.WriteLine("OK");return;
        }
        // Shared mutex with the predecessor intentionally prevents two controllers running concurrently.
        using var mutex=new Mutex(true,@"Local\ViviConnect.SingleInstance",out var first);
        if(!first){F.MessageBox.Show("Vivi Connect уже работает. Закрой предыдущий экземпляр через трей перед запуском.","Vivi Connect");return;}
        F.Application.SetHighDpiMode(F.HighDpiMode.PerMonitorV2);
        F.Application.EnableVisualStyles();
        F.Application.SetCompatibleTextRenderingDefault(false);
        F.Application.Run(new MainForm());
    }
}
sealed class Surface:F.Panel {
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public D.Color Outline {get;set;}=D.Color.FromArgb(43,58,83);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Corner {get;set;}=14;
    public Surface(){DoubleBuffered=true;SetStyle(F.ControlStyles.ResizeRedraw|F.ControlStyles.UserPaint|F.ControlStyles.AllPaintingInWmPaint|F.ControlStyles.OptimizedDoubleBuffer,true);}
    public static D.Drawing2D.GraphicsPath PathFor(D.RectangleF r,float k){var p=new D.Drawing2D.GraphicsPath();float a=k*2;p.AddArc(r.Left,r.Top,a,a,180,90);p.AddArc(r.Right-a,r.Top,a,a,270,90);p.AddArc(r.Right-a,r.Bottom-a,a,a,0,90);p.AddArc(r.Left,r.Bottom-a,a,a,90,90);p.CloseFigure();return p;}
    protected override void OnPaintBackground(F.PaintEventArgs e){e.Graphics.Clear(Parent?.BackColor??BackColor);e.Graphics.SmoothingMode=D.Drawing2D.SmoothingMode.AntiAlias;using var path=PathFor(new D.RectangleF(1,1,Width-3,Height-3),Corner);using var b=new D.SolidBrush(BackColor);e.Graphics.FillPath(b,path);using var p=new D.Pen(Outline,Outline==D.Color.FromArgb(120,232,206)?2:1);e.Graphics.DrawPath(p,path);}
}
sealed class SoftButton:F.Button {
    bool hover,down;
    public SoftButton(){FlatStyle=F.FlatStyle.Flat;FlatAppearance.BorderSize=0;UseVisualStyleBackColor=false;SetStyle(F.ControlStyles.UserPaint|F.ControlStyles.OptimizedDoubleBuffer|F.ControlStyles.AllPaintingInWmPaint,true);Cursor=F.Cursors.Hand;}
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=down=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(F.MouseEventArgs e){down=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(F.MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaint(F.PaintEventArgs e){e.Graphics.Clear(Parent?.BackColor??BackColor);e.Graphics.SmoothingMode=D.Drawing2D.SmoothingMode.AntiAlias;using var path=Surface.PathFor(new D.RectangleF(1,1,Width-3,Height-3),10);var fill=Enabled?(down?F.ControlPaint.Dark(BackColor,.1f):hover?F.ControlPaint.Light(BackColor,.12f):BackColor):D.Color.FromArgb(36,43,59);using var b=new D.SolidBrush(fill);e.Graphics.FillPath(b,path);using var p=new D.Pen(FlatAppearance.BorderColor.IsEmpty?D.Color.FromArgb(43,58,83):FlatAppearance.BorderColor,1);e.Graphics.DrawPath(p,path);F.TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Enabled?ForeColor:D.Color.FromArgb(112,123,141),F.TextFormatFlags.HorizontalCenter|F.TextFormatFlags.VerticalCenter|F.TextFormatFlags.EndEllipsis);}
}
sealed partial class MainForm:F.Form {
    static readonly D.Color Bg=D.Color.FromArgb(16,22,36), Card=D.Color.FromArgb(32,42,61), Ink=D.Color.FromArgb(238,243,255), Muted=D.Color.FromArgb(155,169,192), Accent=D.Color.FromArgb(120,232,206), Edge=D.Color.FromArgb(44,59,85), Lilac=D.Color.FromArgb(172,155,255), ButtonBg=D.Color.FromArgb(38,51,74), ActiveBg=D.Color.FromArgb(25,77,75);
    readonly Preferences p; readonly bool testMode;
    readonly F.Button gameFilter=Btn("Game Filter · OFF",174);
    readonly DarkVpnSelector youtubeWs=new(){Placeholder="YouTube WS · н/д",AccessibleName="YouTube WS",Font=new D.Font("Segoe UI",9,D.FontStyle.Bold)};
    bool fillingTuning,pendingTuningRestart;
    readonly F.ToolTip tuningHints=new();
    readonly F.Label mode=new(){AutoSize=false,Text="Проверка подключения...",ForeColor=Muted,Font=new("Segoe UI",10),AutoEllipsis=true};
    readonly F.Label details=new(){AutoSize=false,Text="Сервер VPN",ForeColor=Ink,Font=new("Segoe UI",22,D.FontStyle.Bold),AutoEllipsis=true};
    readonly F.Label location=new(){AutoSize=false,Text="Ожидаем подключения",ForeColor=Muted,Font=new("Segoe UI",13),AutoEllipsis=true};
    readonly F.Label protocol=new(){AutoSize=false,Text="—",ForeColor=Ink,Font=new("Segoe UI",13,D.FontStyle.Bold),AutoEllipsis=true};
    readonly F.Label vpnStateLabel=new(){AutoSize=false,ForeColor=Muted,Font=new("Segoe UI",11,D.FontStyle.Bold),Text="VPN  /  ПРОВЕРКА"};
    readonly F.Label zapStateLabel=new(){AutoSize=false,ForeColor=Muted,Font=new("Segoe UI",11,D.FontStyle.Bold),Text="ZAPRET  /  ПРОВЕРКА"};
    readonly F.Label strategyInfo=new(){AutoSize=false,ForeColor=Ink,Font=new("Segoe UI",20,D.FontStyle.Bold),AutoEllipsis=true};
    readonly F.Label zapVersion=new(){AutoSize=false,ForeColor=Muted,Font=new("Segoe UI",12),AutoEllipsis=true};
    readonly F.PictureBox flag=new(){SizeMode=F.PictureBoxSizeMode.Zoom};
    string flagCountry="";
    readonly Surface vpnCard=new(){BackColor=Card,Outline=Edge},zapCard=new(){BackColor=Card,Outline=Edge};
    static D.Icon BrandIcon => File.Exists(Path.Combine(AppContext.BaseDirectory,"ViviConnect.ico"))?new D.Icon(Path.Combine(AppContext.BaseDirectory,"ViviConnect.ico")):D.SystemIcons.Shield;
    readonly DarkVpnSelector folders=new(){Placeholder="Выбрать папку Zapret",AccessibleName="Папка Zapret",Font=new D.Font("Segoe UI",10)}, strategies=new(){Placeholder="Выбрать BAT-стратегию",AccessibleName="Стратегия BAT",Font=new D.Font("Segoe UI",10)}; readonly DarkVpnSelector vpnClients=new(){BackColor=ButtonBg,ForeColor=Ink};
    readonly F.Button addVpn=Btn("+",46), openVpn=Btn("↗",45), teachVpn=Btn("Обучить VPN",140), chooseDesktop=Btn("Выбрать стол",160);
    readonly DarkVpnSelector backgroundMode=new(){Placeholder="Фоновый режим",AccessibleName="Фоновый режим",Font=new D.Font("Segoe UI",10)}, combination=new(){Placeholder="Режим работы",AccessibleName="Режим работы VPN и Zapret",Font=new D.Font("Segoe UI",10)};
    bool fillingClients;
    void LoadVpnClients(string? choose=null){
        fillingClients=true;
        var profiles=VpnClients.Discover((p.CustomVpns??[]).Concat((p.LearnedVpns??[]).Select(x=>x.Path)));
        if(VpnClients.ValidPath(p.VpnPath)&&!profiles.Any(x=>VpnClients.SamePath(x.Path,p.VpnPath)))profiles.Add(VpnClients.Profile(p.VpnPath));
        vpnClients.Items.Clear();vpnClients.Items.AddRange(profiles.Cast<object>().ToArray());
        var selected=profiles.FindIndex(x=>VpnClients.SamePath(x.Path,choose??p.VpnPath));
        if(choose==null && selected<0 && VpnClients.ActiveTunnels().Any(n=>n.Equals("AmneziaVPN",StringComparison.OrdinalIgnoreCase))){
            // An existing installation's former default was hidemy.name. Prefer the actual active client on first migration.
            if(!p.VpnChoiceExplicit)selected=profiles.FindIndex(x=>VpnClients.IsAmnezia(x.Path));
        }
        if(selected<0 && profiles.Count>0)selected=0;
        vpnClients.SelectedIndex=selected;
        p.VpnPath=selected<0?"":profiles[selected].Path;
        fillingClients=false;
        integration.ResetVpn();
    }
    async Task SelectVpn(){
        if(fillingClients||training||vpnClients.SelectedItem is not VpnProfile profile)return;
        if(op!=null)return;
        p.VpnPath=profile.Path;p.VpnChoiceExplicit=true;integration.ResetVpn();Save();
        WriteLog("Выбран VPN: "+profile.Name+". Подключение не изменено.");
        await RefreshStatus();
    }
    async Task AddVpn(){
        if(op!=null||training)return;
        using var picker=new F.OpenFileDialog{Title="Выбери исполняемый файл установленного VPN",Filter="Приложения Windows (*.exe)|*.exe",CheckFileExists=true,Multiselect=false};
        if(picker.ShowDialog()!=F.DialogResult.OK)return;
        if(!VpnClients.ValidPath(picker.FileName)){F.MessageBox.Show("Выбери существующий локальный EXE-файл.");return;}
        if(!VpnClients.IsHide(picker.FileName)&&!VpnClients.IsAmnezia(picker.FileName) && F.MessageBox.Show("Добавляй только доверенный VPN-клиент. Vivi Connect работает с правами администратора. Для неизвестного VPN настрой обучение в параметрах. Клиент запускается только по твоей команде.","Добавление VPN",F.MessageBoxButtons.OKCancel,F.MessageBoxIcon.Information)!=F.DialogResult.OK)return;
        p.CustomVpns??=[];
        if(!p.CustomVpns.Any(x=>VpnClients.SamePath(x,picker.FileName)))p.CustomVpns.Add(picker.FileName);
        p.VpnChoiceExplicit=true;LoadVpnClients(picker.FileName);Save();await RefreshStatus();
    }
    async Task RequestZapret(bool scan){
        if(op!=null||training)return;
        if(!scan&&integration.ProcessStatus()=="запущен"){await Run(ct=>integration.StopZapret(ct));return;}
        if(!scan&&p.AllowCombined){await Run(ct=>StartSmart(ct));return;}
        if(!integration.CanAutomate){
            if(scan){F.MessageBox.Show("Автоподбор для необученного VPN недоступен: программа не может гарантировать восстановление соединения. Обучи VPN или выбери BAT в настройках и отключи VPN вручную.");return;}
            if(F.MessageBox.Show("Подтверди, что все VPN отключены вручную. Будет запущена только выбранная BAT-стратегия.","Запуск Zapret",F.MessageBoxButtons.YesNo,F.MessageBoxIcon.Question)!=F.DialogResult.Yes)return;
            await Run(ct=>StartSmart(ct,true));return;
        }
        if(scan&&F.MessageBox.Show("На время подбора VPN будет отключён. Проверки могут занять несколько минут. Начать?","Подбор стратегии",F.MessageBoxButtons.YesNo,F.MessageBoxIcon.Question)!=F.DialogResult.Yes)return;
                if(scan){
            (Score[] Scores,int Failed) results=([],0);
            await Run(async ct=>{results=await FindBest(ct);});
            if(results.Scores.Length==0&&results.Failed==0)return;
            Restore();
            using var picker=new StrategyPicker(results.Scores,results.Failed,p.AllowCombined);
            if(picker.ShowDialog(this)!=F.DialogResult.OK||picker.Selected is not Score chosen){WriteLog("Выбор BAT отменён; предыдущий режим восстановлен, если возможно.");return;}
            await Run(ct=>ApplyRanked(chosen,ct));return;
        }
        await Run(async ct=>{RequireStrategy();await integration.EnsureVpn(false,ct);await StartSmart(ct,true);integration.BackgroundVpn();});
    }
    async Task RequestOff(){
        if(!integration.CanAutomate){
            await Run(async ct=>{await integration.StopZapret(ct);if(VpnClients.ValidPath(p.VpnPath))integration.OpenVpnClient();WriteLog("VPN отключи вручную в его окне.");});return;
        }
        await Run(async ct=>{await integration.StopZapret(ct);await integration.EnsureVpn(false,ct);integration.BackgroundVpn();});
    }
    readonly F.RichTextBox log=new(){ReadOnly=true,BackColor=Bg,ForeColor=Ink,BorderStyle=F.BorderStyle.None,Font=new("Consolas",10)};
    readonly F.ProgressBar progress=new(){Height=7,Visible=false};
    readonly F.NotifyIcon tray=new(){Icon=BrandIcon,Text="Vivi Connect",Visible=true};
    readonly F.Button vpn=Btn("Включить VPN",145), zap=Btn("Включить Zapret",145), off=Btn("Отключить оба",145), test=Btn("Подобрать стратегию",245), cancel=Btn("Отмена",120), browse=Btn("…",48), journalBtn=Btn("Журнал +",100), settingsBtn=new TitleIconButton("gear","Настройки");
    readonly Surface journalPanel=new(){BackColor=Card,Visible=false},settingsPanel=new(){BackColor=Card,Visible=false};
    readonly Integration integration;
    readonly F.Timer timer=new(){Interval=5000};
    CancellationTokenSource? op;
    bool exiting;
    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
    void Drag(F.MouseEventArgs e){if(e.Button==F.MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}}
    static void Place(F.Control parent,F.Control control,int x,int y,int w,int h){control.SetBounds(x,y,w,h);parent.Controls.Add(control);}
    static F.Label TextLabel(string s,int size,D.Color color,bool bold=false)=>new(){Text=s,AutoSize=false,ForeColor=color,Font=new("Segoe UI",size,bold?D.FontStyle.Bold:D.FontStyle.Regular),AutoEllipsis=true,BackColor=D.Color.Transparent};
    static void StyleButton(F.Button b,bool active){b.BackColor=active?ActiveBg:ButtonBg;b.ForeColor=active?Accent:Ink;b.FlatAppearance.BorderColor=active?Accent:Edge;b.Invalidate();}
    internal void OpenSettingsForTest()=>ToggleDrawer("settings"); void ToggleDrawer(string kind){bool show=kind=="journal"?!journalPanel.Visible:!settingsPanel.Visible;journalPanel.Visible=show&&kind=="journal";settingsPanel.Visible=show&&kind=="settings";ClientSize=new D.Size(884,show?(kind=="settings"?833:728):510);journalBtn.Text=journalPanel.Visible?"Журнал −":"Журнал +";StyleButton(settingsBtn,settingsPanel.Visible);}
    public MainForm(bool testMode=false){ this.testMode=testMode; p=testMode?new Preferences():Preferences.Load();
        Text="Vivi Connect 1.5 Beta";FormBorderStyle=F.FormBorderStyle.None;ClientSize=new D.Size(884,510);StartPosition=F.FormStartPosition.CenterScreen;
        AutoScaleMode=F.AutoScaleMode.Dpi;BackColor=Bg;ForeColor=Ink;Font=new("Segoe UI",10);Icon=BrandIcon;
        integration=new(p,WriteLog);
        var title=new F.Panel{BackColor=Bg};Place(this,title,0,0,884,72);title.MouseDown+=(_,e)=>Drag(e);
        var logo=new F.PictureBox{Image=BrandIcon.ToBitmap(),SizeMode=F.PictureBoxSizeMode.Zoom};Place(title,logo,22,15,42,42);logo.MouseDown+=(_,e)=>Drag(e);
        var brand=TextLabel("Vivi Connect 1.5 Beta",20,Ink,true);Place(title,brand,76,7,490,34);brand.MouseDown+=(_,e)=>Drag(e); var subtitle=TextLabel("NETWORK CONTROL CENTER",10,Muted,true);Place(title,subtitle,78,40,460,24);subtitle.MouseDown+=(_,e)=>Drag(e);
        settingsBtn.BackColor=Bg;Place(title,settingsBtn,734,20,38,34);settingsBtn.Click+=(_,_)=>ToggleDrawer("settings");
        var min=new TitleIconButton("min","Свернуть");Place(title,min,778,20,38,34);min.Click+=(_,_)=>WindowState=F.FormWindowState.Minimized;
        var close=new TitleIconButton("close","Закрыть в трей");Place(title,close,822,20,38,34);close.Click+=(_,_)=>Hide();
        var separator=new F.Panel{BackColor=Edge};Place(this,separator,0,71,884,1);
        Place(this,vpnCard,24,94,410,250);Place(this,zapCard,450,94,410,250);
        Place(vpnCard,vpnStateLabel,18,14,374,27);
        Place(vpnCard,vpnClients,18,49,274,34);Place(vpnCard,addVpn,302,49,41,34);Place(vpnCard,openVpn,351,49,41,34);
        var hints=new F.ToolTip();hints.SetToolTip(addVpn,"Добавить свой VPN (.exe)");hints.SetToolTip(openVpn,"Открыть окно выбранного VPN");hints.SetToolTip(vpnClients,"Выбор установленного VPN-клиента");hints.SetToolTip(settingsBtn,"Настройки");hints.SetToolTip(min,"Свернуть");hints.SetToolTip(close,"Закрыть в трей");
        Place(vpnCard,flag,344,97,48,34);flag.Visible=false;Place(vpnCard,details,18,91,316,39);details.Font=new("Segoe UI",18,D.FontStyle.Bold);details.TextAlign=D.ContentAlignment.MiddleLeft;
        Place(vpnCard,location,18,130,374,25);location.Font=new("Segoe UI",11);location.TextAlign=D.ContentAlignment.MiddleLeft;
        var protoCaption=TextLabel("ПРОТОКОЛ / РЕЖИМ",9,Muted,true);protoCaption.TextAlign=D.ContentAlignment.MiddleLeft;Place(vpnCard,protoCaption,18,163,148,30);Place(vpnCard,protocol,173,163,219,30);protocol.Font=new("Segoe UI",11,D.FontStyle.Bold);protocol.TextAlign=D.ContentAlignment.MiddleLeft;
        if(testMode){vpnClients.Items.Add(new VpnProfile("AmneziaVPN",""));vpnClients.SelectedIndex=0;}else LoadVpnClients();vpnClients.SelectedIndexChanged+=async(_,_)=>await SelectVpn();addVpn.Click+=async(_,_)=>await AddVpn();openVpn.Click+=async(_,_)=>await Run(ct=>{integration.OpenVpnClient();return Task.CompletedTask;});
        Place(vpnCard,vpn,18,199,374,37);vpn.Font=new("Segoe UI",11,D.FontStyle.Bold);
        Place(zapCard,zapStateLabel,18,14,374,27);
        var strategyHeader=new Surface{BackColor=ButtonBg,Outline=Edge,Corner=9};
        Place(zapCard,strategyHeader,18,49,374,34);
        var strategyCaption=TextLabel("ТЕКУЩАЯ КОНФИГУРАЦИЯ",10,Muted,true);strategyCaption.TextAlign=D.ContentAlignment.MiddleLeft;Place(strategyHeader,strategyCaption,13,0,347,34);
        Place(zapCard,strategyInfo,18,91,374,39);strategyInfo.Font=new("Segoe UI",18,D.FontStyle.Bold);strategyInfo.TextAlign=D.ContentAlignment.MiddleLeft;
        Place(zapCard,zapVersion,18,130,374,25);zapVersion.Font=new("Segoe UI",11);zapVersion.TextAlign=D.ContentAlignment.MiddleLeft;
        Place(zapCard,gameFilter,18,161,174,31);gameFilter.Font=new("Segoe UI",10,D.FontStyle.Bold);
        gameFilter.AccessibleName="Game Filter On/Off";gameFilter.Enabled=false;
        Place(zapCard,youtubeWs,201,161,191,31);youtubeWs.Enabled=false;
        gameFilter.Click+=async(_,_)=>await ToggleGameFilter();
        youtubeWs.SelectedIndexChanged+=async(_,_)=>await ChangeYoutube();
        Place(zapCard,zap,18,199,374,37);zap.Font=new("Segoe UI",11,D.FontStyle.Bold);
        Place(this,off,24,363,410,47);Place(this,test,450,363,410,47);
        var footer=new Surface{BackColor=D.Color.FromArgb(21,29,43),Outline=Edge};Place(this,footer,24,426,836,53);
        Place(footer,mode,16,13,604,28);Place(footer,cancel,610,9,92,34);cancel.Visible=false;
        Place(footer,journalBtn,710,9,109,34);journalBtn.Click+=(_,_)=>ToggleDrawer("journal");
        Place(this,progress,24,487,836,7);
        Place(this,journalPanel,24,505,836,199);Place(journalPanel,log,14,12,807,173);
        Place(this,settingsPanel,24,505,836,304);
        Place(settingsPanel,TextLabel("ВЕРСИЯ ZAPRET",10,Muted,true),16,14,160,25);Place(settingsPanel,folders,182,14,568,32);Place(settingsPanel,browse,762,14,57,32);
        Place(settingsPanel,TextLabel("СТРАТЕГИЯ BAT",10,Muted,true),16,57,160,25);Place(settingsPanel,strategies,182,57,637,32);
        Place(settingsPanel,TextLabel("УПРАВЛЕНИЕ VPN",10,Muted,true),16,100,160,29);Place(settingsPanel,teachVpn,182,100,637,34);
        Place(settingsPanel,TextLabel("ФОН",10,Muted,true),16,144,160,29);Place(settingsPanel,backgroundMode,182,144,453,34);Place(settingsPanel,chooseDesktop,644,144,175,34);
        Place(settingsPanel,TextLabel("РЕЖИМ РАБОТЫ",10,Muted,true),16,188,160,29);Place(settingsPanel,combination,182,188,637,34);
        Place(settingsPanel,TextLabel("ПОДБОР BAT",10,Muted,true),16,232,160,29);Place(settingsPanel,smartMode,182,232,637,34);SetupSmartMode();
        Place(settingsPanel,TextLabel("Тест: Discord и YouTube · совместный режим может конфликтовать.",10,Muted),16,272,798,25);
        combination.Items.AddRange(new object[]{"Взаимоисключающий режим","VPN и Zapret одновременно"});combination.SelectedIndex=p.AllowCombined?1:0;
        combination.SelectedIndexChanged+=(_,_)=>{p.AllowCombined=combination.SelectedIndex==1;Save();WriteLog(p.AllowCombined?"Совместный режим разрешён. Подключения не изменены.":"Совместный режим выключен. Подключения не изменены.");};
        if(p.BackgroundMode==2&&p.BackgroundDesktop!=Guid.Empty)chooseDesktop.Text="Стол выбран";
        backgroundMode.Items.AddRange(new object[]{"Оставлять окна как есть","Сворачивать после переключения","Другой рабочий стол (если доступно)"});backgroundMode.SelectedIndex=Math.Clamp(p.BackgroundMode,0,2);chooseDesktop.Enabled=p.BackgroundMode==2;
        backgroundMode.SelectedIndexChanged+=(_,_)=>{p.BackgroundMode=backgroundMode.SelectedIndex;chooseDesktop.Enabled=p.BackgroundMode==2;Save();if(p.BackgroundMode==2&&!testMode&&!training){EnsureBackgroundDesktop(true);integration.AutoBackground();}};
        chooseDesktop.Click+=async(_,_)=>await ChooseDesktop();teachVpn.Click+=async(_,_)=>await TeachSelected();
        folders.BackColor=ButtonBg;folders.ForeColor=Ink;strategies.BackColor=ButtonBg;strategies.ForeColor=Ink;
        if(!testMode)folders.Items.AddRange(Core.Installations());if(p.Folder.Length>0&&Core.IsInstall(p.Folder)&&!folders.Items.Contains(p.Folder))folders.Items.Add(p.Folder);
        folders.SelectedIndexChanged+=(_,_)=>LoadFolder();strategies.SelectedIndexChanged+=(_,_)=>{if(strategies.SelectedItem is string s){p.Strategy=s;Save();UpdateStrategy();}};
        if(testMode){folders.Items.Add(@"C:\Example\zapret-discord-youtube-2.0.0");}else if(folders.Items.Count>0)folders.SelectedIndex=folders.Items.Contains(p.Folder)?folders.Items.IndexOf(p.Folder):0;
        browse.Click+=(_,_)=>{using var f=new F.FolderBrowserDialog{Description="Выбери папку Zapret, содержащую general*.bat и bin"};if(f.ShowDialog()==F.DialogResult.OK){if(!Core.IsInstall(f.SelectedPath)){F.MessageBox.Show("Не найдена установка Zapret.");return;}if(!folders.Items.Contains(f.SelectedPath))folders.Items.Add(f.SelectedPath);folders.SelectedItem=f.SelectedPath;}};
        async Task ActivateVpn(CancellationToken ct){
            if(!integration.CanAutomate)throw new InvalidOperationException("Сначала обучи выбранный VPN или открой его через стрелку.");
            if(integration.OtherTunnel()!=null)throw new InvalidOperationException("Сначала отключи другой VPN вручную. Выбор в списке не меняет подключение.");
            var state=await integration.ResolveVpnState(ct);
            if(state==VpnState.Unknown)throw new InvalidOperationException("Статус VPN неизвестен. Открой клиент или обучи профиль.");
            if(state==VpnState.On)await integration.EnsureVpn(false,ct);
            else {if(!p.AllowCombined)await integration.StopZapret(ct);await integration.EnsureVpn(true,ct);}
            integration.BackgroundVpn();
        }
        vpn.Click+=async(_,_)=>{if(integration.CanAutomate)await Run(ActivateVpn);else await TeachSelected();};zap.Click+=async(_,_)=>await RequestZapret(false);
        off.Click+=async(_,_)=>await RequestOff();
        test.Click+=async(_,_)=>await RequestZapret(true);
        cancel.Click+=(_,_)=>op?.Cancel();cancel.Enabled=false;
        var menu=new F.ContextMenuStrip();menu.Items.Add("Открыть Vivi Connect",null,(_,_)=>Restore());menu.Items.Add("VPN",null,async(_,_)=>{if(integration.CanAutomate)await Run(ActivateVpn);else {Restore();await TeachSelected();}});menu.Items.Add("Zapret",null,async(_,_)=>await RequestZapret(false));menu.Items.Add("Выключить оба",null,async(_,_)=>await RequestOff());menu.Items.Add("Выйти из Vivi Connect",null,(_,_)=>{if(op!=null||training){WriteLog("Сначала заверши операцию или обучение.");return;}exiting=true;Close();});
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Restore();Resize+=(_,_)=>{if(WindowState==F.FormWindowState.Minimized)Hide();};FormClosing+=(_,e)=>{if(!exiting){e.Cancel=true;Hide();}else tray.Dispose();};
        timer.Tick+=async(_,_)=>{
            if(!testMode&&op==null&&!training&&!refreshing&&p.BackgroundMode==2){
                if(p.BackgroundDesktop!=Guid.Empty&&(!BackgroundWindows.Desktops().Any(d=>d.Id==p.BackgroundDesktop)||BackgroundWindows.DesktopOf(Handle)==p.BackgroundDesktop))EnsureBackgroundDesktop(true);
                integration.AutoBackground();
            }
            await RefreshStatus();await MonitorSmart();
                };
        if(!testMode){
            timer.Start();Shown+=async(_,_)=>{EnsureBackgroundDesktop(true);Save();integration.AutoBackground();await RefreshStatus();};UpdateStrategy();RefreshTuning();WriteLog("Vivi Connect 1.5 Beta. Выбор VPN не меняет сетевые настройки.");
        }else{
            // Synthetic preview: no user paths, active VPN state, server, network probes or process actions.
            vpnStateLabel.Text="●  VPN  /  АКТИВЕН";vpnStateLabel.ForeColor=Accent;vpnCard.Outline=Accent;
            details.Text="VPN подключён";location.Text="Сервер см. в клиенте";protocol.Text="AmneziaVPN";vpn.Text="Выключить VPN";StyleButton(vpn,true);
            zapStateLabel.Text="●  ZAPRET  /  АКТИВЕН";zapStateLabel.ForeColor=Accent;zapCard.Outline=Accent;
            strategyInfo.Text="Стратегия ALT13";zapVersion.Text="Zapret 2.0.0 · сохранена";
            gameFilter.Text="Game Filter · ON";StyleButton(gameFilter,true);
            youtubeWs.Items.Add(new YoutubeChoice("ws-disorder"));youtubeWs.SelectedIndex=0;
            zap.Text="Выключить Zapret";StyleButton(zap,true);
            off.Text="Выключить оба";mode.Text="Демонстрация · VPN и Zapret активны";
            folders.Placeholder=@"C:\Example\zapret-discord-youtube-2.0.0";
            strategies.Placeholder="general (ALT13).bat";
        }
    }
    bool training;
    async Task TeachSelected(){
        if(op!=null||training)return;
        if(!VpnClients.ValidPath(p.VpnPath)){F.MessageBox.Show("Сначала добавь VPN.");return;}
        if(integration.ProcessStatus()!="не запущен"){F.MessageBox.Show("Выключи Zapret перед обучением.");return;}
        Guid desktop=BackgroundWindows.DesktopOf(Handle);
        if(desktop==Guid.Empty||BackgroundWindows.CurrentDesktop()!=desktop){F.MessageBox.Show("Открой Vivi Connect на текущем рабочем столе перед обучением.");return;}
        training=true;try{
            using var form=new TeachVpnForm(p.VpnPath,()=>integration.OpenVpnForTraining(desktop),desktop);
            // Move the existing window to the wizard's desktop before teaching;
            // the timer and normal background commands are suspended.
            try{await integration.OpenVpnForTraining(desktop);}catch(Exception e){WriteLog("Подготовка окна для обучения: "+e.Message);}
            if(form.ShowDialog(this)==F.DialogResult.OK&&form.Result is LearnedVpn profile){
                var previous=p.LearnedVpns.ToList();string previousPath=p.VpnPath;bool previousChoice=p.VpnChoiceExplicit;
                p.Remember(profile);
                try{p.Save();var persisted=Preferences.Load().FindLearned(profile.Path);if(persisted==null||persisted.Connect!=profile.Connect||persisted.Disconnect!=profile.Disconnect)throw new IOException("Сохранённый профиль не прошёл проверку.");}
                catch(Exception e){p.LearnedVpns=previous;p.VpnPath=previousPath;p.VpnChoiceExplicit=previousChoice;WriteLog("Не удалось сохранить обучение: "+e.Message);F.MessageBox.Show("Не удалось сохранить профиль. Окно оставлено на текущем столе.\r\n"+e.Message,"Vivi Connect");return;}
                integration.ResetVpn();WriteLog("Профиль VPN сохранён. Повторное обучение после запуска не требуется.");EnsureBackgroundDesktop();await Task.Run(integration.BackgroundVpn);
            }
        }finally{training=false;RefreshTuning();await RefreshStatus();}
    }
    void EnsureBackgroundDesktop(bool report=false){
        if(p.BackgroundMode!=2||testMode||!IsHandleCreated)return;
        var target=BackgroundWindows.EnsureTarget(BackgroundWindows.DesktopOf(Handle),p.BackgroundDesktop,WriteLog,report);
        if(p.BackgroundDesktop!=target){p.BackgroundDesktop=target;Save();}
        chooseDesktop.Text=target==Guid.Empty?"Выбрать стол":"Стол выбран";
    }
    async Task ChooseDesktop(){
        if(op!=null||training)return;
        training=true;chooseDesktop.Enabled=false;var own=BackgroundWindows.DesktopOf(Handle);
        try{
            var desks=await Task.Run(BackgroundWindows.Desktops);
            var options=desks.Where(d=>d.Id!=own).ToArray();
            if(options.Length==0){
                if(F.MessageBox.Show("Создать второй рабочий стол Windows для окон VPN и Zapret? Текущий рабочий стол останется активным.","Фоновый рабочий стол",F.MessageBoxButtons.YesNo,F.MessageBoxIcon.Question)!=F.DialogResult.Yes)return;
                var created=await Task.Run(BackgroundWindows.CreateDesktop);
                if(created==Guid.Empty){F.MessageBox.Show("Автоматическое создание недоступно. Создай стол через Win+Tab и снова нажми «Выбрать стол».","Фоновый рабочий стол");return;}
                p.BackgroundDesktop=created;chooseDesktop.Text="Стол выбран";Save();WriteLog("Создан отдельный рабочий стол без переключения текущего.");integration.AutoBackground();return;
            }
            using var picker=new F.Form{Text="Фоновый рабочий стол",ClientSize=new D.Size(420,184),FormBorderStyle=F.FormBorderStyle.None,AutoScaleMode=F.AutoScaleMode.Dpi,StartPosition=F.FormStartPosition.CenterParent,BackColor=Bg,ForeColor=Ink,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false};
            Place(picker,TextLabel("Фоновый рабочий стол",15,Ink,true),18,12,340,36);
            var closePicker=new TitleIconButton("close","Закрыть");closePicker.DialogResult=F.DialogResult.Cancel;Place(picker,closePicker,366,14,36,34);picker.CancelButton=closePicker;
            var selector=new DarkVpnSelector{AccessibleName="Рабочий стол",BackColor=ButtonBg,ForeColor=Ink};selector.Items.AddRange(options.Cast<object>().ToArray());selector.SelectedIndex=Math.Max(0,Array.FindIndex(options,d=>d.Id==p.BackgroundDesktop));Place(picker,selector,18,65,384,36);
            var ok=Btn("Выбрать",384);ok.DialogResult=F.DialogResult.OK;Place(picker,ok,18,122,384,42);picker.AcceptButton=ok;
            if(picker.ShowDialog(this)==F.DialogResult.OK&&selector.SelectedItem is WorkDesktop target){p.BackgroundDesktop=target.Id;Save();chooseDesktop.Text="Стол "+target.Number;WriteLog("Фоновый рабочий стол "+target.Number+" выбран.");integration.AutoBackground();}
        }finally{chooseDesktop.Enabled=p.BackgroundMode==2;training=false;await RefreshStatus();}
    }
    void UpdateStrategy(){string file=p.Strategy;var match=System.Text.RegularExpressions.Regex.Match(file,@"\((.*?)\)");string label=match.Success?match.Groups[1].Value:Path.GetFileNameWithoutExtension(file);strategyInfo.Text=string.IsNullOrEmpty(label)?"Выбери стратегию":"Стратегия "+label;zapVersion.Text=string.IsNullOrEmpty(p.Folder)?"Не выбрана папка Zapret":Path.GetFileName(p.Folder).Replace("zapret-discord-youtube-","Zapret ")+"  ·  сохранена";}
    static F.Button Btn(string text,int width)=>new SoftButton{Text=text,Width=width,Height=34,BackColor=ButtonBg,ForeColor=Ink,Font=new("Segoe UI",10,D.FontStyle.Bold),Margin=new F.Padding(0),FlatAppearance={BorderColor=Edge}};
    void SetFlag(string country){flag.Visible=!string.IsNullOrWhiteSpace(country);details.Width=flag.Visible?316:374;if(flagCountry==country)return;flagCountry=country;var previous=flag.Image;flag.Image=flag.Visible?DrawFlag(country):null;previous?.Dispose();}
    static D.Bitmap DrawFlag(string country){var bmp=new D.Bitmap(144,96);using var g=D.Graphics.FromImage(bmp);g.SmoothingMode=D.Drawing2D.SmoothingMode.AntiAlias;string c=country.ToLowerInvariant();void Fill(D.Color col,int x,int y,int w,int h){using var b=new D.SolidBrush(col);g.FillRectangle(b,x,y,w,h);}D.Color red=D.Color.FromArgb(185,46,64),white=D.Color.FromArgb(245,245,245),blue=D.Color.FromArgb(36,72,147);
        if(c.Contains("нидерланд")||c.Contains("netherlands")){Fill(red,0,0,144,32);Fill(white,0,32,144,32);Fill(blue,0,64,144,32);}
        else if(c.Contains("норвеги")||c.Contains("norway")){Fill(red,0,0,144,96);Fill(white,41,0,24,96);Fill(white,0,35,144,24);Fill(blue,48,0,10,96);Fill(blue,0,42,144,10);}
        else if(c.Contains("германи")||c.Contains("germany")){Fill(D.Color.FromArgb(20,20,20),0,0,144,32);Fill(red,0,32,144,32);Fill(D.Color.FromArgb(240,190,20),0,64,144,32);}
        else if(c.Contains("франци")||c.Contains("france")){Fill(blue,0,0,48,96);Fill(white,48,0,48,96);Fill(red,96,0,48,96);}
        else if(c.Contains("польш")||c.Contains("poland")){Fill(white,0,0,144,48);Fill(red,0,48,144,48);}
        else if(c.Contains("бельги")||c.Contains("belgium")){Fill(D.Color.FromArgb(20,20,20),0,0,48,96);Fill(D.Color.FromArgb(245,207,54),48,0,48,96);Fill(red,96,0,48,96);}
        else if(c.Contains("швеци")||c.Contains("sweden")){Fill(blue,0,0,144,96);Fill(D.Color.Gold,43,0,17,96);Fill(D.Color.Gold,0,39,144,17);}
        else if(c.Contains("финлянди")||c.Contains("finland")){Fill(white,0,0,144,96);Fill(blue,44,0,18,96);Fill(blue,0,39,144,18);}
        else {Fill(ButtonBg,0,0,144,96);using var pen=new D.Pen(Muted,4);g.DrawEllipse(pen,46,16,52,64);g.DrawArc(pen,61,16,22,64,0,360);g.DrawLine(pen,47,48,97,48);}
        return bmp;}
    void Restore(){Show();WindowState=F.FormWindowState.Normal;Activate();}
    void Save(){if(testMode)return;try{p.Save();}catch(Exception e){WriteLog("Настройки не сохранены: "+e.Message);}}
    void LoadFolder(){
        if(folders.SelectedItem is not string dir)return;string previous=p.Strategy;p.Folder=dir;strategies.SelectedIndex=-1;strategies.Items.Clear();strategies.Items.AddRange(Core.Strategies(dir));
        if(strategies.Items.Count>0)strategies.SelectedIndex=strategies.Items.Contains(previous)?strategies.Items.IndexOf(previous):0;pendingTuningRestart=false;Save();RefreshTuning();
    }
    sealed record YoutubeChoice(string Mode){public override string ToString()=>"YouTube · "+Mode;}
    void RefreshTuning(){
        if(fillingTuning)return;
        fillingTuning=true;
        try{
            gameFilter.Enabled=false;youtubeWs.Enabled=false;gameFilter.Text="Game Filter · н/д";
            youtubeWs.SelectedIndex=-1;youtubeWs.Items.Clear();youtubeWs.Invalidate();
            var tuning=new ZapretTuning(p.Folder);var state=tuning.Read();
            if(tuning.GameSupported){gameFilter.Text="Game Filter · "+(state.On?"ON":state.Off?"OFF":"MIX");StyleButton(gameFilter,state.On);gameFilter.Enabled=op==null&&!training;
                tuningHints.SetToolTip(gameFilter,"Game Filter: "+state.Game+"; IPSet: "+state.IPset+". ON = TCP/UDP + any; OFF = disabled + none.");
            }
            if(tuning.YoutubeModes.Length>0){youtubeWs.Items.AddRange(tuning.YoutubeModes.Select(x=>(object)new YoutubeChoice(x)));youtubeWs.SelectedIndex=Array.IndexOf(tuning.YoutubeModes,state.Youtube);youtubeWs.Enabled=op==null&&!training;
                tuningHints.SetToolTip(youtubeWs,"YouTube WS: "+state.Youtube+". Стратегии из установленного service.bat.");
            }
        }catch{StyleButton(gameFilter,false);}
        finally{fillingTuning=false;}
    }
    void TuningSaved(string line){
        WriteLog(line);
        if(integration.ProcessStatus()=="запущен"){pendingTuningRestart=true;WriteLog("Настройки сохранены. Выключи и снова включи Zapret для применения.");}
    }
    async Task ToggleGameFilter(){
        if(op!=null||training||testMode)return;
        await Run(async ct=>{
            var tuning=new ZapretTuning(p.Folder);bool enable=!tuning.Read().On;
            if(enable)WriteLog("Обновление IPSet List...");
            await tuning.SetGame(enable,ct);
            if(enable)WriteLog("IPSet List обновлён и сохранён как резервная копия.");
            TuningSaved(enable?"Game Filter: enabled (TCP and UDP); IPSet Filter: any.":"Game Filter: disabled; IPSet Filter: none.");
        });
    }
    async Task ChangeYoutube(){
        if(fillingTuning||op!=null||training||testMode||youtubeWs.SelectedItem is not YoutubeChoice choice)return;
        await Run(ct=>{ct.ThrowIfCancellationRequested();var tuning=new ZapretTuning(p.Folder);tuning.SetYoutube(choice.Mode);TuningSaved("YouTube WS: "+choice.Mode+".");return Task.CompletedTask;});
    }
    void RequireStrategy(){if(!Core.Strategies(p.Folder).Contains(p.Strategy))throw new InvalidOperationException("Сначала выбери установленный Zapret и BAT-файл.");}
    void WriteLog(string s){if(IsDisposed)return;if(InvokeRequired){BeginInvoke(new Action<string>(WriteLog),s);return;}log.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}\n");log.ScrollToCaret();}
    bool refreshing;
    async Task RefreshStatus(){
        if(refreshing||op!=null||training||IsDisposed)return;refreshing=true;
        try{
            string selected=p.VpnPath; var value=await Task.Run(()=>(integration.VpnStatus(),integration.ProcessStatus(),integration.CurrentServer(),integration.OtherTunnel()));
            if(IsDisposed||op!=null||!VpnClients.SamePath(selected,p.VpnPath))return;
            bool on=value.Item1==VpnState.On,zapOn=value.Item2=="запущен";
            vpnStateLabel.Text=on?"●  VPN  /  АКТИВЕН":value.Item1==VpnState.Off?"●  VPN  /  ВЫКЛЮЧЕН":"●  VPN  /  НЕИЗВЕСТНО";
            vpnStateLabel.ForeColor=on?Accent:Muted;zapStateLabel.Text=zapOn?"●  ZAPRET  /  АКТИВЕН":"●  ZAPRET  /  "+(value.Item2=="не запущен"?"ВЫКЛЮЧЕН":"ПРОВЕРКА");zapStateLabel.ForeColor=zapOn?Accent:Muted;
            vpnCard.Outline=on?Accent:Edge;zapCard.Outline=zapOn?Accent:Edge;vpnCard.Invalidate();zapCard.Invalidate();
            if(on&&value.Item3 is ActiveServer server){var pieces=server.Name.Split(',',2,StringSplitOptions.TrimEntries);details.Text=pieces[0];location.Text=pieces.Length>1?pieces[1]:"Сервер "+server.Id;protocol.Text=server.Protocol;SetFlag(pieces[0]);}
            else {
                details.Text=on?"VPN подключён":value.Item1==VpnState.Off?"VPN отключён":"Статус не подтверждён";
                location.Text=value.Item4!=null?"Активен другой туннель: "+value.Item4:on?"Сервер см. в клиенте":!integration.CanAutomate?"Настрой обучение или открой клиент":"Нет подтверждённого сервера";
                protocol.Text=VpnClients.IsAmnezia(p.VpnPath)?"AmneziaVPN":integration.Learned!=null?"Обученный профиль":!integration.CanAutomate?"Требуется обучение":"—";SetFlag("");
            }
            vpn.Text=!integration.CanAutomate?"Настроить управление":on?"Выключить VPN":value.Item1==VpnState.Unknown?"Проверить и переключить":"Включить VPN";off.Text=integration.CanAutomate?"Выключить оба":"Zapret выкл. · VPN вручную";zap.Text=zapOn?"Выключить Zapret":"Включить Zapret";teachVpn.Text=integration.Learned!=null?"Переобучить выбранный VPN":"Обучить выбранный VPN";StyleButton(vpn,on);StyleButton(zap,zapOn);UpdateStrategy();
            mode.Text=value.Item4!=null?"Другой VPN активен: "+value.Item4:on&&zapOn?(p.AllowCombined?"●  VPN и Zapret активны":"Внимание: активны оба режима"):on?"●  Подключение VPN установлено":zapOn?"●  Zapret запущен":value.Item1==VpnState.Off?"●  Нет активного подключения":"●  Статус VPN неизвестен";
            if(!zapOn)pendingTuningRestart=false;else if(pendingTuningRestart)mode.Text="●  Настройки сохранены · перезапусти Zapret";tray.Text=mode.Text.Length<=63?mode.Text:mode.Text[..63];
        }catch(Exception e){mode.Text="Не удалось проверить статус: "+e.Message;}finally{refreshing=false;}
    }
    async Task Run(Func<CancellationToken,Task> action,bool quiet=false){
        if(op!=null||training){WriteLog("Другая операция уже выполняется.");return;}
        monitoringCancel?.Cancel();if(!quiet)failureGate.Reset();
        EnsureBackgroundDesktop();var current=new CancellationTokenSource();op=current;mode.Text="Выполняется...";cancel.Visible=true;progress.Visible=true;
        foreach(var c in new F.Control[]{vpn,zap,off,test,browse,folders,strategies,vpnClients,addVpn,openVpn,teachVpn,backgroundMode,chooseDesktop,combination,gameFilter,youtubeWs,smartMode})c.Enabled=false;cancel.Enabled=true;
        try{await Task.Run(()=>action(current.Token));WriteLog("Готово.");}
        catch(OperationCanceledException){WriteLog("Операция отменена. Проверь текущее подключение.");}
        catch(Exception e){WriteLog("Ошибка: "+e.Message);if(!quiet){Restore();F.MessageBox.Show(e.Message,"Vivi Connect",F.MessageBoxButtons.OK,F.MessageBoxIcon.Warning);}}
        finally{op=null;current.Dispose();foreach(var c in new F.Control[]{vpn,zap,off,test,browse,folders,strategies,vpnClients,addVpn,openVpn,teachVpn,backgroundMode,chooseDesktop,combination,smartMode})c.Enabled=true;chooseDesktop.Enabled=p.BackgroundMode==2;cancel.Enabled=false;cancel.Visible=false;progress.Value=0;progress.Visible=false;RefreshTuning();await RefreshStatus();}
    }
    async Task RestoreModes(bool originalVpn,bool originalZap,string original){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        try{await integration.StopZapret(timeout.Token);}catch(Exception e){WriteLog("Не удалось остановить тестовый BAT: "+e.Message);}
        try{if(originalVpn){await integration.EnsureVpn(true,timeout.Token);integration.BackgroundVpn();}}
        catch(Exception e){WriteLog("Не удалось восстановить исходный VPN: "+e.Message);}
        try{if(originalZap&&original.Length>0&&(!originalVpn||p.AllowCombined))await integration.StartZapret(original,timeout.Token);}
        catch(Exception e){WriteLog("Не удалось восстановить исходный BAT: "+e.Message);}
    }
    async Task<(Score[] Scores,int Failed)> FindBest(CancellationToken ct){
        RequireStrategy();
        string original=p.Strategy;
        if(integration.OtherTunnel()!=null)throw new InvalidOperationException("Отключи другой VPN вручную до автоподбора.");
        var initial=await integration.ResolveVpnState(ct);
        if(initial==VpnState.Unknown)throw new InvalidOperationException("Открой главное окно VPN, чтобы подтвердить его состояние перед тестом.");
        bool originalVpn=initial==VpnState.On,originalZap=integration.ProcessStatus()=="запущен";
        var files=Core.Strategies(p.Folder).OrderBy(f=>f==original?0:1).ToArray();
        var scores=new List<Score>();int failed=0;bool changed=false;string? key=null;
        try{
            changed=true;await integration.EnsureVpn(false,ct);await Task.Delay(700,ct);
            key=AdaptiveHistory.Key(p.Folder);
            // Diagnostic controls are measured separately and never added to BAT rating.
            var diagnostic=await NetworkProbes.Diagnose(ct);LogDiagnostics(diagnostic);
            for(int i=0;i<files.Length;i++){
                ct.ThrowIfCancellationRequested();string file=files[i];int number=i+1;
                BeginInvoke(new Action(()=>{progress.Maximum=files.Length;progress.Value=number-1;}));
                WriteLog($"Проверка {number}/{files.Length}: {file}");
                try{
                    await integration.StartZapret(file,ct,isolate:true);await Task.Delay(300,ct);
                    Score score=await Core.Test(file,ct);scores.Add(score);
                    LogProbeScore(score,"Полный тест:");
                }catch(OperationCanceledException){throw;}catch(Exception e){failed++;WriteLog("Не удалось запустить/проверить "+file+": "+e.Message);}
            }
            BeginInvoke(new Action(()=>progress.Value=files.Length));
            if(key!=null&&DirectProbeAllowed(true)&&AdaptiveHistory.Key(p.Folder)==key){RememberScores(key,scores);WriteLog("Рейтинг текущей сети сохранён.");}
            else WriteLog("Условия сети изменились или не подтверждены: рейтинг не записан.");
        }finally{if(changed)await RestoreModes(originalVpn,originalZap,original);}
        ct.ThrowIfCancellationRequested();
        var ranked=StrategyRanking.Order(scores);
        if(ranked.Length==0){WriteLog("Ни один BAT не удалось запустить и проверить. Проверь журнал; исходный режим восстановлен, если возможно.");return ([],failed);}
        WriteLog("Лучший результат: "+ranked[0].File+" — критические "+ranked[0].CriticalPassed+"/4, дополнительные "+ranked[0].AuxiliaryPassed+"/4.");
        WriteLog("Подбор окончен. Предыдущий режим восстановлен, если возможно. Выбери BAT в рейтинге.");
        return (ranked,failed);
    }
    async Task ApplyRanked(Score chosen,CancellationToken ct){
        string original=p.Strategy;bool originalZap=integration.ProcessStatus()=="запущен";
        bool originalVpn=integration.VpnStatus()==VpnState.On;
        if(!p.AllowCombined){
            if(integration.OtherTunnel()!=null)throw new InvalidOperationException("Сначала отключи другой VPN вручную.");
            var initial=await integration.ResolveVpnState(ct);
            if(initial==VpnState.Unknown)throw new InvalidOperationException("Не удалось подтвердить состояние VPN.");
            originalVpn=initial==VpnState.On;
        }
        try{
            Core.ValidateStrategy(p.Folder,chosen.File);
            if(!p.AllowCombined)await integration.EnsureVpn(false,ct);
            await integration.StartZapret(chosen.File,ct);integration.BackgroundVpn();
            Invoke(new Action(()=>{p.Strategy=chosen.File;strategies.SelectedItem=chosen.File;pendingTuningRestart=false;Save();UpdateStrategy();}));
            WriteLog("Выбран и запущен "+chosen.File+" ("+chosen.Passed+"/"+chosen.Checks.Length+").");
        }catch{await RestoreModes(originalVpn,originalZap,original);throw;}
    }

}


