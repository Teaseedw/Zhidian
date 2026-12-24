// dotnet run --project tests/MeshDraftTests
using PointStudio;
using Edge=PointStudio.MeshTools.Edge;

static void Check(bool condition,string message)
{
    if(!condition)throw new InvalidOperationException(message);
}
static void Reject(Action change,string message)
{
    try{change();}
    catch(InvalidOperationException){return;}
    throw new Exception(message);
}
static HashSet<int> ApplyDensity(MeshDraft draft,IReadOnlySet<int> selected,int amount,MeshMirror? mirror=null)
{
    var (mesh,updated)=new MeshTools.DensitySelection(draft.Current,selected,mirror).At(amount);
    draft.PreviewDensity(mesh);
    draft.CommitPreview();
    return updated;
}
static async Task CannotSave(MeshDraft draft)
{
    Check(draft.Closure.Problem!=null,"An incomplete graph must disable save");
    try{await draft.SaveAsync(_=>throw new Exception("An open draft reached validation"));}
    catch(InvalidOperationException){return;}
    throw new Exception("An incomplete graph reached save");
}

var staged=new MeshData {
    Width=20,Height=10,AlphaThreshold=7,
    Points=[[0,0],[20,0],[20,10],[0,10]],
    Triangles=[[0,1,2],[2,3,0]]
};
Check(!MeshTools.ThinFace(staged.Points,[0,1,2]),"Normal triangles must not be highlighted");
Check(MeshTools.ThinFace([[0,0],[80,0],[80,2]],[0,1,2]),"Missing narrow angle in preview");
Check(MeshTools.ThinFace([[0,0],[80,0],[80,2]],[2,1,0]),"Preview angles depend on winding");
// An exterior loop can share a single vertex with the existing mesh.
var extension=new MeshDraft(staged);
foreach(double[] p in new double[][]{[17,14],[19,17],[23,14],[22,18]})
    extension.Edit(m=>MeshTools.Insert(m,p,null));
foreach(var edge in new Edge[]{new(2,4),new(4,5),new(5,6),new(6,2),new(5,7)})
    extension.Edit(m=>MeshTools.Connect(m,edge.A,edge.B));
await CannotSave(extension);
extension.Edit(m=>MeshTools.Connect(m,7,6));
Check(extension.Closure.Problem==null,"A closed loop outside the art should be valid");
Check(extension.History(-1)&&extension.Closure.Open[7],"Undo must restore the open endpoint");
await CannotSave(extension);
Check(extension.History(1)&&extension.Closure.Problem==null,"Redo must close the external loop");
await extension.SaveAsync(data=>{
    Check(data.Points.Length==8&&data.Segments?.Length==11,"All external edges must reach validation");
    return Task.FromResult(data);
});

var draft=new MeshDraft(staged);
Check(!draft.HasChanges && !draft.CanUndo,"Entering the editor must leave the layer clean");
Check(await draft.SaveAsync(_=>throw new Exception("Unexpected validation"))==null,"Cannot save a clean draft");
draft.Edit(m=>MeshTools.Move(m,0,[-1,0]));
Check(draft.HasChanges && staged.Points[0][0]==0,"Moving a point must only change the draft");
Check(draft.History(-1) && !draft.HasChanges,"Undo to initial state must disable save");
Check(draft.History(1) && draft.HasChanges,"Redo must restore the dirty state");
draft.Edit(m=>MeshTools.Move(m,0,[0,0]));
Check(!draft.HasChanges,"Moving back to the exact initial position must clear the dirty state");
draft.History(-1);
await draft.SaveAsync(data=>{
    Check(data.Segments==null&&data.Triangles.Length==2,"A pure move must keep the original triangles");
    return Task.FromResult(data);
});
draft.Edit(m=>MeshTools.Insert(m,[15,4],null));
Check(!draft.CanRedo && staged.Points.Length==4 && staged.Triangles.Length==2,"Editing must isolate topology and discard redo");
Check(draft.Current.Lines.Count==5 && draft.Closure.Open[4],"Inside point should start disconnected");
await CannotSave(draft);
draft.Edit(m=>MeshTools.Connect(m,4,0));
Check(draft.Closure.Bridges.SetEquals([new(4,0)]),"Single link must be highlighted");
await CannotSave(draft);
draft.Edit(m=>MeshTools.Connect(m,4,1));
Check(draft.Closure.Problem==null,"Two links close the new point into a face");
Check(draft.History(-1) && draft.Closure.Open[4] && draft.History(1) && !draft.Closure.Open[4],"Undo and redo closure state");

try
{
    await draft.SaveAsync(data=>{
        Check(data.Segments?.Length==7 && data.Triangles.Length==0,"Only drawn lines should be triangulated");
        data.Points[0][0]=99;
        throw new InvalidDataException("Rejected");
    });
    throw new Exception("A validation failure was ignored");
}
catch(InvalidDataException) { }
Check(!draft.Saving && draft.HasChanges && draft.Current.Points[0][0]==-1,"A failed validation must keep the draft intact");

