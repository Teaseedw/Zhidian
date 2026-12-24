namespace PointStudio;

internal static partial class MeshTools
{
    // Walk each directed edge once, always taking the previous ray in angular
    // order. This finds bounded cells, including polygons after manual erasure.
    private static List<int[]> SelectedFaces(MeshGraph m,IReadOnlySet<int> selection,MeshMirror? mirror)
    {
        var p=m.Points;
        var rays=new Dictionary<int,List<int>>();
        var reflected=mirror==null?null:selection.Select(mirror.Partner).ToHashSet();
        bool Include(int v)=>selection.Contains(v)||reflected?.Contains(v)==true;
        void Ray(int a,int b)
        {
            if(!Include(a))return;
            if(!rays.TryGetValue(a,out var list))rays[a]=list=[];
            list.Add(b);
        }
        foreach(var edge in m.Lines){Ray(edge.A,edge.B);Ray(edge.B,edge.A);}
        var next=new Dictionary<(int,int),int>();
        foreach(var (v,list) in rays)
        {
            double Angle(int i)=>Math.Atan2(p[i][1]-p[v][1],p[i][0]-p[v][0]);
            list.Sort((a,b)=>Angle(a).CompareTo(Angle(b)));
            for(int i=0;i<list.Count;i++)next[(list[i],v)]=list[(i+list.Count-1)%list.Count];
        }
        var faces=new List<int[]>();
        var seen=new HashSet<(int,int)>();
        foreach(var start in next.Keys)
        {
            var side=start;
            if(seen.Contains(side))continue;
            var face=new List<int>();
            double area=0;
            while(next.TryGetValue(side,out int c)&&seen.Add(side))
            {
                var (a,b)=side;
                face.Add(a);
                area+=p[a][0]*p[b][1]-p[a][1]*p[b][0];
                side=(b,c);
            }
            if(side!=start||area<=Eps||face.Count<3||face.Distinct().Count()!=face.Count)continue;
            if(!face.All(selection.Contains)&&(reflected==null||!face.All(reflected.Contains)))continue;
            faces.Add(face.ToArray());
        }
        if(faces.Count==0)throw new InvalidOperationException("Select at least one entire closed face including all boundary vertices.");
        // A reflected face must follow the same boundary in reverse.
        if(mirror!=null)
            foreach(var face in faces)
                for(int i=0;i<face.Length;i++)
                {
                    int a=mirror.Partner(face[i]),b=mirror.Partner(face[(i+1)%face.Length]);
                    int c=mirror.Partner(face[(i+2)%face.Length]);
                    if(!next.TryGetValue((c,b),out int turn)||turn!=a)
                        throw new InvalidOperationException("Asymmetric faces. Adjust the edges or disable mirroring.");
                }
        return faces;
    }

    internal static void Relax(MeshGraph m,IReadOnlySet<int> selection,MeshMirror? mirror=null)
    {
        var faces=SelectedFaces(m,selection,mirror);
        RelaxInterior(m,InteriorNeighbours(m,faces,mirror));
    }

    // Draft versions are immutable. Keep the selected version and its indices
    // for all slider positions, including later drags on the same selection.
    internal sealed class DensitySelection
    {
        private readonly MeshGraph original;
        private readonly HashSet<int> selection;
        private readonly MeshMirror? mirror;
        private readonly List<int[]> faces;
        private readonly Dictionary<int,List<int>> interior;
        private readonly List<int[][]> groups=[];
        public int OriginalCount=>original.Points.Length;

        public DensitySelection(MeshGraph m,IReadOnlySet<int> selected,MeshMirror? symmetry=null)
        {
            original=m;
            selection=new(selected);
            mirror=symmetry;
            faces=SelectedFaces(m,selection,mirror);
            interior=InteriorNeighbours(m,faces,mirror);

            // Fill larger cells first. A face and its reflection are one step.
            double Area(int[] face)
            {
                double total=0;
                for(int i=1;i+1<face.Length;i++)
                    total+=Cross(m.Points[face[0]],m.Points[face[i]],m.Points[face[i+1]]);
                return total;
            }
            var ordered=faces.OrderByDescending(Area);
            if(mirror==null)
            {
                foreach(var face in ordered)groups.Add([face]);
                return;
            }
            var sides=new Dictionary<(int,int),int[]>();
            foreach(var face in faces)
                for(int i=0;i<face.Length;i++)sides[(face[i],face[(i+1)%face.Length])]=face;
            var paired=new HashSet<int[]>();
            foreach(var face in ordered)
            {
                if(!paired.Add(face))continue;
                var key=(mirror.Partner(face[1]),mirror.Partner(face[0]));
                if(!sides.TryGetValue(key,out var other))
                    throw new InvalidOperationException("No matching face. Adjust the selection or disable mirroring.");
                groups.Add(paired.Add(other)?[face,other]:[face]);
            }
        }

