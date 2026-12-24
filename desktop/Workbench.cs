namespace PointStudio;

internal sealed partial class Studio
{
    private readonly Panel locatorPanel=new(){BackColor=Ui.Panel};
    private readonly MeshView locator=new(){Locator=true,Headline="Open a model",AccessibleName="Scroll to zoom, drag to pan"};
    private readonly Label locatorTitle=TextLabel("Navigator",10,true);
    private readonly ActionButton full=new("Canvas"), figure=new("Model"), local=new("Layer");
    private readonly Label coords=TextLabel("",8.6f,false,Ui.Dim);
    private readonly Label sizeInfo=TextLabel("",8.6f,false,Ui.Dim);
    private readonly Label masksTitle=TextLabel("Clipping",10,true);
    private readonly Label clips=TextLabel("",8.7f,false,Ui.Ink);
    private readonly Label targets=TextLabel("",8.7f,false,Ui.Dim);
    private readonly ActionButton maskDetails=new("View");
    private readonly ActionButton notices=new("Project notes",Tone.Link);
    private readonly ActionButton advanced=new("Advanced…"), loadProfile=new("Import"),exportProfile=new("Export");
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
        tips.SetToolTip(full,"Show entire canvas. Double-click to reset.");
        tips.SetToolTip(figure,"Fit model.");
        tips.SetToolTip(local,"Zoom to selected layer.");
        tips.SetToolTip(advanced,"Adjust edge rows, detail, fill spacing and categories.");
        tips.SetToolTip(reset,"Restore saved defaults. Keep layer overrides.");
        full.Click+=(_,_)=>locator.ResetZoom();
        figure.Click+=(_,_)=>locator.FocusFigure();
        local.Click+=(_,_)=>locator.FocusLayer();
        maskDetails.Click+=(_,_)=>ShowRelations();
        notices.Click+=(_,_)=>ShowInfo("Project notes",string.Join("\r\n\r\n",warnings));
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
        locatorTitle.Text=compact?"Map":"Navigator";
        full.Text=compact?"All":"Canvas";
        int button=compact?D(46):D(54);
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
                reply.Warnings=[..reply.Warnings,"Overview unavailable."+e.Message];
            }
        }
        var old=session;
        session=next;
        canvasWidth=reply.CanvasWidth;canvasHeight=reply.CanvasHeight;
        artBounds=reply.ArtBounds;
        warnings=reply.Warnings;
        locator.Headline="No overview";
        locator.ShowImage(bitmap);
        tips.SetToolTip(locator,$"{reply.OverviewNote}\r\nCanvas {canvasWidth} × {canvasHeight}");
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
            var visibility=current.Visible?"":"Hidden";
            coords.Text=$"X {b[0]:0.#}   Y {b[1]:0.#}    {visibility}";
            sizeInfo.Text=$"{b[2]:0.#} × {b[3]:0.#} px"+(current.Approximate?"   estimate":"");
        }
        else
        {
            coords.Text=canvasWidth>0?$"Canvas  {canvasWidth} × {canvasHeight}":"Select a layer to locate it";
            sizeInfo.Text="";
        }
        masksTitle.Text=$"Clipping  {maskCount}";
        tips.SetToolTip(masksTitle,$"{maskCount} clipped layers.");
        var masks=current?.Clips??[];
        string[] names=masks.Select(id=>byId.TryGetValue(id,out var layer)?layer.Name:id).ToArray();
        clips.Text=(current?.Inverted==true?"Inverted   ":"Source   ")+(names.Length>0?string.Join("、",names):"None");
        var children=current==null ? [] : clipSources.GetValueOrDefault(current.Id,[]);
        targets.Text=(children.Length>0?$"Used by {children.Length} layers   "+children[0].Name:"Not used as a mask");
        tips.SetToolTip(clips,clips.Text);
        tips.SetToolTip(targets,string.Join("\r\n",children.Take(16).Select(c=>c.Path)));
        if(current==null) {clips.Text=source==""?"Open a project to see masks":"No layer selected";targets.Text="";}
    }

    private void ShowRelations()
    {
        if(layers.Current is not Layer item)return;
        string Row(string id)=>byId.TryGetValue(id,out var source)?source.Path+"    ·    "+id:id;
        string Lines(IEnumerable<string> ids)=>ids.Any()?string.Join("\r\n",ids.Select(Row)):"None";
        var desc=$"Layer\r\n{Row(item.Id)}\r\n\r\nSources\r\n{Lines(item.Clips)}\r\n\r\nUsed by\r\n{Lines(clipSources.GetValueOrDefault(item.Id,[]).Select(k=>k.Id))}";
        if(item.Inverted)desc+="\r\n\r\nInverted mask enabled.";
        ShowInfo($"Clipping  ·  {maskCount} layers",desc);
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
            tips.SetToolTip(reset,code==""?"Restore saved defaults":"Reset only this category to its defaults");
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
        fields[4].Text=limit.Value<0?(all.Length==0?"Limit · Auto":"Auto "+(all.Length*100L).ToString("N0")):"Vertex limit";
        tips.SetToolTip(fields[4],Profile.ByKey("limit").Hint);
        var kind=category.SelectedIndex<=0?(automatic??CurrentType):Types[category.SelectedIndex];
        var settings=kind==null?null:profile.Overrides.GetValueOrDefault(kind);
        var tags=string.Join("\r\n",profile.Overrides.Select(pair=>
            Profile.Categories[pair.Key]+"    "+string.Join("，",pair.Value.Select(v=>Profile.ByKey(v.Key).Label+" "+v.Value))));
        string info=settings?.Count>0?$"{Profile.Categories[kind!]} · overrides {settings.Count}":
            profile.Overrides.Count>0?$"{profile.Overrides.Count} categories":"Global";
        var detected=Profile.Categories.GetValueOrDefault(kind??"","Pending");
        scope.Text=QuickScope==""?"Global · "+detected:"Edit · "+Profile.Categories[QuickScope];
        tips.SetToolTip(scope,"In Auto mode, click to switch between global and category settings."+info+"\r\n"+(profile.CaseLibrary is {Length:>0} id?profile.Name+"   ·   "+id:profile.Name)+
            "\r\nLayer overrides take priority over category and global settings.\r\n"+tags);
        scope.ForeColor=settings?.Count>0?Ui.Accent:Ui.Dim;
        foreach(var index in new[]{2,3})
        {
            string key=index==2?"density":"detail";
            string label=index==2?"Density":"Interior";
            if(QuickScope=="" && settings?.TryGetValue(key,out var custom)==true)
            {
                fields[index].Text=label+" → "+custom.ToString("0.##");
                fields[index].ForeColor=Ui.Accent;
                tips.SetToolTip(fields[index],Profile.ByKey(key).Hint+"\r\nCategory density  "+custom+"×");
            }
            else
            {
                fields[index].Text=label;fields[index].ForeColor=Ui.Dim;tips.SetToolTip(fields[index],Profile.ByKey(key).Hint);
            }
        }
    }
    private void ImportProfile()
    {
        using var dialog=new OpenFileDialog { Title="Import profile",InitialDirectory=Profile.Folder,Filter="Zhidian profile (*.json)|*.json" };
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try
        {
            var loaded=Profile.Read(dialog.FileName);
            UseProfile(loaded);
            Inform($"Loaded {profile.Name} · {profile.Overrides.Count} categories");
        }
        catch(Exception ex) {Fail("Import failed."+ex.Message);}
    }
    private void WriteProfile()
    {
        var valid=new string(profile.Name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
        using var dialog=new SaveFileDialog { Title="Export profile", FileName=valid+".json", DefaultExt="json",
            AddExtension=true, Filter="Zhidian profile (*.json)|*.json", OverwritePrompt=true };
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try { profile.Write(dialog.FileName); Inform("Exported profile   "+Path.GetFileName(dialog.FileName)); }
        catch(Exception ex){Fail(ex.Message);}
    }
}
