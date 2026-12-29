namespace PointStudio;

internal sealed class RecoveryChoice:DeskDialog
{
    public RecoveryChoice(RecoverySnapshot snapshot,int unlock,int glued)
        :base("恢复未保存的网格",534,223+(unlock+glued>0?56:0))
    {
        int hand=snapshot.Layers.Count(e=>e.Manual);
        LabelAt(Path.GetFileName(snapshot.Source),20,12,494,32,11,true);
        LabelAt($"上次暂存  {snapshot.SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",20,45,494,24,9,false,Ui.Dim);
        LabelAt($"手动修改 {hand} 层    批量布点 {snapshot.Layers.Length-hand} 层",20,72,494,28,10,true,Ui.Teal);
        LabelAt("恢复后可继续编辑，点击「保存工程」才会写入文件。\r\n取消打开会保留暂存。删除暂存会直接打开原工程，无法撤销。",20,103,494,53);
        int y=168;
        if(unlock+glued>0)
        {
            var warning=unlock>0?$"恢复将重新解除 {unlock} 层的保护。":"";
            if(glued>0)warning+=$"\r\n包含 {glued} 个胶水层，保存可能改变胶水权重和接缝变形。";
            LabelAt(warning.Trim(),20,157,494,53,9,false,Ui.Hex("AC3325"));
            y+=56;
        }
        var resume=Place(new ActionButton("恢复网格",Tone.Primary){DialogResult=DialogResult.Yes},392,y,122,36);
        var cancel=Place(new ActionButton("取消打开"){DialogResult=DialogResult.Cancel},279,y,104,36);
        Place(new ActionButton("删除暂存"){DialogResult=DialogResult.No},20,y,104,36);
        CancelButton=cancel;
        ActiveControl=glued>0?cancel:resume;
        AcceptButton=glued>0?cancel:resume;
    }
}

internal sealed partial class Studio
{
    private MeshRecovery? recovery;
    private bool recoveryCurrent;
    private sealed record RecoveryPlan(MeshRecovery? File,RecoveryLayer[] Layers);

    // Serialize on a worker, while using the same busy/close guard as engine
    // jobs. A close request must not interrupt the flush and replacement.
    private async Task<T> RecoveryWork<T>(Func<T> work)
    {
        using var own=new CancellationTokenSource();
        job=own;
        stop.Enabled=false;
        UpdateControls();
        try{return await Task.Run(work);}
        finally
        {
            job=null;
            UpdateControls();
            if(closeRequested)BeginInvoke(Close);
        }
    }

    private async Task SaveRecovery()
    {
        recoveryCurrent=false;
        if(recovery is not {} store)return;
        // Confirmed meshes are immutable. Draft edits use a private copy.
        var snapshot=unsaved.Select(id=>{
            if(manual.TryGetValue(id,out var hand))return new RecoveryLayer(id,hand,true);
            var info=preparedInfo[id].Record;
            return new RecoveryLayer(id,prepared[id],false,info.Category,info.EdgeRoles);
        }).ToArray();
        var stamp=sourceStamp;
        try
        {
            await RecoveryWork(()=>{store.Write(stamp,snapshot);return true;});
            recoveryCurrent=snapshot.Length>0;
        }
        catch(Exception ex)
        {
            var note=snapshot.Length>0?"最新修改只保留在本窗口，请在退出前保存工程。":
                "旧暂存可能仍在，下次打开时请核对恢复时间。";
            MessageBox.Show(this,note+"\r\n请检查暂存目录的写入权限和磁盘空间。\r\n"+MeshRecovery.Folder+"\r\n"+ex.Message,"无法更新自动暂存",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    private async Task<RecoveryPlan?> PrepareRecovery(string path,(long Length,DateTime Modified) stamp,Layer[] items)
    {
        if(smoke)return new(null,[]);
        MeshRecovery? store=null;
        bool accepted=false;
        try
        {
            store=StringComparer.OrdinalIgnoreCase.Equals(path,recovery?.Source)
                ?recovery!:new MeshRecovery(MeshRecovery.Folder,path);
            RecoverySnapshot? snapshot;
            try
            {
                snapshot=await RecoveryWork(()=>store.Read(stamp,LocalFile("Recovery")));
                if(closeRequested)return null;
                if(snapshot!=null)
                {
                    var lookup=items.ToDictionary(item=>item.Id);
                    int unlock=0,glued=0;
                    foreach(var entry in snapshot.Layers)
                    {
                        if(!lookup.TryGetValue(entry.Id,out var row)||row.Width!=entry.Mesh.Width||
                            row.Height!=entry.Mesh.Height||!row.Safe&&!row.CanUnlock)
                            throw new InvalidDataException("图层、尺寸或保护状态与暂存时不一致。");
                        if(!row.Safe)unlock++;
                        if(row.Glued)glued++;
                    }
                    using var prompt=new RecoveryChoice(snapshot,unlock,glued);
                    var answer=prompt.ShowDialog(this);
                    if(answer is not (DialogResult.Yes or DialogResult.No))return null;
                    if(answer==DialogResult.No){store.Clear();snapshot=null;}
                }
            }
            catch(Exception ex) when(ex is InvalidDataException or System.Text.Json.JsonException)
            {
                var answer=MessageBox.Show(this,ex.Message+"\r\n\r\n为避免套用错误的网格，未恢复任何图层。"+
                    "\r\n是否删除旧暂存并继续打开？选「否」保留旧文件，本次打开不自动暂存。",
                    "无法恢复网格",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
                if(answer!=DialogResult.Yes)return new(null,[]);
                store.Clear();snapshot=null;
            }
            accepted=true;
            return new(store,snapshot?.Layers??[]);
        }
        catch(Exception ex)
        {
            MessageBox.Show(this,ex.Message+"\r\n本次打开不自动暂存，请及时保存工程。",
                "自动暂存不可用",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return new(null,[]);
        }
        finally
        {
            if(!accepted&&store!=recovery)store?.Dispose();
        }
    }

    private void RestoreRecovery(RecoveryPlan plan)
    {
        if(recovery!=plan.File)recovery?.Dispose();
        recovery=plan.File;
        recoveryCurrent=plan.Layers.Length>0;
        foreach(var entry in plan.Layers)
        {
            var row=byId[entry.Id];
            row.Safe=true;
            row.GlueConfirmed=row.Glued;
            row.Picked=true;
            unsaved.Add(entry.Id);
            if(entry.Manual)manual[entry.Id]=entry.Mesh;
            else
            {
                RememberBeforeAuto(entry.Id);
                prepared[entry.Id]=entry.Mesh;
                preparedInfo[entry.Id]=(GeometryKey(entry.Id),new LayerResult{
                    Id=entry.Id,Category=entry.Category??"",EdgeRoles=entry.EdgeRoles,Points=entry.Mesh.Points.Length});
            }
        }
    }
}