        // Adjacent slider positions often resolve to the same operation
        // on small selections. Negative targets count removable vertices.
        public int Target(int amount)
        {
            if(amount is <-100 or >100)throw new ArgumentOutOfRangeException(nameof(amount));
            int count=amount>0?groups.Count:interior.Count;
            return Math.Sign(amount)*Math.Max(1,(Math.Abs(amount)*count+50)/100);
        }

        public (MeshGraph Mesh,HashSet<int> Selected) At(int amount)
        {
            int target=Target(amount);
            var m=original.Clone();
            var selected=new HashSet<int>(selection);
            if(target==0)return (m,selected);
            if(target>0)
            {
                var picked=groups.Take(target).SelectMany(group=>group).ToList();
                RefineFaces(m,picked);
                for(int i=OriginalCount;i<m.Points.Length;i++)selected.Add(i);
            }
            else
            {
                if(interior.Count==0)throw new InvalidOperationException("No removable interior points. Expand the selection or unlock points.");
                int remaining=-target;
                var cells=faces;
                var available=interior;
                var symmetry=mirror;
                while(available.Count>0)
                {
                    var map=Coarsen(m,cells,available,symmetry,remaining);
                    if(map==null)break;
                    selected=selected.Select(i=>map[i]).Where(i=>i>=0).ToHashSet();
                    remaining-=map.Length-m.Points.Length;
                    if(remaining<=0)break;
                    if(mirror!=null)symmetry=new MeshMirror(m.Points,mirror.Axis,mirror.Center);
                    cells=SelectedFaces(m,selected,symmetry);
                    available=InteriorNeighbours(m,cells,symmetry);
                }
                if(m.Points.Length==OriginalCount)
                    throw new InvalidOperationException("Cannot reduce further while preserving the boundary and deleted edges. Adjust the selection.");
                if(HasCollisions(m.Points,m.Lines))
                    throw new InvalidOperationException("Reduction would cause overlaps or crossings. Selection unchanged.");
            }
            m.TopologyChanged=true;
            return (m,selected);
        }
    }

    private static void RefineFaces(MeshGraph m,List<int[]> faces)
    {
        var p=m.Points;
        if(p.Length+faces.Count>32767)throw new InvalidOperationException("Layer vertex limit exceeded. Select a smaller area.");
        var opposite=new Dictionary<Edge,int>();
        var points=p.ToList();
        foreach(var face in faces)
        {
            int tip=points.Count;
            double[] center=[face.Average(i=>p[i][0]),face.Average(i=>p[i][1])];
            points.Add(center);
            for(int k=0;k<face.Length;k++)
            {
                int a=face[k],b=face[(k+1)%face.Length];
                if(Cross(p[a],p[b],center)<=Eps)
                    throw new InvalidOperationException("Split concave faces into convex faces before proceeding.");
                m.Lines.Add(new(a,tip));
                var edge=new Edge(a,b);
                if(opposite.TryAdd(edge,tip))continue;
                // Apply the local Delaunay test. The two triangles used by
                // each flip occupy their own wedges of the original faces.
                int other=opposite[edge];
                var u=points[other];var v=center;
                if(Cross(u,v,p[a])*Cross(u,v,p[b])>=0)continue;
                double Cot(double[] x)=>((p[a][0]-x[0])*(p[b][0]-x[0])+(p[a][1]-x[1])*(p[b][1]-x[1]))/
                    Math.Abs(Cross(p[a],p[b],x));
                if(Cot(u)+Cot(v)>=-Eps)continue;
                m.Lines.Remove(edge);
                m.Lines.Add(new(other,tip));
            }
        }
        m.Points=points.ToArray();
        if(HasCollisions(m.Points,m.Lines))
            throw new InvalidOperationException("Adding points would cause overlaps or crossings. Selection unchanged.");
    }

    // A vertex is internal only if both sides of every incident edge are selected.
    private static Dictionary<int,List<int>> InteriorNeighbours(MeshGraph m,List<int[]> faces,MeshMirror? mirror)
    {
        var seen=new HashSet<Edge>();
        var internalEdges=new HashSet<Edge>();
        foreach(var face in faces)
            for(int k=0;k<face.Length;k++)
            {
                var edge=new Edge(face[k],face[(k+1)%face.Length]);
                if(!seen.Add(edge))internalEdges.Add(edge);
            }
        var movable=internalEdges.SelectMany(e=>new[]{e.A,e.B}).ToHashSet();
        foreach(var edge in m.Lines)
            if(!internalEdges.Contains(edge)){movable.Remove(edge.A);movable.Remove(edge.B);}
        movable.ExceptWith(m.Locked);
        if(mirror!=null)movable.RemoveWhere(v=>m.Locked.Contains(mirror.Partner(v)));
        var neighbours=movable.ToDictionary(v=>v,_=>new List<int>());
        foreach(var edge in internalEdges)
        {
            if(movable.Contains(edge.A))neighbours[edge.A].Add(edge.B);
            if(movable.Contains(edge.B))neighbours[edge.B].Add(edge.A);
        }
        return neighbours;
    }

