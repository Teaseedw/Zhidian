namespace PointStudio;

internal sealed partial class Studio
{
    private readonly Dictionary<string,MeshData> manual=new(),completed=new();
    private readonly HashSet<string> unsaved=new();
    private readonly ActionButton editMesh=new("手动编辑…",Tone.Dark);
    private readonly ActionButton remaining=new("一键布点剩余图层…",Tone.Primary);

    private int CurrentCount(Layer it)=>manual.GetValueOrDefault(it.Id)?.Points.Length??prepared.GetValueOrDefault(it.Id)?.Points.Length??completed.GetValueOrDefault(it.Id)?.Points.Length??it.Points;
    private bool Pending(Layer it)=>it.Safe&&!it.Unlocked&&it.Default&&!Small(it)&&!prepared.ContainsKey(it.Id)&&!completed.ContainsKey(it.Id)&&!manual.ContainsKey(it.Id);
    private string[] BatchIds(bool fillRemaining)=>all.Where(it=>it.Safe&&(fillRemaining?
        Pending(it)||manual.ContainsKey(it.Id)||prepared.ContainsKey(it.Id)||completed.ContainsKey(it.Id):it.Picked&&!Small(it))).Select(it=>it.Id).ToArray();
    private string FillCaption()
    {
        int auto=all.Count(Pending),hand=BatchIds(true).Length-auto,keep=all.Length-auto-hand;
        return $"自动布点 {auto} 层，带入已有结果 {hand} 层，保留其他 {keep} 层";
    }
    private void ConnectBatch()
    {
        ConnectRebuild();
        center.Controls.Add(editMesh);
        footer.Controls.Add(remaining);
        layers.PointCount=CurrentCount;
        layers.IsManual=it=>manual.ContainsKey(it.Id);
        layers.IsCompleted=it=>completed.ContainsKey(it.Id);
        tips.SetToolTip(editMesh,"手动增删、移动顶点或换边。未布点的层从试布开始，已布点的层优先打开现有网格。");
        remaining.Click+=async(_,_)=>await PreparePicked(true);
        editMesh.Click+=async(_,_)=>await EditMesh();
    }
    private void UpdateBatch()
    {
        UpdateRebuild();
        int pending=all.Count(Pending);
        bool idle=job==null;
        remaining.Visible=idle;
        remaining.Enabled=idle && pending>0;
        remaining.Text=source==""?"一键布点剩余图层":$"一键布点剩余 {pending:N0} 层";
        tips.SetToolTip(remaining,source==""?"打开工程后自动识别未布点的可编辑图层":
            FillCaption()+"\r\n处理整个工程的待布层，不受搜索、折叠或勾选限制。保留已有结果，暂不写文件。");
        editMesh.Enabled=idle&&layers.Current is {Safe:true} layer && File.Exists(layer.Original);
    }
    private bool ConfirmDiscardManual()
    {
        if(smoke)return true;
        if(PendingMasks)
            return MessageBox.Show(this,"还有剪贴蒙版或网格修改尚未保存。确定放弃并继续？","未保存的修改",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        if(unsaved.Count==0)return true;
        return MessageBox.Show(this,$"有 {unsaved.Count} 层网格修改尚未保存。继续会丢失这些修改。\r\n\r\n要放弃并继续吗？",
            "网格尚未保存",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    // Reusing a saved mesh is deliberate only for the fill-remaining path.
    // Explicit selection always lets the user compute a new version.
    private async Task<MeshData?> StartMesh(Layer it,bool? useOriginal)
    {
        if(useOriginal==null)
        {
            if(manual.TryGetValue(it.Id,out var pinned))return pinned.Clone();
            if(prepared.TryGetValue(it.Id,out var stage)&&(canvas.Original||!RecomputePrepared(it.Id)))return stage.Clone();
            if(canvas.Original && completed.TryGetValue(it.Id,out var done))return done.Clone();
        }
        var takeSource=useOriginal??(Small(it)||(!it.Default && canvas.Original));
        var request=RequestFor("edit",[it.Id]) with {EditOriginal=takeSource};
        var result=await RunTask(request,takeSource?"正在读取源网格…":"正在按当前参数准备可编辑网格…");
        return result?.Mesh;
    }
    private async Task<Reply> CheckMesh(Layer item,MeshData mesh)
    {
        if(sourceStamp!=Stamp(source))throw new InvalidDataException("打开的工程已发生变化，请重新打开后再操作。");
        var request=RequestFor("validate",[item.Id]) with { ManualMeshes=new(){[item.Id]=mesh} };
        var reply=await Engine.Run(request,new Progress<Update>(),CancellationToken.None);
        if(reply.Mesh==null)throw new InvalidDataException("网格校验没有返回有效顶点。");
        return reply;
    }
    private async Task EditMesh(bool? useOriginal=null)
    {
        if(job!=null||layers.Current is not {Safe:true} item||!File.Exists(item.Original))return;
        var mesh=await StartMesh(item,useOriginal);
        if(mesh==null||closeRequested)return;
        Reply? checkedMesh=null;
        async Task<string?> Validate(MeshData next)
        {
            try {checkedMesh=await CheckMesh(item,next);return null;}
            catch(Exception ex){return ex.Message;}
        }
        using var dialog=new MeshEditor(item,mesh,Validate);
        if(dialog.ShowDialog(this)!=DialogResult.OK||checkedMesh?.Mesh==null)return;
        PinMesh(item,checkedMesh.Mesh);
        if(layers.Current==item)await Preview();
        Inform($"「{item.Display}」手动网格 {checkedMesh.Mesh.Points.Length} 点已应用。请保存工程，自动布点会保留此层。");
    }
    private void PinMesh(Layer item,MeshData data)
    {
        prepared.Remove(item.Id);preparedFilters.Remove(item.Id);
        manual[item.Id]=data;
        unsaved.Add(item.Id);
        tried.Remove(item.Id);skipped.Remove(item.Id);written.Remove(item.Id);
        item.Picked=true;
        RefreshList();Highlight();
    }
    private void ClearManual()
    {
        if(job!=null||layers.Current is not Layer item||!manual.ContainsKey(item.Id))return;
        if(MessageBox.Show(this,"取消本层手动设置并恢复自动布点？已导出的工程不受影响。","恢复自动",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        manual.Remove(item.Id);unsaved.Remove(item.Id);
        completed.Remove(item.Id);written.Remove(item.Id);tried.Remove(item.Id);
        RefreshList();Highlight();
        Inform($"「{item.Display}」已恢复自动。原本已有网格的层可用「布点勾选层」重布。");
    }
}