var ready=new TaskCompletionSource<MeshData>();
var pending=draft.SaveAsync(data=>ready.Task);
Check(draft.Saving && !draft.History(-1),"Undo during validation");
draft.Edit(_=>throw new Exception("Edit during validation"));
Check(await draft.SaveAsync(_=>throw new Exception("Duplicate validation"))==null,"Duplicate save");
var verified=staged.Clone();
ready.SetResult(verified);
Check(await pending==verified && !draft.Saving,"Only the validated result should be returned");
Check(verified.AlphaThreshold==7 && staged.Points.Length==4,"Saving must preserve the threshold and input mesh");

for(int i=1;i<=80;i++)
    draft.Edit(m=>MeshTools.Move(m,0,[-i,0]));
while(draft.History(-1)) { }
Check(draft.HasChanges,"The oldest retained state is not the original after trimming");

var erase=new MeshDraft(staged);
erase.Edit(m=>MeshTools.Delete(m,0));
Check(erase.Current.Lines.SetEquals([new(0,1),new(1,2)]),"Deleting a corner must not add a diagonal or drop opposite lines");
await CannotSave(erase);
erase.Edit(m=>MeshTools.Connect(m,0,2));
Check(erase.Closure.Problem==null,"A triangle should be closed");
for(int i=2;i>=0;i--)
{
    erase.Edit(m=>MeshTools.Delete(m,i));
    Check(erase.Current.Points.Length==i,"Every point must be deletable");
    await CannotSave(erase);
}
Check(erase.History(-1)&&erase.Current.Points.Length==1&&erase.History(1),"Undo deleting last point");
foreach(double[] point in new double[][]{[-5,-5],[25,-5],[25,15],[-5,15]})
    erase.Edit(m=>MeshTools.Insert(m,point,null));
Check(erase.Current.Lines.Count==0,"Points outside the image should not auto-connect");
for(int i=0;i<4;i++)erase.Edit(m=>MeshTools.Connect(m,i,(i+1)%4));
Check(erase.Closure.Problem==null,"A four-sided outline is closed");
erase.Edit(m=>MeshTools.Connect(m,0,2));
await erase.SaveAsync(data=>{
    Check(data.Segments?.Length==5,"Recreated vertices must not inherit faces solely by matching indices");
    return Task.FromResult(staged);
});
Reject(()=>erase.Edit(m=>MeshTools.Connect(m,1,3)),"Crossing accepted");
Reject(()=>erase.Edit(m=>MeshTools.Connect(m,2,0)),"Duplicate accepted");
Reject(()=>erase.Edit(m=>MeshTools.Connect(m,1,1)),"Loop accepted");
Check(erase.Current.Lines.Count==5,"Invalid edit changed graph");
erase.Edit(m=>MeshTools.Flip(m,new(0,2)));
Check(erase.Current.Lines.Contains(new(1,3))&&!erase.Current.Lines.Contains(new(0,2)),"Flip failed");
erase.Edit(m=>MeshTools.Insert(m,[10,5],null));
Check(erase.Current.Lines.Count==6&&!erase.Current.Lines.Contains(new(1,3))&&erase.Current.Lines.Contains(new(1,4)),"Clicking on an edge should split only that edge");
Reject(()=>erase.Edit(m=>MeshTools.Connect(m,1,3)),"Overlapping line accepted");
Reject(()=>erase.Edit(m=>MeshTools.Connect(m,0,2)),"Segment through third vertex accepted");
erase.Edit(m=>MeshTools.Connect(m,4,0));
erase.Edit(m=>MeshTools.Connect(m,4,2));
erase.Edit(m=>MeshTools.Delete(m,4));
Check(erase.Current.Lines.Count==4&&erase.Closure.Problem==null,"Removing centre should leave exactly the surrounding edges");