    private static void RelaxInterior(MeshGraph m,Dictionary<int,List<int>> neighbours)
    {
        if(neighbours.Count==0)throw new InvalidOperationException("No movable interior points. Select more faces or increase density.");
        var p=m.Points;
        var points=p.ToList();
        // Damped Laplacian smoothing with fixed boundary conditions.
        for(int pass=0;pass<4;pass++)
        {
            var current=points;
            points=current.ToList();
            foreach(var (v,row) in neighbours)
                points[v]=[(current[v][0]+row.Average(i=>current[i][0]))/2,
                           (current[v][1]+row.Average(i=>current[i][1]))/2];
        }
        if(neighbours.Keys.All(v=>Dist2(p[v],points[v])<=Eps))
            throw new InvalidOperationException("Points are already evenly spaced.");
        ApplyPositions(m,points.ToArray());
    }

    // Simplify independent patches in one pass. An edge on the boundary of
    // a patch stays intact, so neighbouring patches may share that edge.
    private static int[]? Coarsen(MeshGraph m,List<int[]> faces,Dictionary<int,List<int>> interior,MeshMirror? mirror,int target)
    {
        var incident=interior.Keys.ToDictionary(v=>v,_=>new List<int>());
        for(int i=0;i<faces.Count;i++)
            foreach(int v in faces[i])
                if(incident.TryGetValue(v,out var row))row.Add(i);

        var removed=new HashSet<int>();
        var used=new HashSet<int>();
        double Spacing(int v)=>interior[v].Min(i=>Dist2(m.Points[v],m.Points[i]));
        foreach(int v in interior.Keys.OrderBy(Spacing).ThenBy(i=>i))
        {
            int peer=mirror?.Partner(v)??v;
            if(peer<v||!incident.TryGetValue(peer,out var other))continue;
            var here=incident[v];
            if(used.Overlaps(here)||used.Overlaps(other))continue;
            bool joined=peer==v||here.Intersect(other).Any();
            var patch=joined&&v!=peer?here.Union(other):here;
            var fill=PatchFan(m,patch.Select(i=>faces[i]),v,joined?peer:v,mirror);
            if(fill==null)continue;
            if(mirror!=null)
            {
                var reflected=fill.Select(mirror.OtherEdge).ToArray();
                // An axis-straddling cell may have no symmetric diagonal.
                // Keep it closed and let the normal save step triangulate it.
                if(joined)fill.IntersectWith(reflected);
                else fill.UnionWith(reflected);
            }
            m.Lines.UnionWith(fill);
            used.UnionWith(here);used.UnionWith(other);
            removed.Add(v);removed.Add(peer);
            if(removed.Count>=target)break;
        }
        return removed.Count==0?null:DeleteMany(m,removed);
    }

    // Removing a vertex exposes a ring. Reconnect it to the corner that
    // maximizes the worst triangle quality without flipping any faces.
    private static HashSet<Edge>? PatchFan(MeshGraph m,IEnumerable<int[]> patch,int v,int peer,MeshMirror? mirror)
    {
        var next=new Dictionary<int,int>();
        foreach(var face in patch)
            for(int i=0;i<face.Length;i++)
            {
                int a=face[i],b=face[(i+1)%face.Length];
                if(a==v||b==v||a==peer||b==peer)continue;
                if(!next.TryAdd(a,b))return null;
            }
        if(next.Count<3)return null;
        int start=next.Keys.First(),current=start;
        for(int i=0;i<next.Count;i++)
            if(!next.TryGetValue(current,out current)||(current==start)!=(i==next.Count-1))return null;

        var p=m.Points;
        double best=0;
        int anchor=-1;
        foreach(int tip in next.Keys.Order())
        {
            double quality=double.MaxValue;
            foreach(var (a,b) in next)
            {
                if(a==tip||b==tip)continue;
                double area=Cross(p[tip],p[a],p[b]);
                if(area<=Eps){quality=0;break;}
                var edge=new Edge(tip,a);
                if(next[tip]!=a&&(m.Removed.Contains(edge)||mirror!=null&&m.Removed.Contains(mirror.OtherEdge(edge))))
                {
                    quality=0;break;
                }
                double sum=Dist2(p[tip],p[a])+Dist2(p[a],p[b])+Dist2(p[b],p[tip]);
                quality=Math.Min(quality,area/sum);
                if(quality<=best)break;
            }
            if(quality>best){best=quality;anchor=tip;}
        }
        if(anchor<0)return null;
        return next.Keys.Where(i=>i!=anchor&&i!=next[anchor]&&next[i]!=anchor)
            .Select(i=>new Edge(anchor,i)).ToHashSet();
    }
}
