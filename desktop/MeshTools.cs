namespace PointStudio;

// The draft is a planar graph. A line can exist without a triangle, and a
// point can have no neighbours until the user finishes drawing.
internal static partial class MeshTools
{
    private const double Eps=1e-6;
    internal readonly record struct Edge
    {
        public readonly int A,B;
        public Edge(int a,int b){A=Math.Min(a,b);B=Math.Max(a,b);}
        public bool Has(int v)=>v==A||v==B;
        public int Other(int v)=>v==A?B:A;
    }

    internal static HashSet<Edge> Edges(MeshData mesh)
    {
        var edges=new HashSet<Edge>();
        foreach(var face in mesh.Triangles)
            for(int i=0;i<3;i++)edges.Add(new(face[i],face[(i+1)%3]));
        return edges;
    }

    internal static double Dist2(double[] p,double[] q)
    {
        var dx=q[0]-p[0];var dy=q[1]-p[1];
        return dx*dx+dy*dy;
    }
    // Match the engine's 10 degree minimum-angle preview warning.
    internal static bool ThinFace(double[][] points,int[] face)
    {
        for(int i=0;i<3;i++)
        {
            var a=points[face[i]];var b=points[face[(i+1)%3]];var c=points[face[(i+2)%3]];
            double dot=(b[0]-a[0])*(c[0]-a[0])+(b[1]-a[1])*(c[1]-a[1]);
            if(Math.Atan2(Math.Abs(Cross(a,b,c)),dot)<Math.PI/18)return true;
        }
        return false;
    }
    internal static int Nearest(double[][] points,double[] cursor,double radiusSquared)
    {
        int found=-1;
        for(int i=0;i<points.Length;i++)
        {
            double dist=Dist2(cursor,points[i]);
            if(dist<=radiusSquared){radiusSquared=dist;found=i;}
        }
        return found;
    }
    internal static double[] Project(double[] p,double[] a,double[] b)
    {
        double dx=b[0]-a[0],dy=b[1]-a[1];
        double t=Math.Clamp(((p[0]-a[0])*dx+(p[1]-a[1])*dy)/Math.Max(1e-16,dx*dx+dy*dy),0,1);
        return [a[0]+t*dx,a[1]+t*dy];
    }
    private static double Cross(double[] a,double[] b,double[] c)
        =>(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
    private static bool OnSegment(double[] p,double[] a,double[] b)
        =>p[0]>=Math.Min(a[0],b[0])-Eps&&p[0]<=Math.Max(a[0],b[0])+Eps&&
          p[1]>=Math.Min(a[1],b[1])-Eps&&p[1]<=Math.Max(a[1],b[1])+Eps&&
          Math.Abs(Cross(a,b,p))<=Eps;

    private static void CheckPoint(double[][] points,int except,double[] p)
    {
        for(int i=0;i<points.Length;i++)
            if(i!=except&&Dist2(p,points[i])<=Eps)
                throw new InvalidOperationException("A vertex already exists here.");
    }

    // A segment may share an endpoint, but may not run through a third
    // vertex. The latter also rules out collinear overlaps at shared ends.
    private static string? SegmentError(MeshGraph m,int start,int end,double[] a,double[] b,Edge? replacing=null)
    {
        var p=m.Points;
        for(int i=0;i<p.Length;i++)
            if(i!=start&&i!=end&&OnSegment(p[i],a,b))
                return "An edge would pass through another vertex. Connect in segments.";
        foreach(var e in m.Lines)
        {
            if(e==replacing||e.Has(start)||e.Has(end))continue;
            var c=p[e.A];var d=p[e.B];
            if(Cross(a,b,c)*Cross(a,b,d)<0&&Cross(c,d,a)*Cross(c,d,b)<0)
                return "That edge would cross an existing edge. Choose other points.";
        }
        return null;
    }
    internal static string? ConnectionError(MeshGraph m,int start,int end,Edge? replacing=null)
    {
        if(start==end)return "Choose two different vertices.";
        if(m.Lines.Contains(new(start,end)))return "Already connected.";
        return SegmentError(m,start,end,m.Points[start],m.Points[end],replacing);
    }
    internal static void Connect(MeshGraph m,int a,int b)
    {
        if(ConnectionError(m,a,b) is string error)throw new InvalidOperationException(error);
        m.Lines.Add(new(a,b));
        m.Removed.Remove(new(a,b));
    }

    internal static void RemoveEdge(MeshGraph m,Edge edge)
    {
        if(!m.Lines.Remove(edge))throw new InvalidOperationException("Choose an existing edge.");
        m.Removed.Add(edge);
    }

    // In continuous drawing, inserting an endpoint and adding its connecting
    // line are one edit. Splitting an incident line already makes this link.
    internal static void Extend(MeshGraph m,int previous,double[] cursor,Edge? snap)
    {
        int added=m.Points.Length;
        Insert(m,cursor,snap);
        if(previous>=0&&!m.Lines.Contains(new(previous,added)))Connect(m,previous,added);
    }

    internal static string? ExtensionError(MeshGraph m,int previous,double[] point,Edge? split)
    {
        if(m.Points.Any(p=>Dist2(point,p)<=Eps))return "A vertex already exists here.";
        if(previous<0||split?.Has(previous)==true)return null;
        return SegmentError(m,previous,-1,m.Points[previous],point,split);
    }

    internal static bool MoveAllowed(MeshGraph m,int v,double[] next)
    {
        if(m.Locked.Contains(v))return false;
        var p=m.Points;
        for(int i=0;i<p.Length;i++)
            if(i!=v&&Dist2(p[i],next)<=Eps)return false;
        foreach(var edge in m.Lines)
        {
            if(edge.Has(v))
            {
                int to=edge.Other(v);
                if(SegmentError(m,v,to,next,p[to])!=null)return false;
            }
            else
            {
                var a=p[edge.A];var b=p[edge.B];
                if(OnSegment(next,a,b))return false;
                if(m.Lines.Contains(new(v,edge.A))&&m.Lines.Contains(new(v,edge.B))&&
                   Cross(a,b,p[v])*Cross(a,b,next)<=0)return false;
            }
        }
        return true;
    }
    internal static void Move(MeshGraph m,int v,double[] next)
    {
        if(m.Locked.Contains(v))throw new InvalidOperationException(LockedMessage);
        if(!MoveAllowed(m,v,next))throw new InvalidOperationException("Move reverted because of overlapping vertices or intersecting edges.");
        m.Points[v]=next;
    }

    internal static void Insert(MeshGraph m,double[] cursor,Edge? snap)
    {
        int n=m.Points.Length;
        if(n>=32767)throw new InvalidOperationException("Vertex limit reached.");
        var p=m.Points;
        if(snap==null)
            foreach(var e in m.Lines)
                if(OnSegment(cursor,p[e.A],p[e.B])){snap=e;break;}
        var point=snap is Edge edge ? Project(cursor,p[edge.A],p[edge.B]):cursor;
        CheckPoint(p,-1,point);
        if(snap is Edge split)
        {
            m.Lines.Remove(split);
            m.Lines.Add(new(split.A,n));m.Lines.Add(new(n,split.B));
        }
        m.Points=[..p,point];
    }
    internal const string LockedMessage="Unlock locked vertices or deselect them first.";
    internal static void Delete(MeshGraph m,int v)=>DeleteMany(m,[v]);

    internal static int[] DeleteMany(MeshGraph m,IReadOnlyCollection<int> vertices)
    {
        if(m.Locked.Overlaps(vertices))throw new InvalidOperationException(LockedMessage);
        var map=new int[m.Points.Length];
        foreach(int i in vertices)map[i]=-1;
        var kept=new List<double[]>(map.Length);
        for(int i=0;i<map.Length;i++)
        {
            if(map[i]<0)continue;
            map[i]=kept.Count;
            kept.Add(m.Points[i]);
        }
        HashSet<Edge> Remap(HashSet<Edge> edges)
        {
            var result=new HashSet<Edge>();
            foreach(var e in edges)
                if(map[e.A]>=0&&map[e.B]>=0)result.Add(new(map[e.A],map[e.B]));
            return result;
        }
        m.Lines=Remap(m.Lines);
        m.Removed=Remap(m.Removed);
        m.Locked=m.Locked.Select(i=>map[i]).ToHashSet();
        m.Points=kept.ToArray();
        return map;
    }

    // Check the final positions together. Moving one point at a time could
    // falsely reject a translation into another selected point's old position.
    internal static void Translate(MeshGraph m,IReadOnlySet<int> selection,double dx,double dy)
    {
        if(selection.Count==0)return;
        if(m.Locked.Overlaps(selection))throw new InvalidOperationException(LockedMessage);
        var positions=(double[][])m.Points.Clone();
        foreach(int i in selection)positions[i]=[m.Points[i][0]+dx,m.Points[i][1]+dy];
        if(selection.Count==positions.Length)m.Points=positions;
        else ApplyPositions(m,positions);
    }

    // Mirrored groups can have three different displacements in one face.
    // Check the final winding once per triangle, then the full line drawing.
    private static void ApplyPositions(MeshGraph m,double[][] positions)
    {
        const string invalid="Move reverted to prevent overlaps, crossings or flipped faces.";
        var original=m.Points;
        var higher=new List<int>?[original.Length];
        foreach(var e in m.Lines)(higher[e.A]??=[]).Add(e.B);
        foreach(var e in m.Lines)
        {
            if(higher[e.B]==null)continue;
            int a=e.A,b=e.B;
            if(higher[a]!.Count>higher[b]!.Count)(a,b)=(b,a);
            foreach(int v in higher[a]!)
            {
                if(v<=e.B||!m.Lines.Contains(new(b,v)))continue;
                if(Cross(original[e.A],original[e.B],original[v])*Cross(positions[e.A],positions[e.B],positions[v])<=0)
                    throw new InvalidOperationException(invalid);
            }
        }
        if(HasCollisions(positions,m.Lines))throw new InvalidOperationException(invalid);
        m.Points=positions;
    }

    // Sweep overlapping boxes, including isolated points and edges of the
    // unfinished drawing. This runs on release, not for every pointer event.
    private static bool HasCollisions(double[][] points,HashSet<Edge> edges)
    {
        const double gap=.001; // same squared tolerance as CheckPoint
        var items=new List<(double Left,double Right,double Low,double High,Edge Pair)>(points.Length+edges.Count);
        void Add(Edge e)
        {
            var a=points[e.A];var b=points[e.B];
            items.Add((Math.Min(a[0],b[0]),Math.Max(a[0],b[0]),Math.Min(a[1],b[1]),Math.Max(a[1],b[1]),e));
        }
        foreach(var e in edges)Add(e);
        for(int i=0;i<points.Length;i++)Add(new(i,i));
        items.Sort((a,b)=>a.Left.CompareTo(b.Left));
        var active=new List<int>();
        for(int i=0;i<items.Count;i++)
        {
            var current=items[i];
            var e=current.Pair;
            var a=points[e.A];var b=points[e.B];
            for(int j=active.Count-1;j>=0;j--)
            {
                var other=items[active[j]];
                if(other.Right+gap<current.Left)
                {
                    active[j]=active[^1];active.RemoveAt(active.Count-1);continue;
                }
                if(other.High+gap<current.Low||current.High+gap<other.Low)continue;
                var f=other.Pair;
                if(f.Has(e.A)||f.Has(e.B))continue;
                var c=points[f.A];var d=points[f.B];
                if(e.A==e.B&&f.A==f.B){if(Dist2(a,c)<=Eps)return true;}
                else if(e.A==e.B){if(OnSegment(a,c,d))return true;}
                else if(f.A==f.B){if(OnSegment(c,a,b))return true;}
                else if(Cross(a,b,c)*Cross(a,b,d)<0&&Cross(c,d,a)*Cross(c,d,b)<0)return true;
            }
            active.Add(i);
        }
        return false;
    }

    // The nearest ray on a given side at each endpoint must reach the same
    // vertex. This keeps Flip local even if other parts are unfinished.
    private static int NextRay(MeshGraph m,int from,int to,int side)
    {
        var a=m.Points[from];var b=m.Points[to];
        int result=-1;
        double best=Math.PI;
        foreach(var e in m.Lines)
        {
            if(!e.Has(from))continue;
            int i=e.Other(from);
            var p=m.Points[i];
            double cross=side*Cross(a,b,p);
            if(cross<=Eps)continue;
            double angle=Math.Atan2(cross,(b[0]-a[0])*(p[0]-a[0])+(b[1]-a[1])*(p[1]-a[1]));
            if(angle<best){best=angle;result=i;}
        }
        return result;
    }
    internal static Edge Flip(MeshGraph m,Edge e)
    {
        int a=e.A,b=e.B;
        int u=NextRay(m,a,b,1),v=NextRay(m,a,b,-1);
        if(u<0||v<0||u!=NextRay(m,b,a,-1)||v!=NextRay(m,b,a,1))
            throw new InvalidOperationException("Choose a shared interior edge.");
        var p=m.Points;
        if(Cross(p[u],p[v],p[a])*Cross(p[u],p[v],p[b])>=0)
            throw new InvalidOperationException("These triangles do not form a convex quadrilateral.");
        if(ConnectionError(m,u,v,e) is string error)throw new InvalidOperationException(error);
        var replacement=new Edge(u,v);
        m.Lines.Remove(e);m.Lines.Add(replacement);m.Removed.Remove(replacement);
        return replacement;
    }

    // A bridge does not bound a face, even when both ends have degree >= 2.
    // Iterative DFS avoids overflowing the stack on long, thin outlines.
    internal sealed class Closure
    {
        public readonly HashSet<Edge> Bridges=[];
        public readonly bool[] Open;
        public readonly int OpenCount;
        public readonly string? Problem;

        public Closure(MeshGraph mesh)
        {
            int n=mesh.Points.Length;
            var neighbours=new List<int>[n];
            for(int i=0;i<n;i++)neighbours[i]=[];
            foreach(var e in mesh.Lines)
            {
                neighbours[e.A].Add(e.B);
                neighbours[e.B].Add(e.A);
            }
            Open=Array.ConvertAll(neighbours,row=>row.Count<2);
            OpenCount=Open.Count(v=>v);
            var order=new int[n];var low=new int[n];var next=new int[n];
            int time=0;
            var stack=new Stack<(int Vertex,int Parent)>();
            for(int root=0;root<n;root++)
            {
                if(order[root]!=0)continue;
                order[root]=low[root]=++time;
                stack.Push((root,-1));
                while(stack.TryPeek(out var step))
                {
                    var (v,parent)=step;
                    if(next[v]<neighbours[v].Count)
                    {
                        int u=neighbours[v][next[v]++];
                        if(u==parent)continue;
                        if(order[u]!=0)low[v]=Math.Min(low[v],order[u]);
                        else
                        {
                            order[u]=low[u]=++time;
                            stack.Push((u,v));
                        }
                        continue;
                    }
                    stack.Pop();
                    if(parent<0)continue;
                    low[parent]=Math.Min(low[parent],low[v]);
                    if(low[v]>order[parent])Bridges.Add(new(v,parent));
                }
            }
            Problem=n<3?"At least three points are needed to close a mesh.":
                OpenCount>0?$"{OpenCount} open vertices in red. Connect each to at least two other vertices.":
                Bridges.Count>0?$"{Bridges.Count} red edges need more connections to form faces.":null;
        }
    }
}
