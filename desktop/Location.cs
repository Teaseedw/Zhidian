using System.Drawing.Drawing2D;
namespace PointStudio;

internal sealed partial class MeshView
{
    public bool Locator { get; set; }
    private Bitmap? marker;
    private Bitmap? alternateOverview;
    private RectangleF alternateBounds;
    private RectangleF target;
    private RectangleF fullFigure;
    private void DrawOverview(Graphics g,RectangleF rect)
    {
        // The union of the selected layer and the figure can alternate
        // between two slightly different transforms. Keep both only when
        // they fit the existing overview buffer budget.
        if(scaledArt!=null&&scaledArt.Size!=ClientSize)ClearScaledArt();
        long pixels=(long)Width*Height;
        if(panning||Width<=0||Height<=0||pixels>CachePixels)
        {
            g.DrawImage(picture!,rect);
            return;
        }
        if(scaledArt!=null&&scaledBounds!=rect&&2*pixels<=CachePixels)
        {
            (alternateOverview,scaledArt)=(scaledArt,alternateOverview);
            (alternateBounds,scaledBounds)=(scaledBounds,alternateBounds);
        }
        if(scaledArt==null||scaledBounds!=rect)
        {
            scaledArt??=new Bitmap(Width,Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var buffer=Graphics.FromImage(scaledArt);
            buffer.Clear(Color.Transparent);
            buffer.InterpolationMode=g.InterpolationMode;
            buffer.PixelOffsetMode=g.PixelOffsetMode;
            buffer.DrawImage(picture!,rect);
            scaledBounds=rect;
        }
        g.DrawImageUnscaled(scaledArt,0,0);
    }
    public bool CanLocate=>picture!=null && target.Width>0 && target.Height>0;
    public void Locate(Layer? layer, int canvasWidth,int canvasHeight,double[] art)
    {
        marker?.Dispose(); marker=null; target=RectangleF.Empty;
        fullFigure=RectangleF.Empty;
        if(art.Length==4&&canvasWidth>0&&canvasHeight>0)
            fullFigure=new RectangleF((float)art[0]/canvasWidth,(float)art[1]/canvasHeight,
                                      (float)art[2]/canvasWidth,(float)art[3]/canvasHeight);
        if(layer?.Bounds is {Length:4} bounds && canvasWidth>0 && canvasHeight>0)
        {
            target=new RectangleF((float)bounds[0]/canvasWidth,(float)bounds[1]/canvasHeight,
                                  (float)bounds[2]/canvasWidth,(float)bounds[3]/canvasHeight);
            if(File.Exists(layer.Highlight))
            {
                try {using var image=new Bitmap(layer.Highlight); marker=new Bitmap(image);}
                catch(Exception e) when (e is ArgumentException or IOException or System.Runtime.InteropServices.ExternalException) {}
            }
        }
        FocusFigure();
    }
    public void FocusFigure()
    {
        if(picture==null || fullFigure.IsEmpty) { ResetZoom();return; }
        var frame=CanLocate ? RectangleF.Union(target,fullFigure) : fullFigure;
        FocusArea(frame,.94f);
    }
    public void FocusLayer()
    {
        if(CanLocate)FocusArea(target,.55f);
    }
    private void FocusArea(RectangleF area,float amount)
    {
        if(picture==null||area.Width<=0||area.Height<=0)return;
        var w=picture.Width*FitScale;var h=picture.Height*FitScale;
        var k=Math.Min(Width/(area.Width*w),Height/(area.Height*h))*amount;
        factor=Math.Clamp(k,1,64);
        ox=(.5f-area.Left-area.Width/2)*w*factor;
        oy=(.5f-area.Top-area.Height/2)*h*factor;
        Clamp();Invalidate();
    }
    private void DrawMarker(Graphics g, RectangleF view)
    {
        g.DrawRectangle(Pens.Gray,view.X,view.Y,view.Width,view.Height);
        if(!CanLocate)return;
        float x=view.X+view.Width*target.Left,y=view.Y+view.Height*target.Top,
              width=view.Width*target.Width,height=view.Height*target.Height;
        if(marker!=null && width>0 && height>0)
            g.DrawImage(marker,new RectangleF(x,y,width,height));
        float margin=Math.Max(2,this.D(1.5f));
        float w=Math.Max(width+margin*2,this.D(14)),h=Math.Max(height+margin*2,this.D(14));
        var rect=new RectangleF(x+(width-w)/2,y+(height-h)/2,w,h);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var back=new Pen(Color.FromArgb(210,Color.White),this.D(3));
        using var pen=new Pen(Ui.Hex("E73325"),this.D(1.45f));
        g.DrawRectangle(back,rect.X,rect.Y,w,h);g.DrawRectangle(pen,rect.X,rect.Y,w,h);
        if(width<this.D(12) && height<this.D(12))
        {
            using var cross=new Pen(Ui.Hex("D22719"),this.D(1));
            float cx=x+width/2,cy=y+height/2;
            g.DrawLine(cross,cx-this.D(11),cy,cx+this.D(11),cy);
            g.DrawLine(cross,cx,cy-this.D(11),cx,cy+this.D(11));
        }
    }
}
