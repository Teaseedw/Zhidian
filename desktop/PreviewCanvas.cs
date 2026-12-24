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
        public readonly int ThinCount;
        public readonly int[] Roles;
        public readonly bool RimIsAxis;
        public Overlay(MeshData mesh,Reply? preview)
        {
            Data=mesh;
            var labels=new Dictionary<Edge,int>();
            RimIsAxis=preview?.RimIsAxis==true;
            if(preview?.EdgeRoles is {} roles)
                foreach(var (name,group) in roles)
                {
                    int role=name switch{"outer"=>1,"rim"=>2,"axis" or "inner"=>3,"guide"=>4,_=>0};
                    if(role==0)continue;
                    foreach(var pair in group)labels[new(pair[0],pair[1])]=role;
                }
            var edges=MeshTools.Edges(mesh);
            Edges=new (Edge,int)[edges.Count];
            int index=0;
            var used=new bool[RoleColors.Length];
            foreach(var edge in edges)
            {
                int role=labels.GetValueOrDefault(edge);
                Edges[index++]=(edge,role);
                used[role]=true;
            }
            Roles=Enumerable.Range(1,used.Length-1).Where(role=>used[role]).ToArray();
            // Only the result pane reports thin-face statistics.
            if(preview!=null)
                foreach(var face in mesh.Triangles)
                    if(MeshTools.ThinFace(mesh.Points,face))ThinCount++;
        }
    }
    private Overlay? before,after;
    private Bitmap? filtered,scaledArt;
    private RectangleF scaledBounds;
    private void ClearScaledArt()
    {
        scaledArt?.Dispose();scaledArt=null;
        alternateOverview?.Dispose();alternateOverview=null;
        rendered?.Image.Dispose();rendered=null;
    }
    private Layer? layer;
    private RectangleF frame;
    public MeshData? ResultMesh=>after?.Data;
    private int Columns=>Original?1:3;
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
        if(!Original)Include(before);
        Include(after);
        frame=RectangleF.FromLTRB(x0,y0,x1,y1);
    }
    private void RememberView()
    {
        if(layer!=null&&HasImage)layer.LastView=View;
    }
    // Scan and preview files are immutable and unique to this session.
    // A large layer only keeps its last viewport. Never reuse a mask,
    // mesh or marker by artwork path. All cached bitmaps have 32 bpp.
    private const long CachePixels=4*1024*1024;
    internal static bool Large(Layer item)=>(long)item.Width*item.Height>CachePixels;
    private sealed record Rendered(Reply Preview,string? Filter,Rectangle Pane,RectangleF Bounds,float Scale,int Dpi,Color Color,Bitmap Image);
    private Rectangle ResultPane=>new(ResultLeft,CaptionHeight,Width-ResultLeft,PaneHeight);
    private Rendered? rendered;
    private static long Pixels(Bitmap? image)=>image==null?0:(long)image.Width*image.Height;
    private sealed record Artwork(string Path,Bitmap? Source,Bitmap? Scaled,RectangleF Bounds,Rendered? Result):IDisposable
    {
        public long Count=>Pixels(Source)+Pixels(Scaled)+Pixels(Result?.Image);
        public void Dispose(){Source?.Dispose();Scaled?.Dispose();Result?.Image.Dispose();}
    }
    private Artwork? previousArt;
    private string? artPath;
    private void SwitchArtwork(string? path)
    {
        if(!File.Exists(path))path=null;
        if(path!=null&&path==artPath)return;
        CancelArtwork();
        var reuse=previousArt;
        previousArt=null;
        if(reuse!=null&&reuse.Path!=path){reuse.Dispose();reuse=null;}
        if(picture!=null&&Pixels(picture)+Pixels(scaledArt)>CachePixels)
        {
            picture.Dispose();picture=null;
        }
        if(Pixels(picture)+Pixels(scaledArt)+Pixels(rendered?.Image)+Pixels(reuse?.Result?.Image)>CachePixels)
        {
            rendered?.Image.Dispose();rendered=null;
        }
        if(path!=null&&artPath!=null&&(picture!=null||scaledArt!=null))
            previousArt=new(artPath,picture,scaledArt,scaledBounds,rendered);
        else {picture?.Dispose();ClearScaledArt();}
        picture=reuse?.Source;
        artPath=path;
        scaledArt=reuse?.Scaled;
        rendered=reuse?.Result;
        if(rendered!=null&&Pixels(rendered.Image)+(previousArt?.Count??0)>CachePixels)
        {
            rendered.Image.Dispose();rendered=null;
        }
        scaledBounds=reuse?.Bounds??default;
        // The scan thumbnail of an 8K layer is still small and cheap to read.
        if(path!=null&&reuse==null&&(layer?.LastPreview?.Reply.Artwork!=path||!Large(layer)))
        {
            picture=Studio.ReadArtwork(path);
            if(picture==null)artPath=null;
        }
    }
    private RectangleF ArtBounds
    {
        get
        {
            float scale=FitScale*factor;
            return new RectangleF(PaneWidth/2f+ox-(frame.X+frame.Width/2)*scale,
                PaneHeight/2f+oy-(frame.Y+frame.Height/2)*scale,ImageWidth*scale,ImageHeight*scale);
        }
    }
    private Size ArtSize=>new(Math.Max(PaneWidth,Width-ResultLeft),PaneHeight);
    private readonly SemaphoreSlim decodeSlot=new(1,1);
    private CancellationTokenSource? decoding;
    private string? pendingFilter;
    internal event Action<Layer>? FilterUnavailable;
    internal Task ArtworkReady {get;private set;}=Task.CompletedTask;
    private void CancelArtwork()
    {
        decoding?.Cancel();
        decoding=null;
    }
    // Move the source to the worker exclusively. While a frame is being
    // scaled, wheel and pan input only update the requested transform.
    private void RefreshViewport()
    {
        if(Locator||artPath==null||layer==null||!Large(layer)||filtered!=null||
           pendingFilter!=null||Original||(long)ArtSize.Width*ArtSize.Height>CachePixels)
        {
            Invalidate();return;
        }
        if(decoding!=null)return;
        if(scaledArt!=null&&scaledArt.Size==ArtSize&&scaledBounds==ArtBounds)
        {
            Invalidate();return;
        }
        var source=picture;
        picture=null;
        ArtworkReady=DecodeArtwork(artPath,null,source);
    }
    private bool EnsureArtwork()
    {
        bool sourceReady=picture!=null||scaledArt!=null&&scaledArt.Size==ArtSize&&scaledBounds==ArtBounds;
        if(sourceReady&&(pendingFilter==null||CanReuseResult()))return true;
        if(artPath!=null&&decoding==null)
            ArtworkReady=DecodeArtwork(sourceReady?null:artPath,pendingFilter);
        return false;
    }
    private async Task DecodeArtwork(string? path,string? filter,Bitmap? source=null)
    {
        using var own=new CancellationTokenSource();
        decoding=own;
        Bitmap? scaled=null,mask=null;
        Rendered? result=null;
        try
        {
            // A GDI+ decode cannot be interrupted. Serialize large reads and
            // discard superseded requests before they allocate another bitmap.
            await decodeSlot.WaitAsync(own.Token);
            try
            {
                if(path!=null)
                {
                    if(source==null)
                        source=await Task.Run(()=>Studio.ReadArtwork(path),own.Token);
                    if(source!=null&&source.PixelFormat==PixelFormat.Format32bppArgb&&filter==null)
                    {
                        // Keep GDI+'s premultiplied display pixels across
                        // transforms. Never convert the input texture itself.
                        source=await Task.Run(()=>ForScaling(source),own.Token);
                    }
                    while(source!=null&&decoding==own)
                    {
                        var size=ArtSize;
                        if((long)size.Width*size.Height>CachePixels)break;
                        var bounds=ArtBounds;
                        var preview=layer?.LastPreview?.Reply;
                        var overlay=after;
                        var pane=ResultPane;
                        var dpi=DeviceDpi;
                        var color=BackColor;
                        float scale=FitScale*factor;
                        bool compose=filter==null&&filtered==null&&preview?.Filtered==null&&
                            preview!=null&&overlay!=null&&preview.Mesh==overlay.Data&&color.A==255&&
                            (long)pane.Width*pane.Height+(previousArt?.Count??0)<=CachePixels;
                        await Task.Run(()=>{
                            if(own.IsCancellationRequested)return;
                            scaled=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
                            ScaleArtwork(scaled,source,bounds);
                            if(compose&&!own.IsCancellationRequested)
                                result=ComposeResult(scaled,overlay!,preview!,pane,bounds,scale,dpi,color);
                        });
                        if(decoding!=own)return;
                        ClearScaledArt();
                        scaledArt=scaled;scaled=null;
                        scaledBounds=bounds;
                        rendered=result;result=null;
                        if(size==ArtSize&&bounds==ArtBounds)break;
                        // Publish a completed frame during continuous input.
                        // Skip all superseded requests, never queue one per tick.
                        if(filter==null&&filtered==null)
                        {
                            // Allow WM_PAINT to consume the completed frame
                            // before the next expensive GDI+ draw starts.
                            Invalidate();
                            await Task.Delay(1,own.Token);
                            if(size==ArtSize&&bounds==ArtBounds)break;
                        }
                    }
                }
                if(filter!=null&&decoding==own)
                    mask=await Task.Run(()=>Studio.ReadArtwork(filter));
            }
            finally {decodeSlot.Release();}
            if(decoding!=own)return;
            if(path!=null)
            {
                picture=source;source=null;
            }
            if(path!=null&&picture==null)
            {
                artPath=null;
                Headline="未找到可显示的原图";
                Caption=layer?.Safe==true?"可双击尝试生成网格预览。":layer?.Reason??"";
                Cursor=OpenHint?Cursors.Hand:Cursors.Default;
                ZoomChanged?.Invoke();
            }
            else if(filter!=null)
            {
                pendingFilter=null;
                filtered=mask;mask=null;
                if(filtered==null&&layer!=null)FilterUnavailable?.Invoke(layer);
            }
            Invalidate();
        }
        catch(OperationCanceledException) when(own.IsCancellationRequested){}
        catch(Exception ex) when(ex is System.Runtime.InteropServices.ExternalException or
            ArgumentException or OutOfMemoryException)
        {
            // A failed optional bitmap allocation must not orphan the
            // source or leave the canvas waiting on an unobserved task.
            if(decoding==own)
            {
                if(source!=null){picture=source;source=null;}
                if(filter!=null&&layer!=null)FilterUnavailable?.Invoke(layer);
                Invalidate();
            }
        }
        finally
        {
            if(decoding==own)decoding=null;
            source?.Dispose();scaled?.Dispose();mask?.Dispose();result?.Image.Dispose();
        }
    }
    private static Bitmap ForScaling(Bitmap source)
    {
        Bitmap converted;
        try{converted=source.Clone(new Rectangle(Point.Empty,source.Size),PixelFormat.Format32bppPArgb);}
        catch(OutOfMemoryException){return source;}
        source.Dispose();
        return converted;
    }
    public void LoadLayer(Layer? next,string? path,Bitmap? mask,string? deferredFilter=null)
    {
        RememberView();
        layer=next;
        if(deferredFilter!=pendingFilter)CancelArtwork();
        pendingFilter=deferredFilter;
        SwitchArtwork(path);
        filtered?.Dispose();filtered=mask;
        before=null;
        var cached=next?.LastPreview?.Reply;
        after=cached?.Mesh is MeshData mesh?new Overlay(mesh,cached):null;
        if(after!=null&&next?.SourceMesh is MeshData source)before=new Overlay(source,null);
        var view=layer?.LastView??new PreviewView(1,0,0);
        FrameMeshes();
        Cursor=HasImage||OpenHint?Cursors.Hand:Cursors.Default;
        Restore(view);
        EnsureArtwork();
    }
    public void LoadResult(Reply reply,Bitmap? art,Bitmap? mask,bool keepMask)
    {
        var view=View;
        var oldFrame=frame;
        int oldHeight=PaneHeight;
        bool compare=!Original;
        if(art!=null){CancelArtwork();ClearScaledArt();picture?.Dispose();picture=art;artPath=reply.Artwork;}
        if(!keepMask)
        {
            if(pendingFilter!=null)CancelArtwork();
            pendingFilter=null;
            filtered?.Dispose();filtered=mask;
        }
        if(before==null&&layer?.SourceMesh is MeshData source)before=new Overlay(source,null);
        after=new Overlay(reply.Mesh!,reply);
        FrameMeshes();
        Cursor=Cursors.Hand;
        if(compare&&art==null&&frame==oldFrame&&PaneHeight==oldHeight)
        {
            // Neither the view transform nor either reference pane changed.
            // The statistics and the colour legend can still span the width.
            int top=CaptionHeight+PaneHeight;
            Invalidate(new Rectangle(ResultLeft,0,Math.Max(0,Width-ResultLeft),top));
            Invalidate(new Rectangle(0,top,Width,StatHeight));
        }
        else
        {
            Restore(view);
            if(art!=null)RefreshViewport();
        }
    }
    private Point PreviewOffset(Point p)
    {
        int pane=Math.Clamp(p.X/PaneWidth,0,Columns-1);
        return new Point(p.X-pane*PaneWidth-PaneWidth/2,p.Y-CaptionHeight-PaneHeight/2);
    }

    protected override bool IsInputKey(Keys keyData)=>!Locator&&keyData is (Keys.Up or Keys.Down)||base.IsInputKey(keyData);
    private static readonly Color[] RoleColors=[Ui.Hex("475964"),Ui.Hex("126597"),Ui.Hex("D77D22"),Ui.Hex("007E6D"),Ui.Hex("B93265")];
    private static void DrawOverlay(Graphics g,Overlay overlay,PointF origin,float scale,Rectangle clip,int dpi)
    {
        const int alpha=217;
        // This immutable overlay can be painted at two scales concurrently.
        var pts=new PointF[overlay.Data.Points.Length];
        for(int i=0;i<pts.Length;i++)
        {
            var p=overlay.Data.Points[i];
            pts[i]=new PointF(origin.X+(float)p[0]*scale,origin.Y+(float)p[1]*scale);
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var painter=new MeshPainter(g);
        {
            bool colored=overlay.Roles.Length>0;
            float width=Math.Max(.5f,1f*dpi/96f);
            using var line=new Pen(Color.Black,width);
            for(int pass=0;pass<(colored?2:1);pass++)
            {
                // Draw guides last and keep ordinary triangulation edges lighter.
                int opacity=colored&&pass==0?alpha*3/4:alpha;
                line.Width=pass==1?width*1.5f:width;
                int last=-1;
                foreach(var (edge,role) in overlay.Edges)
                {
                    int style=role;
                    if((style>0)!=(pass==1))continue;
                    var a=pts[edge.A];var b=pts[edge.B];
                    if(Math.Max(a.X,b.X)<clip.Left||Math.Min(a.X,b.X)>clip.Right||
                       Math.Max(a.Y,b.Y)<clip.Top||Math.Min(a.Y,b.Y)>clip.Bottom)continue;
                    if(style!=last)
                    {
                        painter.Flush();
                        line.Color=Color.FromArgb(opacity,RoleColors[style]);
                        last=style;
                    }
                    painter.Line(line,a,b);
                }
                painter.Flush();
            }
        }
        float r=2.5f*dpi/96f;
        var color=Ui.Hex("102631");
        using var rim=new Pen(Color.FromArgb(alpha,color),Math.Max(1,dpi/96f));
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

        var mask=column==2?filtered:null;
        // Share just the visible, scaled original between the three panes.
        // Keep filtered pixels and opacity out of this transparent buffer.
        var size=ArtSize;
        if(scaledArt!=null&&scaledArt.Size!=size)ClearScaledArt();
        if(mask==null&&(long)size.Width*size.Height<=CachePixels)
        {
            if(scaledArt==null||bounds!=scaledBounds)
            {
                scaledArt??=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
                ScaleArtwork(scaledArt,picture!,bounds);
                scaledBounds=bounds;
            }
            g.DrawImageUnscaled(scaledArt,pane.Location);
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            return;
        }
        bounds.Offset(pane.Location);
        PaintImage(g,mask??picture!,bounds);
    }
    private static void ScaleArtwork(Bitmap target,Bitmap source,RectangleF bounds)
    {
        using var buffer=Graphics.FromImage(target);
        buffer.Clear(Color.Transparent);
        PaintImage(buffer,source,bounds);
    }
    private static void PaintImage(Graphics g,Bitmap image,RectangleF bounds)
    {
        // Bound GDI+ work to the visible source region at high magnification.
        var visible=RectangleF.Intersect(bounds,g.ClipBounds);
        if(visible.IsEmpty)return;
        g.InterpolationMode=bounds.Width>=image.Width*5?InterpolationMode.NearestNeighbor:InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        float sx=image.Width/bounds.Width,sy=image.Height/bounds.Height;
        var source=new RectangleF((visible.Left-bounds.Left)*sx,(visible.Top-bounds.Top)*sy,visible.Width*sx,visible.Height*sy);
        g.DrawImage(image,visible,source,GraphicsUnit.Pixel);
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
        // During a pan use the same completed transform for the image and
        // both mesh overlays, even if another wheel tick has already arrived.
        bool pending=decoding!=null&&scaledArt!=null&&scaledArt.Size==ArtSize&&
            filtered==null&&pendingFilter==null&&!Original;
        if(!pending&&!EnsureArtwork())return;
        var bounds=pending?scaledBounds:ArtBounds;
        var scale=pending?rendered?.Scale??bounds.Width/ImageWidth:FitScale*factor;
        int top=CaptionHeight,height=PaneHeight;
        for(int i=0;i<Columns;i++)
        {
            int left=i*PaneWidth;
            int width=i==Columns-1?Width-left:PaneWidth;
            var clip=new Rectangle(left,top,width,height);
            if(!dirty.IntersectsWith(new Rectangle(left,0,width,top+height))||!g.IsVisible(left,0,width,top+height))continue;
            int column=i;
            var overlay=column switch{1=>before,2=>after,_=>null};
            var origin=new PointF(left+bounds.X,top+bounds.Y);
            var state=g.Save();
            g.SetClip(clip,CombineMode.Intersect);
            if(clip.IntersectsWith(dirty))
            {
                if(Original)
                {
                    int size=Math.Max(4,this.D(10));
                    using var patch=new Bitmap(size*2,size*2);
                    using(var tile=Graphics.FromImage(patch))
                    {
                        tile.Clear(Ui.CheckerLight);
                        using var shade=new SolidBrush(Ui.CheckerDark);
                        tile.FillRectangle(shade,0,0,size,size);
                        tile.FillRectangle(shade,size,size,size,size);
                    }
                    using var grid=new TextureBrush(patch);
                    g.FillRectangle(grid,origin.X,origin.Y,bounds.Width,bounds.Height);
                }
                if(column!=2||overlay==null||!DrawCachedResult(g,overlay,clip,bounds,origin,scale))
                {
                    DrawArt(g,bounds,clip,column);
                    if(overlay!=null)DrawOverlay(g,overlay,origin,scale,clip,DeviceDpi);
                }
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
        if(after is {Roles.Length:>0})
            DrawLegend(g,after,ref info);
        var data=after;
        string text=$"{ImageWidth} × {ImageHeight} px";
        if(data!=null)
        {
            string count=$"{data.Data.Points.Length:N0} 点";
            if(data==after&&before!=null)count=$"{before.Data.Points.Length:N0} → "+count;
            text=$"{count}    {data.Edges.Length:N0} 边    {data.Data.Triangles.Length:N0} 面    细长面 {data.ThinCount:N0}";
            if(data.Data.AlphaThreshold>0)text+=$"    α > {data.Data.AlphaThreshold}";
        }
        Ui.Draw(g,info,text,Font,Ui.Dim,TextFormatFlags.HorizontalCenter);
    }
    private bool CanReuseResult()=>CanReuseResult(ArtBounds,FitScale*factor);
    private bool CanReuseResult(RectangleF bounds,float scale)
    {
        return rendered!=null&&rendered.Preview==layer?.LastPreview?.Reply&&
            rendered.Preview.Mesh==after?.Data&&rendered.Filter==rendered.Preview.Filtered&&
            rendered.Pane==ResultPane&&rendered.Bounds==bounds&&rendered.Scale==scale&&
            rendered.Dpi==DeviceDpi&&rendered.Color==BackColor;
    }
    private static Rendered ComposeResult(Bitmap scaled,Overlay overlay,Reply preview,Rectangle pane,
        RectangleF bounds,float scale,int dpi,Color color)
    {
        var image=new Bitmap(pane.Width,pane.Height,PixelFormat.Format32bppPArgb);
        try
        {
            using var buffer=Graphics.FromImage(image);
            buffer.Clear(color);
            buffer.TranslateTransform(-pane.Left,-pane.Top);
            buffer.SetClip(pane);
            buffer.DrawImageUnscaled(scaled,pane.Location);
            buffer.PixelOffsetMode=PixelOffsetMode.HighQuality;
            DrawOverlay(buffer,overlay,new PointF(pane.Left+bounds.X,pane.Top+bounds.Y),scale,pane,dpi);
            return new(preview,null,pane,bounds,scale,dpi,color,image);
        }
        catch{image.Dispose();throw;}
    }
    private bool DrawCachedResult(Graphics g,Overlay overlay,Rectangle pane,RectangleF bounds,PointF origin,float scale)
    {
        // Only an opaque result can be composited independently.
        // Keep fractional coordinates in canvas space for GDI+ antialiasing.
        if(!CanReuseResult(bounds,scale))
        {
            if(layer?.LastPreview?.Reply is not {} preview||preview.Mesh!=overlay.Data||
               BackColor.A!=255||panning||scaledArt==null||
               (long)pane.Width*pane.Height+(previousArt?.Count??0)>CachePixels)return false;
            // GDI+ rounds bicubic samples differently under a translated
            // transform. Paint filtered images in the original canvas frame.
            if(filtered!=null&&(!ClientRectangle.Contains(pane)||(long)Width*Height>CachePixels))return false;
            rendered?.Image.Dispose();rendered=null;
            if(filtered==null)
                rendered=ComposeResult(scaledArt,overlay,preview,pane,bounds,scale,DeviceDpi,BackColor);
            else
            {
                using var canvas=new Bitmap(Width,Height);
                using(var buffer=Graphics.FromImage(canvas))
                {
                    buffer.Clear(BackColor);
                    buffer.SetClip(pane);
                    DrawArt(buffer,bounds,pane,2);
                    DrawOverlay(buffer,overlay,origin,scale,pane,DeviceDpi);
                }
                rendered=new(preview,preview.Filtered,pane,bounds,scale,DeviceDpi,BackColor,
                    canvas.Clone(pane,PixelFormat.Format32bppArgb));
            }
        }
        g.DrawImageUnscaled(rendered!.Image,pane.Location);
        return true;
    }
}