var two=new MeshDraft(new MeshData {
    Width=40, Height=10,
    Points=[[0,0],[10,0],[5,10],[20,0],[30,0],[25,10]],
    Triangles=[[0,1,2],[3,4,5]]
});
Check(two.Closure.Problem==null,"Separate closed islands must be allowed");
two.Edit(m=>MeshTools.Connect(m,1,3));
Check(two.Closure.OpenCount==0&&two.Closure.Bridges.SetEquals([new Edge(1,3)]),"Bridge between closed islands not detected");
await CannotSave(two);
two.Edit(m=>MeshTools.Connect(m,2,5));
Check(two.Closure.Problem==null,"Second bridge closes the area");
Reject(()=>two.Edit(m=>MeshTools.Move(m,2,[20,-10])),"Move crossing an edge accepted");
Reject(()=>two.Edit(m=>MeshTools.Move(m,2,[10,0])),"Moving onto another point accepted");
Check(!two.History(1),"Invalid edits must not enter history");
// A point and the preceding edge form one atomic edit, including a split.
var pen=new MeshDraft(new MeshData { Width=20, Height=10 });
pen.Edit(m=>MeshTools.Extend(m,-1,[0,0],null));
pen.Edit(m=>MeshTools.Extend(m,0,[20,10],null));
pen.Edit(m=>MeshTools.Extend(m,1,[0,10],null));
var beforeCrossing=pen.Current;
Reject(()=>pen.Edit(m=>MeshTools.Extend(m,2,[20,0],null)),"Crossing stroke accepted");
Check(pen.Current==beforeCrossing&&pen.Current.Points.Length==3,"Rejected stroke left an orphan vertex");
pen.Edit(m=>MeshTools.Connect(m,2,0));
Check(pen.Closure.Problem==null&&pen.Current.Points.Length==3,"Closing stroke should reuse first vertex");
pen.Edit(m=>MeshTools.Extend(m,0,[10,5],new(0,1)));
Check(pen.Current.Points.Length==4&&pen.Current.Lines.Count==4&&pen.Closure.Problem==null,"Split next to tail should not add a duplicate");
Check(pen.History(-1)&&pen.Current.Points.Length==3&&pen.Current.Lines.Contains(new(0,1)),"Split undo");
Check(pen.History(-1)&&pen.History(-1)&&pen.Current.Points.Length==2&&pen.Current.Lines.Count==1,"Drawing undo should remove point and line");

var outline=new MeshDraft(staged);
outline.Edit(m=>MeshTools.RemoveEdge(m,new(0,2)));
Check(outline.Current.Lines.Count==4&&outline.Current.Points.Length==4&&outline.Closure.Problem==null,"Remove an internal edge only");
await outline.SaveAsync(data=>{
    Check(data.RemovedSegments is [[0,2]]&&data.Segments?.Length==4,"Erased diagonal was not sent for validation");
    return Task.FromResult(staged);
});
Check(outline.History(-1)&&!outline.HasChanges&&outline.Current.Removed.Count==0,"Undo erasure");
outline.History(1);
outline.Edit(m=>MeshTools.Connect(m,0,2));
Check(!outline.HasChanges&&outline.Current.Removed.Count==0,"Reconnect erased edge");
outline.Edit(m=>MeshTools.RemoveEdge(m,new(0,1)));
await CannotSave(outline);
outline.Edit(m=>MeshTools.RemoveEdge(m,new(2,3)));
outline.Edit(m=>MeshTools.DeleteMany(m,[0,1]));
Check(outline.Current.Points.Length==2&&outline.Current.Removed.SetEquals([new Edge(0,1)]),"Deleted edge IDs after batch remove");
outline.History(-1);
Check(outline.Current.Points.Length==4&&outline.Current.Removed.Count==2,"Batch delete undo");

var group=new MeshDraft(staged);
var pair=new HashSet<int>{0,3};
group.Edit(m=>MeshTools.Translate(m,pair,0,10));
Check(group.Current.Points[0][1]==10&&group.Current.Points[3][1]==20&&group.Current.Points[1][1]==0,"Group must move together");
Check(group.History(-1)&&!group.HasChanges,"Group translation should be one edit");
Reject(()=>group.Edit(m=>MeshTools.Translate(m,pair,20,0)),"Coinciding vertices");
Reject(()=>group.Edit(m=>MeshTools.Translate(m,pair,30,0)),"Group flipped across triangles");
Check(!group.HasChanges&&group.CanRedo,"Invalid translation must preserve both geometry and history");
group.Edit(m=>MeshTools.Translate(m,new HashSet<int>{0,1,2,3},20,-3));
Check(group.Current.Points[0][0]==20&&group.Current.Points[3][1]==7,"Rigid move of full mesh");
group.Edit(m=>MeshTools.DeleteMany(m,[1,3]));
Check(group.Current.Points.Length==2&&group.Current.Lines.SetEquals([new Edge(0,1)]),"Batch delete renumbered unaffected edge incorrectly");
group.Edit(m=>MeshTools.DeleteMany(m,[0,1]));
Check(group.Current.Points.Length==0&&group.Current.Lines.Count==0,"Delete entire selection");
Check(group.History(-1)&&group.Current.Points.Length==2,"Undo delete entire selection");

var loose=new MeshDraft(new MeshData { Width=20, Height=10 });
foreach(double[] point in new double[][]{[0,0],[20,0],[10,3],[10,9]})
    loose.Edit(m=>MeshTools.Insert(m,point,null));
loose.Edit(m=>MeshTools.Connect(m,0,1));
var loosePair=new HashSet<int>{2,3};
Reject(()=>loose.Edit(m=>MeshTools.Translate(m,loosePair,0,-3)),"Moving loose points onto an unsplit edge");
loose.Edit(m=>MeshTools.Connect(m,2,3));
Reject(()=>loose.Edit(m=>MeshTools.Translate(m,loosePair,0,-5)),"Group crossing a stationary edge");
Check(loose.Current.Points[2][1]==3&&loose.Current.Points[3][1]==9,"Invalid group move changed coordinates");

