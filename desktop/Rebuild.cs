namespace PointStudio;

internal sealed partial class Studio
{
    private readonly ActionButton unlock=new("解除保护…",Tone.Dark);
    private readonly ActionButton prepare=new("布点勾选层",Tone.Dark),saveReady=new("保存工程…",Tone.Primary);
    private readonly NumericUpDown smallSize=new(){Maximum=65535,AccessibleName="跳过长边不超过指定像素的小图层"};
    private readonly Label smallLabel=TextLabel("跳过小图层 ≤",9,false,Ui.Deep),pxLabel=TextLabel("px",9,false,Ui.Dim);
    private readonly Dictionary<string,MeshData> prepared=new();
    private readonly NumericUpDown alphaThreshold=Profile.ByKey("alphaThreshold").Numeric(0);
    private readonly NumericUpDown canvasAdapt=Profile.ByKey("canvasAdapt").Numeric(0);
    private readonly Label alphaLabel=TextLabel("Alpha 阈值",9,false,Ui.Deep);
    private readonly Label adaptLabel=TextLabel("按画布占比降密",9,false,Ui.Deep);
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
        string kind=local?.Category??Types[categoryPicker.Index];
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
        var type=local?.Category??Types[Math.Max(0,categoryPicker.Index)];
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
        const string alphaNote="0 关闭。1–254 时自动布点忽略 Alpha 小于或等于该值的像素。贴图不变，边缘和浅色阴影可能不再显示。整层低于阈值时跳过。";
        const string adaptNote="0 关闭。图层占画布越小，自动布点越疏。调高此值可加强降密，100 为最强。";
        foreach(var c in new Control[]{alphaLabel,alphaThreshold})tips.SetToolTip(c,alphaNote);
        foreach(var c in new Control[]{adaptLabel,canvasAdapt,adaptUnit})tips.SetToolTip(c,adaptNote);
        tips.SetToolTip(filterHint,alphaNote+"\r\n"+adaptNote);
        alphaLabel.Click+=(_,_)=>alphaThreshold.Focus();
        adaptLabel.Click+=(_,_)=>canvasAdapt.Focus();
        alphaThreshold.ValueChanged+=(_,_)=>ChangedSettings();
        canvasAdapt.ValueChanged+=(_,_)=>ChangedSettings();
        layers.IsPrepared=row=>prepared.ContainsKey(row.Id);
        string note="0～65535 px。"+Profile.ByKey("minLayerSize").Description+" 已经布好、待保存的网格不会被丢弃。";
        foreach(var c in new Control[]{smallSize,smallLabel,pxLabel})tips.SetToolTip(c,note);
        tips.SetToolTip(unlock,"Ctrl 点选、Shift 连选保护层后点击此处一次解锁。未选择时可一键解除全部。仅对本次打开的工程有效，不改变原工程锁定状态。");
        tips.SetToolTip(prepare,"按当前参数重新生成勾选层，暂不写文件。已手动修改的层保持不动。");
        tips.SetToolTip(saveReady,"保存或另存全部批次和手动修改，保留此前已保存的结果。不受当前勾选影响。");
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
        filterHint.Text=alphaThreshold.Value>0?$"Alpha ≤ {alphaThreshold.Value} 的细节可能消失":
            canvasAdapt.Value>0?"小部件按画布占比降密":"两项设为 0 时关闭";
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
        saveReady.Text=unsaved.Count>0?$"保存工程（待保存 {unsaved.Count} 层）…":"保存工程…";
        if(all.Length==0)return;
        int tiny=all.Count(Small);
        budget.Text=tiny>0?$"保护 {all.Count(x=>!x.Safe)} 层   ·   阈值跳过 {tiny} 层":$"原工程 {all.Sum(x=>x.Points):N0} 点   ·   保护 {all.Count(x=>!x.Safe)} 层";
        tips.SetToolTip(budget,$"原工程 {all.Sum(x=>x.Points):N0} 点，胶水 {all.Count(x=>x.Glued)} 层，本次解除保护 {all.Count(x=>x.Unlocked)} 层。");
    }
    private void UnlockLayers(Layer? current)
    {
        if(job!=null)return;
        if(current!=null&&!current.CanUnlock)
        {
            MessageBox.Show(this,current.Path+"\r\n"+current.Reason,"保留原网格",MessageBoxButtons.OK,MessageBoxIcon.Information);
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
                $"选中了 {glued.Length} 个胶水图层。重新布点可能改变胶水权重和接缝变形，建议先备份工程。\r\n\r\n{names}\r\n\r\n确定解除这些胶水层的保护吗？选「否」只处理其他层，选「取消」停止本次操作。",
                "确认解除胶水层保护",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button3);
                if(answer==DialogResult.Cancel)return;
                if(answer==DialogResult.Yes)foreach(var layer in glued)layer.GlueConfirmed=true;
            }
            valid=valid.Where(it=>!it.Glued||it.GlueConfirmed).ToArray();
        }
        var blocked=chosen.Where(it=>!it.CanUnlock).ToArray();
        if(!smoke&&blocked.Length>0)
            ShowInfo($"跳过 {blocked.Length} 层，保留原网格",string.Join("\r\n",blocked.Select(it=>it.Path+"  ·  "+it.Reason)));
        if(valid.Length==0)return;
        if(!keep)foreach(var row in all)row.Picked=false;
        foreach(var row in chosen)row.MarkedForUnlock=false;
        foreach(var row in valid){row.Safe=true;row.Picked=true;}
        refreshing=true;
        try {filter.SelectedIndex=keep?0:3;search.Clear();}finally{refreshing=false;}
        RefreshList();layers.SelectedItem=valid[0];Highlight();
        Inform($"已解锁并勾选 {valid.Length} 层。点「布点勾选层」生成网格，检查完再保存。");
    }
    private int onceSymmetry=-1;
    private async Task PreparePicked(bool fillRemaining=false,bool useDefaults=false)
    {
        if(job!=null)return;
        var ids=useDefaults?all.Where(it=>it.Safe&&it.Picked&&!manual.ContainsKey(it.Id)).Select(it=>it.Id).ToArray():fillRemaining?all.Where(Pending).Select(it=>it.Id).ToArray():BatchIds(false).Where(id=>!manual.ContainsKey(id)&&!BelowThreshold(byId[id])).ToArray();
        if(ids.Length==0)return;
        int hidden=ids.Length-layers.Items.Count(it=>it.Picked&&it.Safe&&!BelowThreshold(it)&&!manual.ContainsKey(it.Id));
        if(!fillRemaining&&!smoke&&hidden>0&&MessageBox.Show(this,$"本次重布 {ids.Length} 层，其中 {hidden} 层在当前筛选结果之外。一起处理吗？",
            "确认批量范围",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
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
        var result=await RunTask(request,fillRemaining?"正在为剩余图层布点…":"正在为勾选图层布点…");
        if(result?.CompletedMeshes==null||closeRequested)return;
        skipped.Clear();
        void Collect(Reply reply)
        {
            foreach(var r in reply.Records)
            {
                if(r.Status=="skipped"){skipped.Add(r.Id);continue;}
                skipped.Remove(r.Id);
                RememberBeforeAuto(r.Id);
                prepared[r.Id]=reply.CompletedMeshes![r.Id];
                preparedInfo[r.Id]=(GeometryKey(r.Id),r);
                unsaved.Add(r.Id);tried.Remove(r.Id);written.Remove(r.Id);
            }
        }
        Collect(result);
        if(!smoke&&!useDefaults&&skipped.Count>0)
        {
            var failed=result.Records.Where(r=>r.Status=="skipped").ToArray();
            var retry=failed.Where(r=>!(r.Error??"").Contains("仅外轮廓")).Select(r=>r.Id).ToArray();
            if(retry.Length>0 && MessageBox.Show(this,
                string.Join("\r\n",failed.Take(5).Select(r=>byId[r.Id].Name+" · "+r.Error))+
                $"\r\n\r\n是否只对失败的 {retry.Length} 层强行布点？保留原边，每层最多增加 512 点。忽略密度、对称和阈值，可能增加空面或细长面。建议另存副本。",
                "强行布点",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK)
            {
                // Include the successful layers verbatim in the model budget.
                var keep=result.CompletedMeshes.Keys.ToArray();
                var again=request with {Ids=[..retry,..keep],ForceIds=retry,
                    ManualMeshes=keep.ToDictionary(k=>k,k=>prepared[k]),PreservedIds=keep,
                    UnlockedIds=request.UnlockedIds?.Where(k=>retry.Contains(k)||keep.Contains(k)).ToArray(),
                    ConfirmedGlueIds=request.ConfirmedGlueIds?.Where(k=>retry.Contains(k)||keep.Contains(k)).ToArray()};
                var extra=await RunTask(again,"正在重试失败图层…");
                if(extra?.CompletedMeshes!=null){
                    foreach(var r in extra.Records.Where(r=>retry.Contains(r.Id))){
                        if(!extra.CompletedMeshes.TryGetValue(r.Id,out var mesh))continue;
                        RememberBeforeAuto(r.Id);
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
            ShowInfo($"跳过 {skipped.Count} 层，保留这些层之前的网格",
                string.Join("\r\n",skipped.Select(id=>byId[id].Path+"  ·  "+result.Records.FirstOrDefault(r=>r.Id==id)?.Error)));
        if(layers.Current is Layer row && prepared.ContainsKey(row.Id))await Preview();
        Inform(result.Message+$" 共 {unsaved.Count} 层待保存。可继续布点，检查完点「保存工程」。");
    }
}

internal sealed class UnlockDialog:DeskDialog
{
    private readonly HashSet<Layer> chosen=new();
    internal IEnumerable<Layer> Chosen=>chosen;
    internal bool KeepSelection=>keep.Checked;
    private readonly CheckBox keep=new(){Text="保留之前的勾选",AutoSize=false};
    private readonly CheckedListBox list=new(){CheckOnClick=true,IntegralHeight=false,HorizontalScrollbar=true,
        BorderStyle=BorderStyle.FixedSingle,BackColor=Color.White,ForeColor=Ui.Ink,AccessibleName="可多选的保护图层"};
    private readonly TextBox query=new(){PlaceholderText="搜索图层名、文件夹或 ID",BorderStyle=BorderStyle.FixedSingle};
    private readonly ActionButton ok=new("解锁并勾选",Tone.Primary);
    private readonly Label info;
    private readonly Layer[] locked;
    private Layer[] shown=[];
    private bool updating;
    public UnlockDialog(Layer[] source,Layer? current,string search):base("解除图层保护",730,536)
    {
        locked=source.Where(x=>!x.Safe).ToArray();
        if(current!=null){chosen.Add(current);keep.Checked=source.Any(x=>x.Unlocked&&x.Picked);}
        LabelAt("选择要重新布点的图层",19,10,420,31,12,true,Ui.Deep);
        LabelAt("仅本次解锁。关键形将按原网格插值，局部变形可能有差异，保存后请检查。",20,42,690,24);
        LabelAt("胶水层需要另行确认。可在主图层树按 Ctrl 点选、Shift 连选，再点「解除保护」。",20,66,690,23,9,false,Ui.Dim);
        Place(query,20,101,422,29);
        var select=Place(new ActionButton("全选搜索结果"),453,98,137,31);
        var clear=Place(new ActionButton("清空选择"),599,98,110,31);
        Place(list,20,141,689,285);
        list.Font=Ui.Font(10);
        info=LabelAt("",20,431,695,29,9,true,Ui.Teal);
        Place(keep,20,478,188,33);
        var unlockAll=Place(new ActionButton("一键解除全部保护"),222,475,188,36);
        unlockAll.Enabled=locked.Any(x=>x.CanUnlock);
        unlockAll.Click+=(_,_)=>{
            chosen.Clear();
            chosen.UnionWith(locked.Where(x=>x.CanUnlock));
            DialogResult=DialogResult.OK;
        };
        var cancel=Place(new ActionButton("取消"),464,475,87,36);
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
                list.Items.Add($"{(!x.CanUnlock?"只读跳过":x.Glued?"胶水需确认":"可解锁")}    {x.Path}    ·    {x.Id}    ·    {x.Points} 点    ·    {x.Reason}",chosen.Contains(x));
        }
        finally {list.EndUpdate();updating=false;}
        UpdateSummary();
    }
    private void UpdateSummary()
    {
        int valid=chosen.Count(x=>x.CanUnlock);
        info.Text=$"显示 {shown.Length} 层     已选 {chosen.Count} 层     可解锁 {valid} 层     跳过 {chosen.Count-valid} 层";
        ok.Enabled=chosen.Count>0;
    }
}
