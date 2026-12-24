namespace PointStudio;

internal sealed class RecoveryChoice:DeskDialog
{
    public RecoveryChoice(RecoverySnapshot snapshot,int unlock,int glued)
        :base("Recover unsaved meshes",534,223+(unlock+glued>0?56:0))
    {
        int hand=snapshot.Layers.Count(e=>e.Manual);
        LabelAt(Path.GetFileName(snapshot.Source),20,12,494,32,11,true);
        LabelAt($"Last saved locally  {snapshot.SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",20,45,494,24,9,false,Ui.Dim);
        LabelAt($"Manual edits on {hand} layers    Auto meshes on {snapshot.Layers.Length-hand} layers",20,72,494,28,10,true,Ui.Teal);
        LabelAt("Review and edit, then click Save project to write changes.\r\nCancel keeps the recovery file. Delete opens the original and permanently discards recovered changes.",20,103,494,53);
        int y=168;
        if(unlock+glued>0)
        {
            var warning=unlock>0?$"Recovery will unlock {unlock} layers.":"";
            if(glued>0)warning+=$"\r\nIncludes {glued} glued layers. Saving may affect glue weights and seam deformation.";
            LabelAt(warning.Trim(),20,157,494,53,9,false,Ui.Hex("AC3325"));
            y+=56;
        }
        var resume=Place(new ActionButton("Recover",Tone.Primary){DialogResult=DialogResult.Yes},392,y,122,36);
        var cancel=Place(new ActionButton("Cancel"){DialogResult=DialogResult.Cancel},279,y,104,36);
        Place(new ActionButton("Delete"){DialogResult=DialogResult.No},20,y,104,36);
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
            var note=snapshot.Length>0?"Latest changes are only in memory. Save the project before closing.":
                "Older recovery data may remain. Check the timestamp when reopening.";
            MessageBox.Show(this,note+"\r\nCheck disk space and recovery folder permissions.\r\n"+MeshRecovery.Folder+"\r\n"+ex.Message,"Cannot update recovery file",MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
                            throw new InvalidDataException("Layers, dimensions or protection settings differ from the recovery file.");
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
                var answer=MessageBox.Show(this,ex.Message+"\r\n\r\nRecovery stopped to avoid applying an incorrect mesh. No changes made."+
                    "\r\nDelete the old recovery file and continue? No keeps it and turns off recovery for this session.",
                    "Cannot recover meshes",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
                if(answer!=DialogResult.Yes)return new(null,[]);
                store.Clear();snapshot=null;
            }
            accepted=true;
            return new(store,snapshot?.Layers??[]);
        }
        catch(Exception ex)
        {
            MessageBox.Show(this,ex.Message+"\r\nRecovery is off for this session. Save your project regularly.",
                "Recovery unavailable",MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
                prepared[entry.Id]=entry.Mesh;
                preparedInfo[entry.Id]=(GeometryKey(entry.Id),new LayerResult{
                    Id=entry.Id,Category=entry.Category??"",EdgeRoles=entry.EdgeRoles,Points=entry.Mesh.Points.Length});
            }
        }
    }
}
