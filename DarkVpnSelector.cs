using System.Drawing.Drawing2D;
using D = System.Drawing;
using F = System.Windows.Forms;
namespace ViviConnect;

sealed class DarkVpnSelector : F.Control {
    static readonly D.Color Fill=D.Color.FromArgb(38,51,74),Edge=D.Color.FromArgb(53,70,97),Ink=D.Color.FromArgb(238,243,255),Muted=D.Color.FromArgb(155,169,192),Accent=D.Color.FromArgb(120,232,206);
    public List<object> Items {get;}=[]; [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Placeholder {get;set;}="Выбрать VPN-клиент";
    int selected=-1;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int SelectedIndex {
        get=>selected>=0&&selected<Items.Count?selected:-1;
        set {
            if(value< -1||value>=Items.Count)throw new ArgumentOutOfRangeException(nameof(value));
            bool changed=selected!=value;selected=value;
            Text=SelectedItem?.ToString()??Placeholder;
            Invalidate();
            if(changed)SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
        }
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public object? SelectedItem {get=>SelectedIndex<0?null:Items[SelectedIndex]; set=>SelectedIndex=value==null?-1:Items.IndexOf(value);}
    public event EventHandler? SelectedIndexChanged;
    bool hover;
    F.ContextMenuStrip? dropdown;
    public DarkVpnSelector(){
        Font=new D.Font("Segoe UI",10,D.FontStyle.Bold);
        ForeColor=Ink;BackColor=Fill;AccessibleRole=F.AccessibleRole.ComboBox;
        AccessibleName="Выбрать VPN-клиент";TabStop=true;Cursor=F.Cursors.Hand;
        SetStyle(F.ControlStyles.UserPaint|F.ControlStyles.OptimizedDoubleBuffer|F.ControlStyles.AllPaintingInWmPaint|F.ControlStyles.ResizeRedraw|F.ControlStyles.Selectable,true);
    }
    protected override void OnPaintBackground(F.PaintEventArgs e)=>e.Graphics.Clear(Parent?.BackColor??Fill);
    protected override void OnPaint(F.PaintEventArgs e){
        base.OnPaint(e);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        if(Width<6||Height<6)return;
        using var shape=Surface.PathFor(new D.RectangleF(1,1,Width-3,Height-3),9);
        using var bg=new D.SolidBrush(Enabled?(hover||Focused?D.Color.FromArgb(47,64,90):BackColor):D.Color.FromArgb(36,43,59));
        using var border=new D.Pen(Focused?Accent:Edge,1);
        e.Graphics.FillPath(bg,shape);e.Graphics.DrawPath(border,shape);
        D.Color foreground=Enabled?Ink:Muted;
        F.TextRenderer.DrawText(e.Graphics,SelectedItem?.ToString()??Placeholder,Font,new D.Rectangle(13,0,Math.Max(1,Width-45),Height),foreground,F.TextFormatFlags.Left|F.TextFormatFlags.VerticalCenter|F.TextFormatFlags.EndEllipsis|F.TextFormatFlags.NoPadding);
        using var arrow=new D.Pen(foreground,1.8f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        float x=Width-19,y=Height/2f;e.Graphics.DrawLines(arrow,[new D.PointF(x-4,y-2),new D.PointF(x,y+2),new D.PointF(x+4,y-2)]);
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
    protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
    protected override void OnEnabledChanged(EventArgs e){Invalidate();base.OnEnabledChanged(e);}
    protected override void OnMouseClick(F.MouseEventArgs e){base.OnMouseClick(e);if(Enabled&&e.Button==F.MouseButtons.Left){Focus();OpenMenu();}}
    protected override bool IsInputKey(F.Keys keyData)=>((keyData&F.Keys.KeyCode) is F.Keys.Enter or F.Keys.Up or F.Keys.Down or F.Keys.Space)||base.IsInputKey(keyData);
    protected override void OnKeyDown(F.KeyEventArgs e){
        if(!Enabled){base.OnKeyDown(e);return;}
        if(e.KeyCode is F.Keys.Enter or F.Keys.Space || (e.Alt&&e.KeyCode==F.Keys.Down)){OpenMenu();e.Handled=true;e.SuppressKeyPress=true;}
        else if(e.KeyCode is F.Keys.Up or F.Keys.Down){if(Items.Count>0)SelectedIndex=Math.Clamp(SelectedIndex+(e.KeyCode==F.Keys.Up?-1:1),0,Items.Count-1);e.Handled=true;e.SuppressKeyPress=true;}
        else base.OnKeyDown(e);
    }
    internal F.ContextMenuStrip MakeMenu(){
        var menu=new F.ContextMenuStrip{BackColor=D.Color.FromArgb(28,38,56),ForeColor=Ink,Font=Font,ShowImageMargin=false,ShowCheckMargin=false,Renderer=new F.ToolStripProfessionalRenderer(new DarkMenuColors()),Padding=new F.Padding(4),MinimumSize=new D.Size(Width,0)};
        if(Items.Count==0){menu.Items.Add(new F.ToolStripMenuItem("Нет доступных вариантов"){Enabled=false});return menu;}
        for(int i=0;i<Items.Count;i++){
            int index=i;
            var item=new F.ToolStripMenuItem((i==SelectedIndex?"✓  ":"    ")+(Items[i]?.ToString()??"")){ForeColor=i==SelectedIndex?Accent:Ink,AutoSize=false,Size=new D.Size(Math.Max(180,Width-10),34),Padding=new F.Padding(8,0,6,0)};
            item.ToolTipText=Items[i] is VpnProfile profile?profile.Path:Items[i]?.ToString()??"";
            item.Click+=(_,_)=>SelectedIndex=index;menu.Items.Add(item);
        }
        return menu;
    }
    void OpenMenu(){
        if(dropdown?.Visible==true)return;
        dropdown?.Dispose();dropdown=MakeMenu();dropdown.Show(this,new D.Point(0,Height+3));
    }
    protected override void Dispose(bool disposing){if(disposing)dropdown?.Dispose();base.Dispose(disposing);}
    sealed class DarkMenuColors:F.ProfessionalColorTable {
        D.Color bg=D.Color.FromArgb(28,38,56),border=D.Color.FromArgb(53,70,97),selected=D.Color.FromArgb(44,61,84);
        public override D.Color ToolStripDropDownBackground=>bg;
        public override D.Color MenuBorder=>border;
        public override D.Color MenuItemBorder=>border;
        public override D.Color MenuItemSelected=>selected;
        public override D.Color MenuItemSelectedGradientBegin=>selected;
        public override D.Color MenuItemSelectedGradientEnd=>selected;
        public override D.Color MenuItemPressedGradientBegin=>selected;
        public override D.Color MenuItemPressedGradientMiddle=>selected;
        public override D.Color MenuItemPressedGradientEnd=>selected;
        public override D.Color ImageMarginGradientBegin=>bg;
        public override D.Color ImageMarginGradientMiddle=>bg;
        public override D.Color ImageMarginGradientEnd=>bg;
        public override D.Color SeparatorDark=>border;
        public override D.Color SeparatorLight=>bg;
    }
}
