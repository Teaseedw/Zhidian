using Edge = PointStudio.MeshTools.Edge;

namespace PointStudio;

internal sealed class MeshData
{
    public double[][] Points {get;set;}=[];
    public int[][] Triangles {get;set;}=[];
    // Only sent for a topology-changing validation. The engine returns the
    // final triangles and never persists the intermediate line graph.
    public int[][]? Segments {get;set;}
    public int[][]? RemovedSegments {get;set;}
    public int Width {get;set;}
    public int Height {get;set;}
    public int AlphaThreshold {get;set;}
    // Cloning for editing deliberately drops the read-only source/quad intent.
    public string? Restore {get;set;}
    public MeshData Clone()=>new(){
        Width=Width, Height=Height, AlphaThreshold=AlphaThreshold,
        Points=Array.ConvertAll(Points,p=>(double[])p.Clone()),
        Segments=Segments==null?null:Array.ConvertAll(Segments,e=>(int[])e.Clone()),
        RemovedSegments=RemovedSegments==null?null:Array.ConvertAll(RemovedSegments,e=>(int[])e.Clone()),
        Triangles=Array.ConvertAll(Triangles,t=>(int[])t.Clone())};
}

internal sealed class MeshGraph
{
    public double[][] Points {get;set;}
    public HashSet<Edge> Lines {get;set;}
    // Do not let automatic triangulation silently put a hand-erased edge back.
    public HashSet<Edge> Removed {get;set;}=[];
    public HashSet<int> Locked {get;set;}=[];
    public int Width {get;}
    public int Height {get;}
    public bool TopologyChanged {get;set;}
    public MeshGraph(MeshData mesh)
    {
        Width=mesh.Width;Height=mesh.Height;
        Points=Array.ConvertAll(mesh.Points,p=>(double[])p.Clone());
        Lines=MeshTools.Edges(mesh);
    }
    public MeshGraph Clone()
    {
        var copy=(MeshGraph)MemberwiseClone();
        copy.Points=Array.ConvertAll(Points,p=>(double[])p.Clone());
        copy.Lines=new(Lines);
        copy.Removed=new(Removed);
        copy.Locked=new(Locked);
        return copy;
    }
    public bool SameGeometry(MeshGraph other)
    {
        if(Points.Length!=other.Points.Length||Lines.Count!=other.Lines.Count)return false;
        for(int i=0;i<Points.Length;i++)
            if(!Points[i].AsSpan().SequenceEqual(other.Points[i]))return false;
        return Lines.SetEquals(other.Lines);
    }
}

// A change always works on a private copy. Only a validated snapshot can
// leave the editor, even when the source is an already staged mesh.
internal sealed class MeshDraft
{
    private readonly MeshData source;
    private readonly MeshGraph initial;
    private readonly List<MeshGraph> versions;
    private readonly int capacity;
    private int version;
    private MeshGraph? preview;
    public MeshGraph Current=>preview??versions[version];
    public MeshTools.Closure Closure {get;private set;}
    public bool CanUndo=>preview!=null||version>0;
    public bool CanRedo=>preview==null&&version+1<versions.Count;
    public bool HasChanges {get;private set;}
    public bool Saving {get;private set;}

    public MeshDraft(MeshData mesh)
    {
        source=mesh;
        initial=new MeshGraph(mesh);
        versions=[initial];
        Closure=new(initial);
        capacity=Math.Clamp(330000/Math.Max(1,initial.Points.Length+initial.Lines.Count),6,70);
    }

    public void Edit(Action<MeshGraph> change)
    {
        if(Saving)return;
        CommitPreview();
        var candidate=Current.Clone();
        change(candidate);
        // After removing and recreating points, the same index pairs can
        // describe a different outline or the reverse winding.
        candidate.TopologyChanged|=candidate.Points.Length!=Current.Points.Length||!candidate.Lines.SetEquals(Current.Lines);
        UpdateState(candidate);
        Record(candidate);
    }

    // While the slider is held, replace just the live preview. Returning to
    // the starting position must leave both undo and redo stacks untouched.
    public void PreviewDensity(MeshGraph candidate)
    {
        if(Saving)return;
        preview=candidate.SameGeometry(versions[version])?null:candidate;
        UpdateState(Current);
    }

    public void CommitPreview()
    {
        if(preview==null)return;
        var candidate=preview;
        preview=null;
        Record(candidate);
    }

    private void UpdateState(MeshGraph candidate)
    {
        Closure=new(candidate);
        // Locks participate in undo but are private to this edit session.
        HasChanges=!initial.SameGeometry(candidate);
        if(!HasChanges)
        {
            candidate.TopologyChanged=false;
            candidate.Removed.Clear();
        }
    }

    private void Record(MeshGraph candidate)
    {
        if(CanRedo)versions.RemoveRange(version+1,versions.Count-1-version);
        versions.Add(!HasChanges&&candidate.Locked.Count==0?initial:candidate);
        if(versions.Count>capacity)versions.RemoveAt(0);
        version=versions.Count-1;
    }

    public bool History(int direction)
    {
        CommitPreview();
        if(Saving||!(direction==-1&&CanUndo||direction==1&&CanRedo))return false;
        version+=direction;
        HasChanges=!initial.SameGeometry(Current);
        Closure=new(Current);
        return true;
    }

    public async Task<MeshData?> SaveAsync(Func<MeshData,Task<MeshData>> validate)
    {
        CommitPreview();
        if(Saving||!HasChanges)return null;
        if(Closure.Problem is string problem)throw new InvalidOperationException(problem);
        Saving=true;
        try
        {
            var data=new MeshData {
                Width=source.Width,Height=source.Height,AlphaThreshold=source.AlphaThreshold,
                Points=Array.ConvertAll(Current.Points,p=>(double[])p.Clone())
            };
            if(!Current.TopologyChanged)
                data.Triangles=Array.ConvertAll(source.Triangles,t=>(int[])t.Clone());
            else
            {
                data.Segments=Current.Lines.Select(e=>new[]{e.A,e.B}).ToArray();
                if(Current.Removed.Count>0)
                    data.RemovedSegments=Current.Removed.Select(e=>new[]{e.A,e.B}).ToArray();
            }
            return await validate(data);
        }
        finally {Saving=false;}
    }
}
