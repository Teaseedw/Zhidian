namespace PointStudio;

// Pair by source coordinates, independent of zoom and current screen snapping.
// A map belongs to one immutable draft version, never to a saved project.
internal sealed class MeshMirror
{
    public int Axis {get;}
    public double Center {get;}
    private readonly int[] pairs;
    private const double Tolerance=.02;
    public MeshMirror(double[][] points,int axis,double center)
    {
        Axis=axis;Center=center;
        var cells=new Dictionary<(long,long),List<int>>();
        long Cell(double x)=>(long)Math.Floor(x/Tolerance);
        for(int i=0;i<points.Length;i++)
        {
            var p=points[i];
            var key=(Cell(p[0]),Cell(p[1]));
            if(!cells.TryGetValue(key,out var row))cells[key]=row=[];
            row.Add(i);
        }
        var nearest=new int[points.Length];
        for(int i=0;i<points.Length;i++)
        {
            var target=Reflect(points[i]);
            long x=Cell(target[0]),y=Cell(target[1]);
            double best=Tolerance*Tolerance;
            nearest[i]=-1;
            for(long a=x-1;a<=x+1;a++)
                for(long b=y-1;b<=y+1;b++)
                    if(cells.TryGetValue((a,b),out var candidates))
                        foreach(int j in candidates)
                        {
                            double d=MeshTools.Dist2(target,points[j]);
                            if(d<best){best=d;nearest[i]=j;}
                        }
        }
        pairs=(int[])nearest.Clone();
        for(int i=0;i<pairs.Length;i++)
            if(nearest[i]<0||nearest[nearest[i]]!=i)pairs[i]=-1;
    }

    public double[] Reflect(double[] p)=>Axis==0?[2*Center-p[0],p[1]]:[p[0],2*Center-p[1]];
    public int FindPartner(int i)=>pairs[i];
    public int Partner(int i)=>pairs[i]>=0?pairs[i]:
        throw new InvalidOperationException("No mirrored vertex. Adjust the axis or disable mirroring.");
    public MeshTools.Edge OtherEdge(MeshTools.Edge edge)=>new(Partner(edge.A),Partner(edge.B));
    public MeshTools.Edge? MatchingSplit(MeshGraph m,MeshTools.Edge? edge)
    {
        if(edge is not MeshTools.Edge e||pairs[e.A]<0||pairs[e.B]<0)return null;
        var other=OtherEdge(e);
        return other!=edge&&m.Lines.Contains(other)?other:null;
    }

    // An almost parallel edge can meet the axis far from the cursor. Only
    // offer the intersection if it is also within the screen snap radius.
    public double[] SnapToAxis(MeshGraph m,double[] point,MeshTools.Edge? edge,double radius)
    {
        if(Math.Abs(point[Axis]-Center)>radius)return point;
        var target=(double[])point.Clone();
        target[Axis]=Center;
        if(edge is MeshTools.Edge e)
        {
            var a=m.Points[e.A];var b=m.Points[e.B];
            if((a[Axis]-Center)*(b[Axis]-Center)>=0)return point;
            double t=(Center-a[Axis])/(b[Axis]-a[Axis]);
            target[1-Axis]=a[1-Axis]+t*(b[1-Axis]-a[1-Axis]);
            if(MeshTools.Dist2(point,target)>radius*radius)return point;
        }
        return target;
    }

    public HashSet<int> Expand(IEnumerable<int> selection)
    {
        var both=new HashSet<int>();
        foreach(int i in selection){both.Add(i);both.Add(Partner(i));}
        return both;
    }

    // Resolve both sides only once at drag start. If a box contains both
    // partners, the side under the pointer follows the pointer.
    public Dictionary<int,int> Directions(MeshGraph m,IReadOnlySet<int> selection,int anchor)
    {
        var result=new Dictionary<int,int>();
        foreach(int i in selection)
        {
            if(result.ContainsKey(i))continue;
            int j=Partner(i);
            if(m.Locked.Contains(i)||m.Locked.Contains(j))throw new InvalidOperationException(MeshTools.LockedMessage);
            if(i==j){result[i]=0;continue;}
            bool opposite=selection.Contains(j)&&(m.Points[i][Axis]-Center)*(m.Points[anchor][Axis]-Center)<0;
            result[i]=opposite?-1:1;
            result[j]=-result[i];
        }
        return result;
    }
}

