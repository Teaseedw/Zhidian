namespace PointStudio;

// Local edits preserve every face outside the one-ring being changed. Coordinates
// remain in original source pixels (including vertices outside the image).
internal static class MeshTools
{
    const double Eps=1e-6;
    internal readonly record struct Edge
    {
        public readonly int A, B;
        public Edge(int a,int b) { A=Math.Min(a,b); B=Math.Max(a,b); }
        public bool Has(int v)=>v==A||v==B;
    }

    internal static Dictionary<Edge,int> Edges(MeshData mesh)
    {
        var edges=new Dictionary<Edge,int>();
        foreach(var f in mesh.Triangles)
            for(int k=0;k<3;k++)
            {
                var edge=new Edge(f[k],f[(k+1)%3]);
                edges[edge]=edges.GetValueOrDefault(edge)+1;
            }
        return edges;
    }
    internal static double Dist2(double[] p,double[] q)
    {
        var dx=q[0]-p[0];var dy=q[1]-p[1];
        return dx*dx+dy*dy;
    }
    internal static double[] Project(double[] p,double[] a,double[] b)
    {
        double dx=b[0]-a[0],dy=b[1]-a[1];
        double t=Math.Clamp(((p[0]-a[0])*dx+(p[1]-a[1])*dy)/Math.Max(1e-16,dx*dx+dy*dy),0,1);
        return [a[0]+t*dx,a[1]+t*dy];
    }
    private static double Cross(double[] a,double[] b,double[] c)
        =>(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
    private static bool Inside(double[] p,double[] a,double[] b,double[] c)
        =>Cross(a,b,p)>=-Eps&&Cross(b,c,p)>=-Eps&&Cross(c,a,p)>=-Eps;
    private static bool Between(double[] p,double[] a,double[] b)
        =>p[0]>=Math.Min(a[0],b[0])-Eps&&p[0]<=Math.Max(a[0],b[0])+Eps&&
          p[1]>=Math.Min(a[1],b[1])-Eps&&p[1]<=Math.Max(a[1],b[1])+Eps;
    private static bool Intersects(double[] a,double[] b,double[] c,double[] d)
    {
        if(Math.Max(a[0],b[0])+Eps<Math.Min(c[0],d[0])||Math.Max(c[0],d[0])+Eps<Math.Min(a[0],b[0])||
           Math.Max(a[1],b[1])+Eps<Math.Min(c[1],d[1])||Math.Max(c[1],d[1])+Eps<Math.Min(a[1],b[1]))return false;
        double ac=Cross(a,b,c),ad=Cross(a,b,d),ca=Cross(c,d,a),cb=Cross(c,d,b);
        return (ac*ad<0&&ca*cb<0) ||
            (Math.Abs(ac)<Eps&&Between(c,a,b)) || (Math.Abs(ad)<Eps&&Between(d,a,b)) ||
            (Math.Abs(ca)<Eps&&Between(a,c,d)) || (Math.Abs(cb)<Eps&&Between(b,c,d));
    }
    private static void CheckEdges(double[][] points,Dictionary<Edge,int> edges,IEnumerable<Edge> changed)
    {
        foreach(var e in changed)
        {
            var a=points[e.A];var b=points[e.B];
            foreach(var f in edges.Keys)
            {
                if(f.Has(e.A)||f.Has(e.B))continue;
                if(Intersects(a,b,points[f.A],points[f.B]))throw new InvalidOperationException("会与其他网格边相交，请调整位置。");
            }
        }
    }
    private static void Require(bool pass,string message)
    {
        if(!pass)throw new InvalidOperationException(message);
    }
    private static void CheckPoint(double[][] points,int except,double[] p)
    {
        for(int k=0;k<points.Length;k++)
            Require(k==except||Dist2(p,points[k])>Eps,"和已有点重合，请换个位置。");
    }
    internal static bool MoveAllowed(MeshData m,int v,double[] next)
    {
        foreach(var f in m.Triangles)
        {
            int i=Array.IndexOf(f,v);
            if(i>=0&&Cross(next,m.Points[f[(i+1)%3]],m.Points[f[(i+2)%3]])<=Eps)return false;
        }
        return true;
    }
    // Edits are made to private history candidates only. Invalid candidates
    // are discarded and never replace the current snapshot.
    internal static void Move(MeshData m,int v,double[] next)
    {
        CheckPoint(m.Points,v,next);
        Require(MoveAllowed(m,v,next),"移动后有三角形翻转或压平，已还原该点。");
        m.Points[v]=next;
        var edges=Edges(m);
        CheckEdges(m.Points,edges,edges.Keys.Where(e=>e.Has(v)));
    }
    internal static void Insert(MeshData m,double[] cursor,Edge? snap)
    {
        int n=m.Points.Length;
        Require(n<32767,"此层已达到顶点上限。");
        var p=m.Points;
        var pixel=snap is Edge edge ? Project(cursor,p[edge.A],p[edge.B]):cursor;
        CheckPoint(p,-1,pixel);
        var faces=new List<int[]>(m.Triangles.Length+2);
        int found=0;
        foreach(var f in m.Triangles)
        {
            int i=0;
            if(snap.HasValue)
            {
                while(i<3&&new Edge(f[i],f[(i+1)%3])!=snap.Value)i++;
                if(i==3){faces.Add(f);continue;}
            }
            else if(!Inside(pixel,p[f[0]],p[f[1]],p[f[2]])){faces.Add(f);continue;}
            found++;
            int a=f[i],b=f[(i+1)%3],c=f[(i+2)%3];
            Require(Cross(p[a],pixel,p[c])>Eps&&Cross(pixel,p[b],p[c])>Eps,
                "离顶点太近，放大后重试。");
            faces.Add([a,n,c]);faces.Add([n,b,c]);
            if(snap==null)
            {
                Require(Cross(p[a],p[b],pixel)>Eps,"请直接点击连线加点。");
                faces.Add([a,b,n]);
            }
        }
        Require(found>0,"请在已有三角面内或连线上加点。");
        Require(found<=(snap.HasValue?2:1),"加点处有重叠的三角面。");
        m.Points=[..p,pixel];
        m.Triangles=faces.ToArray();
    }
    internal static void Flip(MeshData m,Edge e)
    {
        int ab=-1,ba=-1,u=-1,v=-1;
        for(int k=0;k<m.Triangles.Length;k++)
        {
            var f=m.Triangles[k];
            for(int i=0;i<3;i++)
            {
                if(f[i]==e.A&&f[(i+1)%3]==e.B){ab=k;u=f[(i+2)%3];}
                if(f[i]==e.B&&f[(i+1)%3]==e.A){ba=k;v=f[(i+2)%3];}
            }
        }
        Require(ab>=0&&ba>=0,"请选择两个三角形共用的内部连线。");
        var p=m.Points;
        Require(Cross(p[u],p[v],p[e.B])>Eps&&Cross(p[v],p[u],p[e.A])>Eps,
            "这两个三角形无法组成凸四边形，换边会翻面。");
        Require(!Edges(m).ContainsKey(new Edge(u,v)),"另一条对角线已经存在。");
        m.Triangles[ab]=[u,v,e.B];m.Triangles[ba]=[v,u,e.A];
    }
    // Follow oriented opposite edges around the removed vertex. An outer
    // vertex has an open fan. An interior vertex has a closed fan.
    internal static void Delete(MeshData m,int v)
    {
        Require(m.Points.Length>3,"至少需要保留三个点。");
        var next=new Dictionary<int,int>();
        var incoming=new HashSet<int>();
        var keep=new List<int[]>();
        const string badFan="此处连接了多个网格或无法闭合，请保留这个点。";
        foreach(var f in m.Triangles)
        {
            int i=Array.IndexOf(f,v);
            if(i<0){keep.Add(f);continue;}
            int a=f[(i+1)%3],b=f[(i+2)%3];
            Require(next.TryAdd(a,b)&&incoming.Add(b),badFan);
        }
        var start=next.Keys.Where(k=>!incoming.Contains(k)).ToArray();
        Require(next.Count>0&&start.Length<=1,badFan);
        int at=start.Length==0 ? next.Keys.First():start[0];
        var ring=new List<int>{at};
        while(next.Remove(at,out int b))
        {
            if(b==ring[0])break;
            ring.Add(b);at=b;
        }
        Require(next.Count==0,badFan);
        var fresh=new HashSet<Edge>();
        void Add(int a,int b,int c)
        {
            keep.Add([a,b,c]);
            fresh.Add(new(a,b));fresh.Add(new(b,c));fresh.Add(new(c,a));
        }
        // Clip the best-shaped eligible ear first to avoid long slivers.
        var p=m.Points;
        while(ring.Count>=3)
        {
            int n=ring.Count,best=-1;
            double score=0;
            for(int j=0;j<n;j++)
            {
                int a=ring[(j+n-1)%n],b=ring[j],c=ring[(j+1)%n];
                var area=Cross(p[a],p[b],p[c]);
                if(area<=Eps)continue;
                double q=area/(Dist2(p[a],p[b])+Dist2(p[b],p[c])+Dist2(p[c],p[a]));
                if(q<=score)continue;
                if(ring.Any(k=>k!=a&&k!=b&&k!=c&&Inside(p[k],p[a],p[b],p[c])))continue;
                best=j;score=q;
            }
            Require(best>=0,"删除后无法补齐邻近三角面，请先移动该点。");
            Add(ring[(best+n-1)%n],ring[best],ring[(best+1)%n]);
            ring.RemoveAt(best);
        }
        var used=new bool[p.Length];
        var indices=new HashSet<(int,int)>();
        foreach(var face in keep)
        {
            for(int j=0;j<3;j++)
            {
                used[face[j]]=true;
                Require(indices.Add((face[j],face[(j+1)%3])),"删点会使三角面重叠。");
            }
        }
        Require(used.Count(k=>!k)==1,"删点会留下孤点或消除一整块网格。");
        m.Triangles=keep.ToArray();
        CheckEdges(p,Edges(m),fresh);
        foreach(var f in m.Triangles)for(int i=0;i<3;i++)if(f[i]>v)f[i]--;
        m.Points=p.Where((_,i)=>i!=v).ToArray();
    }
}
