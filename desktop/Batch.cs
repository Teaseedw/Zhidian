namespace PointStudio;

internal sealed partial class Studio
{
    private readonly Dictionary<string,MeshData> manual=new(),completed=new();
    private readonly HashSet<string> unsaved=new();
    private MeshEditor? meshEditor;
    private readonly ActionButton localDensity=new("Local density…");
    private readonly ActionButton editMesh=new("Edit mesh",Tone.Dark);
    private readonly ActionButton remaining=new("Mesh remaining…",Tone.Primary);

    private int CurrentCount(Layer it)=>manual.GetValueOrDefault(it.Id)?.Points.Length??prepared.GetValueOrDefault(it.Id)?.Points.Length??completed.GetValueOrDefault(it.Id)?.Points.Length??it.Points;
    private bool Pending(Layer it)=>it.Safe&&!it.Unlocked&&it.Default&&!Small(it)&&!prepared.ContainsKey(it.Id)&&!completed.ContainsKey(it.Id)&&!manual.ContainsKey(it.Id);
    private string[] BatchIds(bool fillRemaining)=>all.Where(it=>it.Safe&&(fillRemaining?
        Pending(it)||manual.ContainsKey(it.Id)||prepared.ContainsKey(it.Id)||completed.ContainsKey(it.Id):it.Picked&&!Small(it))).Select(it=>it.Id).ToArray();
    private string FillCaption()
    {
        int auto=all.Count(Pending),hand=BatchIds(true).Length-auto,keep=all.Length-auto-hand;
        return $"Generate {auto}, reuse {hand}, keep {keep}";
    }
    private void ConnectBatch()
    {
        ConnectRebuild();
        center.Controls.AddRange([editMesh,localDensity]);
        tips.SetToolTip(localDensity,"Lasso faces in a separate window to add or remove vertices.");
        localDensity.Click+=async(_,_)=>await EditMesh(densityOnly:true);
        footer.Controls.Add(remaining);
        layers.PointCount=CurrentCount;
        layers.IsManual=it=>manual.ContainsKey(it.Id);
        layers.IsCompleted=it=>completed.ContainsKey(it.Id);
        tips.SetToolTip(editMesh,"Edit in the main window. Click Apply to update this layer.");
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
        remaining.Text=source==""?"Mesh remaining":$"Mesh {pending:N0} left";
        tips.SetToolTip(remaining,source==""?"Detect editable layers without a mesh on open.":
            FillCaption()+"\r\nMesh all pending layers, including hidden search results and collapsed groups. Review before saving.");
        localDensity.Enabled=editMesh.Enabled=idle&&layers.Current is {Safe:true} layer && File.Exists(layer.Original);
    }
    private bool ConfirmDiscardManual()
    {
        if(meshEditor?.Saving==true)return false;
        if(smoke)return true;
        if(meshEditor?.HasChanges==true)
        {
            var extra=unsaved.Count==0?"":recoveryCurrent?$" Local recovery includes {unsaved.Count} layers.":
                $" Changes to {unsaved.Count} layers may be lost because recovery is incomplete.";
            return MessageBox.Show(this,"Your draft will be lost on exit. Click Apply to keep it."+(PendingMasks?" Unsaved mask edits will also be lost.":"")+extra+"\r\n\r\nDiscard draft and exit?",
                "Unsaved draft",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        if(PendingMasks)
            return MessageBox.Show(this,"Discard unsaved mask or mesh edits and continue?","Unsaved changes",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        if(unsaved.Count==0)return true;
        if(recoveryCurrent)
            return MessageBox.Show(this,$"Meshes for {unsaved.Count} layers are stored locally. Reopen the original project to recover them.\r\n\r\nKeep the recovery file and continue?",
                "Meshes pending save",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        return MessageBox.Show(this,$"Discard unsaved mesh edits on {unsaved.Count} layers and continue?",
            "Unsaved meshes",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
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
        var result=await RunTask(request,takeSource?"Reading original mesh…":"Preparing mesh…");
        return result?.Mesh;
    }
    private async Task<MeshData> CheckMesh(Layer item,MeshData mesh)
    {
        if(sourceStamp!=Stamp(source))throw new InvalidDataException("Project changed. Reopen it first.");
        var request=RequestFor("validate",[item.Id]) with { ManualMeshes=new(){[item.Id]=mesh} };
        var reply=await Engine.Run(request,new Progress<Update>(),CancellationToken.None);
        if(sourceStamp!=Stamp(source))throw new InvalidDataException("The source changed during validation. No changes were applied.");
        return reply.Mesh??throw new InvalidDataException("No valid vertices returned.");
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
            Inform($"{item.Display} · {data.Points.Length} edited vertices ready. {(recoveryCurrent?"Recovery saved. ":"")}Click Save project to write the file.");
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
        if(MessageBox.Show(this,"Remove manual edits from this layer? Exported files stay unchanged.","Use auto mesh",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        manual.Remove(item.Id);unsaved.Remove(item.Id);
        completed.Remove(item.Id);written.Remove(item.Id);tried.Remove(item.Id);
        await SaveRecovery();
        RefreshList();Highlight();
        Inform($"{item.Display} now uses auto mesh. Use Mesh selected to rebuild it.");
    }
}