internal static partial class MeshTools
{
    internal static void MoveMirrored(MeshGraph m,MeshMirror mirror,Dictionary<int,int> directions,double dx,double dy)
    {
        var next=(double[][])m.Points.Clone();
        foreach(var (i,sign) in directions)
        {
            if(m.Locked.Contains(i))throw new InvalidOperationException(LockedMessage);
            var p=m.Points[i];
            next[i]=[p[0]+(mirror.Axis==0?sign*dx:dx),p[1]+(mirror.Axis==1?sign*dy:dy)];
            if(sign!=0&&(p[mirror.Axis]-mirror.Center)*(next[i][mirror.Axis]-mirror.Center)<=0)
                throw new InvalidOperationException("Mirrored vertices cannot cross the axis.");
        }
        ApplyPositions(m,next);
    }

    internal static bool MirrorStrokeAllowed(MeshGraph m,MeshMirror mirror,int previous,int target,double[] point,Edge? split)
    {
        int start=mirror.FindPartner(previous);
        if(start<0)return false;
        int axis=mirror.Axis;
        // Crossing the axis crosses the reflected stroke unless the new
        // line connects a pair of partners, in which case it is shared.
        if(start!=previous&&target!=start&&
           (m.Points[previous][axis]-mirror.Center)*(point[axis]-mirror.Center)<0)return false;
        if(target>=0)
        {
            int end=mirror.FindPartner(target);
            return end>=0&&(m.Lines.Contains(new(start,end))||ConnectionError(m,start,end)==null);
        }
        var reflected=mirror.Reflect(point);
        int existing=Nearest(m.Points,reflected,Eps);
        if(existing>=0)return m.Lines.Contains(new(start,existing))||ConnectionError(m,start,existing)==null;
        var other=mirror.MatchingSplit(m,split);
        if(other==null&&split is Edge e&&OnSegment(reflected,m.Points[e.A],m.Points[e.B]))other=e;
        return ExtensionError(m,start,reflected,other)==null;
    }

    internal static void DrawPoint(MeshGraph m,MeshMirror? mirror,int previous,double[] point,Edge? snap)
    {
        if(mirror==null){Extend(m,previous,point,snap);return;}
        int from=previous<0?-1:mirror.Partner(previous);
        int a=m.Points.Length;
        Insert(m,point,snap);
        var reflected=mirror.Reflect(m.Points[a]);
        int b=Nearest(m.Points,reflected,Eps);
        if(b<0)
        {
            b=m.Points.Length;
            Insert(m,reflected,mirror.MatchingSplit(m,snap));
        }
        if(previous<0)return;
        if(!m.Lines.Contains(new(previous,a)))Connect(m,previous,a);
        if(!m.Lines.Contains(new(from,b)))Connect(m,from,b);
    }

    internal static void DrawLine(MeshGraph m,MeshMirror? mirror,int a,int b)
    {
        Connect(m,a,b);
        if(mirror==null)return;
        var other=mirror.OtherEdge(new(a,b));
        if(!m.Lines.Contains(other))Connect(m,other.A,other.B);
    }

    internal static void EditEdge(MeshGraph m,MeshMirror? mirror,Edge edge,bool erase)
    {
        var other=mirror?.OtherEdge(edge)??edge;
        if(!m.Lines.Contains(other))throw new InvalidOperationException("No mirrored edge. Adjust the axis or disable mirroring.");
        if(erase)
        {
            RemoveEdge(m,edge);
            if(other!=edge)RemoveEdge(m,other);
            return;
        }
        var first=Flip(m,edge);
        var second=other==edge?first:Flip(m,other);
        if(mirror!=null&&mirror.OtherEdge(first)!=second)
            throw new InvalidOperationException("Cannot flip both edges on asymmetric triangles.");
    }
}
