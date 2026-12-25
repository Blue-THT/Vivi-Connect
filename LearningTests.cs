using System.Diagnostics;
using System.IO;

using System.Runtime.InteropServices;
using System.Windows.Automation;
using F = System.Windows.Forms;
using D = System.Drawing;
namespace ViviConnect;
static class LearningTests {
    sealed class FixtureForm:F.Form {
        protected override bool ShowWithoutActivation=>true;
        public FixtureForm(bool activateOnClick=false) {
            Text="Vivi mock VPN — offline test";ShowInTaskbar=true;StartPosition=F.FormStartPosition.Manual;
            var bounds=F.Screen.PrimaryScreen!.WorkingArea;Location=new D.Point(bounds.Right-300,bounds.Bottom-165);ClientSize=new D.Size(280,115);
            var button=new F.Button{Name="vpnSwitch",Text="Connect",AccessibleName="Connect",Size=new D.Size(210,44),Location=new D.Point(35,35)};
            button.Click+=(_,_)=>{button.Text=button.Text=="Connect"?"Disconnect":"Connect";button.AccessibleName=button.Text;if(activateOnClick){WindowState=F.FormWindowState.Normal;Activate();}};
            Controls.Add(button);
        }
    }
    public static void Fixture(bool activateOnClick=false){F.Application.EnableVisualStyles();F.Application.Run(new FixtureForm(activateOnClick));}
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child,IntPtr parent);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr hwnd,int x,int y,int w,int h,bool repaint);
    public static void ChildFixture(IntPtr parent){
        F.Application.EnableVisualStyles();
        using var form=new F.Form{Text="Vivi renderer fixture",FormBorderStyle=F.FormBorderStyle.None,ShowInTaskbar=false,ClientSize=new D.Size(240,45)};
        var btn=new F.Button{Name="webControl",Text="WebConnect",AccessibleName="WebConnect",Dock=F.DockStyle.Fill};
        btn.Click+=(_,_)=>{btn.Text=btn.Text=="WebConnect"?"WebDisconnect":"WebConnect";btn.AccessibleName=btn.Text;};form.Controls.Add(btn);
        form.Shown+=(_,_)=>{var h=form.Handle;int style=GetWindowLong(h,-16);SetWindowLong(h,-16,(style&~unchecked((int)0x80000000))|0x40000000);SetParent(h,parent);MoveWindow(h,20,5,240,45,true);};
        F.Application.Run(form);
    }
    public static void TestForeignControls(){
        // This fixture is run using dotnet; the separate apphost simulates a different renderer executable.
        var exe=Environment.ProcessPath??"";
        if(!System.IO.Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase)){Console.WriteLine("Run with framework-dependent DLL.");Environment.ExitCode=7;return;}
        var dll=System.IO.Path.Combine(AppContext.BaseDirectory,"Vivi Connect.dll");
        Process? host=null,renderer=null;
        try{
            host=Process.Start(new ProcessStartInfo(exe,"\""+dll+"\" --fixture-vpn"){UseShellExecute=false,CreateNoWindow=true})!;
            var root=Wait(()=>Root(host.Id));var hwnd=(IntPtr)root.Current.NativeWindowHandle;
            var apphost=Environment.GetEnvironmentVariable("VIVI_NCC_TEST_RENDERER")??throw new InvalidOperationException("Test renderer path missing");
            renderer=Process.Start(new ProcessStartInfo(apphost,"--fixture-child "+hwnd.ToInt64()){UseShellExecute=false,CreateNoWindow=true})!;
            var control=Wait(()=>Button(root,"WebConnect"));
            Check(control.Current.ProcessId!=root.Current.ProcessId,"renderer PID differs from host");
            Check(!VpnLearning.Belongs(control.Current.ProcessId,exe),"renderer exe differs from host");
            var connect=VpnLearning.CaptureElement(exe,control,root).Control;
            VpnLearning.Invoke(root,connect,exe);
            var disconnect=Wait(()=>Button(root,"WebDisconnect"));
            var off=VpnLearning.CaptureElement(exe,disconnect,root).Control;
            Check(VpnLearning.State(root,new LearnedVpn(exe,connect,off,[]),false)==VpnState.On,"foreign click verified within host");
            VpnLearning.Invoke(root,off,exe);Wait(()=>Button(root,"WebConnect"));
            Check(VpnLearning.State(root,new LearnedVpn(exe,connect,off,[]),false)==VpnState.Off,"foreign disconnect verified");
            bool rejected=false;try{VpnLearning.CaptureElement(apphost,control,root);}catch(InvalidOperationException){rejected=true;}
            Check(rejected,"wrong host executable rejected");
        }catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=7;}
        finally{foreach(var proc in new[]{renderer,host})if(proc!=null){try{if(!proc.HasExited){proc.Kill();proc.WaitForExit(3000);}}catch{}proc.Dispose();}}
    }
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    static void Check(bool value,string label){if(!value)throw new InvalidOperationException("Learning self-test failed: "+label);Console.WriteLine("OK: "+label);}
    static AutomationElement? Root(int pid){
        return AutomationElement.RootElement.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ProcessIdProperty,pid))
            .Cast<AutomationElement>().FirstOrDefault(w=>w.Current.Name=="Vivi mock VPN — offline test");
    }
    static AutomationElement? Button(AutomationElement root,string label)=>root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.NameProperty,label)));
    static T Wait<T>(Func<T?> find) where T:class {
        for(int i=0;i<50;i++){try{var value=find();if(value!=null)return value;}catch(ElementNotAvailableException){}Thread.Sleep(100);}
        throw new TimeoutException("Fixture did not expose expected control");
    }
    public static void TestConsole(){
        const string label="zapret: general (Vivi console fixture)";
        string logPath=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"netduet-console-selftest.txt");
        var output=new List<string>();Process? fixture=null;IntPtr hwnd=IntPtr.Zero;Guid original=Guid.Empty,created=Guid.Empty;
        try{
            fixture=Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")??"cmd.exe","/d /k \"title "+label+"\""){UseShellExecute=true,WindowStyle=ProcessWindowStyle.Minimized})??throw new InvalidOperationException("Console fixture did not start");
            for(int cycle=0;cycle<30;cycle++){Thread.Sleep(250);hwnd=BackgroundWindows.FindZapretConsole(fixture.Id,["general (Vivi console fixture).bat"]);if(hwnd!=IntPtr.Zero)break;}
            var console=BackgroundWindows.ConsoleOf(fixture.Id);
            output.Add("attached console: "+console?.Handle+" title: "+console?.Title+" visible: "+(console!=null&&BackgroundWindows.Visible(console.Handle)));
            foreach(var w in BackgroundWindows.VisibleWindows().Where(w=>w.Title.Contains(label,StringComparison.OrdinalIgnoreCase)))output.Add("matching top-level: "+w.Handle+" pid="+w.Pid+" title="+w.Title);
            Check(hwnd!=IntPtr.Zero,"actual console window discovered");output.Add("discovered hwnd="+hwnd);
            original=BackgroundWindows.DesktopOf(hwnd);Check(original!=Guid.Empty,"console desktop");
            var before=BackgroundWindows.Desktops().Select(d=>d.Id).ToHashSet();
            var target=BackgroundWindows.EnsureTarget(original,Guid.Empty,output.Add,true);
            if(target!=Guid.Empty&&!before.Contains(target))created=target;
            Check(target!=Guid.Empty,"background desktop available");
            Check(BackgroundWindows.PutAway(hwnd,2,target,output.Add),"console moved");
            Check(BackgroundWindows.DesktopOf(hwnd)==target,"console target verified");output.Add("verified console move");
            Check(BackgroundWindows.Move(hwnd,original),"console returned");
        }catch(Exception e){output.Add(e.ToString());Environment.ExitCode=7;}
        finally{
            if(fixture!=null){try{if(original!=Guid.Empty&&hwnd!=IntPtr.Zero)BackgroundWindows.Move(hwnd,original);if(!fixture.HasExited){fixture.Kill();fixture.WaitForExit(3000);}}catch{}fixture.Dispose();}
            if(created!=Guid.Empty)output.Add("temporary desk removed="+BackgroundWindows.RemoveTestDesktopIfEmpty(created,original));
            File.WriteAllLines(logPath,output);
        }
    }

    public static void TestDesktops(){
        string exe=Environment.ProcessPath??throw new InvalidOperationException("No process path");
        string args=System.IO.Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase)?"\""+System.IO.Path.Combine(AppContext.BaseDirectory,"Vivi Connect.dll")+"\" --fixture-focus-vpn":"--fixture-focus-vpn";
        Process? fixture=null;Guid created=Guid.Empty,original=Guid.Empty;IntPtr hwnd=IntPtr.Zero;
        try{
            fixture=Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true})??throw new InvalidOperationException("Cannot start fixture");
            var root=Wait(()=>Root(fixture.Id));hwnd=(IntPtr)root.Current.NativeWindowHandle;
            original=BackgroundWindows.DesktopOf(hwnd);Check(original!=Guid.Empty,"fixture desktop identity");
            Guid userDesktop=BackgroundWindows.CurrentDesktop();Check(userDesktop==original,"active desktop identified");
            void SameDesktop(string step)=>Check(BackgroundWindows.CurrentDesktop()==userDesktop,"desktop unchanged: "+step);
            var existing=BackgroundWindows.Desktops().Select(d=>d.Id).ToHashSet();
            var messages=new List<string>();
            var second=BackgroundWindows.EnsureTarget(original,Guid.Empty,messages.Add,true);
            if(second!=Guid.Empty&&!existing.Contains(second))created=second;
            Check(second!=Guid.Empty,"second virtual desktop automatically resolved");
            Check(created==Guid.Empty||messages.Any(m=>m.Contains("Автоматически создан")),"creation recorded in journal");
            int count=BackgroundWindows.Desktops().Length;
            Check(BackgroundWindows.EnsureTarget(original,second,messages.Add,true)==second&&BackgroundWindows.Desktops().Length==count,"desktop reused without duplicate");
            Check(BackgroundWindows.PutAway(hwnd,2,second,Console.WriteLine),"move foreign fixture to second desktop");
            Check(BackgroundWindows.DesktopOf(hwnd)==second,"verified second desktop by id");SameDesktop("initial background move");
            Check(BackgroundWindows.BringMinimized(hwnd,original),"bring hidden fixture back minimized");SameDesktop("prepare Connect");
            Thread.Sleep(500);
            root=AutomationElement.FromHandle(hwnd);
            bool restored=false;
            try{Wait(()=>Button(root,"Connect"));}catch(TimeoutException){BackgroundWindows.RestoreWithoutActivation(hwnd);Thread.Sleep(400);root=AutomationElement.FromHandle(hwnd);restored=true;}
            var connect=VpnLearning.CaptureElement(exe,Wait(()=>Button(root,"Connect")),root).Control;
            VpnLearning.Invoke(root,connect,exe);
            var disconnect=VpnLearning.CaptureElement(exe,Wait(()=>Button(root,"Disconnect")),root).Control;
            Check(VpnLearning.State(root,new LearnedVpn(exe,connect,disconnect,[]),false)==VpnState.On,restored?"control invoked after non-activating restore":"control invoked while minimized");SameDesktop("Connect (fixture activates itself)");
            Check(BackgroundWindows.PutAway(hwnd,2,second,Console.WriteLine),"return connected fixture to background desktop");SameDesktop("return after Connect");
            Check(BackgroundWindows.BringMinimized(hwnd,original),"prepare Disconnect without activation");SameDesktop("prepare Disconnect");Thread.Sleep(400);
            root=AutomationElement.FromHandle(hwnd);
            try{Wait(()=>Button(root,"Disconnect"));}catch(TimeoutException){Check(BackgroundWindows.RestoreWithoutActivation(hwnd),"non-activating restore");Thread.Sleep(350);root=AutomationElement.FromHandle(hwnd);}
            VpnLearning.Invoke(root,disconnect,exe);Wait(()=>Button(root,"Connect"));
            Check(VpnLearning.State(root,new LearnedVpn(exe,connect,disconnect,[]),false)==VpnState.Off,"disconnect verified");SameDesktop("Disconnect (fixture activates itself)");
            Check(BackgroundWindows.PutAway(hwnd,2,second,Console.WriteLine),"return disconnected fixture to background desktop");SameDesktop("return after Disconnect");
            Check(BackgroundWindows.Move(hwnd,original),"move fixture back");
            Check(BackgroundWindows.DesktopOf(hwnd)==original,"verified original desktop");
        }catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=6;}
        finally{
            if(fixture!=null){try{if(!fixture.HasExited){if(original!=Guid.Empty&&hwnd!=IntPtr.Zero)BackgroundWindows.Move(hwnd,original);fixture.CloseMainWindow();if(!fixture.WaitForExit(1500)){fixture.Kill();fixture.WaitForExit(3000);}}}catch{}fixture.Dispose();}
            if(created!=Guid.Empty){bool removed=BackgroundWindows.RemoveTestDesktopIfEmpty(created,original);Console.WriteLine("Temporary empty desktop cleanup: "+removed);}
        }
    }
    public static void Run(){
        string exe=Environment.ProcessPath??throw new InvalidOperationException("No process path");
        string args=System.IO.Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase)?"\""+System.IO.Path.Combine(AppContext.BaseDirectory,"Vivi Connect.dll")+"\" --fixture-vpn":"--fixture-vpn";
        Process? fixture=null;
        try{
            fixture=Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true})??throw new InvalidOperationException("Cannot start fixture");
            var root=Wait(()=>Root(fixture.Id));var on=Wait(()=>Button(root,"Connect"));
            var connect=VpnLearning.CaptureElement(exe,on).Control;
            Check(VpnLearning.Find(root,connect).Length==1,"unique connect selector");
            Check(!VpnLearning.Belongs(fixture.Id,@"C:\Windows\notepad.exe"),"reject wrong executable");
            VpnLearning.Invoke(root,connect,exe);
            var off=Wait(()=>Button(root,"Disconnect"));
            var disconnect=VpnLearning.CaptureElement(exe,off).Control;
            var profile=new LearnedVpn(exe,connect,disconnect,[]);
            Check(VpnLearning.State(root,profile,false)==VpnState.On,"client state connected");
            Check(VpnLearning.Find(root,connect).Length==0,"old selector no longer matches");
            VpnLearning.Invoke(root,disconnect,exe);
            Wait(()=>Button(root,"Connect"));
            Check(VpnLearning.State(root,profile,false)==VpnState.Off,"client state disconnected");
            Check(VpnLearning.State(null,profile,false)==VpnState.Unknown,"missing window is unknown");
            var adapterProfile=profile with {Adapters=["Mock Tunnel"]};
            Check(adapterProfile.Owns("mock tunnel")&&!adapterProfile.Owns("Other tunnel"),"learned adapter identity");
            var same=profile with {Disconnect=connect};
            Check(VpnLearning.State(root,same,false)==VpnState.Unknown,"same button without adapter is unknown");
            var restored=System.Text.Json.JsonSerializer.Deserialize<LearnedVpn>(System.Text.Json.JsonSerializer.Serialize(profile));
            Check(restored!=null&&restored.Connect==connect&&restored.Disconnect==disconnect,"profile persistence");
            var hwnd=(IntPtr)root.Current.NativeWindowHandle;
            Check(hwnd!=IntPtr.Zero,"fixture window handle");
            Check(!BackgroundWindows.Move(hwnd,Guid.Empty),"invalid desktop refused");
            bool fallback=false;
            BackgroundWindows.PutAway(hwnd,2,Guid.NewGuid(),_=>fallback=true);
            for(int i=0;i<20&&!IsIconic(hwnd);i++)Thread.Sleep(100);
            Check(fallback&&IsIconic(hwnd),"other desktop unavailable: minimize fallback");
            Console.WriteLine("Learning tests passed; no actual VPN or networking invoked.");
        }catch(Exception e){Console.Error.WriteLine(e);try{File.WriteAllText(Path.Combine(Path.GetTempPath(),"netduet-learning-selftest-error.txt"),e.ToString());}catch{}Environment.ExitCode=5;}
        finally{if(fixture!=null){try{if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(1500)){fixture.Kill();fixture.WaitForExit(3000);}}}catch{}fixture.Dispose();}}
    }
}

