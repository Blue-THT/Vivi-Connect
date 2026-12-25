using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using F = System.Windows.Forms;
using D = System.Drawing;
namespace ViviConnect;

record VpnControl(string Name,string Id,int Type,string Class,bool Toggle) {
    public override string ToString()=>Name.Length>0?Name:Id;
}
record LearnedVpn(string Path,VpnControl Connect,VpnControl Disconnect,string[] Adapters) {
    public bool Owns(string name)=>Adapters.Any(x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));
    public bool SameControl=>Connect==Disconnect;
}
static class VpnLearning {
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X,Y; }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    static IntPtr RootHandle(IntPtr h){if(h==IntPtr.Zero)return h;var root=GetAncestor(h,2);return root==IntPtr.Zero?h:root;}
    static bool WindowBelongs(IntPtr hwnd,string path){if(hwnd==IntPtr.Zero)return false;GetWindowThreadProcessId(hwnd,out uint pid);return pid!=0&&Belongs((int)pid,path);}
    public static bool Belongs(int id,string path) {
        try {using var proc=Process.GetProcessById(id);return VpnClients.SamePath(proc.MainModule?.FileName,path);}
        catch{return false;}
    }
    static bool IsControl(AutomationElement e) {
        try {var t=e.Current.ControlType;return (t==ControlType.Button||t==ControlType.CheckBox||t==ControlType.Hyperlink||t==ControlType.Custom)&&e.Current.IsEnabled&&!e.Current.IsPassword;}
        catch{return false;}
    }
    static VpnControl? Describe(AutomationElement e) {
        if(!IsControl(e))return null;
        try {
            bool toggle=e.TryGetCurrentPattern(TogglePattern.Pattern,out _);
            bool invoke=!toggle&&e.TryGetCurrentPattern(InvokePattern.Pattern,out _);
            if(!invoke&&!toggle)return null;
            string name=e.Current.Name.Trim(),id=e.Current.AutomationId,cls=e.Current.ClassName;
            if((name.Length==0&&id.Length==0)||name.Length>120||id.Length>160)return null;
            // HTML utility-class lists can be hundreds of characters and change by state.
            if(cls.Length>160)cls="";
            return new(name,id,e.Current.ControlType.Id,cls,toggle);
        }catch{return null;}
    }
    static AutomationElement? Root(AutomationElement e,string path) {
        try {var walker=TreeWalker.RawViewWalker;AutomationElement? current=e;
            for(int i=0;i<48&&current!=null;i++){
                var h=RootHandle((IntPtr)current.Current.NativeWindowHandle);
                if(WindowBelongs(h,path))return AutomationElement.FromHandle(h);
                current=walker.GetParent(current);
            }
        }catch{}
        return null;
    }
    static bool OwnedRoot(AutomationElement root,string path){try{
        var h=(IntPtr)root.Current.NativeWindowHandle;
        return h!=IntPtr.Zero&&RootHandle(h)==h&&WindowBelongs(h,path);
    }catch{return false;}}
    public static (VpnControl Control,AutomationElement Root) Capture(string path,Guid expectedDesktop=default) {
        var pt=F.Cursor.Position;
        var top=RootHandle(WindowFromPoint(new NativePoint{X=pt.X,Y=pt.Y}));
        if(!WindowBelongs(top,path))throw new InvalidOperationException("Наведи курсор на окно выбранного VPN. Не на другое приложение.");
        if(expectedDesktop!=Guid.Empty&&(BackgroundWindows.CurrentDesktop()!=expectedDesktop||BackgroundWindows.DesktopOf(top)!=expectedDesktop))
            throw new InvalidOperationException("Окно VPN и мастер должны находиться на одном рабочем столе.");
        var point=new System.Windows.Point(pt.X,pt.Y);var root=AutomationElement.FromHandle(top);
        // WebView2 can expose the enclosing pane rather than the HTML button at
        // FromPoint; resolve the unique actionable descendant by its bounds.
        try{return CaptureElement(path,AutomationElement.FromPoint(point),root);}
        catch(InvalidOperationException){return CaptureByBounds(path,root,point);}
        catch(ElementNotAvailableException){return CaptureByBounds(path,root,point);}
    }
    internal static (VpnControl Control,AutomationElement Root) CaptureByBounds(string path,AutomationElement root,System.Windows.Point pt){
        if(!OwnedRoot(root,path))throw new InvalidOperationException("Выбранное окно не принадлежит VPN.");
        var hits=new List<(AutomationElement Element,VpnControl Control,double Area)>();
        foreach(var e in root.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>()){
            try{
                if(Describe(e) is not VpnControl c||e.Current.IsOffscreen)continue;
                var rect=e.Current.BoundingRectangle;
                if(rect.IsEmpty||rect.Width<=0||rect.Height<=0||!rect.Contains(pt))continue;
                var found=Find(root,c);
                if(found.Length==1&&Automation.Compare(found[0],e))hits.Add((e,c,rect.Width*rect.Height));
            }catch{}
        }
        var sorted=hits.OrderBy(x=>x.Area).ToArray();
        if(sorted.Length==0||sorted.Length>1&&Math.Abs(sorted[0].Area-sorted[1].Area)<1)
            throw new InvalidOperationException("Не удалось однозначно определить кнопку VPN под курсором. Наведи курсор на центр кнопки.");
        // Refuse ambiguous overlapping actionable elements unless the smaller
        // element is a descendant of every other matching container.
        if(sorted.Length>1){
            var parents=new List<AutomationElement>();AutomationElement? parent=sorted[0].Element;
            for(int i=0;i<48&&parent!=null;i++){parents.Add(parent);parent=TreeWalker.RawViewWalker.GetParent(parent);}
            if(sorted.Skip(1).Any(x=>!parents.Any(p=>Automation.Compare(p,x.Element))))
                throw new InvalidOperationException("Под курсором несколько разных кнопок. Наведи курсор точнее.");
        }
        return (sorted[0].Control,root);
    }
    internal static bool InspectFixnet(string path,Action<string> log){
        if(!VpnClients.IsFixnet(path)||!VpnClients.ValidPath(path))return false;
        foreach(var proc in Process.GetProcessesByName("fixnet"))using(proc){
            if(!Belongs(proc.Id,path))continue;
            var h=proc.MainWindowHandle;if(h==IntPtr.Zero)continue;
            try{
                var root=AutomationElement.FromHandle(h);if(!OwnedRoot(root,path))continue;
                var controls=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)).Cast<AutomationElement>().ToArray();
                var full=controls.Where(e=>e.Current.Name.Trim().Equals("Включить полный режим",StringComparison.Ordinal)).ToArray();
                var combined=controls.Where(e=>e.Current.Name.Trim().Equals("Запустить",StringComparison.Ordinal)).ToArray();
                log("Fixnet full-mode buttons="+full.Length+"; combined-mode buttons="+combined.Length);
                if(full.Length!=1)return false;
                var selected=CaptureElement(path,full[0],root).Control;
                var rect=full[0].Current.BoundingRectangle;
                var fromBounds=CaptureByBounds(path,root,new System.Windows.Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2)).Control;
                log("Fixnet full-mode button captured from actual WebView: "+selected.Name+"; pattern="+(selected.Toggle?"Toggle":"Invoke")+"; same via bounds="+(selected==fromBounds));
                return selected==fromBounds;
            }catch(Exception e){log("Fixnet inspection: "+e.Message);}
        }
        return false;
    }
    public static (VpnControl Control,AutomationElement Root) CaptureElement(string path,AutomationElement e,AutomationElement? root=null) {
        root??=Root(e,path);
        if(root==null||!OwnedRoot(root,path))throw new InvalidOperationException("Окно не принадлежит выбранному VPN. Проверь, что выбран основной EXE клиента.");
        // WebView2 controls may belong to a renderer subprocess. Do not compare its exe name;
        // require the exact matching UIA element to be inside the verified host window.
        for(int i=0;i<24&&e!=null;i++){
            if(Automation.Compare(e,root))break;
            if(Describe(e) is VpnControl c){
                var found=Find(root,c);
                if(found.Length==1&&Automation.Compare(found[0],e))return (c,root);
            }
            e=TreeWalker.RawViewWalker.GetParent(e);
        }
        throw new InvalidOperationException("Не удалось однозначно определить кнопку внутри окна VPN. Наведи курсор на саму кнопку и повтори.");
    }
    static bool Matches(AutomationElement e,VpnControl c) {
        try {
            return IsControl(e)&&e.Current.ControlType.Id==c.Type&&
                e.Current.AutomationId==c.Id&&e.Current.Name.Trim()==c.Name&&(c.Class.Length==0||e.Current.ClassName==c.Class)&&
                (c.Toggle?e.TryGetCurrentPattern(TogglePattern.Pattern,out _):e.TryGetCurrentPattern(InvokePattern.Pattern,out _));
        }catch{return false;}
    }
    public static AutomationElement[] Find(AutomationElement? root,VpnControl c) {
        if(root==null)return [];
        try {
            var type=ControlType.LookupById(c.Type);
            if(type==null)return [];
            var all=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,type)).Cast<AutomationElement>().ToArray();
            var exact=all.Where(e=>Matches(e,c)).Take(2).ToArray();
            if(exact.Length!=0||string.IsNullOrWhiteSpace(c.Name))return exact;
            // Chromium/WebView-generated IDs and class names may change across
            // launches. A meaningful exact accessible name is usable only if
            // unique under the same verified executable's root.
            return all.Where(e=>{try{return IsControl(e)&&e.Current.Name.Trim()==c.Name&&
                (c.Toggle?e.TryGetCurrentPattern(TogglePattern.Pattern,out _):e.TryGetCurrentPattern(InvokePattern.Pattern,out _));}catch{return false;}}).Take(2).ToArray();
        }catch{return [];}
    }
    public static VpnState State(AutomationElement? root,LearnedVpn profile,bool adapterUp) {
        if(adapterUp)return VpnState.On;
        if(profile.Adapters.Length>0) {
            // A learned tunnel being down is required for OFF, but a button still must confirm it.
            if(profile.SameControl&&!profile.Connect.Toggle)return root!=null&&Find(root,profile.Connect).Length==1?VpnState.Off:VpnState.Unknown;
        }
        if(profile.SameControl){
            var controls=Find(root,profile.Connect);
            if(profile.Connect.Toggle&&controls.Length==1&&controls[0].TryGetCurrentPattern(TogglePattern.Pattern,out var pattern)){
                var state=((TogglePattern)pattern).Current.ToggleState;
                return state==ToggleState.On?(profile.Adapters.Length==0?VpnState.On:VpnState.Unknown):state==ToggleState.Off?VpnState.Off:VpnState.Unknown;
            }
            return VpnState.Unknown;
        }
        bool connect=Find(root,profile.Connect).Length==1,disconnect=Find(root,profile.Disconnect).Length==1;
        if(connect==disconnect)return VpnState.Unknown;
        if(connect)return VpnState.Off;
        return profile.Adapters.Length==0?VpnState.On:VpnState.Unknown;
    }
    public static void Invoke(AutomationElement root,VpnControl control,string path) {
        if(!OwnedRoot(root,path))throw new InvalidOperationException("Окно не принадлежит выбранному VPN.");
        var matches=Find(root,control);
        if(matches.Length!=1)throw new InvalidOperationException("Кнопка VPN изменилась или недоступна. Переобучи профиль.");
        if(control.Toggle&&matches[0].TryGetCurrentPattern(TogglePattern.Pattern,out var t))((TogglePattern)t).Toggle();
        else if(matches[0].TryGetCurrentPattern(InvokePattern.Pattern,out var a))((InvokePattern)a).Invoke();
        else throw new InvalidOperationException("Кнопка VPN больше не поддерживает управление.");
    }
}
sealed class TeachVpnForm:F.Form {
    readonly string path;
    readonly Func<Task> open;readonly Guid teachingDesktop;
    static readonly D.Color Bg=D.Color.FromArgb(16,22,36),Card=D.Color.FromArgb(32,42,61),Ink=D.Color.FromArgb(238,243,255),Muted=D.Color.FromArgb(155,169,192),Accent=D.Color.FromArgb(120,232,206),Edge=D.Color.FromArgb(44,59,85),ButtonBg=D.Color.FromArgb(38,51,74);
    readonly F.Label instructions=new(){Font=new("Segoe UI",11),ForeColor=Ink,TextAlign=D.ContentAlignment.MiddleLeft,BackColor=D.Color.Transparent,AutoEllipsis=false};
    readonly F.Label progressLabel=new(){Font=new("Segoe UI",10,D.FontStyle.Bold),ForeColor=Accent,TextAlign=D.ContentAlignment.MiddleLeft,BackColor=D.Color.Transparent};
    readonly F.Button next=new SoftButton{Text="Начать",BackColor=D.Color.FromArgb(25,77,75),ForeColor=Accent,Font=new("Segoe UI",11,D.FontStyle.Bold),FlatAppearance={BorderColor=Accent}};
    readonly F.Button reopen=new SoftButton{Text="Открыть окно VPN",BackColor=ButtonBg,ForeColor=Ink,Font=new("Segoe UI",10,D.FontStyle.Bold),FlatAppearance={BorderColor=Edge}};
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
    void Drag(F.MouseEventArgs e){if(e.Button==F.MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}}
    static void Place(F.Control parent,F.Control control,int x,int y,int w,int h){control.SetBounds(x,y,w,h);parent.Controls.Add(control);}
    int step; VpnControl? connect,disconnect; string[] before=[],seen=[];
    public LearnedVpn? Result {get;private set;}
    public TeachVpnForm(string path,Func<Task> open,Guid teachingDesktop=default) {
        this.path=path;this.open=open;this.teachingDesktop=teachingDesktop;
        Text="Обучение VPN — "+System.IO.Path.GetFileNameWithoutExtension(path);
        StartPosition=F.FormStartPosition.CenterParent;ClientSize=new D.Size(560,338);AutoScaleMode=F.AutoScaleMode.Dpi;BackColor=Bg;ForeColor=Ink;FormBorderStyle=F.FormBorderStyle.None;MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
        var title=new F.Panel{BackColor=Bg};Place(this,title,0,0,560,76);title.MouseDown+=(_,e)=>Drag(e);
        var brand=new F.Label{Text="Обучение VPN",Font=new("Segoe UI",20,D.FontStyle.Bold),ForeColor=Ink,TextAlign=D.ContentAlignment.MiddleLeft,BackColor=D.Color.Transparent};
        Place(title,brand,24,7,430,36);brand.MouseDown+=(_,e)=>Drag(e);
        var sub=new F.Label{Text=System.IO.Path.GetFileNameWithoutExtension(path),Font=new("Segoe UI",10),ForeColor=Muted,BackColor=D.Color.Transparent};
        Place(title,sub,25,48,430,22);sub.MouseDown+=(_,e)=>Drag(e);
        var close=new TitleIconButton("close","Закрыть мастер");Place(title,close,504,20,36,34);close.Click+=(_,_)=>{DialogResult=F.DialogResult.Cancel;Close();};CancelButton=close;
        var card=new Surface{BackColor=Card,Outline=Edge};Place(this,card,24,83,512,187);
        progressLabel.Text="ШАГ 1 ИЗ 3";Place(card,progressLabel,18,14,476,25);Place(card,instructions,18,45,476,126);
        Place(this,reopen,24,284,250,40);Place(this,next,286,284,250,40);
        instructions.Text="Отключи выбранный VPN и остальные VPN; Zapret тоже должен быть выключен. Открой главное окно клиента. Затем нажми «Начать», наведи курсор на кнопку подключения и НЕ нажимай её до захвата.";
        if(VpnClients.IsFixnet(path))instructions.Text="Fixnet: для VPN выбери «Включить полный режим». Отключи другие VPN и Zapret. Нажми «Начать», затем наведи курсор на кнопку полного режима, не кликай.";
        reopen.Click+=async(_,_)=>{try{await open();}catch(Exception e){instructions.Text=e.Message;}};
        next.Click+=async(_,_)=>await Advance();
    }
    async Task<(VpnControl Control,AutomationElement Root)> Pick(string caption){
        if(teachingDesktop!=Guid.Empty&&BackgroundWindows.CurrentDesktop()!=teachingDesktop)throw new InvalidOperationException("Вернись на рабочий стол мастера обучения.");
        await open();
        for(int i=7;i>0;i--){if(IsDisposed)throw new OperationCanceledException();instructions.Text=caption+" — наведи курсор, не кликай. Захват через "+i+" с.";await Task.Delay(1000);}
        if(IsDisposed)throw new OperationCanceledException();
        return await Task.Run(()=>VpnLearning.Capture(path,teachingDesktop));
    }
    async Task Advance(){
        next.Enabled=false;reopen.Enabled=false;
        try {
            if(step==0){
                before=VpnClients.ActiveTunnels();
                if(before.Length>0)throw new InvalidOperationException("Обнаружен активный туннель. Отключи VPN вручную перед обучением.");
                var sel=await Pick("Кнопка ПОДКЛЮЧЕНИЯ");connect=sel.Control;step=1;progressLabel.Text="ШАГ 2 ИЗ 3";
                instructions.Text="Кнопка подключения запомнена. Теперь подключи VPN вручную. Когда клиент подтвердит соединение, нажми «Запомнить отключение» и наведи курсор на кнопку отключения.";
                next.Text="Запомнить отключение";
            } else if(step==1) {
                var sel=await Pick("Кнопка ОТКЛЮЧЕНИЯ");disconnect=sel.Control;
                seen=VpnClients.ActiveTunnels().Except(before,StringComparer.OrdinalIgnoreCase).ToArray();
                var temp=new LearnedVpn(path,connect!,disconnect,seen);
                if(seen.Length>1)throw new InvalidOperationException("Одновременно появилось несколько туннелей. Обучение неоднозначно.");
                if(VpnLearning.State(sel.Root,temp,seen.Length==1)!=VpnState.On)
                    throw new InvalidOperationException("Не удалось подтвердить состояние подключения. Для этого клиента может потребоваться ручной режим.");
                step=2;progressLabel.Text="ШАГ 3 ИЗ 3";next.Text="Проверить и сохранить";
                instructions.Text="Кнопка отключения запомнена. Отключи VPN вручную. После отключения нажми «Проверить и сохранить» и снова наведи курсор на кнопку подключения.";
            } else {
                var sel=await Pick("Повторная проверка ПОДКЛЮЧЕНИЯ");
                var profile=new LearnedVpn(path,connect!,disconnect!,seen);
                if((sel.Control!=connect&&(string.IsNullOrWhiteSpace(connect!.Name)||sel.Control.Name!=connect.Name||sel.Control.Type!=connect.Type||sel.Control.Toggle!=connect.Toggle||VpnLearning.Find(sel.Root,connect).Length!=1))||VpnClients.ActiveTunnels().Length>0||VpnLearning.State(sel.Root,profile,false)!=VpnState.Off)
                    throw new InvalidOperationException("Отключение или кнопка подключения не подтверждены. Проверь клиент и повтори.");
                Result=profile;DialogResult=F.DialogResult.OK;Close();
            }
        } catch(OperationCanceledException){} catch(Exception e) {if(!IsDisposed)instructions.Text=e.Message+"\r\n\r\nПовтори текущий шаг или закрой мастер.";}
        finally{if(!IsDisposed){next.Enabled=true;reopen.Enabled=true;}}
    }
}