Check(MeshTools.Nearest(staged.Points,[19,9],9)==2,"Snap to nearest vertex");
Check(MeshTools.Nearest(staged.Points,[19,9],1)==-1,"No snap outside radius");
var nearAxis=new MeshGraph(new MeshData{Points=[[4.99,0],[5.01,100],[4,10],[6,10]]});
var guide=new MeshMirror(nearAxis.Points,0,5);
Check(guide.SnapToAxis(nearAxis,[4.992,10],new(0,1),1)[1]==10,"Axis snap jumped along nearly parallel edge");
Check(guide.SnapToAxis(nearAxis,[4.5,10],new(2,3),1).SequenceEqual([5d,10d]),"Axis and edge snap");
Check(guide.SnapToAxis(nearAxis,[5.4,20],null,1).SequenceEqual([5d,20d]),"Axis snap in open space");

var locked=new MeshDraft(staged);
locked.Edit(m=>m.Locked.Add(2));
Check(!locked.HasChanges&&locked.Current.Locked.SetEquals([2])&&locked.CanUndo,"Locks must not dirty a clean draft");
Check(locked.History(-1)&&locked.Current.Locked.Count==0&&locked.History(1)&&locked.Current.Locked.Contains(2),"Undo and redo lock");
Reject(()=>locked.Edit(m=>MeshTools.Move(m,2,[21,10])),"Moved locked vertex");
Reject(()=>locked.Edit(m=>MeshTools.Translate(m,new HashSet<int>{2,3},1,0)),"Moved mixed selection");
Reject(()=>locked.Edit(m=>MeshTools.DeleteMany(m,[2,3])),"Deleted mixed selection");
Check(!locked.HasChanges&&locked.Current.Points.Length==4,"Blocked edit must keep entire selection");
locked.Edit(m=>MeshTools.Delete(m,1));
Check(locked.Current.Locked.SetEquals([1]),"Lock remapping after delete");
locked.Edit(m=>m.Locked.Clear());
Check(locked.HasChanges&&locked.Current.Locked.Count==0,"Unlock should preserve previous changes");

var symmetric=new MeshDraft(new MeshData{Width=20,Height=10});
MeshMirror Horizontal()=>new(symmetric.Current.Points,0,10);
foreach(var (tail,point) in new (int,double[])[]{(-1,[1,2]),(0,[7,2]),(2,[4,9])})
{
    var axis=Horizontal();
    symmetric.Edit(m=>MeshTools.DrawPoint(m,axis,tail,point,null));
}
symmetric.Edit(m=>MeshTools.DrawLine(m,Horizontal(),4,0));
Check(symmetric.Current.Points.Length==6&&symmetric.Current.Lines.Count==6&&symmetric.Closure.Problem==null,"Mirror a closed stroke");
Check(symmetric.Current.Points[3][0]==13&&Horizontal().Partner(4)==5,"Reflected coordinates");
symmetric.Edit(m=>MeshTools.EditEdge(m,Horizontal(),new Edge(0,2),true));
Check(symmetric.Current.Removed.SetEquals([new Edge(0,2),new Edge(1,3)]),"Erase reflected edges once");
Check(symmetric.History(-1)&&symmetric.Closure.Problem==null,"Undo mirrored erase");
symmetric.Edit(m=>MeshTools.DrawPoint(m,Horizontal(),0,[4,2],new Edge(0,2)));
Check(symmetric.Current.Lines.Count==8&&symmetric.Closure.Problem==null,"Mirrored edge split must not duplicate a line");
symmetric.History(-1);
var moveBoth=Horizontal();
var directions=moveBoth.Directions(symmetric.Current,new HashSet<int>{0,1},1);
symmetric.Edit(m=>MeshTools.MoveMirrored(m,moveBoth,directions,1,1));
Check(symmetric.Current.Points[0].SequenceEqual([0d,3d])&&symmetric.Current.Points[1].SequenceEqual([20d,3d]),"Both partners selected, drag from right");
symmetric.History(-1);
symmetric.Edit(m=>m.Locked.Add(1));
Reject(()=>Horizontal().Directions(symmetric.Current,new HashSet<int>{0},0),"Moved locked counterpart");
Reject(()=>symmetric.Edit(m=>MeshTools.DeleteMany(m,Horizontal().Expand([0]))),"Deleted locked counterpart");
symmetric.History(-1);
symmetric.Edit(m=>MeshTools.DeleteMany(m,Horizontal().Expand([0,1])));
Check(symmetric.Current.Points.Length==4&&symmetric.Current.Lines.Count==2,"Delete partners exactly once");
symmetric.History(-1);
ApplyDensity(symmetric,new HashSet<int>{0,2,4},100,Horizontal());
Check(symmetric.Current.Points.Length==8&&symmetric.Current.Lines.Count==12&&Horizontal().Partner(6)==7,"Mirrored region refinement");
var leftPatch=new HashSet<int>{0,2,4,6};
symmetric.Edit(m=>m.Locked.Add(7));
Reject(()=>ApplyDensity(symmetric,leftPatch,-100,Horizontal()),"Ignored locked mirror partner");
symmetric.History(-1);
ApplyDensity(symmetric,leftPatch,-100,Horizontal());
Check(symmetric.Current.Points.Length==6&&symmetric.Current.Lines.Count==6&&symmetric.Closure.Problem==null,"Mirrored coarsening");
symmetric.History(-1);
symmetric.History(-1);

