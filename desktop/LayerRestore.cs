namespace PointStudio;

internal sealed partial class Studio
{
    // Confirmed meshes are immutable. Keep one step per layer across Save As
    // and in-place saves, without retaining another copy of the whole model.
    private readonly Dictionary<string,(MeshData Mesh,bool Default)> beforeAuto=new();
    private void RememberBeforeAuto(string id)
    {
        var prior=prepared.GetValueOrDefault(id)??completed.GetValueOrDefault(id)??byId[id].SourceMesh;
        if(prior!=null)beforeAuto[id]=(prior,prior==byId[id].SourceMesh&&byId[id].Default);
    }
    private bool CanRestoreLayer(Layer? item,bool quad)
    {
        if(job!=null||meshEditor!=null||item is not {Safe:true,SourceMesh:not null})return false;
        if(quad)return !item.Unlocked&&!item.Glued;
        return beforeAuto.ContainsKey(item.Id);
    }
    private void ShowLayerActions(Layer item,Point at)
    {
        if(job!=null||meshEditor!=null||layers.Current!=item)return;
        var menu=new ContextMenuStrip();
        menu.Items.Add("撤销本层布点",null,async(_,_)=>await RestoreLayer(item,false)).Enabled=CanRestoreLayer(item,false);
        menu.Items.Add("本层重置为默认四点",null,async(_,_)=>await RestoreLayer(item,true)).Enabled=CanRestoreLayer(item,true);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("手动编辑网格…",null,async(_,_)=>await EditMesh()).Enabled=editMesh.Enabled;
        menu.Items.Add("单独设置本层…",null,(_,_)=>EditSingle()).Enabled=individual.Enabled;
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(layers,at);
    }
    private static MeshData DefaultQuad(Layer layer)=>new(){
        Width=layer.Width,Height=layer.Height,
        Points=[[layer.Width+1,-1],[-1,-1],[layer.Width+1,layer.Height+1],[-1,layer.Height+1]],
        Triangles=[[0,2,3],[0,3,1]],Restore="quad"
    };
    private async Task RestoreLayer(Layer? item,bool quad)
    {
        if(item==null||!CanRestoreLayer(item,quad))return;
        string id=item.Id;
        var current=manual.GetValueOrDefault(id)??prepared.GetValueOrDefault(id)??completed.GetValueOrDefault(id)??item.SourceMesh!;
        var previous=beforeAuto.GetValueOrDefault(id);
        var prior=quad?(item.Default?item.SourceMesh!:DefaultQuad(item)):previous.Mesh;
        if(!smoke && (quad||manual.ContainsKey(id)) &&
            MessageBox.Show(this,$"只修改「{item.Display}」({id})。\r\n当前 {current.Points.Length} 点将替换为 {prior.Points.Length} 点，其他图层保持不变。\r\n点击「保存工程」后写入文件。",quad?"重置为默认四点":"撤销本层布点",
                MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        CancelNavigation();
        // After overwriting a file, its old default quad is no longer the
        // current source. Request a new native quad, including its original UIDs.
        if(!quad&&previous.Default&&prior!=item.SourceMesh&&!item.Unlocked)prior=DefaultQuad(item);
        if((quad||previous.Default)&&prior==completed.GetValueOrDefault(id)&&item.Default&&!item.Unlocked)prior=DefaultQuad(item);
        var target=prior.Clone();
        target.Restore=prior==item.SourceMesh&&prior!=completed.GetValueOrDefault(id)?"source":prior.Restore;
        if(target.Restore=="source")target.AlphaThreshold=0;
        // The document engine validates this against the current texture,
        // protection flags and source before we touch any staged result.
        var reply=await RunTask(RequestFor("validate",[id]) with {ManualMeshes=new(){[id]=target}},"正在检查本层网格…");
        if(reply?.Mesh==null||closeRequested)return;
        if(Stamp(source)!=sourceStamp){Fail("工程已更改，请重新打开。");return;}
        if(quad)beforeAuto[id]=(current,current==item.SourceMesh&&item.Default);
        else beforeAuto.Remove(id);
        ForgetPreview(item);
        completed.Remove(id);
        PinMesh(item,target);
        await SaveRecovery();
        if(closeRequested)return;
        if(layers.Current==item)await Preview();
        Inform($"「{item.Display}」已恢复为 {target.Points.Length} 点，按手动网格保留。点「保存工程」写入，或点「取消手动」重新参与自动布点。");
    }
}
