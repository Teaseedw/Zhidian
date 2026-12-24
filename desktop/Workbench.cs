namespace PointStudio;

internal sealed partial class Studio
{
    private readonly Panel locatorPanel=new(){BackColor=Ui.Panel};
    private readonly MeshView locator=new(){Locator=true,Headline="打开文件后显示立绘",AccessibleName="立绘定位，滚轮缩放，拖动平移"};
    private readonly Label locatorTitle=TextLabel("立绘定位",10,true);
    private readonly ActionButton full=new("画布"), figure=new("全身"), local=new("局部");
    private readonly Label coords=TextLabel("",8.6f,false,Ui.Dim);
    private readonly Label sizeInfo=TextLabel("",8.6f,false,Ui.Dim);
    private readonly Label masksTitle=TextLabel("剪贴蒙版",10,true);
    private readonly Label clips=TextLabel("",8.7f,false,Ui.Ink);
    private readonly Label targets=TextLabel("",8.7f,false,Ui.Dim);
    private readonly ActionButton maskDetails=new("查看");
    private readonly ActionButton notices=new("工程提示",Tone.Link);
    private readonly ActionButton advanced=new("高级参数…"), loadProfile=new("导入配置"),exportProfile=new("导出配置");
    private Profile profile=Profile.Read(Path.Combine(Profile.Folder,"chazi.json"));
    private DirectoryInfo? session;
    private int canvasWidth,canvasHeight;
    private double[] artBounds=[];
    private string[] warnings=[];
    private bool settingProfile;
    private Dictionary<string,Layer> byId=new();
    private Dictionary<string,Layer[]> clipSources=new();
    private int maskCount;
    private static bool Supported(string path)=>Path.GetExtension(path).Equals(".cmo3",StringComparison.OrdinalIgnoreCase);
    private static void RemoveSession(DirectoryInfo? dir)
    {
        if(dir is null)return;
        try
        {
            if(dir.Exists&&dir.Name.StartsWith("Weave-",StringComparison.Ordinal)
                && StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),dir.Parent?.FullName))
                dir.Delete(recursive:true);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    private void ConnectWorkbench()
    {
        locatorPanel.Controls.AddRange([locatorTitle,full,figure,local,locator,coords,sizeInfo,masksTitle,maskDetails,clips,targets]);
        header.Controls.Add(notices);
        setup.Controls.AddRange([advanced,loadProfile,exportProfile]);
        locatorTitle.BackColor=Ui.Panel;
        tips.SetToolTip(full,"查看完整画布，双击立绘也可恢复画布。");
        tips.SetToolTip(figure,"缩放至立绘范围。");
        tips.SetToolTip(local,"以所选图层为中心放大显示。");
        tips.SetToolTip(advanced,"查看参数含义，调整护边、色界、补点间距和分类配置。");
        tips.SetToolTip(reset,"恢复「配置 → 更改默认设置」中保存的参数，保留单独设置的图层。");
        full.Click+=(_,_)=>locator.ResetZoom();
        figure.Click+=(_,_)=>locator.FocusFigure();
        local.Click+=(_,_)=>locator.FocusLayer();
        maskDetails.Click+=(_,_)=>ShowRelations();
        notices.Click+=(_,_)=>ShowInfo("工程提示",string.Join("\r\n\r\n",warnings));
        loadProfile.Click+=(_,_)=>ImportProfile();
        exportProfile.Click+=(_,_)=>WriteProfile();
        advanced.Click+=(_,_)=>{
            var code=QuickScope==""?CurrentType:QuickScope;
            using var dialog=new ProfileEditor(profile,code);
            if(dialog.ShowDialog(this)==DialogResult.OK) SetProfile(dialog.Edited);
        };
        foreach(var (field,control) in new[]{("density",density),("detail",detail),("limit",limit)})
        {
            var def=Profile.ByKey(field);
            control.Minimum=def.Min;control.Maximum=def.Max;control.Increment=def.Step;
            tips.SetToolTip(control,def.Hint);
        }
        SetProfile(profile);
    }

