namespace PointStudio;

internal sealed partial class Studio
{
    private readonly Dictionary<string,MeshData> manual=new(),completed=new();
    private readonly HashSet<string> unsaved=new();
    private MeshEditor? meshEditor;
    private readonly ActionButton localDensity=new("局部密度…");
    private readonly ActionButton editMesh=new("手动编辑",Tone.Dark);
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
        layers.LayerActions+=ShowLayerActions;
        center.Controls.AddRange([editMesh,localDensity]);
        tips.SetToolTip(localDensity,"在独立窗口圈选网格，增加或减少圈内顶点。");
        localDensity.Click+=async(_,_)=>await EditMesh(densityOnly:true);
        footer.Controls.Add(remaining);
        layers.PointCount=CurrentCount;
        layers.IsManual=it=>manual.ContainsKey(it.Id);
        layers.IsCompleted=it=>completed.ContainsKey(it.Id);
        tips.SetToolTip(editMesh,"在主窗口编辑网格。点击「保存修改」后才应用到本层。");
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
        localDensity.Enabled=editMesh.Enabled=idle&&layers.Current is {Safe:true} layer && File.Exists(layer.Original);
    }
    private bool ConfirmDiscardManual()
    {
        if(meshEditor?.Saving==true)return false;
        if(smoke)return true;
        if(meshEditor?.HasChanges==true)
        {
            var extra=unsaved.Count==0?"":recoveryCurrent?$"此前已确认的 {unsaved.Count} 层已在本机暂存。":
                $"另有 {unsaved.Count} 层修改未能完整暂存，退出后可能丢失。";
            return MessageBox.Show(this,"当前草稿尚未点击「保存修改」，退出后会丢失。"+(PendingMasks?"未保存的蒙版修改也会丢失。":"")+extra+"\r\n\r\n放弃草稿并退出？",
                "草稿未保存",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        if(PendingMasks)
            return MessageBox.Show(this,"还有剪贴蒙版或网格修改尚未保存。确定放弃并继续？","未保存的修改",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        if(unsaved.Count==0)return true;
        if(recoveryCurrent)
            return MessageBox.Show(this,$"有 {unsaved.Count} 层网格已在本机暂存，尚未写入工程。下次打开原工程时可以恢复。\r\n\r\n保留暂存并继续吗？",
                "网格尚未写入工程",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        return MessageBox.Show(this,$"有 {unsaved.Count} 层网格修改尚未保存。继续会丢失这些修改。\r\n\r\n要放弃并继续吗？",
            "网格尚未保存",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    // The draft clones the selected starting mesh before any edits.
    // Explicit source and regenerate commands bypass the preview.
    private async Task<MeshData?> StartMesh(Layer it,bool? useOriginal)
    {
        bool noPreview=canvas.ResultMesh==null;
        if(useOriginal==null)
        {
            if(layers.Current==it&&HasCurrentPreview(it))return canvas.ResultMesh;
            if(manual.TryGetValue(it.Id,out var pinned))return pinned;
            if(prepared.TryGetValue(it.Id,out var stage)&&(noPreview||!RecomputePrepared(it.Id)))return stage;
            if(noPreview && completed.TryGetValue(it.Id,out var done))return done;
        }
        var takeSource=useOriginal??(Small(it)||(!it.Default && noPreview));
        var request=RequestFor("edit",[it.Id]) with {EditOriginal=takeSource};
        var result=await RunTask(request,takeSource?"正在读取源网格…":"正在按当前参数准备可编辑网格…");
        return result?.Mesh;
    }
    private async Task<MeshData> CheckMesh(Layer item,MeshData mesh)
    {
        if(sourceStamp!=Stamp(source))throw new InvalidDataException("打开的工程已发生变化，请重新打开后再操作。");
        var request=RequestFor("validate",[item.Id]) with { ManualMeshes=new(){[item.Id]=mesh} };
        var reply=await Engine.Run(request,new Progress<Update>(),CancellationToken.None);
        if(sourceStamp!=Stamp(source))throw new InvalidDataException("校验期间源工程发生变化，未应用修改。");
        return reply.Mesh??throw new InvalidDataException("网格校验没有返回有效顶点。");
    }
    private async Task EditMesh(bool? useOriginal=null,bool densityOnly=false)
    {
        if(job!=null||meshEditor!=null||layers.Current is not {Safe:true} item||!File.Exists(item.Original))return;
        CancelNavigation();
        var mesh=await StartMesh(item,useOriginal);
        if(mesh==null||closeRequested||layers.Current!=item)return;
        if(densityOnly)
        {
            using var dialog=new DensityDialog(item,mesh,next=>CheckMesh(item,next));
            if(dialog.ShowDialog(this)==DialogResult.OK&&dialog.Result is {} result)
                await ApplyManual(result);
            return;
        }
        var editor=new MeshEditor(item,mesh,next=>CheckMesh(item,next),canvas.BackColor);
        editor.Cancelled+=()=>SetMeshEditor(null);
        editor.Saved+=async data=>{SetMeshEditor(null);await ApplyManual(data);};
        SetMeshEditor(editor);
        async Task ApplyManual(MeshData data)
        {
            PinMesh(item,data);
            await SaveRecovery();
            if(closeRequested)return;
            if(layers.Current==item)await Preview();
            Inform($"「{item.Display}」手动网格 {data.Points.Length} 点已加入待保存。{(recoveryCurrent?"已在本机暂存。":"")}点击「保存工程」写入文件。");
        }
    }
    private void SetMeshEditor(MeshEditor? editor)
    {
        SuspendLayout();
        var previous=meshEditor;
        meshEditor=editor;
        previous?.Dispose();
        // Keep the preview (including pan and zoom) intact while the draft is open.
        header.Enabled=sidebar.Enabled=editor==null;
        center.Visible=setup.Visible=locatorPanel.Visible=footer.Visible=editor==null;
        if(editor!=null)Controls.Add(editor);
        Arrange();
        ResumeLayout(false);
        if(editor!=null)editor.FocusCanvas();
        else editMesh.Focus();
    }
    private void PinMesh(Layer item,MeshData data)
    {
        prepared.Remove(item.Id);preparedInfo.Remove(item.Id);
        manual[item.Id]=data;
        unsaved.Add(item.Id);
        tried.Remove(item.Id);skipped.Remove(item.Id);written.Remove(item.Id);
        item.Picked=true;
        RefreshList();Highlight();
    }
    private async void ClearManual()
    {
        if(job!=null||layers.Current is not Layer item||!manual.ContainsKey(item.Id))return;
        if(MessageBox.Show(this,"取消本层手动设置并恢复自动布点？已导出的工程不受影响。","恢复自动",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        beforeAuto.Remove(item.Id);
        manual.Remove(item.Id);unsaved.Remove(item.Id);
        completed.Remove(item.Id);written.Remove(item.Id);tried.Remove(item.Id);
        await SaveRecovery();
        RefreshList();Highlight();
        Inform($"「{item.Display}」已恢复自动。原本已有网格的层可用「布点勾选层」重布。");
    }
}
