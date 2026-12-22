using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Edge=PointStudio.MeshTools.Edge;

namespace PointStudio;

internal readonly record struct PreviewView(float Factor,float X,float Y);
internal sealed record PreviewSnapshot(string Settings,MeshData? Input,Reply Reply);

// The source mesh, filtered artwork and annotations all use the original
// texture coordinates. No pixels or display options enter the editable DTO.
internal sealed partial class MeshView
{
    private sealed class Overlay
    {
        public readonly MeshData Data;
        public readonly (Edge Edge,int Role)[] Edges;
        public readonly List<int[]> Thin=[];
        public readonly PointF[] Projected;
        public readonly int[] Roles;
        public readonly bool RimIsAxis;
        public Overlay(MeshData mesh,Reply? preview)
        {
            Data=mesh;
            Projected=new PointF[mesh.Points.Length];
            var labels=new Dictionary<Edge,int>();
            RimIsAxis=preview?.RimIsAxis==true;
            if(preview?.EdgeRoles is {} roles)
                foreach(var (name,group) in roles)
                {
                    int role=name switch{"outer"=>1,"rim"=>2,"axis" or "inner"=>3,"guide"=>4,_=>0};
                    if(role==0)continue;
                    foreach(var pair in group)labels[new(pair[0],pair[1])]=role;
                }
            Edges=MeshTools.Edges(mesh).Select(e=>(e,labels.GetValueOrDefault(e))).ToArray();
            Roles=Edges.Select(e=>e.Role).Where(role=>role!=0).Distinct().Order().ToArray();
            foreach(var face in mesh.Triangles)
                if(MeshTools.ThinFace(mesh.Points,face))Thin.Add(face);
        }
    }
    private Overlay? before,after;
    private Bitmap? filtered,scaledArt;
    private RectangleF scaledBounds;
    private void ClearScaledArt()
    {
        scaledArt?.Dispose();scaledArt=null;
    }
    private Layer? layer;
    private RectangleF frame;
    private bool peek;
    public MeshData? ResultMesh=>after?.Data;
    public bool ShowPoints=true,ShowLines=true,ShowThin;
    public int LineColor,ArtOpacity=100,MeshOpacity=85;
    public Color CustomColor=Ui.Hex("3071B4");
    public float LineWidth=1,PointRadius=2.5f;
    public bool ResultOnly {get;private set;}
    private int Columns=>ResultOnly?1:3;
    private int ResultLeft=>(Columns-1)*PaneWidth;
    private int PaneWidth=>Math.Max(1,Width/Columns);
    private int CaptionHeight=>this.D(25);
    private bool StackLegend=>Width<this.D(760)&&after?.Roles.Length>0;
    private int StatHeight=>this.D(StackLegend?46:25);
    private int PaneHeight=>Math.Max(1,Height-CaptionHeight-StatHeight);
    private float PreviewFit=>Math.Max(.0001f,Math.Min(Math.Max(1,PaneWidth-this.D(32))/frame.Width,
                                                      Math.Max(1,PaneHeight-this.D(32))/frame.Height));
    private int ImageWidth=>layer?.Width>0?layer.Width:before?.Data.Width??after?.Data.Width??picture?.Width??1;
    private int ImageHeight=>layer?.Height>0?layer.Height:before?.Data.Height??after?.Data.Height??picture?.Height??1;