    private void ArrangeWorkbench()
    {
        int D(int n)=>this.D(n);
        int w=locatorPanel.Width,h=locatorPanel.Height;
        bool compact=w<D(244);
        int button=compact?D(40):D(45);
        int bx=w-button*3-D(12);
        locatorTitle.SetBounds(D(8),0,bx-D(9),D(36));
        for(int i=0;i<3;i++)(new[]{full,figure,local})[i].SetBounds(bx+i*(button+D(2)),D(5),button,D(27));
        int infoHeight=D(h<D(410)?122:138);
        int at=h-infoHeight;
        locator.SetBounds(0,D(37),w,Math.Max(1,at-D(37)));
        coords.SetBounds(D(9),at+D(2),w-D(16),D(20));
        sizeInfo.SetBounds(D(9),at+D(22),w-D(16),D(20));
        int my=at+infoHeight-D(80);
        int left=w-D(54);
        masksTitle.SetBounds(D(8),my,left-D(9),D(29));
        maskDetails.SetBounds(left,my,D(47),D(27));
        clips.SetBounds(D(9),my+D(29),w-D(17),D(23));
        targets.SetBounds(D(9),my+D(51),w-D(17),D(22));
        int sw=setup.Width;
        advanced.SetBounds(sw-D(298),D(5),D(87),D(28));
        loadProfile.SetBounds(sw-D(208),D(5),D(71),D(28));
        exportProfile.SetBounds(sw-D(134),D(5),D(71),D(28));
        int right=open.Left;
        notices.SetBounds(right-D(99),D(8),D(94),D(30));

    }

    private void OpenOverview(Reply reply,DirectoryInfo next)
    {
        Bitmap? bitmap=null;
        if(File.Exists(reply.Overview))
        {
            try
            {
                using var input=new Bitmap(reply.Overview);
                bitmap=new Bitmap(input);
            }
            catch(Exception e) when(e is ArgumentException or IOException or System.Runtime.InteropServices.ExternalException)
            {
                reply.Warnings=[..reply.Warnings,"整图定位暂不可用。"+e.Message];
            }
        }
        var old=session;
        session=next;
        canvasWidth=reply.CanvasWidth;canvasHeight=reply.CanvasHeight;
        artBounds=reply.ArtBounds;
        warnings=reply.Warnings;
        locator.Headline="无可用立绘";
        locator.ShowImage(bitmap);
        tips.SetToolTip(locator,$"{reply.OverviewNote}\r\n画布 {canvasWidth} × {canvasHeight} px\r\n滚轮缩放，按住左键拖动。");
        tips.SetToolTip(notices,string.Join("\r\n",warnings.Take(3)));
        RemoveSession(old);
    }
    private void ReindexClips()
    {
        byId=all.ToDictionary(it=>it.Id);
        clipSources=all.SelectMany(t=>t.Clips.Select(id=>(id,t))).GroupBy(g=>g.id)
            .ToDictionary(g=>g.Key,g=>g.Select(z=>z.t).ToArray());
        maskCount=all.Count(t=>t.Clips.Length>0);
    }
    private void UpdateWorkbench()
    {
        bool idle=job==null;
        var current=layers.Current;
        full.Enabled=figure.Enabled=locator.HasImage;
        local.Enabled=locator.CanLocate;
        maskDetails.Enabled=idle&&current!=null;
        notices.Visible=warnings.Length>0;
        notices.Enabled=idle;
        if(current?.Bounds is {Length:4} b)
        {
            var visibility=current.Visible?"":"隐藏";
            coords.Text=$"X {b[0]:0.#}   Y {b[1]:0.#}    {visibility}";
            sizeInfo.Text=$"{b[2]:0.#} × {b[3]:0.#} px"+(current.Approximate?"   估算位置":"");
        }
        else
        {
            coords.Text=canvasWidth>0?$"画布  {canvasWidth} × {canvasHeight} px":"选择图层后标出位置";
            sizeInfo.Text="";
        }
        masksTitle.Text=$"剪贴蒙版  {maskCount}";
        tips.SetToolTip(masksTitle,$"工程有 {maskCount} 个图层使用剪贴蒙版。");
        var masks=current?.Clips??[];
        string[] names=masks.Select(id=>byId.TryGetValue(id,out var layer)?layer.Name:id).ToArray();
        clips.Text=(current?.Inverted==true?"反转蒙版   ":"来源   ")+(names.Length>0?string.Join("、",names):"无");
        var children=current==null ? [] : clipSources.GetValueOrDefault(current.Id,[]);
        targets.Text=(children.Length>0?$"供 {children.Length} 层使用   "+children[0].Name:"未用作其他层的蒙版");
        tips.SetToolTip(clips,clips.Text);
        tips.SetToolTip(targets,string.Join("\r\n",children.Take(16).Select(c=>c.Path)));
        if(current==null) {clips.Text=source==""?"打开工程后可查看剪贴关系":"未选择图层";targets.Text="";}
    }

