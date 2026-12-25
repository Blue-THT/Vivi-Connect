using F = System.Windows.Forms;
using D = System.Drawing;
namespace ViviConnect;

static class StrategyRanking {
    public static Score[] Order(IEnumerable<Score> scores)=>scores.OrderByDescending(s=>s.CriticalPassed).ThenByDescending(s=>s.AuxiliaryPassed).ThenBy(s=>s.Time).ThenBy(s=>s.File,StringComparer.OrdinalIgnoreCase).ToArray();
    public static string Part(Score s,int offset)=>(s.Checks.Skip(offset).Take(2).Count(c=>c.Success)+s.Checks.Skip(offset+4).Take(2).Count(c=>c.Success))+"/4";
    public static bool SelfTest(){
        var a=AdaptiveHistory.Fake("a",3,4,10);var b=AdaptiveHistory.Fake("b",4,1,80);var c=AdaptiveHistory.Fake("c",4,1,20);var d=AdaptiveHistory.Fake("d",4,3,200);
        return Order([a,b,c,d]).Select(s=>s.File).SequenceEqual(["d","c","b","a"])&&Part(d,0)=="4/4"&&Part(d,2)=="3/4";
    }
}
sealed class StrategyPicker:F.Form {
    static readonly D.Color Bg=D.Color.FromArgb(16,22,36), Card=D.Color.FromArgb(32,42,61), Ink=D.Color.FromArgb(238,243,255), Muted=D.Color.FromArgb(155,169,192), Accent=D.Color.FromArgb(120,232,206), Edge=D.Color.FromArgb(44,59,85), ButtonBg=D.Color.FromArgb(38,51,74), ActiveBg=D.Color.FromArgb(25,77,75);
    readonly F.DataGridView grid=new();
    readonly F.Button accept;
    public Score? Selected=>grid.SelectedRows.Count==1?grid.SelectedRows[0].Tag as Score:null;
    static void Place(F.Control parent,F.Control c,int x,int y,int w,int h){c.SetBounds(x,y,w,h);parent.Controls.Add(c);}
    static F.Label Label(string text,int size,D.Color col,bool bold=false)=>new(){Text=text,ForeColor=col,BackColor=Bg,Font=new("Segoe UI",size,bold?D.FontStyle.Bold:D.FontStyle.Regular),TextAlign=D.ContentAlignment.MiddleLeft,AutoEllipsis=true};
    public StrategyPicker(IEnumerable<Score> results,int failed,bool combined){
        var scores=StrategyRanking.Order(results);
        Text="Результаты подбора BAT";ClientSize=new D.Size(800,538);BackColor=Bg;ForeColor=Ink;FormBorderStyle=F.FormBorderStyle.None;StartPosition=F.FormStartPosition.CenterParent;AutoScaleMode=F.AutoScaleMode.Dpi;ShowInTaskbar=false;
        Place(this,Label("Результаты подбора BAT",22,Ink,true),24,14,666,46);
        Place(this,Label($"Проверено: {scores.Length}  ·  Критические 4/4: {scores.Count(x=>x.CriticalAll)}  ·  не запустились: {failed}",11,Muted),24,62,752,32);
        var close=new TitleIconButton("close","Закрыть"){DialogResult=F.DialogResult.Cancel};Place(this,close,738,20,38,34);CancelButton=close;
        grid.BackgroundColor=Card;grid.BorderStyle=F.BorderStyle.None;grid.ColumnHeadersBorderStyle=F.DataGridViewHeaderBorderStyle.None;grid.CellBorderStyle=F.DataGridViewCellBorderStyle.SingleHorizontal;grid.GridColor=Edge;grid.EnableHeadersVisualStyles=false;
        grid.ColumnHeadersDefaultCellStyle=new F.DataGridViewCellStyle{BackColor=ButtonBg,ForeColor=Muted,Font=new("Segoe UI",10,D.FontStyle.Bold),SelectionBackColor=ButtonBg,SelectionForeColor=Muted,Alignment=F.DataGridViewContentAlignment.MiddleCenter};
        grid.DefaultCellStyle=new F.DataGridViewCellStyle{BackColor=Card,ForeColor=Ink,Font=new("Segoe UI",10),SelectionBackColor=ActiveBg,SelectionForeColor=Accent,Alignment=F.DataGridViewContentAlignment.MiddleCenter};
        grid.AlternatingRowsDefaultCellStyle.BackColor=D.Color.FromArgb(27,37,54);grid.RowHeadersVisible=false;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;grid.AllowUserToResizeColumns=false;grid.ReadOnly=true;grid.MultiSelect=false;grid.SelectionMode=F.DataGridViewSelectionMode.FullRowSelect;grid.RowTemplate.Height=35;grid.ColumnHeadersHeight=37;grid.ColumnHeadersHeightSizeMode=F.DataGridViewColumnHeadersHeightSizeMode.DisableResizing;grid.AutoSizeColumnsMode=F.DataGridViewAutoSizeColumnsMode.Fill;
        string[] names=["BAT-файл","Discord","YouTube","Критич.","Доп.","мс"];float[] weights=[38,13,13,13,12,11];
        for(int i=0;i<names.Length;i++){var col=new F.DataGridViewTextBoxColumn{HeaderText=names[i],FillWeight=weights[i],SortMode=F.DataGridViewColumnSortMode.NotSortable};if(i==0){col.DefaultCellStyle.Alignment=F.DataGridViewContentAlignment.MiddleLeft;col.DefaultCellStyle.Padding=new F.Padding(7,0,0,0);}grid.Columns.Add(col);}
        foreach(var s in scores){int n=grid.Rows.Add(s.File,StrategyRanking.Part(s,0),StrategyRanking.Part(s,2),s.CriticalPassed+"/4",s.AuxiliaryPassed+"/4",s.CriticalPassed==0?"—":s.Time.ToString());var row=grid.Rows[n];row.Tag=s;row.Cells[3].Style.ForeColor=s.CriticalAll?Accent:s.CriticalPassed>0?D.Color.FromArgb(245,200,119):Muted;row.Cells[0].ToolTipText=s.File;row.Cells[5].ToolTipText="Сумма задержек успешных критических проверок, мс";}
        Place(this,grid,24,104,752,324);
        string info=combined?"Выбранный BAT будет запущен. VPN останется в текущем состоянии.":"Выбранный BAT будет запущен. В режиме переключения VPN будет отключён.";
        Place(this,Label(scores.Length==0?"Нет проверенных BAT. Подробности в журнале.":scores.Any(s=>s.CriticalAll)?"Рейтинг: критические проверки → дополнительные → задержка.":"Нет 4/4 критических проверок; можно выбрать частичный результат.",10,Muted),24,434,752,28);
        Place(this,Label(info,10,Muted),24,462,752,24);
        var cancel=new SoftButton{Text="Отмена",BackColor=ButtonBg,ForeColor=Ink,Font=new("Segoe UI",11,D.FontStyle.Bold),DialogResult=F.DialogResult.Cancel};
        accept=new SoftButton{Text="Выбрать и запустить",BackColor=ActiveBg,ForeColor=Accent,Font=new("Segoe UI",11,D.FontStyle.Bold),DialogResult=F.DialogResult.OK,Enabled=scores.Length>0};accept.FlatAppearance.BorderColor=Accent;
        Place(this,cancel,24,490,244,36);Place(this,accept,280,490,496,36);AcceptButton=accept;
        grid.SelectionChanged+=(_,_)=>accept.Enabled=Selected!=null;
        if(grid.Rows.Count>0){grid.ClearSelection();grid.Rows[0].Selected=true;grid.CurrentCell=grid.Rows[0].Cells[0];}
    }
}
