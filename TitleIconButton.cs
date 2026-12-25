using F = System.Windows.Forms;
using D = System.Drawing;
using System.Drawing.Drawing2D;
namespace ViviConnect;
sealed class TitleIconButton:F.Button {
    readonly string kind;
    bool hover,pressed;
    public TitleIconButton(string kind,string accessible) {
        this.kind=kind;AccessibleName=accessible;AccessibleRole=F.AccessibleRole.PushButton;
        BackColor=D.Color.FromArgb(16,22,36);ForeColor=D.Color.FromArgb(238,243,255);
        FlatStyle=F.FlatStyle.Flat;FlatAppearance.BorderColor=D.Color.FromArgb(44,59,85);
        Cursor=F.Cursors.Hand;TabStop=true;Text="";
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=pressed=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(F.MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(F.MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaint(F.PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent?.BackColor??BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        using var shape=Surface.PathFor(new D.RectangleF(1,1,Width-3,Height-3),9);
        var fill=pressed?F.ControlPaint.Dark(BackColor,.12f):hover?F.ControlPaint.Light(BackColor,.16f):BackColor;
        using var brush=new D.SolidBrush(fill);g.FillPath(brush,shape);
        using var outline=new D.Pen(FlatAppearance.BorderColor,1);g.DrawPath(outline,shape);
        var cx=(Width-1)*.5f;var cy=(Height-1)*.5f;
        using var pen=new D.Pen(Enabled?ForeColor:D.Color.Gray,1.7f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        if(kind=="min")g.DrawLine(pen,cx-5.8f,cy,cx+5.8f,cy);
        else if(kind=="close"){g.DrawLine(pen,cx-4.9f,cy-4.9f,cx+4.9f,cy+4.9f);g.DrawLine(pen,cx+4.9f,cy-4.9f,cx-4.9f,cy+4.9f);}
        else {
            var points=new List<D.PointF>();
            // eight symmetric gear teeth; same optical center as other controls
            for(int i=0;i<32;i++){double a=i*Math.PI/16-Math.PI/2;float r=(i%4==0||i%4==3)?6.0f:7.7f;points.Add(new D.PointF(cx+(float)Math.Cos(a)*r,cy+(float)Math.Sin(a)*r));}
            g.DrawPolygon(pen,points.ToArray());g.DrawEllipse(pen,cx-2.7f,cy-2.7f,5.4f,5.4f);
        }
        if(Focused&&ShowFocusCues){using var focus=new D.Pen(D.Color.FromArgb(120,232,206)){DashStyle=DashStyle.Dot};g.DrawRectangle(focus,4,4,Width-9,Height-9);}
    }
}