    private PreviewView View=>new(factor,ox/Math.Max(1,frame.Width*FitScale*factor),oy/Math.Max(1,frame.Height*FitScale*factor));
    private void Restore(PreviewView view)
    {
        factor=view.Factor;
        ox=view.X*frame.Width*FitScale*factor;
        oy=view.Y*frame.Height*FitScale*factor;
        Clamp();ZoomChanged?.Invoke();Invalidate();
    }
    private void FrameMeshes()
    {
        float x0=0,y0=0,x1=ImageWidth,y1=ImageHeight;
        void Include(Overlay? overlay)
        {
            if(overlay==null)return;
            foreach(var p in overlay.Data.Points)
            {
                x0=Math.Min(x0,(float)p[0]);y0=Math.Min(y0,(float)p[1]);
                x1=Math.Max(x1,(float)p[0]);y1=Math.Max(y1,(float)p[1]);
            }
        }
        Include(before);Include(after);
        frame=RectangleF.FromLTRB(x0,y0,x1,y1);
    }
    private PreviewView? SavedView=>ResultOnly?layer?.LastResultView:layer?.LastView;
    private void RememberView()
    {
        if(layer==null||!HasImage)return;
        if(ResultOnly)layer.LastResultView=View;
        else layer.LastView=View;
    }
    public void ToggleResultOnly()
    {
        RememberView();
        var previous=View;
        ResultOnly=!ResultOnly;
        ClearScaledArt();
        // Start around the same subject, then remember each layout independently.
        Restore(SavedView??previous);
    }
    public void LoadLayer(Layer? next,Bitmap? art,Bitmap? mask)
    {
        RememberView();
        layer=next;
        ClearScaledArt();
        picture?.Dispose();picture=art;
        filtered?.Dispose();filtered=mask;
        before=next?.SourceMesh is MeshData source?new Overlay(source,null):null;
        var cached=next?.LastPreview?.Reply;
        after=cached?.Mesh is MeshData mesh?new Overlay(mesh,cached):null;
        var view=SavedView??new PreviewView(1,0,0);
        peek=false;
        FrameMeshes();
        Cursor=HasImage||OpenHint?Cursors.Hand:Cursors.Default;
        Restore(view);
    }
    public void LoadResult(Reply reply,Bitmap? art,Bitmap? mask,bool keepMask)
    {
        var view=View;
        var oldFrame=frame;
        int oldHeight=PaneHeight;
        if(art!=null){ClearScaledArt();picture?.Dispose();picture=art;}
        if(!keepMask){filtered?.Dispose();filtered=mask;}
        after=new Overlay(reply.Mesh!,reply);
        FrameMeshes();
        Cursor=Cursors.Hand;
        if(art==null&&frame==oldFrame&&PaneHeight==oldHeight)
        {
            // Neither the view transform nor either reference pane changed.
            // The statistics and the colour legend can still span the width.
            int top=CaptionHeight+PaneHeight;
            Invalidate(new Rectangle(ResultLeft,0,Math.Max(0,Width-ResultLeft),top));
            Invalidate(new Rectangle(0,top,Width,StatHeight));
        }
        else Restore(view);
    }
    public void ActualSize()
    {
        if(!HasImage)return;
        Zoom(1/(FitScale*factor));
    }

    private Point PreviewOffset(Point p)
    {
        int pane=Math.Clamp(p.X/PaneWidth,0,Columns-1);
        return new Point(p.X-pane*PaneWidth-PaneWidth/2,p.Y-CaptionHeight-PaneHeight/2);
    }