var axisDraft=new MeshDraft(new MeshData {Width=10, Height=10});
axisDraft.Edit(m=>MeshTools.DrawPoint(m,new(m.Points,1,5),-1,[2,5],null));
Check(axisDraft.Current.Points.Length==1,"Point on axis is its own partner");
var vertical=new MeshMirror(axisDraft.Current.Points,1,5);
axisDraft.Edit(m=>MeshTools.MoveMirrored(m,vertical,vertical.Directions(m,new HashSet<int>{0},0),3,4));
Check(axisDraft.Current.Points[0].SequenceEqual([5d,5d]),"Axis point slid off axis");
axisDraft.Edit(m=>MeshTools.DrawPoint(m,new(m.Points,1,5),0,[1,1],null));
Check(axisDraft.Current.Points.Length==3&&axisDraft.Current.Points[2].SequenceEqual([1d,9d]),"Up/down reflection");
axisDraft.Edit(m=>MeshTools.DrawLine(m,new(m.Points,1,5),1,2));
Check(axisDraft.Closure.Problem==null,"An edge across the axis must be added once");
var asymmetric=new MeshDraft(new MeshData{Points=[[1,1],[5,1],[9,1],[9,5]]});
var center=new MeshMirror(asymmetric.Current.Points,0,5);
Reject(()=>asymmetric.Edit(m=>MeshTools.DrawLine(m,center,1,3)),"Missing partner should reject both sides");
Check(!asymmetric.HasChanges,"Unpaired endpoint left one line behind");
var conflict=new MeshDraft(new MeshData{Points=[[0,0],[10,0],[0,10],[10,10]]});
Check(!MeshTools.MirrorStrokeAllowed(conflict.Current,new(conflict.Current.Points,0,5),0,3,[10,10],null),"Missing mirror crossing warning");
Check(MeshTools.MirrorStrokeAllowed(conflict.Current,new(conflict.Current.Points,0,5),0,1,[10,0],null),"Shared edge crossing axis was rejected");
Reject(()=>conflict.Edit(m=>MeshTools.DrawLine(m,new(m.Points,0,5),0,3)),"Mirrored edges crossed each other");
Check(!conflict.HasChanges&&!conflict.CanUndo,"Mirror conflict should be atomic");

var twinQuads=new MeshDraft(new MeshData{
    Points=[[0,0],[4,0],[4,4],[0,4],[10,0],[6,0],[6,4],[10,4]],
    Triangles=[[0,1,2],[2,3,0],[4,6,5],[4,7,6]]
});
twinQuads.Edit(m=>MeshTools.EditEdge(m,new(m.Points,0,5),new(0,2),false));
Check(twinQuads.Current.Lines.Contains(new(1,3))&&twinQuads.Current.Lines.Contains(new(5,7)),"Both diagonals flipped");
Check(twinQuads.History(-1)&&!twinQuads.HasChanges,"One undo for both flips");
var skewed=new MeshDraft(new MeshData{Points=[[5,0],[5,10],[0,4],[10,6]],Triangles=[[0,1,2],[0,3,1]]});
Reject(()=>skewed.Edit(m=>MeshTools.EditEdge(m,new(m.Points,0,5),new(0,1),false)),"Asymmetric flip along mirror axis");
Check(!skewed.HasChanges,"Rejected flip must preserve original diagonal");
var local=new MeshDraft(staged);
var firstFace=new HashSet<int>{0,1,2};
var allCorners=new HashSet<int>{0,1,2,3};
ApplyDensity(local,firstFace,100);
Check(local.Current.Points.Length==5&&local.Current.Lines.Count==8&&local.Closure.Problem==null,"Refine one triangle");
Check(local.Current.Lines.IsSupersetOf(MeshTools.Edges(staged))&&!local.Current.Lines.Contains(new(3,4)),"Refinement touched exterior");
Check(Enumerable.Range(0,4).All(i=>local.Current.Points[i].SequenceEqual(staged.Points[i])),"Moved boundary");
Check(local.History(-1)&&!local.HasChanges,"One undo for local remeshing");
Reject(()=>ApplyDensity(local,new HashSet<int>{0,1,3},100),"Refined partial faces");
Reject(()=>ApplyDensity(local,allCorners,100,new(local.Current.Points,0,10)),"Asymmetric triangles should not be mirrored");
ApplyDensity(local,allCorners,100);
Check(local.Current.Points.Length==6&&local.Current.Lines.Count==11&&local.Closure.Problem==null,"Adjacent faces refined incorrectly");
Check(!local.Current.Lines.Contains(new Edge(0,2))&&local.Current.Lines.Contains(new Edge(4,5)),"Did not improve interior diagonal");
local.History(-1);
local.Edit(m=>MeshTools.RemoveEdge(m,new(0,2)));
ApplyDensity(local,allCorners,100);
Check(local.Current.Points.Length==5&&local.Current.Points[4].SequenceEqual([10d,5d])&&local.Current.Lines.Count==8,"Subdivide a drawn quadrilateral");
Check(local.Current.Removed.Contains(new(0,2))&&!local.Current.Lines.Contains(new(0,2)),"Refinement restored erased edge");
var changedRegion=new MeshTools.DensitySelection(local.Current,new HashSet<int>{0,1,2,3,4});
var beforeSlider=local.Current;
local.PreviewDensity(changedRegion.At(-100).Mesh);
local.PreviewDensity(changedRegion.At(0).Mesh);
local.CommitPreview();
Check(local.Current==beforeSlider&&local.HasChanges&&local.Current.Removed.Contains(new(0,2)),
    "Reset discarded previous edits or restored the manually removed diagonal");
