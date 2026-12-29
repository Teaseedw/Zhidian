using System.Drawing.Drawing2D;
namespace PointStudio;

internal sealed partial class Studio
{
    private readonly MenuStrip menus=new(){AutoSize=false,Dock=DockStyle.None,GripStyle=ToolStripGripStyle.Hidden,
        BackColor=Ui.Header,ForeColor=Ui.Ink,Padding=Padding.Empty,Font=Ui.Font(9.5f),Renderer=new MenuStyle()};
    private readonly ActionButton learn=new("本地学习…",Tone.Dark),originalButton=new("看原图");
    private readonly Label totals=TextLabel("",8.7f,false,Ui.Deep);
    private readonly Label layerState=TextLabel("",9f,false,Ui.Dim);
    private readonly ActionButton individual=new("单层参数…"), restore=new("恢复统一",Tone.Link);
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
        totals.AccessibleName="源工程图层统计";
        setup.BackColor=Ui.Header;
        layersTitle.ForeColor=locatorTitle.ForeColor=setupTitle.ForeColor=Ui.Deep;
        title.ForeColor=Ui.Ink;
        tips.SetToolTip(totals,"仅统计可编辑层。待布为还需要自动生成网格的图层，手动层计入已布。保护层在下方单列。");
        tips.SetToolTip(individual,"只修改当前图层的参数。确认后将勾选本层，其他层保持原样。");
        tips.SetToolTip(restore,"本层取消独立设置，重新跟随统一参数。");
        tips.SetToolTip(learn,"选择自己的多个已布点 CMO3 工程，在本机生成可分享的参数文件。");
        tips.SetToolTip(originalButton,"从三图对照返回当前层独立原图。");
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
        var files=Group("文件(&F)");
        Link(files,"打开 CMO3 工程…",open,"",Keys.Control|Keys.O);
        Add(files,"保存",async()=>await SaveCurrent(false),CanSaveCurrent,"",Keys.Control|Keys.S);
        Add(files,"另存为…",async()=>await SaveCurrent(true),CanSaveCurrent,"",Keys.Control|Keys.Shift|Keys.S);
        Sep(files);
        Link(files,"一键布点剩余图层",remaining,"",Keys.Control|Keys.Shift|Keys.B);
        Add(files,"查看本次检查报告",OpenReport,()=>job==null&&File.Exists(reportPath));
        Sep(files);Add(files,"退出织点",Close,null,"Alt+F4");
        var edit=Group("图层(&L)");
        Add(edit,"搜索图层",()=>{search.Focus();search.SelectAll();},()=>search.Enabled,"",Keys.Control|Keys.F);
        Link(edit,"解除图层保护…",unlock,"",Keys.Control|Keys.U);
        Link(edit,"布点勾选层",prepare);
        Link(edit,"勾选筛选结果",selectFiltered);
        Link(edit,"仅勾选待自动布点层",defaults);Link(edit,"取消全部选中图层",clear);
        Sep(edit);
        Link(edit,"预览当前层",preview,"",Keys.F5);
        Link(edit,"手动编辑网格…",editMesh,"",Keys.Control|Keys.M);
        Link(edit,"局部密度…",localDensity);
        Add(edit,"从源网格编辑…",async()=>await EditMesh(true),()=>editMesh.Enabled);
        Add(edit,"从当前参数重新生成并编辑…",async()=>await EditMesh(false),()=>editMesh.Enabled);
        Add(edit,"撤销本层布点",async()=>await RestoreLayer(layers.Current,false),()=>CanRestoreLayer(layers.Current,false));
        Add(edit,"本层重置为默认四点",async()=>await RestoreLayer(layers.Current,true),()=>CanRestoreLayer(layers.Current,true));
        Add(edit,"取消本层手动编辑",ClearManual,()=>job==null&&layers.Current is Layer row&&manual.ContainsKey(row.Id));
        Sep(edit);
        Link(edit,"单独设置本层…",individual,"",Keys.Control|Keys.E);
        Add(edit,"本层恢复统一参数",RestoreSingle,()=>job==null&&layers.Current is Layer row&&single.ContainsKey(row.Id)&&!manual.ContainsKey(row.Id));
        Link(edit,"查看剪贴蒙版…",maskDetails);
        Add(edit,"按默认参数布点",async()=>await PreparePicked(useDefaults:true),()=>job==null&&all.Any(x=>x.Picked&&x.Safe&&!manual.ContainsKey(x.Id)));
        var once=new ToolStripMenuItem("本次对称布点");
        edit.DropDownItems.Add(once);
        string[] modes=["跟随配置","自动识别","左右对称","上下对称","双轴对称","关闭对称"];
        for(int n=0;n<modes.Length;n++){
            int choice=n-1;
            Add(once,modes[n],()=>{onceSymmetry=choice;Inform("下次布点将使用「"+modes[choice+1]+"」。");},()=>job==null);
            var entry=(ToolStripMenuItem)once.DropDownItems[n];
            once.DropDownOpening+=(_,_)=>entry.Checked=onceSymmetry==choice;
        }
        var view=Group("视图(&V)");
        Link(view,"展开全部文件夹",expand);Link(view,"收起全部文件夹",collapse);
        Sep(view);Link(view,"查看本层原图",originalButton);Link(view,"适配窗口",fit,"",Keys.Control|Keys.D0);
        Link(view,"查看全身",figure);Link(view,"定位局部",local);
        var cfg=Group("配置(&P)");
        Add(cfg,"更改默认设置…",EditDefaults,()=>job==null);
        Add(cfg,"快捷键设置…",()=>Hotkeys.Configure(this),()=>job==null);
        Link(cfg,"从本地工程学习…",learn,"",Keys.Control|Keys.L);
        Link(cfg,"导入个人配置…",loadProfile);Link(cfg,"导出统一配置…",exportProfile);
        Link(cfg,"高级参数…",advanced);
        Sep(cfg);
        Add(cfg,"茶籽qnq 默认 · 两排 / 自动上限",()=>LoadPreset("chazi.json"),()=>job==null);
        Add(cfg,"基础默认 · 自动上限",()=>LoadPreset("default.json"),()=>job==null);
        var help=Group("帮助(&H)");
        var tipsMenu=new ToolStripMenuItem("布点操作提示");
        help.DropDownItems.Add(tipsMenu);
        tipsMenu.DropDownItems.Add("单击「全局 · 类型」可切换到当前分类调整");
        tipsMenu.DropDownItems.Add("按默认参数布点仅使用保存的默认值");
        tipsMenu.DropDownItems.Add("仅外轮廓在高级参数中设置");
        Add(help,"快速入门",ShowIntroduction);
        Add(help,"使用说明",()=>ReadGuide("使用说明.txt"),null,"",Keys.F1);
        Add(help,"更新日志",()=>ReadGuide("更新日志.txt"));
        Add(help,"学习与个人配置",()=>ReadGuide("个人配置说明.md"));
        Add(help,"图层标记说明",()=>ShowInfo("如何看图层状态",Legend));
        Add(help,"组件及参考",()=>ReadGuide("组件及参考.txt"));
        Sep(help);Add(help,"关于织点",AboutStudio);
    }
    private const string Legend="源工程\r\n可编辑图层中，待布代表仍使用默认四点、未手动编辑且本次未保存的可编辑图层。「一键布点剩余」处理全部待布层，保留已做网格，不受勾选和筛选限制。这是按几何形状判断，无法推断作者意图。按 Ctrl 逐层点选或 Shift 连选保护层，再点「解除保护」。胶水层需要额外确认。\r\n\r\n参数来源\r\n统一表示跟随下方的统一参数，包含各分类覆盖。单独表示使用此层自己的参数。右键图层可撤销本层布点或重置为默认四点。手动网格优先，需先取消手动才能重新按参数布点。整模上限始终共用。\r\n\r\n本次操作\r\n已预览只显示试布结果。布点勾选层和一键布点剩余都暂不写文件。可分批布点、检查，最后点「保存工程」一起保存。已保存记录本次打开工程后保存过的图层。已跳过表示最近导出未能处理该层。当前窗口仍显示原工程，打开导出文件可查看已写入的网格。\r\n\r\n勾选范围\r\n单击图层或文件夹替换全工程选择。Ctrl 增减，Shift 连选，Ctrl+Shift 追加。范围内的文件夹包含筛选命中的折叠子层。箭头展开或收起，方框独立勾选，文件夹方框只勾选可编辑层。";
    private void ReadGuide(string name)
    {
        try{ShowInfo("织点  ·  "+Path.GetFileNameWithoutExtension(name),
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory,name)).ReplaceLineEndings("\r\n"));}
        catch(Exception e){Fail("无法打开说明文档。"+e.Message);}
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
        menus.SetBounds(D(147),D(7),menuWidth,D(35));
        learn.SetBounds(right-D(111),D(8),D(102),D(33));
        int remain=learn.Left-menus.Right-D(14);
        file.Visible=remain>D(58);file.SetBounds(menus.Right,0,Math.Max(1,remain),header.Height);
        totals.SetBounds(0,sidebar.Height-D(29),sidebar.Width,D(29));
        originalButton.SetBounds(z-D(67),D(5),D(63),D(27));
        int y=center.Height-D(42),w=center.Width;
        editMesh.SetBounds(w-D(103),y+D(5),D(95),D(32));
        localDensity.SetBounds(w-D(198),y+D(5),D(91),D(32));
        individual.SetBounds(w-D(296),y+D(5),D(94),D(32));
        restore.SetBounds((individual.Visible?individual.Left:localDensity.Left)-D(86),y+D(6),D(84),D(30));
        layerState.SetBounds(D(10),y,Math.Max(1,(restore.Visible?restore.Left:individual.Left)-D(14)),D(42));
    }
    private string StatusLabel(Layer item)=>skipped.Contains(item.Id)?"已跳过":
        written.ContainsKey(item.Id)?"已保存":tried.Contains(item.Id)?"已预览":"";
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
        restore.Text=pinned?"取消手动":"恢复统一";
        tips.SetToolTip(restore,pinned?"取消本层手动设置并恢复自动布点。":"恢复跟随统一设置。");
        originalButton.Enabled=idle&&item!=null&&!canvas.Original&&File.Exists(item.Original);
        totals.Text=source==""?"点击图层查看原画":$"待布 {all.Count(Pending)}   ·   已布 {all.Count(i=>i.Safe&&!Pending(i)&&!Small(i))}   ·   手动 {manual.Count}";
        if(Visible)foreach(var refresh in refreshMenu)refresh();
        layerState.ForeColor=custom?Ui.Teal:Ui.Dim;
        if(item==null)
        {
            layerState.Text=source==""?"单击图层查看原图，双击对照网格":"未选择图层";
            tips.SetToolTip(layerState,null);return;
        }
        string origin=Pending(item)?"待布点":"已布点";
        string setting=!item.Safe?"保护":custom?"单独参数":"统一参数";
        string result=written.TryGetValue(item.Id,out var pts)?$"保存 {pts} 点":StatusLabel(item);
        string status=origin+"  ·  "+item.Points+" 点  ·  "+setting+(result!=""?"  ·  "+result:"");
        if(completed.ContainsKey(item.Id))status=$"已保存  ·  {CurrentCount(item)} 点  ·  {setting}";
        else if(center.Width<this.D(510)&&custom)status=$"{item.Points} 点 · 单独"+(result!=""?" · "+result:"");
        if(pinned)status=$"手动网格  ·  {manual[item.Id].Points.Length} 点  ·  "+(unsaved.Contains(item.Id)?"待保存":"已保存");
        if(prepared.ContainsKey(item.Id)) status=$"待保存  ·  {CurrentCount(item)} 点  ·  再次布点勾选层可更新";
        if(prepared.ContainsKey(item.Id)&&RecomputePrepared(item.Id))status="参数已变  ·  勾选布点可更新，保存工程保留原结果";
        if(Small(item))status=Faint(item)?$"最高 Alpha {item.PeakAlpha}  ·  跳过自动布点":$"长边 {item.PaintSize} px  ·  跳过自动布点";
        if(!item.Safe)status="已保护  ·  "+item.Points+" 点  ·  "+item.Reason;
        if(item.Unlocked) status="已解锁  ·  "+status;
        layerState.Text=status;
        var hint=pinned?"手动结果已锁定，不随统一参数变化。":item.Safe?(custom?"本层参数独立。阈值、画布降密与整模上限使用统一值。":"本层使用统一参数。"):item.Reason;
        string symmetryHint=item.Symmetric?"\r\n"+item.SymmetryHint:"";
        tips.SetToolTip(layerState,status+"\r\n"+item.Path+"\r\n"+item.Id+"\r\n"+hint+symmetryHint);
        previewTitle.Text=(canvas.Original?"原图   /   ":"网格   /   ")+item.Display+
            (item.Symmetric?"   ·   "+item.SymmetryTitle:"");
        tips.SetToolTip(previewTitle,item.Path+"\r\n"+item.Id+symmetryHint+(item.Safe?"":"\r\n"+item.Reason));
    }
    private void ShowOriginal()
    {
        var item=layers.Current;
        CancelNavigation();
        if(item?.LastPreview is {} last&&!PreviewValid(item,last))ForgetPreview(item);
        var cached=item?.LastPreview?.Reply;
        var path=cached?.Artwork??item?.Original;
        string? filter=cached?.Filtered;
        bool defer=filter!=null&&MeshView.Large(item!)&&File.Exists(filter);
        Bitmap? mask=defer?null:ReadArtwork(filter);
        if(filter!=null&&!defer&&mask==null)ForgetPreview(item!);
        canvas.LoadLayer(item,path,mask,defer?filter:null);
        if(item!=null&&!canvas.HasImage)
        {
            canvas.Headline="未找到可显示的原图";
            canvas.Caption=item.Safe?"可双击尝试生成网格预览。":item.Reason;
        }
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
        var basis=single.GetValueOrDefault(item.Id)??new LayerSetting(profile,Types[categoryPicker.Index]);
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
        Inform("已单独设置并勾选「"+item.Display+"」。"+(prepared.ContainsKey(item.Id)?"可重新预览。点「布点勾选层」更新待存结果。":"点「布点勾选层」应用该层参数。"));
    }
    private void RestoreSingle()
    {
        if(job!=null||layers.Current is not Layer item||!single.Remove(item.Id))return;
        tried.Remove(item.Id);
        RefreshList();Highlight();
        Inform("「"+item.Display+"」已恢复统一参数。");
    }
    private void GlobalSettingsChanged(bool globalFilterChanged)
    {
        CancelNavigation();
        tried.RemoveWhere(id=>(globalFilterChanged||!single.ContainsKey(id))&&!manual.ContainsKey(id));
        if(filter.SelectedIndex==9)RefreshList();
        if(layers.Current is Layer item&&(globalFilterChanged||!single.ContainsKey(item.Id))&&!manual.ContainsKey(item.Id)&&!canvas.Original)ShowOriginal();
        layers.Invalidate();
        UpdateDesktop();
        if(source!="")Inform(prepared.Count>0?"预览和勾选布点按新参数处理。「保存工程」保留原结果。":all.Any(Pending)?"参数已更新。点右下角「一键布点剩余」处理所有待布层。":"参数已更新。要重布已有网格，请勾选图层后点「布点勾选层」。");
    }
    private void UseProfile(Profile value)
    {
        settingProfile=true;
        followDetected=false;
        try{categoryPicker.Reset(0);}finally{settingProfile=false;}
        SetProfile(value);
    }
    private void LoadPreset(string name)
    {
        try
        {
            UseProfile(Profile.Read(Path.Combine(Profile.Folder,name)));
            Inform("已切换至「"+profile.Name+"」。已有单层设置保留。");
        }
        catch(Exception ex){Fail(ex.Message);}
    }
    private void LearnProfile()
    {
        if(job!=null)return;
        using var dialog=new LearnDialog(profile);
        if(dialog.ShowDialog(this)!=DialogResult.OK||dialog.Learned==null)return;
        UseProfile(dialog.Learned.Clone());
        Inform("已应用「"+profile.Name+"」。可用「导出配置」与他人分享。");
    }
}
