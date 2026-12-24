using System.Drawing.Drawing2D;
namespace PointStudio;

internal sealed partial class Studio
{
    private readonly MenuStrip menus=new(){AutoSize=false,Dock=DockStyle.None,GripStyle=ToolStripGripStyle.Hidden,
        BackColor=Ui.Header,ForeColor=Ui.Ink,Padding=Padding.Empty,Font=Ui.Font(9.5f),Renderer=new MenuStyle()};
    private readonly ActionButton learn=new("Learn style…",Tone.Dark),originalButton=new("Original");
    private readonly Label totals=TextLabel("",8.7f,false,Ui.Deep);
    private readonly Label layerState=TextLabel("",9f,false,Ui.Dim);
    private readonly ActionButton individual=new("Settings…"), restore=new("Use global",Tone.Link);
    private readonly Dictionary<string,LayerSetting> single=new();
    private readonly HashSet<string> tried=new(),skipped=new();
    private readonly Dictionary<string,int> written=new();
    private readonly List<Action> refreshMenu=new();

    private sealed class MenuStyle : ToolStripProfessionalRenderer
    {
        public MenuStyle(){RoundedEdges=false;}
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor=!e.Item.Enabled ? Ui.Dim : e.Item.Selected ? Ui.Accent : Ui.Ink;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if(e.ToolStrip is ToolStripDropDown)base.OnRenderToolStripBorder(e);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if(!e.Item.Enabled||(!e.Item.Selected&&!e.Item.Pressed))return;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using var shape=Ui.Rounded(new Rectangle(1,1,e.Item.Width-2,e.Item.Height-2),5);
            using var fill=new SolidBrush(Ui.Selected);
            e.Graphics.FillPath(fill,shape);
        }
    }
    private void ConnectDesktop()
    {
        header.Controls.AddRange([menus,learn]);
        sidebar.Controls.Add(totals);
        center.Controls.AddRange([originalButton,layerState,individual,restore]);
        totals.BackColor=Ui.Mist;
        totals.TextAlign=ContentAlignment.MiddleCenter;
        totals.AccessibleName="Project stats";
        setup.BackColor=Ui.Header;
        layersTitle.ForeColor=locatorTitle.ForeColor=setupTitle.ForeColor=Ui.Deep;
        title.ForeColor=Ui.Ink;
        tips.SetToolTip(totals,"Pending and manual counts cover editable layers. Manual layers count as meshed. Protected layers are listed separately.");
        tips.SetToolTip(individual,"Override this layer and select it. Other layers are unchanged.");
        tips.SetToolTip(restore,"Use global settings on this layer.");
        tips.SetToolTip(learn,"Learn a shareable profile from several meshed CMO3 files on this PC.");
        tips.SetToolTip(originalButton,"Show the original layer.");
        originalButton.Click+=(_,_)=>{if(layers.Current is {} row)ForgetPreview(row);ShowOriginal(); UpdateDesktop();};
        individual.Click+=(_,_)=>EditSingle();
        restore.Click+=(_,_)=>{if(layers.Current is Layer row&&manual.ContainsKey(row.Id))ClearManual();else RestoreSingle();};
        learn.Click+=(_,_)=>LearnProfile();
        MainMenuStrip=menus;
        ToolStripMenuItem Group(string text)
        {
            var item=new ToolStripMenuItem(text){Padding=new Padding(this.D(5),0,this.D(5),0)};
            item.DropDownOpening+=(_,_)=>{foreach(var update in refreshMenu)update();};
            menus.Items.Add(item);return item;
        }
        void Add(ToolStripMenuItem parent,string label,Action go,Func<bool>? ready=null,string shortcut="",Keys keys=Keys.None)
        {
            var item=new ToolStripMenuItem(label){ShortcutKeyDisplayString=shortcut};
            item.Click+=(_,_)=>{if(meshEditor==null&&ready?.Invoke()!=false)go();};
            parent.DropDownItems.Add(item);
            Hotkeys.Register(item,keys);
            if(ready!=null)refreshMenu.Add(()=>item.Enabled=ready());
        }
        void Link(ToolStripMenuItem parent,string label,Button button,string shortcut="",Keys keys=Keys.None)
            =>Add(parent,label,button.PerformClick,()=>button.Enabled&&button.Visible,shortcut,keys);
        void Sep(ToolStripMenuItem parent)=>parent.DropDownItems.Add(new ToolStripSeparator());
        var files=Group("&File");
        Link(files,"Open CMO3…",open,"",Keys.Control|Keys.O);
        Add(files,"Save",async()=>await SaveCurrent(false),CanSaveCurrent,"",Keys.Control|Keys.S);
        Add(files,"Save as…",async()=>await SaveCurrent(true),CanSaveCurrent,"",Keys.Control|Keys.Shift|Keys.S);
        Sep(files);
        Link(files,"Mesh remaining",remaining,"",Keys.Control|Keys.Shift|Keys.B);
        Add(files,"Last report",OpenReport,()=>job==null&&File.Exists(reportPath));
        Sep(files);Add(files,"Exit",Close,null,"Alt+F4");
        var edit=Group("&Layers");
        Add(edit,"Find layer",()=>{search.Focus();search.SelectAll();},()=>search.Enabled,"",Keys.Control|Keys.F);
        Link(edit,"Unlock layers…",unlock,"",Keys.Control|Keys.U);
        Link(edit,"Mesh selected",prepare);
        Link(edit,"Select results",selectFiltered);
        Link(edit,"Select pending only",defaults);Link(edit,"Deselect all",clear);
        Sep(edit);
        Link(edit,"Preview",preview,"",Keys.F5);
        Link(edit,"Edit mesh…",editMesh,"",Keys.Control|Keys.M);
        Link(edit,"Local density…",localDensity);
        Add(edit,"Edit original mesh…",async()=>await EditMesh(true),()=>editMesh.Enabled);
        Add(edit,"Generate from settings…",async()=>await EditMesh(false),()=>editMesh.Enabled);
        Add(edit,"Remove manual edits",ClearManual,()=>job==null&&layers.Current is Layer row&&manual.ContainsKey(row.Id));
        Sep(edit);
        Link(edit,"Settings…",individual,"",Keys.Control|Keys.E);
        Add(edit,"Use global settings",RestoreSingle,()=>job==null&&layers.Current is Layer row&&single.ContainsKey(row.Id)&&!manual.ContainsKey(row.Id));
        Link(edit,"Clipping masks…",maskDetails);
        Add(edit,"Mesh with defaults",async()=>await PreparePicked(useDefaults:true),()=>job==null&&all.Any(x=>x.Picked&&x.Safe&&!manual.ContainsKey(x.Id)));
        var once=new ToolStripMenuItem("Symmetry for next run");
        edit.DropDownItems.Add(once);
        string[] modes=["Use profile","Auto","Left / right","Top / bottom","Both axes","Off"];
        for(int n=0;n<modes.Length;n++){
            int choice=n-1;
            Add(once,modes[n],()=>{onceSymmetry=choice;Inform("Next run uses "+modes[choice+1]+".");},()=>job==null);
            var entry=(ToolStripMenuItem)once.DropDownItems[n];
            once.DropDownOpening+=(_,_)=>entry.Checked=onceSymmetry==choice;
        }
        var view=Group("&View");
        Link(view,"Expand all",expand);Link(view,"Collapse all",collapse);
        Sep(view);Link(view,"Show original",originalButton);Link(view,"Fit to window",fit,"",Keys.Control|Keys.D0);
        Link(view,"Full model",figure);Link(view,"Locate layer",local);
        var cfg=Group("&Settings");
        Add(cfg,"Set defaults…",EditDefaults,()=>job==null);
        Add(cfg,"Shortcuts…",()=>Hotkeys.Configure(this),()=>job==null);
        Link(cfg,"Learn from projects…",learn,"",Keys.Control|Keys.L);
        Link(cfg,"Import profile…",loadProfile);Link(cfg,"Export global profile…",exportProfile);
        Link(cfg,"Advanced…",advanced);
        Sep(cfg);
        Add(cfg,"Chazi · 2 rows / auto limit",()=>LoadPreset("chazi.json"),()=>job==null);
        Add(cfg,"Basic · Auto limit",()=>LoadPreset("default.json"),()=>job==null);
        var help=Group("&Help");
        var tipsMenu=new ToolStripMenuItem("Meshing tips");
        help.DropDownItems.Add(tipsMenu);
        tipsMenu.DropDownItems.Add("Click Global · Type to adjust the detected category.");
        tipsMenu.DropDownItems.Add("Mesh with defaults uses your saved defaults.");
        tipsMenu.DropDownItems.Add("Find Outline only in Advanced.");
        Add(help,"Quick start",ShowIntroduction);
        Add(help,"User guide",()=>ReadGuide("Guide.txt"),null,"",Keys.F1);
        Add(help,"Release notes",()=>ReadGuide("Changelog.txt"));
        Add(help,"Learning and profiles",()=>ReadGuide("Profiles.md"));
        Add(help,"Layer status",()=>ShowInfo("Layer status guide",Legend));
        Add(help,"Credits",()=>ReadGuide("Credits.txt"));
        Sep(help);Add(help,"About Zhidian",AboutStudio);
    }
    private const string Legend="Pending layers still have the initial four vertices. Mesh remaining skips existing meshes regardless of filters or selection. Check the results as this is a geometric estimate.\r\n\r\nGlobal includes category overrides. Layer settings take priority. Remove manual edits before regenerating. The project limit applies across layers.\r\n\r\nPreview tests one layer. Mesh selected and Mesh remaining stage meshes in memory. Save when ready. Reopen exported copies to inspect the written meshes.\r\n\r\nClick a layer or folder to select it. Ctrl toggles, Shift selects a range, Ctrl+Shift adds a range. Folders include matching children even when collapsed. Folder checks select editable layers. Unlock protected layers before editing. Glue requires confirmation.";
    private void ReadGuide(string name)
    {
        try{ShowInfo("Zhidian  ·  "+Path.GetFileNameWithoutExtension(name),
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory,name)).ReplaceLineEndings("\r\n"));}
        catch(Exception e){Fail("Cannot open this file."+e.Message);}
    }
    private void AboutStudio()
    {
        using var dialog=new AboutBox();
        dialog.ShowDialog(this);
    }
    private void ArrangeDesktop(int z)
    {
        int D(int value)=>this.D(value);
        int right=warnings.Length>0?notices.Left:open.Left;
        int menuWidth=Math.Min(D(349),right-D(260));
        menus.SetBounds(D(151),D(7),menuWidth,D(35));
        learn.SetBounds(right-D(111),D(8),D(102),D(33));
        int remain=learn.Left-menus.Right-D(14);
        file.Visible=remain>D(58);file.SetBounds(menus.Right,0,Math.Max(1,remain),header.Height);
        totals.SetBounds(0,sidebar.Height-D(29),sidebar.Width,D(29));
        originalButton.SetBounds(z-D(67),D(5),D(63),D(27));
        int y=center.Height-D(42),w=center.Width;
        editMesh.SetBounds(w-D(92),y+D(5),D(84),D(32));
        localDensity.SetBounds(w-D(198),y+D(5),D(102),D(32));
        individual.SetBounds(w-D(296),y+D(5),D(94),D(32));
        restore.SetBounds((individual.Visible?individual.Left:localDensity.Left)-D(86),y+D(6),D(84),D(30));
        layerState.SetBounds(D(10),y,Math.Max(1,(restore.Visible?restore.Left:individual.Left)-D(14)),D(42));
    }
    private string StatusLabel(Layer item)=>skipped.Contains(item.Id)?"Skipped":
        written.ContainsKey(item.Id)?"Saved":tried.Contains(item.Id)?"Preview":"";
    private void UpdateDesktop()
    {
        var item=layers.Current;
        bool custom=item!=null&&single.ContainsKey(item.Id);
        bool idle=job==null;
        learn.Enabled=idle;
        bool pinned=item!=null&&manual.ContainsKey(item.Id);
        UpdateBatch();
        individual.Visible=!pinned;
        individual.Enabled=idle&&item?.Safe==true&&!pinned;
        restore.Visible=custom||pinned;
        restore.Enabled=idle&&(custom||pinned);
        restore.Text=pinned?"Undo edit":"Use global";
        tips.SetToolTip(restore,pinned?"Remove manual edits and use auto mesh.":"Use global settings.");
        originalButton.Enabled=idle&&item!=null&&!canvas.Original&&File.Exists(item.Original);
        totals.Text=source==""?"Click to view art":$"New {all.Count(Pending)}   ·   Done {all.Count(i=>i.Safe&&!Pending(i)&&!Small(i))}   ·   Edits {manual.Count}";
        if(Visible)foreach(var refresh in refreshMenu)refresh();
        layerState.ForeColor=custom?Ui.Teal:Ui.Dim;
        if(item==null)
        {
            layerState.Text=source==""?"Use ↑ or ↓ to preview layers":"No layer selected";
            tips.SetToolTip(layerState,null);return;
        }
        string origin=Pending(item)?"Pending":"Meshed";
        string setting=!item.Safe?"Locked":custom?"Custom":"Global";
        string result=written.TryGetValue(item.Id,out var pts)?$"Save {pts} vertices":StatusLabel(item);
        string status=origin+"  ·  "+item.Points+" pts  ·  "+setting+(result!=""?"  ·  "+result:"");
        if(completed.ContainsKey(item.Id))status=$"Saved  ·  {CurrentCount(item)} pts  ·  {setting}";
        else if(center.Width<this.D(510)&&custom)status=$"{item.Points} pts · Custom"+(result!=""?" · "+result:"");
        if(pinned)status=$"Manual  ·  {manual[item.Id].Points.Length} pts  ·  "+(unsaved.Contains(item.Id)?"Unsaved":"Saved");
        if(prepared.ContainsKey(item.Id)) status=$"Unsaved  ·  {CurrentCount(item)} pts  ·  Mesh selected to update";
        if(prepared.ContainsKey(item.Id)&&RecomputePrepared(item.Id))status="Settings changed. Mesh selected to update, or save the existing result.";
        if(Small(item))status=Faint(item)?$"Peak alpha {item.PeakAlpha}  ·  Skipped":$"Long side {item.PaintSize} px  ·  Skipped";
        if(!item.Safe)status="Locked  ·  "+item.Points+" pts  ·  "+item.Reason;
        if(item.Unlocked) status="Unlocked  ·  "+status;
        layerState.Text=center.Width<this.D(510)&&restore.Visible ? $"{CurrentCount(item)} pts" : status;
        var hint=pinned?"Manual edits take priority over global settings.":item.Safe?(custom?"Custom settings. Global threshold, canvas scaling and limit apply.":"Uses global settings."):item.Reason;
        string symmetryHint=item.Symmetric?"\r\n"+item.SymmetryHint:"";
        tips.SetToolTip(layerState,status+"\r\n"+item.Path+"\r\n"+item.Id+"\r\n"+hint+symmetryHint);
        previewTitle.Text=(canvas.Original?"Art   /   ":"Mesh   /   ")+item.Display+
            (item.Symmetric?"   ·   "+item.SymmetryTitle:"");
        tips.SetToolTip(previewTitle,item.Path+"\r\n"+item.Id+symmetryHint+(item.Safe?"":"\r\n"+item.Reason));
    }
    private void ShowOriginal()
    {
        var item=layers.Current;
        CancelNavigation();
        if(item?.LastPreview is {} last&&!PreviewValid(item,last))ForgetPreview(item);
        var cached=item?.LastPreview?.Reply;
        Bitmap? raw=ReadArtwork(cached?.Artwork??item?.Original);
        Bitmap? mask=ReadArtwork(cached?.Filtered);
        if(cached?.Filtered!=null&&mask==null)ForgetPreview(item!);
        if(item!=null&&raw==null)
        {
            canvas.Headline="No layer image";
            canvas.Caption=item.Safe?"Double-click to try a mesh preview.":item.Reason;
        }
        canvas.LoadLayer(item,raw,mask);
    }
    private void RecordResults(Reply result)
    {
        skipped.Clear();
        foreach(var row in result.Records)
        {
            if(row.Status=="saved")
            {
                written[row.Id]=row.Points??0;
                if(result.CompletedMeshes?.TryGetValue(row.Id,out var snapshot)==true)
                {
                    ForgetPreview(byId[row.Id]);
                    completed[row.Id]=snapshot;
                    prepared.Remove(row.Id);preparedInfo.Remove(row.Id);unsaved.Remove(row.Id);
                }
            }
            else if(row.Status=="skipped")skipped.Add(row.Id);
        }
        RefreshList();
    }
    private void EditSingle()
    {
        if(job!=null||layers.Current is not {Safe:true} item)return;
        var basis=single.GetValueOrDefault(item.Id)??new LayerSetting(profile,Types[category.SelectedIndex]);
        using var dialog=new LayerEditor(item,basis);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        ApplySingle(item,dialog.Result);
    }
    private void ApplySingle(Layer item,LayerSetting value)
    {
        single[item.Id]=value;
        item.Picked=true;
        tried.Remove(item.Id);
        RefreshList();Highlight();
        Inform("Selected with custom settings · "+item.Display+"."+(prepared.ContainsKey(item.Id)?"Preview again. Mesh selected to update staged results.":"Click Mesh selected to apply."));
    }
    private void RestoreSingle()
    {
        if(job!=null||layers.Current is not Layer item||!single.Remove(item.Id))return;
        tried.Remove(item.Id);
        RefreshList();Highlight();
        Inform(""+item.Display+" now uses global settings.");
    }
    private void GlobalSettingsChanged(bool globalFilterChanged)
    {
        CancelNavigation();
        tried.RemoveWhere(id=>(globalFilterChanged||!single.ContainsKey(id))&&!manual.ContainsKey(id));
        if(filter.SelectedIndex==9)RefreshList();
        if(layers.Current is Layer item&&(globalFilterChanged||!single.ContainsKey(item.Id))&&!manual.ContainsKey(item.Id)&&!canvas.Original)ShowOriginal();
        layers.Invalidate();
        UpdateDesktop();
        if(source!="")Inform(prepared.Count>0?"Generate again to apply changes. Save keeps existing results.":all.Any(Pending)?"Settings updated. Mesh remaining to process pending layers.":"Settings updated. Select layers and click Mesh selected to rebuild.");
    }
    private void UseProfile(Profile value)
    {
        settingProfile=true;
        followDetected=false;
        try{category.SelectedIndex=0;}finally{settingProfile=false;}
        SetProfile(value);
    }
    private void LoadPreset(string name)
    {
        try
        {
            UseProfile(Profile.Read(Path.Combine(Profile.Folder,name)));
            Inform("Switched to "+profile.Name+". Layer settings retained.");
        }
        catch(Exception ex){Fail(ex.Message);}
    }
    private void LearnProfile()
    {
        if(job!=null)return;
        using var dialog=new LearnDialog(profile);
        if(dialog.ShowDialog(this)!=DialogResult.OK||dialog.Learned==null)return;
        UseProfile(dialog.Learned.Clone());
        Inform("Applied "+profile.Name+". Export your profile to share it.");
    }
}