local.Edit(m=>MeshTools.Move(m,4,[3,4]));
local.Edit(m=>m.Locked.Add(4));
var whole=new HashSet<int>{0,1,2,3,4};
Reject(()=>local.Edit(m=>MeshTools.Relax(m,whole)),"Locked centre smoothed");
local.Edit(m=>m.Locked.Clear());
local.Edit(m=>MeshTools.Relax(m,whole));
Check(local.Current.Points[4][0]>9&&local.Current.Points[4][1]>4&&local.Closure.Problem==null,"Interior point did not relax toward centre");
Check(Enumerable.Range(0,4).All(i=>local.Current.Points[i].SequenceEqual(staged.Points[i])),"Relaxation moved boundary");
Check(local.History(-1)&&local.Current.Points[4][0]==3,"Undo relaxation");
// Coarsening must keep the edit boundary, lock state and explicit erasures.
Reject(()=>ApplyDensity(new MeshDraft(staged),allCorners,-100),"Removed corner of an empty selection interior");
local.Edit(m=>m.Locked.Add(4));
Reject(()=>ApplyDensity(local,whole,-100),"Removed locked centre");
local.Edit(m=>m.Locked.Clear());
ApplyDensity(local,whole,-100);
Check(local.Current.Points.Length==4&&local.Current.Lines.Count==5&&local.Closure.Problem==null,"Did not reconnect a simplified patch");
Check(local.Current.Lines.Contains(new(1,3))&&!local.Current.Lines.Contains(new(0,2)),"Coarsening restored the erased diagonal");
Check(local.History(-1)&&local.Current.Points.Length==5&&local.History(1)&&local.Current.Points.Length==4,"Coarsening must be one undo step");
await local.SaveAsync(data=>{
    Check(data.Segments?.Length==5&&data.RemovedSegments?.Length==1,"Coarsening lost the save constraints");
    return Task.FromResult(data);
});

var gridFaces=new List<int[]>();
for(int y=0;y<6;y++)
    for(int x=0;x<7;x++)
    {
        int a=8*y+x;
        gridFaces.Add([a,a+1,a+9]);gridFaces.Add([a,a+9,a+8]);
    }
var region=new MeshDraft(new MeshData{Width=80,Height=70,Triangles=gridFaces.ToArray(),
    Points=Enumerable.Range(0,56).Select(i=>new double[]{i%8*10,i/8*10}).ToArray()});
region.Edit(m=>m.Locked.Add(27));
var box=Enumerable.Range(0,56).Where(i=>i%8>=1&&i%8<=6&&i/8>=1&&i/8<=5).ToHashSet();
// A concave freehand loop, closed by the implicit last-to-first segment.
var lasso=new MeshLasso(1);
lasso.Add(new(0,0));lasso.Add(new(5,0));lasso.Add(new(10,0));
Check(!lasso.Contains(0,new(5,0)),"A straight drag made a selection");
lasso.Add(new(10,12));lasso.Add(new(4,3));lasso.Add(new(0,10));
Check(lasso.Contains(0,new(1,5))&&lasso.Contains(0,new(9,8)),"Lost the sides of a concave lasso");
Check(!lasso.Contains(0,new(4,8))&&!lasso.Contains(0,new(-1,0)),"Selected outside a concave lasso");
Check(lasso.Contains(0,new(4,3))&&lasso.Contains(0,new(0,4))&&lasso.Contains(0,new(5,0)),"Lasso boundary was excluded");
lasso.Add(new(0,0));
Check(!lasso.Contains(0,new(4,8))&&lasso.Contains(0,new(1,5)),"Explicit closure changed selection");