    private void ShowRelations()
    {
        if(layers.Current is not Layer item)return;
        string Row(string id)=>byId.TryGetValue(id,out var source)?source.Path+"    ·    "+id:id;
        string Lines(IEnumerable<string> ids)=>ids.Any()?string.Join("\r\n",ids.Select(Row)):"无";
        var desc=$"当前图层\r\n{Row(item.Id)}\r\n\r\n蒙版来源\r\n{Lines(item.Clips)}\r\n\r\n使用本层作为蒙版的图层\r\n{Lines(clipSources.GetValueOrDefault(item.Id,[]).Select(k=>k.Id))}";
        if(item.Inverted)desc+="\r\n\r\n当前图层已启用反转蒙版。";
        ShowInfo($"剪贴蒙版  ·  共 {maskCount} 个图层使用蒙版",desc);
    }
    private void ShowInfo(string title,string content)
    {
        using var dialog=new Form{Text=title,Font=Font,StartPosition=FormStartPosition.CenterParent,
            ShowInTaskbar=false,ClientSize=new Size(Math.Min(this.D(620),Width-this.D(60)),Math.Min(this.D(440),Height-this.D(80)))};
        dialog.Controls.Add(new TextBox { Text=content,Multiline=true,ScrollBars=ScrollBars.Vertical,ReadOnly=true,BackColor=Color.White,Dock=DockStyle.Fill });
        dialog.ShowDialog(this);
    }
    private bool followDetected;
    private string CurrentType=>layers.Current?.Detected??"";
    private string QuickScope=>category.SelectedIndex>0?Types[category.SelectedIndex]:followDetected?CurrentType:"";
    private void CopyQuickSettings()
    {
        var code=QuickScope;
        void Store(string key,decimal value)
        {
            if(code=="")profile.SetGlobal(key,value);
            else if(Profile.ByKey(key).AppliesTo.Contains(code)&&value!=profile.Effective(code,key))
                profile.SetOverride(code,key,value);
        }
        Store("rows",rows.SelectedIndex==0?3:2);
        Store("density",density.Value);
        Store("detail",detail.Value);
        Store("alphaThreshold",alphaThreshold.Value);
        profile.Params["limit"]=limit.Value;
        profile.Params["minLayerSize"]=smallSize.Value;
        profile.Params["canvasAdapt"]=canvasAdapt.Value;
    }
    private void ShowQuickSettings()
    {
        settingProfile=true;
        try
        {
            var code=QuickScope;
            tips.SetToolTip(reset,code==""?"恢复保存的默认设置":"只恢复当前图层类型的默认参数");
            rows.SelectedIndex=profile.Effective(code,"rows")==3?0:1;
            density.Value=profile.Effective(code,"density");
            detail.Value=profile.Effective(code,"detail");
            limit.Value=profile.Params["limit"];
            smallSize.Value=profile.Params["minLayerSize"];
            alphaThreshold.Value=profile.Effective(code,"alphaThreshold");
            canvasAdapt.Value=profile.Params["canvasAdapt"];
            rows.Enabled=profile.Effective(code,"outlineOnly")==0;
            detail.Enabled=rows.Enabled&&code!="stroke";
        }
        finally{settingProfile=false;}
    }
    private void SetProfile(Profile updated)
    {
        profile=updated;
        ShowQuickSettings();
        ChangedSettings();
    }
    private Profile SavedDefaults()=>Profile.Read(!smoke&&File.Exists(DefaultFile)?DefaultFile:Path.Combine(Profile.Folder,"chazi.json"));
    private void ResetScope()
    {
        string code=QuickScope;
        if(code==""){RestoreDefaults();return;}
        try
        {
            var original=SavedDefaults();
            foreach(var def in Profile.Definitions.Where(d=>d.Overridable&&d.AppliesTo.Contains(code)))
                profile.SetOverride(code,def.Key,original.Overrides.TryGetValue(code,out var g)&&g.TryGetValue(def.Key,out var value)?value:null);
            SetProfile(profile);
        }
        catch(Exception ex){Fail(ex.Message);}
    }
    private void ShowProfile(string? automatic=null)
    {
        fields[4].Text=limit.Value<0?(all.Length==0?"上限 · 自动":"自动 "+(all.Length*100L).ToString("N0")):"整模点数上限";
        tips.SetToolTip(fields[4],Profile.ByKey("limit").Hint);
        var kind=category.SelectedIndex<=0?(automatic??CurrentType):Types[category.SelectedIndex];
        var settings=kind==null?null:profile.Overrides.GetValueOrDefault(kind);
        var tags=string.Join("\r\n",profile.Overrides.Select(pair=>
            Profile.Categories[pair.Key]+"    "+string.Join("，",pair.Value.Select(v=>Profile.ByKey(v.Key).Label+" "+v.Value))));
        string info=settings?.Count>0?$"{Profile.Categories[kind!]}覆盖 {settings.Count} 项":
            profile.Overrides.Count>0?$"{profile.Overrides.Count} 类有覆盖":"全局";
        var detected=Profile.Categories.GetValueOrDefault(kind??"","待识别");
        scope.Text=QuickScope==""?"全局 · "+detected:"调整 · "+Profile.Categories[QuickScope];
        tips.SetToolTip(scope,"自动识别时点击此处切换全局与当前分类。"+info+"\r\n"+(profile.CaseLibrary is {Length:>0} id?profile.Name+"   ·   "+id:profile.Name)+
            "\r\n单层设置优先，其余按分类和统一设置布点。\r\n"+tags);
        scope.ForeColor=settings?.Count>0?Ui.Accent:Ui.Dim;
        foreach(var index in new[]{2,3})
        {
            string key=index==2?"density":"detail";
            string label=index==2?"整体密度":"内部密度";
            if(QuickScope=="" && settings?.TryGetValue(key,out var custom)==true)
            {
                fields[index].Text=label+" → "+custom.ToString("0.##");
                fields[index].ForeColor=Ui.Accent;
                tips.SetToolTip(fields[index],Profile.ByKey(key).Hint+"\r\n当前分类按 "+custom+" 倍布点。");
            }
            else
            {
                fields[index].Text=label;fields[index].ForeColor=Ui.Dim;tips.SetToolTip(fields[index],Profile.ByKey(key).Hint);
            }
        }
    }
    private void ImportProfile()
    {
        using var dialog=new OpenFileDialog { Title="加载个人布点配置",InitialDirectory=Profile.Folder,Filter="织点配置 (*.json)|*.json" };
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try
        {
            var loaded=Profile.Read(dialog.FileName);
            UseProfile(loaded);
            Inform($"已载入「{profile.Name}」，{profile.Overrides.Count} 个分类有独立设置。");
        }
        catch(Exception ex) {Fail("配置未能载入。"+ex.Message);}
    }
    private void WriteProfile()
    {
        var valid=new string(profile.Name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
        using var dialog=new SaveFileDialog { Title="导出个人布点配置", FileName=valid+".json", DefaultExt="json",
            AddExtension=true, Filter="织点配置 (*.json)|*.json", OverwritePrompt=true };
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try { profile.Write(dialog.FileName); Inform("已导出个人配置    "+Path.GetFileName(dialog.FileName)); }
        catch(Exception ex){Fail(ex.Message);}
    }
}