    public void Peek(bool enabled)
    {
        if(enabled==peek||Locator)return;
        peek=enabled;Invalidate();
    }
    protected override void OnLostFocus(EventArgs e){Peek(false);base.OnLostFocus(e);}
    protected override bool IsInputKey(Keys keyData)=>!Locator&&keyData is (Keys.Space or Keys.Up or Keys.Down)||base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.KeyData==Keys.Space&&!Locator){Peek(true);e.Handled=true;}
        base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if(e.KeyCode==Keys.Space)Peek(false);
        base.OnKeyUp(e);
    }

    private static readonly Color[] RoleColors=[Ui.Hex("475964"),Ui.Hex("126597"),Ui.Hex("D77D22"),Ui.Hex("007E6D"),Ui.Hex("B93265")];
    private static readonly Color[] SolidLines=[Ui.Ink,Ui.Ink,Color.White,Ui.Hex("00B8C4"),Ui.Hex("FF612A")];
    private Color MeshColor(int role)=>LineColor switch{0=>RoleColors[role],5=>CustomColor,_=>SolidLines[LineColor]};
    private void DrawOverlay(Graphics g,Overlay overlay,PointF origin,float scale,Rectangle clip)
    {
        int alpha=MeshOpacity*255/100;
        if(alpha==0||!ShowPoints&&!ShowLines&&!ShowThin)return;
        var pts=overlay.Projected;
        for(int i=0;i<pts.Length;i++)
        {
            var p=overlay.Data.Points[i];
            pts[i]=new PointF(origin.X+(float)p[0]*scale,origin.Y+(float)p[1]*scale);
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(ShowThin)
        {
            using var shade=new SolidBrush(Color.FromArgb(alpha*2/3,220,42,45));
            foreach(var f in overlay.Thin)g.FillPolygon(shade,new[]{pts[f[0]],pts[f[1]],pts[f[2]]});
        }
        using var painter=new MeshPainter(g);
        if(ShowLines)
        {
            bool colored=LineColor==0&&overlay.Roles.Length>0;
            float width=Math.Max(.5f,LineWidth*DeviceDpi/96f);
            using var line=new Pen(Color.Black,width);
            for(int pass=0;pass<(colored?2:1);pass++)
            {
                // Draw guides last and keep ordinary triangulation edges lighter.
                int opacity=colored&&pass==0?alpha*3/4:alpha;
                line.Width=pass==1?width*1.5f:width;
                int last=-1;
                foreach(var (edge,role) in overlay.Edges)
                {
                    int style=LineColor==0?role:0;
                    if((style>0)!=(pass==1))continue;
                    var a=pts[edge.A];var b=pts[edge.B];
                    if(Math.Max(a.X,b.X)<clip.Left||Math.Min(a.X,b.X)>clip.Right||
                       Math.Max(a.Y,b.Y)<clip.Top||Math.Min(a.Y,b.Y)>clip.Bottom)continue;
                    if(style!=last)
                    {
                        painter.Flush();
                        line.Color=Color.FromArgb(opacity,MeshColor(style));
                        last=style;
                    }
                    painter.Line(line,a,b);
                }
                painter.Flush();
            }
        }
        if(!ShowPoints)return;
        float r=PointRadius*DeviceDpi/96f;
        var color=LineColor==0?Ui.Hex("102631"):MeshColor(0);
        using var rim=new Pen(Color.FromArgb(alpha,color),Math.Max(1,DeviceDpi/96f));
        using var fill=new SolidBrush(Color.FromArgb(alpha,color.GetBrightness()>.75f?Ui.Ink:Color.White));
        foreach(var pt in pts)
        {
            if(pt.X<clip.Left-r||pt.Y<clip.Top-r||pt.X>clip.Right+r||pt.Y>clip.Bottom+r)continue;
            painter.Dot(rim,fill,pt,r);
        }
        painter.Flush();
    }
    private void DrawArt(Graphics g,RectangleF bounds,Rectangle pane,int column)
    {
        int opacity=column==0||peek?100:ArtOpacity;
        if(opacity==0)return;
        var image=column==2&&filtered!=null?filtered:picture!;
        // Share just the visible, scaled original between the three panes.
        // Keep filtered pixels and opacity out of this transparent buffer.
        var size=new Size(Math.Max(PaneWidth,Width-ResultLeft),pane.Height);
        if(scaledArt!=null&&scaledArt.Size!=size)ClearScaledArt();
        if(image==picture&&opacity==100&&(long)size.Width*size.Height<=4*1024*1024)
        {
            if(scaledArt==null||bounds!=scaledBounds)
            {
                scaledArt??=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
                using var buffer=Graphics.FromImage(scaledArt);
                buffer.Clear(Color.Transparent);
                PaintImage(buffer,image,bounds,100);
                scaledBounds=bounds;
            }
            g.DrawImageUnscaled(scaledArt,pane.Location);
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            return;
        }
        bounds.Offset(pane.Location);
        PaintImage(g,image,bounds,opacity);
    }
    private static void PaintImage(Graphics g,Bitmap image,RectangleF bounds,int opacity)
    {
        // Bound GDI+ work to the visible source region at high magnification.
        var visible=RectangleF.Intersect(bounds,g.ClipBounds);
        if(visible.IsEmpty)return;
        g.InterpolationMode=bounds.Width>=image.Width*5?InterpolationMode.NearestNeighbor:InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        float sx=image.Width/bounds.Width,sy=image.Height/bounds.Height;
        var source=new RectangleF((visible.Left-bounds.Left)*sx,(visible.Top-bounds.Top)*sy,visible.Width*sx,visible.Height*sy);
        if(opacity==100)g.DrawImage(image,visible,source,GraphicsUnit.Pixel);
        else
        {
            using var attrs=new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix{Matrix33=opacity/100f});
            g.DrawImage(image,new PointF[]{visible.Location,new(visible.Right,visible.Top),new(visible.Left,visible.Bottom)},
                source,GraphicsUnit.Pixel,attrs);
        }
    }
    private void DrawLegend(Graphics g,Overlay overlay,ref Rectangle info)
    {
        string Label(int role)=>role switch
        {
            1=>"外排",2=>overlay.RimIsAxis?"共用中轴":"填色内侧",3=>"内排或支撑",_=>"色界"
        };
        int EntryWidth(int role)=>this.D(34+14*Label(role).Length);
        int total=overlay.Roles.Sum(EntryWidth);
        int left=StackLegend?(Width-total)/2:Width-total;
        int h=this.D(23);
        int top=info.Top;
        if(StackLegend)info=Rectangle.FromLTRB(0,top+h,Width,info.Bottom);
        else info.Width=left;
        foreach(int role in overlay.Roles)
        {
            int w=EntryWidth(role);
            using var ink=new SolidBrush(RoleColors[role]);
            g.FillRectangle(ink,left,top+this.D(10),this.D(15),this.D(4));
            Ui.Draw(g,new Rectangle(left+this.D(20),top,w-this.D(20),h),Label(role),Font,Ui.Dim);
            left+=w;
        }
    }
    private void DrawPreview(Graphics g,Rectangle dirty)
    {
        var scale=FitScale*factor;
        int top=CaptionHeight,height=PaneHeight;
        var bounds=new RectangleF(PaneWidth/2f+ox-(frame.X+frame.Width/2)*scale,
            height/2f+oy-(frame.Y+frame.Height/2)*scale,ImageWidth*scale,ImageHeight*scale);
        for(int i=0;i<Columns;i++)
        {
            int left=i*PaneWidth;
            int width=i==Columns-1?Width-left:PaneWidth;
            var clip=new Rectangle(left,top,width,height);
            if(!dirty.IntersectsWith(new Rectangle(left,0,width,top+height))||!g.IsVisible(left,0,width,top+height))continue;
            int column=ResultOnly?2:i;
            var overlay=column switch{1=>before,2=>after,_=>null};
            var origin=new PointF(left+bounds.X,top+bounds.Y);
            var state=g.Save();
            g.SetClip(clip,CombineMode.Intersect);
            if(clip.IntersectsWith(dirty))
            {
                DrawArt(g,bounds,clip,column);
                if(overlay!=null&&!peek)DrawOverlay(g,overlay,origin,scale,clip);
            }
            g.Restore(state);
            var label=new Rectangle(left,0,width,top);
            g.FillRectangle(Brushes.White,label);
            string title=column switch{0=>"原画",1=>"原网格",_=>"新网格"};
            if(overlay!=null)title+=$"  {overlay.Data.Points.Length:N0} 点";
            else if(column==1)title+=" · 无";
            else if(column==2)title+=layer?.Safe==true?" · 待预览":" · 已保护";
            Ui.Draw(g,label,title,Font,column==2?Ui.Teal:Ui.Ink,TextFormatFlags.HorizontalCenter);
            if(i>0)g.DrawLine(Pens.Gray,left,0,left,top+height);
        }
        var info=new Rectangle(0,top+height,Width,StatHeight);
        if(!info.IntersectsWith(dirty))return;
        g.FillRectangle(Brushes.White,info);
        if(LineColor==0&&ShowLines&&MeshOpacity>0&&after is {Roles.Length:>0})
            DrawLegend(g,after,ref info);
        var data=ResultOnly?after:after??before;
        string text=$"{ImageWidth} × {ImageHeight} px";
        if(data!=null)
        {
            string count=$"{data.Data.Points.Length:N0} 点";
            if(!ResultOnly&&data==after&&before!=null)count=$"{before.Data.Points.Length:N0} → "+count;
            text=$"{count}    {data.Edges.Length:N0} 边    {data.Data.Triangles.Length:N0} 面    细长面 {data.Thin.Count:N0}";
            if(data.Data.AlphaThreshold>0)text+=$"    α > {data.Data.AlphaThreshold}";
        }
        Ui.Draw(g,info,text,Font,ShowThin&&data?.Thin.Count>0?Ui.Hex("AC3325"):Ui.Dim,TextFormatFlags.HorizontalCenter);
    }
}
