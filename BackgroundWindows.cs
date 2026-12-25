using System.Runtime.InteropServices;
namespace ViviConnect;

// Public API for window desktop identity; version-gated shell interfaces only for
// moving another process's authorized window. Interface layout based on
// MScholtes/VirtualDesktop (MIT, Copyright 2017 Markus Scholtes).
[ComImport,Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IVirtualDesktopManager {
    [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow,[MarshalAs(UnmanagedType.Bool)] out bool onCurrent);
    [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow,out Guid id);
    [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow,ref Guid id);
}
[ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopServices { [return:MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service,ref Guid iid); }
[ComImport,Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopView {}
[ComImport,Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopArray { void GetCount(out int n); void GetAt(int index,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out object value); }
[ComImport,Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopViews {
    [PreserveSig] int GetViews(out DesktopArray a); [PreserveSig] int GetViewsByZOrder(out DesktopArray a);
    [PreserveSig] int GetViewsByAppUserModelId(string id,out DesktopArray a);
    [PreserveSig] int GetViewForHwnd(IntPtr hwnd,out DesktopView view);
}
[ComImport,Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface Desktop11 { bool IsViewVisible(DesktopView v); Guid GetId(); }
[ComImport,Guid("FF72FFDD-BE7E-43FC-9C03-AD81681E88E4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface Desktop10 { bool IsViewVisible(DesktopView v); Guid GetId(); }
[ComImport,Guid("53F5CA0B-158F-4124-900C-057158060B27"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopManager11 {
    int GetCount(); void MoveViewToDesktop(DesktopView v,Desktop11 d); bool CanViewMoveDesktops(DesktopView v);
    Desktop11 GetCurrentDesktop(); void GetDesktops(out DesktopArray a);
}
[ComImport,Guid("F31574D6-B682-4CDC-BD56-1827860ABEC6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopManager10 {
    int GetCount(); void MoveViewToDesktop(DesktopView v,Desktop10 d); bool CanViewMoveDesktops(DesktopView v);
    Desktop10 GetCurrentDesktop(); void GetDesktops(out DesktopArray a);
}
[ComImport,Guid("0F3A72B0-4566-487E-9A33-4ED302F6D6CE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopManager10B {
    int GetCount(); void MoveViewToDesktop(DesktopView v,Desktop10 d); bool CanViewMoveDesktops(DesktopView v);
    Desktop10 GetCurrentDesktop(); void GetDesktops(out DesktopArray a);
}
[ComImport,Guid("53F5CA0B-158F-4124-900C-057158060B27"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface DesktopManager24 {
    int GetCount(); void MoveViewToDesktop(DesktopView v,Desktop11 d); bool CanViewMoveDesktops(DesktopView v);
    Desktop11 GetCurrentDesktop(); void GetDesktops(out DesktopArray a);
    [PreserveSig] int GetAdjacentDesktop(Desktop11 from,int direction,out Desktop11 d);
    void SwitchDesktop(Desktop11 d); void SwitchDesktopAndMoveForegroundView(Desktop11 d);
    Desktop11 CreateDesktop(); void MoveDesktop(Desktop11 d,int i); void RemoveDesktop(Desktop11 d,Desktop11 fallback);
}
record WorkDesktop(Guid Id,int Number) { public override string ToString()=>"Рабочий стол "+Number; }
static class BackgroundWindows {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr,IntPtr> ReturnFocus=new();
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int mode);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    delegate bool WindowEnum(IntPtr hwnd,IntPtr lparam);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowEnum proc,IntPtr lparam);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern uint GetConsoleTitle(System.Text.StringBuilder title,uint size);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder title,int size);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    internal record NativeWindow(IntPtr Handle,int Pid,string Title);
    internal static NativeWindow[] VisibleWindows(){
        var windows=new List<NativeWindow>();
        EnumWindows((h,_)=>{if(IsWindowVisible(h)&&GetWindow(h,4)==IntPtr.Zero){
            var title=new System.Text.StringBuilder(512);
            if(GetWindowText(h,title,title.Capacity)>0){GetWindowThreadProcessId(h,out uint pid);if(pid>0)windows.Add(new(h,(int)pid,title.ToString()));}
        }return true;},IntPtr.Zero);
        return windows.ToArray();
    }
    internal static IntPtr[] WindowsForPid(int pid)=>VisibleWindows().Where(w=>w.Pid==pid).Select(w=>w.Handle).ToArray();
    internal static bool Visible(IntPtr h)=>h!=IntPtr.Zero&&IsWindow(h)&&IsWindowVisible(h);
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] list,uint size);
    static readonly object consoleGate=new();
    static void Release(object? obj){try{if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);}catch{}}
    static IVirtualDesktopManager? Manager(){
        try{return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!) as IVirtualDesktopManager;}catch{return null;}
    }
    static DesktopServices Shell()=>(DesktopServices)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"))!)!;
    static T Query<T>(DesktopServices s,Guid service) where T:class {var iid=typeof(T).GUID;return (T)s.QueryService(ref service,ref iid);}
    static readonly Guid managerService=new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
    static object? Internal(DesktopServices s){
        int build=Environment.OSVersion.Version.Build;
        if(build>=22621&&build<=26200)try{return Query<DesktopManager11>(s,managerService);}catch{return null;}
        if(build>=17763&&build<=19045){try{return Query<DesktopManager10>(s,managerService);}catch{try{return Query<DesktopManager10B>(s,managerService);}catch{return null;}}}
        return null;
    }
    static DesktopArray ArrayOf(object m){
        DesktopArray result;
        if(m is DesktopManager11 a)a.GetDesktops(out result);
        else if(m is DesktopManager10 b)b.GetDesktops(out result);
        else if(m is DesktopManager10B c)c.GetDesktops(out result);
        else throw new NotSupportedException();
        return result;
    }
    static object At(DesktopArray items,object m,int i){var iid=m is DesktopManager11?typeof(Desktop11).GUID:typeof(Desktop10).GUID;items.GetAt(i,ref iid,out var d);return d;}
    static Guid Identity(object d)=>d is Desktop11 a?a.GetId():((Desktop10)d).GetId();
    public static WorkDesktop[] Desktops(){
        DesktopServices? shell=null;object? manager=null;DesktopArray? items=null;
        try{
            shell=Shell();manager=Internal(shell);if(manager==null)return [];
            items=ArrayOf(manager);items.GetCount(out int count);if(count<1||count>128)return [];
            var result=new List<WorkDesktop>();
            for(int i=0;i<count;i++){object? d=null;try{d=At(items,manager,i);var id=Identity(d);if(id!=Guid.Empty)result.Add(new(id,i+1));}finally{Release(d);}}
            return result.ToArray();
        }catch{return [];}finally{Release(items);Release(manager);Release(shell);}
    }
    // Keep an explicit valid choice, otherwise reuse another desktop before creating one.
    // Never switch the user's current desktop or create a duplicate if enumeration fails.
    internal static Guid EnsureTarget(Guid own,Guid preferred,Action<string> log,bool report=false,
        Func<WorkDesktop[]>? enumerate=null,Func<Guid>? create=null){
        enumerate??=Desktops;create??=CreateDesktop;
        var desks=enumerate();
        if(own==Guid.Empty||!desks.Any(d=>d.Id==own)){
            if(report)log("Не удалось определить рабочий стол. Окна будут сворачиваться.");
            return Guid.Empty;
        }
        var target=desks.FirstOrDefault(d=>d.Id!=own&&d.Id==preferred)??desks.FirstOrDefault(d=>d.Id!=own);
        if(target!=null){
            if(report||target.Id!=preferred)log("Фоновый рабочий стол "+target.Number+" выбран. Существующий стол используется повторно.");
            return target.Id;
        }
        var id=create();
        if(id!=Guid.Empty&&id!=own){
            var confirmed=enumerate().FirstOrDefault(d=>d.Id==id);
            if(confirmed!=null){log("Автоматически создан рабочий стол "+confirmed.Number+" для окон VPN и Zapret. Текущий рабочий стол не переключён.");return id;}
        }
        // The shell can be updating or a second desktop could have appeared in parallel.
        var existing=enumerate().FirstOrDefault(d=>d.Id!=own);
        if(existing!=null){log("Фоновый рабочий стол "+existing.Number+" выбран.");return existing.Id;}
        log("Автоматическое создание второго рабочего стола недоступно. Окна будут сворачиваться; можно создать стол через Win+Tab.");
        return Guid.Empty;
    }
    internal static bool TestTargetSelection(){
        Guid own=Guid.NewGuid(), second=Guid.NewGuid(), third=Guid.NewGuid();
        WorkDesktop[] desks=[new(own,1)];int calls=0;var messages=new List<string>();
        Guid Create(){calls++;desks=[new(own,1),new(second,2)];return second;}
        Guid Get(Guid p)=>EnsureTarget(own,p,messages.Add,true,()=>desks,Create);
        if(Get(Guid.Empty)!=second||calls!=1||!messages.Any(m=>m.Contains("Автоматически создан")))return false;
        if(Get(second)!=second||calls!=1)return false;
        desks=[new(own,1),new(second,2),new(third,3)];
        if(Get(third)!=third||Get(Guid.NewGuid())!=second||calls!=1)return false;
        desks=[];if(Get(Guid.Empty)!=Guid.Empty||calls!=1)return false;
        desks=[new(own,1)];if(EnsureTarget(own,Guid.Empty,messages.Add,true,()=>desks,()=>Guid.Empty)!=Guid.Empty)return false;
        return messages.Any(m=>m.Contains("недоступно"));
    }
    public static Guid CreateDesktop(){
        // The extra 24H2 methods differ from earlier Win11; never call them on other builds.
        int build=Environment.OSVersion.Version.Build;
        if(build<26100||build>26200)return Guid.Empty;
        DesktopServices? shell=null;DesktopManager24? m=null;Desktop11? d=null;
        try{shell=Shell();m=Query<DesktopManager24>(shell,managerService);d=m.CreateDesktop();return d.GetId();}
        catch{return Guid.Empty;}finally{Release(d);Release(m);Release(shell);}
    }
    internal static bool RemoveTestDesktopIfEmpty(Guid id,Guid fallback){
        if(id==Guid.Empty||fallback==Guid.Empty||id==fallback||ForegroundDesktop()==id)return false;
        int build=Environment.OSVersion.Version.Build;if(build<26100||build>26200)return false;
        bool occupied=false;EnumWindows((h,_)=>{if(IsWindowVisible(h)&&DesktopOf(h)==id){occupied=true;return false;}return true;},IntPtr.Zero);
        if(occupied)return false;
        DesktopServices? shell=null;DesktopManager24? m=null;DesktopArray? list=null;Desktop11? target=null,back=null;
        try{
            shell=Shell();m=Query<DesktopManager24>(shell,managerService);m.GetDesktops(out list);list.GetCount(out int n);
            for(int i=0;i<n;i++){var iid=typeof(Desktop11).GUID;list.GetAt(i,ref iid,out object obj);var d=(Desktop11)obj;var current=d.GetId();if(current==id)target=d;else if(current==fallback)back=d;else Release(d);}
            if(target==null||back==null)return false;
            m.RemoveDesktop(target,back);return !Desktops().Any(d=>d.Id==id);
        }catch{return false;}finally{Release(back);Release(target);Release(list);Release(m);Release(shell);}
    }
    static bool MoveForeign(IntPtr window,Guid target){
        DesktopServices? shell=null;object? manager=null;DesktopArray? items=null;DesktopViews? views=null;DesktopView? view=null;
        try{
            shell=Shell();manager=Internal(shell);if(manager==null)return false;
            items=ArrayOf(manager);items.GetCount(out int count);if(count<1||count>128)return false;
            views=Query<DesktopViews>(shell,typeof(DesktopViews).GUID);
            if(views.GetViewForHwnd(window,out view)!=0||view==null)return false;
            for(int i=0;i<count;i++){
                object? d=null;try{
                    d=At(items,manager,i);if(Identity(d)!=target)continue;
                    if(manager is DesktopManager11 a){if(!a.CanViewMoveDesktops(view))return false;a.MoveViewToDesktop(view,(Desktop11)d);}
                    else if(manager is DesktopManager10 b){if(!b.CanViewMoveDesktops(view))return false;b.MoveViewToDesktop(view,(Desktop10)d);}
                    else if(manager is DesktopManager10B c){if(!c.CanViewMoveDesktops(view))return false;c.MoveViewToDesktop(view,(Desktop10)d);}
                    else return false;
                    return DesktopOf(window)==target;
                }finally{Release(d);}
            }
            return false;
        }catch{return false;}finally{Release(view);Release(views);Release(items);Release(manager);Release(shell);}
    }
    public static Guid DesktopOf(IntPtr window){
        if(window==IntPtr.Zero)return Guid.Empty;
        var m=Manager();
        try{return m!=null&&m.GetWindowDesktopId(window,out var id)==0?id:Guid.Empty;}catch{return Guid.Empty;}
        finally{Release(m);}
    }
    public static Guid ForegroundDesktop()=>DesktopOf(GetForegroundWindow());
    public static Guid CurrentDesktop(){
        DesktopServices? shell=null;object? manager=null,desktop=null;
        try{
            shell=Shell();manager=Internal(shell);
            desktop=manager switch{DesktopManager11 m=>m.GetCurrentDesktop(),DesktopManager10 m=>m.GetCurrentDesktop(),DesktopManager10B m=>m.GetCurrentDesktop(),_=>null};
            if(desktop!=null)return Identity(desktop);
        }catch{}finally{Release(desktop);Release(manager);Release(shell);}
        return ForegroundDesktop();
    }
    static bool MinimizeHere(IntPtr window,Guid current){
        if(current==Guid.Empty||DesktopOf(window)!=current||CurrentDesktop()!=current)return false;
        // SW_MINIMIZE releases the already-active window. Only issue it on
        // the confirmed current desktop, never on a background desktop.
        if(GetForegroundWindow()==window)ShowWindowAsync(window,6);
        else if(!IsIconic(window))ShowWindowAsync(window,7);
        for(int i=0;i<30;i++){
            if(!IsWindow(window)||CurrentDesktop()!=current)return false;
            if(IsIconic(window)&&GetForegroundWindow()!=window)return true;
            if(GetForegroundWindow()==window&&IsIconic(window)&&ReturnFocus.TryGetValue(window,out var previous)
                &&previous!=window&&IsWindow(previous)&&IsWindowVisible(previous)&&!IsIconic(previous)&&DesktopOf(previous)==current){
                // Restore focus only to the window the user had before the operation,
                // and only if it is still on the same desktop.
                SetForegroundWindow(previous);
            }
            if(i==10&&GetForegroundWindow()==window&&DesktopOf(window)==current)ShowWindowAsync(window,6);
            Thread.Sleep(35);
        }
        return IsIconic(window)&&GetForegroundWindow()!=window&&CurrentDesktop()==current;
    }
    public static bool Move(IntPtr window,Guid target){
        if(window==IntPtr.Zero||target==Guid.Empty||!IsWindow(window))return false;
        if(DesktopOf(window)==target)return true;
        var m=Manager();
        try{if(m!=null&&m.MoveWindowToDesktop(window,ref target)==0&&m.GetWindowDesktopId(window,out var actual)==0&&actual==target)return true;}
        catch{}finally{Release(m);}
        return MoveForeign(window,target);
    }
    public static bool BringMinimized(IntPtr window,Guid target){
        if(window==IntPtr.Zero||target==Guid.Empty||!IsWindow(window)||CurrentDesktop()!=target)return false;
        var previous=GetForegroundWindow();
        if(previous!=IntPtr.Zero&&previous!=window&&DesktopOf(previous)==target)ReturnFocus[window]=previous;
        // Never show or activate a window on a different virtual desktop.
        if(DesktopOf(window)!=target&&!Move(window,target))return false;
        if(CurrentDesktop()!=target||DesktopOf(window)!=target)return false;
        return MinimizeHere(window,target);
    }
    public static bool RestoreWithoutActivation(IntPtr window){
        Guid current=CurrentDesktop();
        if(window==IntPtr.Zero||!IsWindow(window)||current==Guid.Empty||DesktopOf(window)!=current)return false;
        ShowWindowAsync(window,4);return true;
    }
    internal record ConsoleIdentity(IntPtr Handle,string Title);
    internal static ConsoleIdentity? ConsoleOf(int pid){
        lock(consoleGate){
            if(pid<=0||GetConsoleWindow()!=IntPtr.Zero||!AttachConsole((uint)pid))return null;
            try{var ids=new uint[64];uint count=GetConsoleProcessList(ids,(uint)ids.Length);
                if(count==0||count>ids.Length||!ids.Take((int)count).Contains((uint)pid))return null;
                var title=new System.Text.StringBuilder(512);GetConsoleTitle(title,(uint)title.Capacity);
                return new(GetConsoleWindow(),title.ToString());}
            catch{return null;}finally{FreeConsole();}
        }
    }
    public static IntPtr ConsoleFor(int pid)=>ConsoleOf(pid)?.Handle??IntPtr.Zero;
    internal static IntPtr FindZapretConsole(int pid,string[] strategies){
        var console=ConsoleOf(pid);if(console==null)return IntPtr.Zero;
        if(Visible(console.Handle))return console.Handle;
        // A pseudoconsole's HWND is invisible. Locate a dedicated Terminal host
        // only if its title identifies the attached console and it has one tab.
        string Normalize(string title){
            foreach(var prefix in new[]{"Administrator:","Администратор:"})
                if(title.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return title[prefix.Length..].Trim();
            return title.Trim();
        }
        string name=Normalize(console.Title);
        if(!strategies.Any(s=>name.Equals("zapret: "+System.IO.Path.GetFileNameWithoutExtension(s),StringComparison.OrdinalIgnoreCase)))return IntPtr.Zero;
        var matches=VisibleWindows().Where(w=>Normalize(w.Title).Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length!=1)return IntPtr.Zero;
        foreach(var w in matches){
            try{
                using var owner=System.Diagnostics.Process.GetProcessById(w.Pid);
                if(owner.ProcessName.Equals("conhost",StringComparison.OrdinalIgnoreCase))return w.Handle;
                if(!owner.ProcessName.Equals("WindowsTerminal",StringComparison.OrdinalIgnoreCase))continue;
                var root=System.Windows.Automation.AutomationElement.FromHandle(w.Handle);
                var tabs=root.FindAll(System.Windows.Automation.TreeScope.Descendants,new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.TabItem));
                if(tabs.Count==1)return w.Handle;
            }catch{}
        }
        return IntPtr.Zero;
    }
    // Return true for a verified move, false for a minimized fallback/no window.
    public static bool PutAway(IntPtr window,int mode,Guid desktop,Action<string> log){
        if(window==IntPtr.Zero||mode==0||!IsWindow(window))return false;
        Guid current=CurrentDesktop(),location=DesktopOf(window);
        if(mode==2&&desktop!=Guid.Empty&&location==desktop)return true;
        // A foreground window moved to another desktop may cause Explorer to follow it.
        // Minimize and release foreground first, but never show an off-desktop window.
        if(location==current&&current!=Guid.Empty&&!MinimizeHere(window,current)){
            if(mode==2)log("Не удалось безопасно свернуть окно. Перенос отложен, рабочий стол не переключаем.");
            return false;
        }
        if(mode==2&&desktop!=Guid.Empty&&desktop!=current&&CurrentDesktop()==current&&GetForegroundWindow()!=window){
            if(Move(window,desktop)){log("Окно перенесено на фоновый рабочий стол.");return true;}
        }
        if(mode==2)log(location==current?"Перенос окна недоступен. Окно свёрнуто.":"Окно оставлено в фоне без активации.");
        return false;
    }
}

