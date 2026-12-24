using System.Drawing;

namespace PointStudio;

// Use the same implicitly closed, odd-even path for highlighting and selection.
internal sealed class MeshLasso(int vertices)
{
    // All but the closing segment are final once drawn. Remember their
    // crossing parity per vertex so a long stroke stays cheap to extend.
    private struct Hit
    {
        public PointF Position;
        public int Processed;
        public bool Inside,Boundary;
    }
    private readonly Hit[] hits=new Hit[vertices];
    private readonly List<Point> path=[];
    private int left,right,top,bottom;
    private bool hasArea;
    public int Count=>path.Count;
    public Rectangle Bounds=>Rectangle.FromLTRB(left,top,right+1,bottom+1);
    public Point[] Outline()=>path.ToArray();

    public void Add(Point p,int spacing=1)
    {
        if(path.Count==0)
        {
            left=right=p.X;top=bottom=p.Y;
        }
        else
        {
            var last=path[^1];
            if(Math.Abs(last.X-p.X)<spacing&&Math.Abs(last.Y-p.Y)<spacing)return;
            if(!hasArea&&path.Count>=2)
            {
                var a=path[0];var b=path[1];
                hasArea=(long)(p.X-a.X)*(b.Y-a.Y)!=(long)(p.Y-a.Y)*(b.X-a.X);
            }
            left=Math.Min(left,p.X);right=Math.Max(right,p.X);
            top=Math.Min(top,p.Y);bottom=Math.Max(bottom,p.Y);
        }
        path.Add(p);
    }

    private static bool Crosses(PointF p,Point a,Point b,ref bool inside)
    {
        if(p.Y<Math.Min(a.Y,b.Y)||p.Y>Math.Max(a.Y,b.Y))return false;
        double cross=(p.X-a.X)*(double)(b.Y-a.Y)-(p.Y-a.Y)*(double)(b.X-a.X);
        if(cross==0&&p.X>=Math.Min(a.X,b.X)&&p.X<=Math.Max(a.X,b.X))return true;
        if((a.Y>p.Y)!=(b.Y>p.Y)&&(cross<0)==(b.Y>a.Y))inside=!inside;
        return false;
    }

    public bool Contains(int vertex,PointF p)
    {
        if(!hasArea||p.X<left||p.X>right||p.Y<top||p.Y>bottom)return false;
        ref var hit=ref hits[vertex];
        if(hit.Position!=p)hit=new Hit{Position=p};
        if(hit.Boundary)return true;
        while(hit.Processed+1<path.Count)
        {
            int i=hit.Processed++;
            if(Crosses(p,path[i],path[i+1],ref hit.Inside))
            {
                hit.Boundary=true;
                return true;
            }
        }
        bool inside=hit.Inside;
        return Crosses(p,path[^1],path[0],ref inside)||inside;
    }
}
