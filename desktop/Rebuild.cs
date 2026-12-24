namespace PointStudio;

internal sealed partial class Studio
{
    private readonly ActionButton unlock=new("Unlock…",Tone.Dark);
    private readonly ActionButton prepare=new("Mesh selected",Tone.Dark),saveReady=new("Save project…",Tone.Primary);
    private readonly NumericUpDown smallSize=new(){Maximum=65535,AccessibleName="Skip layers with a long side up to this many pixels."};
    private readonly Label smallLabel=TextLabel("Skip size ≤",9,false,Ui.Deep),pxLabel=TextLabel("px",9,false,Ui.Dim);
    private readonly Dictionary<string,MeshData> prepared=new();
    private readonly NumericUpDown alphaThreshold=Profile.ByKey("alphaThreshold").Numeric(0);
    private readonly NumericUpDown canvasAdapt=Profile.ByKey("canvasAdapt").Numeric(0);
    private readonly Label alphaLabel=TextLabel("Alpha limit",9,false,Ui.Deep);
    private readonly Label adaptLabel=TextLabel("Canvas scaling",9,false,Ui.Deep);
    private readonly Label adaptUnit=TextLabel("%",9,false,Ui.Dim);
    private readonly Label filterHint=TextLabel("",9,false,Ui.Dim);
    private decimal lastThreshold;
    private (decimal Alpha,decimal Adapt,decimal Contrast) GlobalFilters=>(profile.Params["alphaThreshold"],canvasAdapt.Value,profile.Params["sizeContrast"]);
    private (decimal Alpha,decimal Adapt,decimal Contrast) lastFilters;
    // A preview or an explicit rebuild should follow geometry edits. Save
    // Prepared / Fill Remaining still use the confirmed mesh verbatim.
    private readonly Dictionary<string,(string Settings,LayerResult Record)> preparedInfo=new();
    private string GeometryKey(string id)
    {
        var local=single.GetValueOrDefault(id);
        var config=local?.Profile??profile;
        string kind=local?.Category??Types[category.SelectedIndex];
        var stamp=new System.Text.StringBuilder($"{kind}|{GlobalFilters}");
        foreach(var d in Profile.Definitions)
        {
            if(d.Key is "limit" or "minLayerSize" or "canvasAdapt" or "sizeContrast")continue;
            stamp.Append('|').Append(config.Params[d.Key].ToString("G29"));
            foreach(var (code,group) in config.Overrides)
                if((kind=="auto"||kind==code)&&group.TryGetValue(d.Key,out var value))
                    stamp.Append(';').Append(code).Append('=').Append(value.ToString("G29"));
        }
        return stamp.ToString();
    }
    private bool RecomputePrepared(string id)=>preparedInfo.TryGetValue(id,out var old)
        && !BelowThreshold(byId[id]) && old.Settings!=GeometryKey(id);
    private decimal Cutoff(Layer row)
    {
        var local=single.GetValueOrDefault(row.Id);
        var type=local?.Category??Types[Math.Max(0,category.SelectedIndex)];
        var code=type=="auto"?row.Detected:type;
        var cfg=local?.Profile??profile;
        if(code==""&&cfg.Overrides.Values.Any(v=>v.ContainsKey("alphaThreshold")))return 0;
        return cfg.Overrides.GetValueOrDefault(code)?.GetValueOrDefault("alphaThreshold",profile.Params["alphaThreshold"])??profile.Params["alphaThreshold"];
    }
    private bool Faint(Layer row)=>Cutoff(row)>0 && row.PeakAlpha>=0 && row.PeakAlpha<=Cutoff(row);
    private bool BelowThreshold(Layer row)=>Faint(row) || (smallSize.Value>0 && row.PaintSize>=0 && row.PaintSize<=smallSize.Value);
    private bool Small(Layer row)=>row.Safe && !manual.ContainsKey(row.Id) && !prepared.ContainsKey(row.Id)
        && BelowThreshold(row);
    private void ConnectRebuild()
    {
        sidebar.Controls.AddRange([unlock,smallLabel,smallSize,pxLabel,saveReady]);
        setup.Controls.AddRange([alphaLabel,alphaThreshold,adaptLabel,canvasAdapt,adaptUnit,filterHint]);
        layers.IsSmall=Small;
        layers.IsFaint=Faint;
        const string alphaNote="0 = off. Ignore pixels at or below this alpha (1–254).";
        const string adaptNote="0 = off. Higher values reduce density on small layers relative to the canvas.";
        foreach(var c in new Control[]{alphaLabel,alphaThreshold})tips.SetToolTip(c,alphaNote);
        foreach(var c in new Control[]{adaptLabel,canvasAdapt,adaptUnit})tips.SetToolTip(c,adaptNote);
        tips.SetToolTip(filterHint,alphaNote+"\r\n"+adaptNote);
        alphaLabel.Click+=(_,_)=>alphaThreshold.Focus();
        adaptLabel.Click+=(_,_)=>canvasAdapt.Focus();
        alphaThreshold.ValueChanged+=(_,_)=>ChangedSettings();
        canvasAdapt.ValueChanged+=(_,_)=>ChangedSettings();
        layers.IsPrepared=row=>prepared.ContainsKey(row.Id);
        string note="0–65535 px. "+Profile.ByKey("minLayerSize").Description+" Staged meshes are kept.";
        foreach(var c in new Control[]{smallSize,smallLabel,pxLabel})tips.SetToolTip(c,note);
        tips.SetToolTip(unlock,"Use Ctrl or Shift to select locked layers, then unlock.");
        tips.SetToolTip(prepare,"Regenerate selected meshes in memory. Keep manual edits.");
        tips.SetToolTip(saveReady,"Save all batches and manual edits regardless of current selection.");
        smallSize.ValueChanged+=(_,_)=>ChangedSettings();
        unlock.Click+=(_,_)=>UnlockLayers(null);
        prepare.Click+=async(_,_)=>await PreparePicked();
        saveReady.Click+=async(_,_)=>await SaveCurrent(false);
    }
    private void ArrangeDensityFilters()
    {
        int D(int n)=>this.D(n);
        int y=D(99),h=D(27);
        alphaLabel.SetBounds(D(12),y,D(76),h);
        alphaThreshold.SetBounds(D(90),y,D(67),h);
        adaptLabel.SetBounds(D(177),y,D(103),h);
        canvasAdapt.SetBounds(D(280),y,D(67),h);
        adaptUnit.SetBounds(D(351),y,D(21),h);
        filterHint.SetBounds(D(378),y,Math.Max(1,setup.Width-D(389)),h);
    }
    private bool UpdateThreshold()
    {
        filterHint.Text=alphaThreshold.Value>0?$"Alpha ≤ {alphaThreshold.Value} ignored":
            canvasAdapt.Value>0?"Small layers use lower density":"0 = off";
        filterHint.ForeColor=alphaThreshold.Value>0?Color.FromArgb(163,75,16):Ui.Dim;
        bool changed=lastFilters!=GlobalFilters;
        if(lastThreshold==smallSize.Value&&!changed)return false;
        lastThreshold=smallSize.Value;
        lastFilters=GlobalFilters;
        if(all.Length>0)
        {
            RefreshList();
            if(layers.Current is Layer active&&Small(active)) ShowOriginal();
        }
        return changed;
    }
    private void UpdateRebuild()
    {
        bool idle=job==null;
        smallSize.Enabled=idle;
        unlock.Enabled=idle&&all.Any(x=>!x.Safe);
        prepare.Enabled=idle&&all.Any(x=>x.Picked&&x.Safe&&!BelowThreshold(x)&&!manual.ContainsKey(x.Id));
        saveReady.Enabled=CanSaveCurrent();
        saveReady.Text=unsaved.Count>0?$"Save project ({unsaved.Count})…":"Save project…";
        if(all.Length==0)return;
        int tiny=all.Count(Small);
        budget.Text=tiny>0?$"Locked {all.Count(x=>!x.Safe)}  ·  Small {tiny}":$"Original {all.Sum(x=>x.Points):N0} pts  ·  Locked {all.Count(x=>!x.Safe)}";
        tips.SetToolTip(budget,$"Original {all.Sum(x=>x.Points):N0} pts  ·  Glue {all.Count(x=>x.Glued)}  ·  Open {all.Count(x=>x.Unlocked)}");
    }
    private void UnlockLayers(Layer? current)
    {
        if(job!=null)return;
        if(current!=null&&!current.CanUnlock)
        {
            MessageBox.Show(this,current.Path+"\r\n"+current.Reason,"Keep original mesh",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return;
        }
        var marked=all.Where(x=>x.MarkedForUnlock).ToArray();
        if(marked.Length>0 && (current==null || current.MarkedForUnlock))
        {
            ApplyUnlock(marked,true);
            return;
        }
        using var dialog=new UnlockDialog(all,current,search.Text);
        if(dialog.ShowDialog(this)==DialogResult.OK) ApplyUnlock(dialog.Chosen,dialog.KeepSelection);
    }
    private void ApplyUnlock(IEnumerable<Layer> requested,bool keep)
    {
        var chosen=requested.Distinct().ToArray();
        var valid=chosen.Where(it=>it.CanUnlock&&!it.Safe).ToArray();
        var glued=valid.Where(it=>it.Glued).ToArray();
        if(glued.Length>0)
        {
            var names=string.Join("\r\n",glued.Take(6).Select(x=>x.Path+"  ·  "+x.Id));
            if(glued.Length>6)names+="\r\n…";
            if(!smoke)
            {
                var answer=MessageBox.Show(this,
                $"Remeshing {glued.Length} glued layers may change the joins. Check seams and deformations before saving.\r\n\r\n{names}\r\n\r\nUnlock these layers?",
                "Unlock glued layers?",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button3);
                if(answer==DialogResult.Cancel)return;
                if(answer==DialogResult.Yes)foreach(var layer in glued)layer.GlueConfirmed=true;
            }
            valid=valid.Where(it=>!it.Glued||it.GlueConfirmed).ToArray();
        }
        var blocked=chosen.Where(it=>!it.CanUnlock).ToArray();
        if(!smoke&&blocked.Length>0)
            ShowInfo($"Skipped {blocked.Length}. Original mesh kept.",string.Join("\r\n",blocked.Select(it=>it.Path+"  ·  "+it.Reason)));
        if(valid.Length==0)return;
        if(!keep)foreach(var row in all)row.Picked=false;
        foreach(var row in chosen)row.MarkedForUnlock=false;
        foreach(var row in valid){row.Safe=true;row.Picked=true;}
        refreshing=true;
        try {filter.SelectedIndex=keep?0:3;search.Clear();}finally{refreshing=false;}
        RefreshList();layers.SelectedItem=valid[0];Highlight();
        Inform($"Unlocked {valid.Length} layers. Mesh selected, review and save.");
    }
    private int onceSymmetry=-1;
    private async Task PreparePicked(bool fillRemaining=false,bool useDefaults=false)
    {
        if(job!=null)return;
        var ids=useDefaults?all.Where(it=>it.Safe&&it.Picked&&!manual.ContainsKey(it.Id)).Select(it=>it.Id).ToArray():fillRemaining?all.Where(Pending).Select(it=>it.Id).ToArray():BatchIds(false).Where(id=>!manual.ContainsKey(id)&&!BelowThreshold(byId[id])).ToArray();
        if(ids.Length==0)return;
        int hidden=ids.Length-layers.Items.Count(it=>it.Picked&&it.Safe&&!BelowThreshold(it)&&!manual.ContainsKey(it.Id));
        if(!fillRemaining&&!smoke&&hidden>0&&MessageBox.Show(this,$"Remesh {ids.Length} layers including {hidden} outside this view?",
            "Confirm selection",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        var request=RequestFor("prepare",ids) with {ReportSkipped=true};
        if(useDefaults)
        {
            try {request=request with {Profile=SavedDefaults(),Category="auto",LayerSettings=null};}
            catch(Exception ex){Fail(ex.Message);return;}
        }
        else if(onceSymmetry>=0)
        {
            request.Profile!.Params["symmetryMode"]=onceSymmetry;
            if(request.LayerSettings!=null)
                foreach(var (key,setting) in request.LayerSettings.ToArray()){
                    var local=setting.Profile.Clone();local.Params["symmetryMode"]=onceSymmetry;
                    request.LayerSettings[key]=setting with {Profile=local};
                }
            onceSymmetry=-1;
        }
        var result=await RunTask(request,fillRemaining?"Meshing remaining layers…":"Meshing selected layers…");
        if(result?.CompletedMeshes==null||closeRequested)return;
        skipped.Clear();
        void Collect(Reply reply)
        {
            foreach(var r in reply.Records)
            {
                if(r.Status=="skipped"){skipped.Add(r.Id);continue;}
                skipped.Remove(r.Id);
                prepared[r.Id]=reply.CompletedMeshes![r.Id];
                preparedInfo[r.Id]=(GeometryKey(r.Id),r);
                unsaved.Add(r.Id);tried.Remove(r.Id);written.Remove(r.Id);
            }
        }
        Collect(result);
        if(!smoke&&!useDefaults&&skipped.Count>0)
        {
            var failed=result.Records.Where(r=>r.Status=="skipped").ToArray();
            var retry=failed.Where(r=>!(r.Error??"").Contains("Outline only")).Select(r=>r.Id).ToArray();
            if(retry.Length>0 && MessageBox.Show(this,
                string.Join("\r\n",failed.Take(5).Select(r=>byId[r.Id].Name+" · "+r.Error))+
                $"\r\n\r\nForce mesh on the {retry.Length} failed layers? Keeps existing edges and adds up to 512 vertices per layer. Ignores density, symmetry and threshold. May create empty or thin faces. Save a copy.",
                "Force mesh",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK)
            {
                // Include the successful layers verbatim in the model budget.
                var keep=result.CompletedMeshes.Keys.ToArray();
                var again=request with {Ids=[..retry,..keep],ForceIds=retry,
                    ManualMeshes=keep.ToDictionary(k=>k,k=>prepared[k]),PreservedIds=keep,
                    UnlockedIds=request.UnlockedIds?.Where(k=>retry.Contains(k)||keep.Contains(k)).ToArray(),
                    ConfirmedGlueIds=request.ConfirmedGlueIds?.Where(k=>retry.Contains(k)||keep.Contains(k)).ToArray()};
                var extra=await RunTask(again,"Retrying failed layers…");
                if(extra?.CompletedMeshes!=null){
                    foreach(var r in extra.Records.Where(r=>retry.Contains(r.Id))){
                        if(!extra.CompletedMeshes.TryGetValue(r.Id,out var mesh))continue;
                        prepared[r.Id]=mesh;preparedInfo[r.Id]=(GeometryKey(r.Id),r);
                        skipped.Remove(r.Id);unsaved.Add(r.Id);tried.Remove(r.Id);written.Remove(r.Id);
                    }
                    result=extra;
                }
            }
        }
        await SaveRecovery();
        if(closeRequested)return;
        RefreshList();Highlight();
        if(!smoke&&skipped.Count>0)
            ShowInfo($"Skipped {skipped.Count}. Previous meshes retained.",
                string.Join("\r\n",skipped.Select(id=>byId[id].Path+"  ·  "+result.Records.FirstOrDefault(r=>r.Id==id)?.Error)));
        if(layers.Current is Layer row && prepared.ContainsKey(row.Id))await Preview();
        Inform(result.Message+$" {unsaved.Count} layers ready to save. Continue meshing or save now.");
    }
}

internal sealed class UnlockDialog:DeskDialog
{
    private readonly HashSet<Layer> chosen=new();
    internal IEnumerable<Layer> Chosen=>chosen;
    internal bool KeepSelection=>keep.Checked;
    private readonly CheckBox keep=new(){Text="Keep previous selection",AutoSize=false};
    private readonly CheckedListBox list=new(){CheckOnClick=true,IntegralHeight=false,HorizontalScrollbar=true,
        BorderStyle=BorderStyle.FixedSingle,BackColor=Color.White,ForeColor=Ui.Ink,AccessibleName="Protected layers"};
    private readonly TextBox query=new(){PlaceholderText="Layer, folder or ID",BorderStyle=BorderStyle.FixedSingle};
    private readonly ActionButton ok=new("Unlock selected",Tone.Primary);
    private readonly Label info;
    private readonly Layer[] locked;
    private Layer[] shown=[];
    private bool updating;
    public UnlockDialog(Layer[] source,Layer? current,string search):base("Unlock layers",730,536)
    {
        locked=source.Where(x=>!x.Safe).ToArray();
        if(current!=null){chosen.Add(current);keep.Checked=source.Any(x=>x.Unlocked&&x.Picked);}
        LabelAt("Select layers to remesh",19,10,420,31,12,true,Ui.Deep);
        LabelAt("Session only. Keyforms are interpolated. Review deformations before saving.",20,42,690,24);
        LabelAt("Glue requires confirmation. Ctrl toggles, Shift selects a range.",20,66,690,23,9,false,Ui.Dim);
        Place(query,20,101,422,29);
        var select=Place(new ActionButton("Select results"),453,98,137,31);
        var clear=Place(new ActionButton("Clear"),599,98,110,31);
        Place(list,20,141,689,285);
        list.Font=Ui.Font(10);
        info=LabelAt("",20,431,695,29,9,true,Ui.Teal);
        Place(keep,20,478,188,33);
        var unlockAll=Place(new ActionButton("Unlock all"),222,475,188,36);
        unlockAll.Enabled=locked.Any(x=>x.CanUnlock);
        unlockAll.Click+=(_,_)=>{
            chosen.Clear();
            chosen.UnionWith(locked.Where(x=>x.CanUnlock));
            DialogResult=DialogResult.OK;
        };
        var cancel=Place(new ActionButton("Cancel"),464,475,87,36);
        Place(ok,560,475,149,36);
        cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
        ok.DialogResult=DialogResult.OK;AcceptButton=ok;
        list.ItemCheck+=(_,e)=>{
            if(updating)return;
            if(e.NewValue==CheckState.Checked)chosen.Add(shown[e.Index]);else chosen.Remove(shown[e.Index]);
            UpdateSummary();
        };
        query.TextChanged+=(_,_)=>Rebuild();
        select.Click+=(_,_)=>{chosen.UnionWith(shown);Rebuild();};
        clear.Click+=(_,_)=>{chosen.Clear();Rebuild();};
        query.Text=current==null?search:current.Id;
        Rebuild();
    }
    private void Rebuild()
    {
        var term=query.Text.Trim();
        shown=locked.Where(x=>x.Path.Contains(term,StringComparison.OrdinalIgnoreCase)||x.Id.Contains(term,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x=>x.Id.Equals(term,StringComparison.OrdinalIgnoreCase)).ThenByDescending(x=>x.CanUnlock).ToArray();
        updating=true;list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(var x in shown)
                list.Items.Add($"{(!x.CanUnlock?"Read only":x.Glued?"Glue":"Available")}    {x.Path}    ·    {x.Id}    ·    {x.Points} pts    ·    {x.Reason}",chosen.Contains(x));
        }
        finally {list.EndUpdate();updating=false;}
        UpdateSummary();
    }
    private void UpdateSummary()
    {
        int valid=chosen.Count(x=>x.CanUnlock);
        info.Text=$"Showing {shown.Length}     Selected {chosen.Count}     Eligible {valid}     Skipped {chosen.Count-valid}";
        ok.Enabled=chosen.Count>0;
    }
}
