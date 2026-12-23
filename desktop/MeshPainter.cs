using System.Drawing.Drawing2D;

namespace PointStudio;

// Keep GDI+ calls bounded on large meshes. Disconnected figures never add
// links between consecutive edges. Flush before changing a pen or brush.
internal sealed class MeshPainter(Graphics graphics):IDisposable
{
    private readonly GraphicsPath path=new();
    private readonly RectangleF[] dots=new RectangleF[64];
    private Pen? stroke;
    private Brush? fill;
    private int count;

    public void Flush()
    {
        if(count==0)return;
        if(fill!=null)graphics.FillPath(fill,path);
        graphics.DrawPath(stroke!,path);
        path.Reset();
        count=0;
    }

    public void Line(Pen pen,PointF a,PointF b)
    {
        if(stroke!=pen||fill!=null||count==128)Flush();
        stroke=pen;fill=null;
        path.StartFigure();
        path.AddLine(a,b);
        count++;
    }

    public void Dot(Pen pen,Brush brush,PointF center,float radius)
    {
        if(stroke!=pen||fill!=brush||count==dots.Length)Flush();
        stroke=pen;fill=brush;
        // Overlapping markers need their own fill and outline in the
        // original order, especially at low zoom or on narrow edges.
        float r=radius+pen.Width/2;
        var bounds=new RectangleF(center.X-r,center.Y-r,2*r,2*r);
        for(int i=0;i<count;i++)
            if(dots[i].IntersectsWith(bounds)){Flush();break;}
        dots[count++]=bounds;
        path.AddEllipse(center.X-radius,center.Y-radius,2*radius,2*radius);
    }

    public void Dispose()=>path.Dispose();
}