// Compare incremental hits to a fresh walk after each change to the closing
// segment, including a self-intersection and a viewport shift.
var stroke=new MeshLasso(121);
var trail=new List<System.Drawing.Point>();
foreach(var point in new System.Drawing.Point[]{new(1,1),new(9,9),new(8,2),new(1,9),new(10,4),new(1,1)})
{
    trail.Add(point);
    stroke.Add(point);
    var fresh=new MeshLasso(1);
    foreach(var q in trail)fresh.Add(q);
    for(int i=0;i<121;i++)
    {
        var q=new System.Drawing.PointF(i%11,i/11);
        Check(stroke.Contains(i,q)==fresh.Contains(0,q),"Incremental lasso disagreed with a fresh hit test");
        if(i%3==0)
        {
            q.X+=.5f;
            Check(stroke.Contains(i,q)==fresh.Contains(0,q),"Lasso did not follow a changed projection");
        }
    }
}

// All slider values refer to the original selection, including across drags.
var startGrid=region.Current;
var density=new MeshTools.DensitySelection(startGrid,box);
Check(density.Target(0)==0&&density.Target(1)>0&&density.Target(-1)<0,"Density crossed the neutral step");
Check(density.Target(25)==density.Target(26)&&density.Target(-10)==density.Target(-11),"Equivalent slider steps");
var finer=density.At(25);
Check(finer.Mesh.Points.Length==66&&finer.Selected.Count==box.Count+10,"Wrong partial density or selected points");
region.PreviewDensity(finer.Mesh);
Check(region.HasChanges&&region.Closure.Problem==null,"Live preview missing from draft");
region.PreviewDensity(density.At(-100).Mesh);
Check(region.Current.Points.Length<56&&region.Closure.Problem==null,"Slider did not cross neutral");
Check(region.Current.Points[region.Current.Locked.Single()].SequenceEqual([30d,30d]),"Slider lost lock");
region.PreviewDensity(density.At(0).Mesh);
region.CommitPreview();
Check(!region.HasChanges&&region.Current==startGrid,"Returning to neutral created an edit");
region.PreviewDensity(density.At(-15).Mesh);
region.PreviewDensity(density.At(75).Mesh);
region.PreviewDensity(density.At(25).Mesh);
region.CommitPreview();
Check(region.Current.SameGeometry(finer.Mesh),"Dragging back compounded density");
Check(region.History(-1)&&region.Current==startGrid,"Slider drag created multiple undo steps");
region.PreviewDensity(density.At(-30).Mesh);
region.PreviewDensity(density.At(0).Mesh);
region.CommitPreview();
Check(region.History(1)&&region.Current.SameGeometry(finer.Mesh),"Neutral drag lost redo");
region.PreviewDensity(density.At(0).Mesh);
region.CommitPreview();
Check(!region.HasChanges&&region.Current.SameGeometry(startGrid),"Another drag did not restore original");
Check(region.History(-1)&&region.Current.SameGeometry(finer.Mesh),"Undo reset failed");
region.History(-1);
for(int repeat=0;repeat<3;repeat++)
{
    var before=region.Current;
    var updated=ApplyDensity(region,box,-33);
    var after=region.Current;
    var remap=before.Points.Select(p=>Array.FindIndex(after.Points,q=>q.SequenceEqual(p))).ToArray();
    Check(after.Points.Length<before.Points.Length&&region.Closure.Problem==null,"Repeated reduction left an open patch");
    Check(after.Lines.Count==3*after.Points.Length-3-26,"Incomplete triangulation after coarsening");
    Check(after.Points[after.Locked.Single()].SequenceEqual([30d,30d]),"Lock did not follow new indices");
    foreach(int i in Enumerable.Range(0,before.Points.Length))
    {
        var p=before.Points[i];
        if(remap![i]<0)Check(p[0]>10&&p[0]<60&&p[1]>10&&p[1]<50,"Removed a boundary or exterior point");
        else Check(after.Points[remap[i]].SequenceEqual(p),"Coarsening moved a retained point");
    }
    foreach(var e in before.Lines.Where(e=>!box.Contains(e.A)||!box.Contains(e.B)))
        Check(after.Lines.Contains(new(remap![e.A],remap[e.B])),"Modified unselected edges");
    Check(updated.SetEquals(box.Select(i=>remap[i]).Where(i=>i>=0)),"Selection indices after reduction");
    box=updated;
}
// A crash cannot turn an unfinished replacement into the current mesh.
static void CheckRecovery(MeshData input)
{
    var folder=Directory.CreateTempSubdirectory("ZhidianTests-");
    try
    {
        string source=Path.Combine(folder.FullName,"Project.cmo3");
        File.WriteAllText(source,"original");
        var stamp=(new FileInfo(source).Length,File.GetLastWriteTimeUtc(source));
        var dir=Path.Combine(folder.FullName,"Recovery");
        var hand=new RecoveryLayer("layer1",input,true);
        var batch=new RecoveryLayer("layer2",input.Clone(),false,"hair",new(){["rim"]=[[0,1]]});
        string file;
        using(var first=new MeshRecovery(dir,source))
        {
            Check(first.Read(stamp)==null,"New project already has recovery data");
            try{using var busy=new MeshRecovery(dir,source);throw new Exception("Accepted a second writer");}
            catch(IOException){}
            first.Write(stamp,[hand]);
            file=Directory.GetFiles(dir).Single();
            for(int i=0;i<5;i++)
            {
                batch.Mesh.Points[0][0]=i;
                first.Write(stamp,[hand,batch]);
                Check(Directory.GetFiles(dir).Single()==file,"Recovery versions accumulated");
            }
            var invalid=input.Clone();
            invalid.Points[1][0]=double.NaN;
            try{first.Write(stamp,[hand with {Mesh=invalid}]);throw new Exception("Stored illegal point");}
            catch(InvalidDataException){}
            Check(!File.Exists(file+".tmp"),"Left a failed temporary file");
        }
        File.WriteAllText(file+".tmp","{");
        using(var reopened=new MeshRecovery(dir,source))
        {
            var entries=reopened.Read(stamp)!.Layers;
            Check(entries.Length==2&&entries[0].Manual&&!entries[1].Manual,"Lost recovered layer types");
            Check(entries[0].Mesh.AlphaThreshold==input.AlphaThreshold&&
                entries[1].Mesh.Points[0][0]==4&&entries[1].Category=="hair"&&
                entries[1].EdgeRoles!["rim"][0].SequenceEqual([0,1]),"Lost geometry or guide labels");
            Check(!File.Exists(file+".tmp"),"Orphaned interrupted replacement");
            try{reopened.Read((stamp.Item1,stamp.Item2.AddSeconds(1)));throw new Exception("Accepted changed source");}
            catch(InvalidDataException){}
            try{reopened.Read((stamp.Item1+1,stamp.Item2));throw new Exception("Accepted resized source");}
            catch(InvalidDataException){}
            using var other=new MeshRecovery(dir,Path.Combine(folder.FullName,"sub","Project.cmo3"));
            Check(other.Read(stamp)==null,"Mixed up same-named projects");
            other.Write(stamp,[hand]);
            reopened.Write(stamp,[entries[1]]);
            Check(reopened.Read(stamp)!.Layers.Single().Id=="layer2","Partial save lost skipped layer");
            File.Move(file,file+".tmp");
            Check(reopened.Read(stamp)!.Layers.Length==1&&File.Exists(file),"Lost first completed temporary write");
            File.WriteAllText(file,"{");
            try{reopened.Read(stamp);throw new Exception("Loaded truncated recovery");}
            catch(System.Text.Json.JsonException){}
            reopened.Write(stamp,[]);
            Check(!File.Exists(file)&&other.Read(stamp)!.Layers.Single().Manual,"Cleanup affected other project");
            other.Clear();
            Check(Directory.GetFiles(dir).Length==0,"Cleanup left recovery files");
        }
        Check(MeshRecovery.Folder==Path.Combine(AppContext.BaseDirectory,"Recovery"),"Recovery folder moved away from app");
        var legacy=Path.Combine(folder.FullName,"legacy");
        using(var old=new MeshRecovery(legacy,source))old.Write(stamp,[hand]);
        string previous=Directory.GetFiles(legacy).Single();
        using(var portable=new MeshRecovery(dir,source))
        {
            var found=portable.Read(stamp,legacy);
            Check(portable.HasLegacyFile&&found!.Layers.Single().Manual&&File.Exists(previous),
                "Inspecting a legacy file must not remove it");
            Check(!File.Exists(file),"Opening the recovery prompt migrated a file prematurely");
        }
        using(var portable=new MeshRecovery(dir,source))
        {
            var found=portable.Read(stamp,legacy)!;
            Directory.CreateDirectory(file+".tmp");
            try{portable.Write(stamp,found.Layers);throw new Exception("Unexpected migration success");}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            Directory.Delete(file+".tmp");
            Check(File.Exists(previous)&&!File.Exists(file),"Failed migration lost the original");
            portable.Write(stamp,found.Layers);
            Check(!portable.HasLegacyFile&&!File.Exists(previous)&&File.Exists(file),"Recovery migration incomplete");
            portable.Write(stamp,[batch]);
            Check(portable.Read(stamp,legacy)!.Layers.Single().Id=="layer2"&&Directory.GetFiles(dir).Length==1,
                "Subsequent edits must replace only the portable copy");
            portable.Clear();
            Check(portable.Read(stamp,legacy)==null,"Cleared recovery reappeared from legacy folder");
        }
        Check(File.ReadAllText(source)=="original","Auto-save changed the source project");
    }
    finally{folder.Delete(true);}
}
CheckRecovery(staged);
Console.WriteLine("Mesh draft checks passed.");
