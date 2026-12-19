using System.Drawing.Drawing2D;
using Edge = PointStudio.MeshTools.Edge;

namespace PointStudio;

internal sealed class MeshEditor:Form
{
    private readonly Func<MeshData,Task<string?>> validate;
    private readonly MeshSurface surface;
    private readonly Panel tools=new(){BackColor=Ui.Header};
    private readonly Panel footer=new(){BackColor=Ui.Panel};
    private readonly Label stats=Caption(9f,true), zoom=Caption(), hint=Caption(), status=Caption();
    private readonly RadioButton[] modes;
    private readonly ToolTip tips=new(){AutoPopDelay=14000};
    private readonly ActionButton undo=new("撤销"), redo=new("重做"), minus=new("−"), plus=new("+"), fit=new("适配");
    private readonly ActionButton cancel=new("取消"), apply=new("应用到本层",Tone.Primary);
    private static readonly string[] Hints=[
        "拖动顶点调整位置，翻面或交叉会自动还原。选中顶点后可用删除快捷键。",
        "单击三角面加点。靠近连线时，橙色圆点会吸附在线上，并同时拆分相邻面。",
        "单击顶点删除并重新连面。请保留轮廓和尖角需要的支撑点。",
        "单击相邻三角形的共用边，切换为另一条对角线。仅限凸四边形。"];
    private bool busy;
    public MeshData Result {get;private set;}
    private static Label Caption(float size=9f,bool bold=false)=>new(){
        AutoSize=false,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,
        Font=Ui.Font(size,bold),ForeColor=Ui.Ink,UseMnemonic=false};
    public MeshEditor(Layer layer,MeshData mesh,Func<MeshData,Task<string?>> validate)
    {
        this.validate=validate;
        Result=mesh.Clone();
        AutoScaleMode=AutoScaleMode.None;
        Text="手动编辑网格   ·   "+layer.Display+"   /   "+layer.Id;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;KeyPreview=true;
        Font=Ui.Font();ForeColor=Ui.Ink;BackColor=Ui.Line;DoubleBuffered=true;
        surface=new MeshSurface(mesh.Clone(),layer.Original);
        modes=new[]{"移点","加点","删点","换边"}.Select((title,i)=>
        {
            var key=Hotkeys.EditorLabel(i);
            var button=new RadioButton {Text=key.Length<=2?title+"  "+key:title,Appearance=Appearance.Button,FlatStyle=FlatStyle.Flat,
                BackColor=Ui.Header,ForeColor=Ui.Ink,Cursor=Cursors.Hand,TextAlign=ContentAlignment.MiddleCenter};
            button.FlatAppearance.BorderColor=Ui.Line;
            button.FlatAppearance.CheckedBackColor=Ui.Accent;
            button.FlatAppearance.MouseOverBackColor=Ui.Highlight;
            button.CheckedChanged+=(_,_)=>{
                button.ForeColor=button.Checked?Color.White:Ui.Ink;
                button.FlatAppearance.MouseOverBackColor=button.Checked?Ui.Accent:Ui.Highlight;
                if(!button.Checked)return;
                surface.SetMode(i);
                hint.Text=Hints[i];
                tips.SetToolTip(hint,hint.Text);
                UpdateView();
            };
            tips.SetToolTip(button,key+"    "+Hints[i]);
            return button;
        }).ToArray();
        tools.Controls.AddRange(modes);
        tools.Controls.AddRange([undo,redo,minus,plus,zoom,fit,stats]);
        footer.Controls.AddRange([status,cancel,apply]);
        Controls.AddRange([tools,hint,surface,footer]);
        hint.BackColor=Ui.Panel;hint.Padding=new Padding(this.D(12),0,0,0);
        zoom.TextAlign=ContentAlignment.MiddleCenter;stats.TextAlign=ContentAlignment.MiddleRight;
        tips.SetToolTip(undo,"撤销上次操作    "+Hotkeys.EditorLabel(5));tips.SetToolTip(redo,"重做    "+Hotkeys.EditorLabel(6));
        tips.SetToolTip(fit,"适配画布    "+Hotkeys.EditorLabel(8));tips.SetToolTip(plus,"放大");tips.SetToolTip(minus,"缩小");
        tips.SetToolTip(apply,"检查翻面、空面及原图覆盖，校验通过后应用。另存工程时写入网格。");
        undo.Click+=(_,_)=>surface.History(-1);redo.Click+=(_,_)=>surface.History(1);
        minus.Click+=(_,_)=>surface.Zoom(1/1.25f);plus.Click+=(_,_)=>surface.Zoom(1.25f);
        fit.Click+=(_,_)=>surface.Fit();
        apply.Click+=async(_,_)=>await ApplyChanges();
        cancel.Click+=(_,_)=>DialogResult=DialogResult.Cancel;
        surface.Changed+=UpdateView;
        surface.Feedback+=Notify;
        modes[0].Checked=true;
        var work=Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize=new Size(Math.Min(work.Width,this.D(740)),Math.Min(work.Height,this.D(435)));
        ClientSize=new Size(Math.Min(work.Width-this.D(45),this.D(1020)),Math.Min(work.Height-this.D(80),this.D(740)));
        Resize+=(_,_)=>Arrange();
        DpiChanged+=(_,_)=>BeginInvoke(Arrange);
        KeyDown+=OnShortcut;
        KeyUp+=(_,e)=>{if(e.KeyCode==Keys.Space){surface.ShowOriginal(false);e.SuppressKeyPress=true;}};
        Deactivate+=(_,_)=>surface.ShowOriginal(false);
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;};
        Shown+=(_,_)=>{surface.Focus();surface.Fit();};
        Arrange();
        UpdateView();
        Notify(surface.HasPicture?"滚轮缩放    右键或中键平移    按住空格查看原画":"未找到图层原画，当前仅显示网格。",!surface.HasPicture);
    }
    private void Arrange()
    {
        if(WindowState==FormWindowState.Minimized)return;
        int D(int n)=>this.D(n);
        int w=ClientSize.Width,h=ClientSize.Height;
        bool compact=w<D(890);
        int step=D(compact?68:78), x=D(10);
        tools.SetBounds(0,0,w,D(46));
        foreach(var button in modes){button.SetBounds(x,D(8),step-D(3),D(30));x+=step;}
        x+=D(8);
        undo.SetBounds(x,D(7),D(52),D(32));
        redo.SetBounds(x+D(54),D(7),D(52),D(32));
        int z=w-D(194);
        stats.SetBounds(x+D(110),0,Math.Max(1,z-x-D(120)),D(46));
        minus.SetBounds(z,D(7),D(30),D(32));zoom.SetBounds(z+D(30),0,D(62),D(46));
        plus.SetBounds(z+D(92),D(7),D(30),D(32));fit.SetBounds(z+D(124),D(7),D(60),D(32));
        hint.SetBounds(0,D(46)+1,w,D(32));
        surface.SetBounds(0,D(78)+2,w,Math.Max(1,h-D(135)-3));
        footer.SetBounds(0,h-D(57),w,D(57));
        status.SetBounds(D(12),D(2),Math.Max(1,w-D(262)),D(53));
        cancel.SetBounds(w-D(238),D(10),D(90),D(37));
        apply.SetBounds(w-D(140),D(10),D(128),D(37));
        UpdateView();
    }
    private void UpdateView()
    {
        var m=surface.Mesh;
        undo.Enabled=surface.CanUndo;redo.Enabled=surface.CanRedo;
        stats.Text=stats.Width<this.D(154)?$"{m.Points.Length:N0} 点":$"{m.Points.Length:N0} 点    {m.Triangles.Length:N0} 面";
        zoom.Text=$"{surface.Percent}%";
    }
    private void Notify(string message,bool error)
    {
        status.Text=message;status.ForeColor=error?Ui.Hex("AC3325"):Ui.Dim;
        tips.SetToolTip(status,message);
    }
    private async Task ApplyChanges()
    {
        if(busy||surface.Dragging)return;
        surface.ShowOriginal(false);
        busy=true;
        tools.Enabled=surface.Enabled=apply.Enabled=cancel.Enabled=false;
        Notify("正在检查三角面、连线和原图覆盖…",false);
        var edit=surface.Mesh.Clone();
        string? problem;
        try{problem=await validate(edit);}
        catch(Exception e){problem=e.Message;}
        finally{busy=false;tools.Enabled=surface.Enabled=apply.Enabled=cancel.Enabled=true;}
        if(problem!=null)
        {
            Notify(problem+"  可撤销上次操作后重试。",true);
            surface.Focus();
            return;
        }
        Result=edit;DialogResult=DialogResult.OK;
    }
    private void OnShortcut(object? sender,KeyEventArgs e)
    {
        if(busy)return;
        if(e.KeyCode==Keys.Escape)
        {
            if(surface.Dragging)surface.StopDrag();
            else DialogResult=DialogResult.Cancel;
        }
        else if(e.KeyCode==Keys.Space)surface.ShowOriginal(true);
        else if(surface.Dragging)return;
        else switch(Hotkeys.EditorAction(e.KeyData))
        {
            case 0:modes[0].Checked=true;break;
            case 1:modes[1].Checked=true;break;
            case 2:modes[2].Checked=true;break;
            case 3:modes[3].Checked=true;break;
            case 4:surface.DeleteSelected();break;
            case 5:surface.History(-1);break;
            case 7:
            case 6:surface.History(1);break;
            case 8:case 9:surface.Fit();break;
            default:return;
        }
        e.Handled=true;e.SuppressKeyPress=e.KeyCode!=Keys.Space;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)tips.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class MeshSurface:Control
{
    private readonly Bitmap? image;
    private readonly List<MeshData> versions=[];
    private readonly int capacity;
    private int version,mode;
    private int dragging=-1,hover=-1,selected=-1;
    private Edge? nearby;
    private double[]? ghost;
    private bool valid=true,pan,raw;
    private Point pressed,at;
    private float scale=1,baseScale=1,x,y,cx,cy;
    private float minX,minY,maxX,maxY;
    private bool fitted=true;
    private Dictionary<Edge,int> edges;
    public MeshData Mesh=>versions[version];
    public bool Dragging=>dragging>=0||pan;
    public bool HasPicture=>image!=null;
    public bool CanUndo=>version>0;
    public bool CanRedo=>version+1<versions.Count;
    public int Percent=>(int)Math.Round(scale*100);
    public event Action? Changed;
    public event Action<string,bool>? Feedback;
    public MeshSurface(MeshData mesh,string? file)
    {
        PointerWheel.ZoomAtCursor(this,Zoom);
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|
            ControlStyles.AllPaintingInWmPaint|ControlStyles.Selectable,true);
        AccessibleName="编辑图层网格";BackColor=Ui.Stage;TabStop=true;
        versions.Add(mesh);edges=MeshTools.Edges(mesh);
        capacity=Math.Clamp(330000/Math.Max(1,mesh.Points.Length+mesh.Triangles.Length),6,70);
        if(File.Exists(file))
        {
            try{using var input=new Bitmap(file);image=new Bitmap(input);}
            catch(Exception e) when(e is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException){}
        }
    }
    public void ShowOriginal(bool on){raw=on&&HasPicture;Invalidate();}
    public void SetMode(int next)
    {
        mode=next;StopDrag();selected=-1;
        Cursor=next==0?Cursors.Default:Cursors.Cross;
    }
    private void ClearHover()
    {
        hover=-1;nearby=null;ghost=null;valid=true;
    }
    public void StopDrag()
    {
        pan=false;dragging=-1;
        ClearHover();
        Capture=false;
        Cursor=mode==0?Cursors.Default:Cursors.Cross;
        Invalidate();
    }
    private void Rested()
    {
        StopDrag();selected=-1;
        edges=MeshTools.Edges(Mesh);
        Changed?.Invoke();
    }
    public void History(int direction)
    {
        if(Dragging||direction<0&&!CanUndo||direction>0&&!CanRedo)return;
        version+=direction;
        Rested();
        Feedback?.Invoke(direction<0?"已撤销上一步。":"已重做。",false);
    }
    private void Edit(Action<MeshData> change,string note,int select=-1)
    {
        var candidate=Mesh.Clone();
        try{change(candidate);}
        catch(InvalidOperationException e){Feedback?.Invoke(e.Message,true);StopDrag();return;}
        if(CanRedo)versions.RemoveRange(version+1,versions.Count-1-version);
        versions.Add(candidate);
        if(versions.Count>capacity)versions.RemoveAt(0);
        version=versions.Count-1;
        Rested();selected=select;
        Feedback?.Invoke(note,false);
    }
    public void DeleteSelected()
    {
        if(!Dragging&&selected>=0)Edit(m=>MeshTools.Delete(m,selected),"已删除顶点，邻近三角面已重连。");
    }
    public void Fit()
    {
        if(versions.Count==0||Width<1||Height<1)return;
        var p=Mesh.Points;
        minX=(float)Math.Min(0,p.Min(v=>v[0]));maxX=(float)Math.Max(Mesh.Width,p.Max(v=>v[0]));
        minY=(float)Math.Min(0,p.Min(v=>v[1]));maxY=(float)Math.Max(Mesh.Height,p.Max(v=>v[1]));
        float gap=this.D(40);
        scale=baseScale=Math.Max(.001f,Math.Min((Width-gap)/(maxX-minX),(Height-gap)/(maxY-minY)));
        x=(Width-(minX+maxX)*scale)/2;y=(Height-(minY+maxY)*scale)/2;
        fitted=true;ClearHover();Changed?.Invoke();Invalidate();
    }
    private void LimitPan()
    {
        float mx=Math.Min(Width/2f,this.D(45)),my=Math.Min(Height/2f,this.D(45));
        x=Math.Clamp(x,mx-maxX*scale,Width-mx-minX*scale);
        y=Math.Clamp(y,my-maxY*scale,Height-my-minY*scale);
    }
    public void Zoom(float multiplier,Point? anchor=null)
    {
        if(Dragging)return;
        var p=anchor??new Point(Width/2,Height/2);
        var old=scale;
        scale=Math.Clamp(old*multiplier,.45f*baseScale,Math.Max(24*baseScale,48));
        x=p.X+(x-p.X)*scale/old;y=p.Y+(y-p.Y)*scale/old;
        fitted=false;ClearHover();LimitPan();Changed?.Invoke();Invalidate();
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if(fitted)Fit();else LimitPan();
    }
    private PointF ScreenPoint(double[] p)=>new(x+(float)p[0]*scale,y+(float)p[1]*scale);
    private double[] Source(Point p)=>[(p.X-x)/(double)scale,(p.Y-y)/(double)scale];
    private void PointAt(Point location)
    {
        ClearHover();
        var p=Mesh.Points;
        var cursor=Source(location);
        if(mode==0||mode==2)
        {
            double radius=Math.Pow(this.D(9)/scale,2);
            for(int i=0;i<p.Length;i++)
            {
                double dist=MeshTools.Dist2(cursor,p[i]);
                if(dist<radius){radius=dist;hover=i;}
            }
            Cursor=hover>=0?Cursors.Hand:mode==0?Cursors.Default:Cursors.Cross;
        }
        else
        {
            double radius=Math.Pow(this.D(mode==1?4:8)/scale,2);
            foreach(var edge in edges.Keys)
            {
                var a=p[edge.A];var b=p[edge.B];
                double dx=b[0]-a[0],dy=b[1]-a[1],ux=cursor[0]-a[0],uy=cursor[1]-a[1];
                double t=Math.Clamp((ux*dx+uy*dy)/Math.Max(1e-16,dx*dx+dy*dy),0,1);
                double d=(ux-t*dx)*(ux-t*dx)+(uy-t*dy)*(uy-t*dy);
                if(d<radius){radius=d;nearby=edge;}
            }
            if(mode==1)ghost=nearby is Edge side ? MeshTools.Project(cursor,p[side.A],p[side.B]):cursor;
        }
        Invalidate();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);Focus();
        if(Dragging)return;
        at=pressed=e.Location;
        if(e.Button is MouseButtons.Right or MouseButtons.Middle)
        {
            ClearHover();pan=true;Capture=true;Cursor=Cursors.SizeAll;return;
        }
        if(e.Button!=MouseButtons.Left||raw)return;
        PointAt(e.Location);
        if(mode==0)
        {
            selected=dragging=hover;
            if(dragging>=0)
            {
                var target=ScreenPoint(Mesh.Points[dragging]);
                cx=target.X-e.X;cy=target.Y-e.Y;
                Capture=true;Cursor=Cursors.SizeAll;
            }
            else if(e.Clicks>1)Fit();
        }
        else if(mode==1)
        {
            var point=Source(e.Location);
            Edit(m=>MeshTools.Insert(m,point,nearby),"已添加顶点。",Mesh.Points.Length);
        }
        else if(mode==2)
        {
            if(hover<0)Feedback?.Invoke("请单击要删除的顶点。",false);
            else Edit(m=>MeshTools.Delete(m,hover),"已删除顶点，邻近三角面已重连。");
        }
        else if(nearby is Edge edge)
            Edit(m=>MeshTools.Flip(m,edge),"已切换两个三角形之间的对角线。");
        else Feedback?.Invoke("请单击两个三角形之间的连线。",false);
    }
    private double[] DragTo(Point location)=>[(location.X+cx-x)/(double)scale,(location.Y+cy-y)/(double)scale];
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(pan)
        {
            x+=e.X-at.X;y+=e.Y-at.Y;at=e.Location;LimitPan();
            fitted=false;Invalidate();
        }
        else if(dragging>=0)
        {
            ghost=DragTo(e.Location);
            valid=MeshTools.MoveAllowed(Mesh,dragging,ghost);Invalidate();
        }
        else if(!raw)PointAt(e.Location);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(pan&&e.Button is MouseButtons.Middle or MouseButtons.Right)StopDrag();
        if(dragging>=0&&e.Button==MouseButtons.Left)
        {
            int moving=dragging;
            if(e.Location==pressed)StopDrag();
            else
            {
                var next=DragTo(e.Location);
                Edit(m=>MeshTools.Move(m,moving,next),"已移动顶点。",moving);
            }
        }
        base.OnMouseUp(e);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        if(!Dragging){ClearHover();Invalidate();}
        base.OnMouseLeave(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if(!Capture&&Dragging)StopDrag();
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Zoom((float)Math.Pow(1.18,e.Delta/120f),e.Location);
        base.OnMouseWheel(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Ui.Stage);
        var rect=new RectangleF(x,y,Mesh.Width*scale,Mesh.Height*scale);
        if(image!=null)
        {
            int tile=this.D(11);
            using var patch=new Bitmap(2*tile,2*tile);
            using(var pixels=Graphics.FromImage(patch))
            using(var brush=new SolidBrush(Ui.CheckerDark))
            {
                pixels.Clear(Ui.CheckerLight);pixels.FillRectangle(brush,0,0,tile,tile);pixels.FillRectangle(brush,tile,tile,tile,tile);
            }
            using var paper=new TextureBrush(patch);
            g.FillRectangle(paper,rect);
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(image,rect);
            if(raw)return;
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var pts=Array.ConvertAll(Mesh.Points,ScreenPoint);
        if(dragging>=0&&ghost!=null)pts[dragging]=ScreenPoint(ghost);
        using var normal=new Pen(Color.FromArgb(165,25,25,25),Math.Max(1,this.D(.85f)));
        using var outer=new Pen(Color.FromArgb(216,24,24,24),this.D(1.2f));
        using var focus=new Pen(valid?Ui.Orange:Ui.Hex("E31515"),this.D(2));
        using var rim=new Pen(Ui.Ink,Math.Max(1,this.D(.9f)));
        using var hot=new SolidBrush(focus.Color);
        foreach(var (edge,degree) in edges)
        {
            var pen=edge.Has(dragging)||edge==nearby?focus:degree==1?outer:normal;
            g.DrawLine(pen,pts[edge.A],pts[edge.B]);
        }
        int size=this.D(2.35f);
        void Dot(PointF p,bool active)
        {
            float r=active?this.D(4):size;
            if(p.X< -r||p.Y< -r||p.X>Width+r||p.Y>Height+r)return;
            var dot=new RectangleF(p.X-r,p.Y-r,2*r,2*r);
            g.FillEllipse(active?hot:Brushes.White,dot);g.DrawEllipse(rim,dot);
        }
        for(int k=0;k<pts.Length;k++)Dot(pts[k],k==selected||k==hover);
        if(mode==1&&ghost!=null)Dot(ScreenPoint(ghost),true);
    }
    protected override void Dispose(bool disposing){if(disposing)image?.Dispose();base.Dispose(disposing);}
}
