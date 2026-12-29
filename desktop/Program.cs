using System.Diagnostics;
using System.Drawing.Imaging;

namespace PointStudio;

internal static class Program
{
    internal static string VersionLabel => Application.ProductVersion;

    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool smoke=args.FirstOrDefault()=="--smoke";
        try
        {
            Profile.Initialize();
            using var main = new Studio(args,smoke);
            Application.Run(main);
            return main.Result;
        }
        catch(Exception ex)
        {
            if (smoke)
            {
                if (args.Length>=3) File.WriteAllText(args[2]+".log",ex.ToString());
            }
            else MessageBox.Show(ex.Message,"织点 · 无法启动",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal sealed partial class Studio : Form
{
    private readonly Panel header = new() { BackColor=Ui.Header };
    private readonly Panel sidebar = new() { BackColor=Ui.Panel };
    private readonly Panel center = new() { BackColor=Ui.Panel };
    private readonly Panel setup = new() { BackColor=Ui.Panel };
    private readonly Panel footer = new() { BackColor=Ui.Panel };
    private readonly PictureBox logo = new() { SizeMode=PictureBoxSizeMode.Zoom };
    private readonly Label title = TextLabel("织点",13,true);
    private readonly Label purpose = TextLabel("测试版\r\n"+Program.VersionLabel,8.5f,true,Ui.Accent);
    private readonly Label file = TextLabel("尚未打开工程",9.5f,false,Ui.Ink);
    private readonly ActionButton open = new("打开文件…", Tone.Primary);
    private readonly Label layersTitle = TextLabel("工程图层",11,true);
    private readonly Label searchLabel = TextLabel("搜索",9,false,Ui.Dim);
    private readonly Label layersInfo = TextLabel("",9,false,Ui.Dim);
    private readonly TextBox search = new() { PlaceholderText="搜索图层、路径或 ID", BorderStyle=BorderStyle.FixedSingle };
    private readonly ActionButton expand = new("展开",Tone.Link), collapse = new("收起",Tone.Link);
    private readonly ComboBox filter = Choice("全部图层","待自动布点","已有网格","已勾选","已保护","有剪贴蒙版","蒙版来源","单独参数","统一参数","已预览","已保存","已跳过","手动编辑","可解除保护","已解锁","胶水层","小图层","待保存","对称与镜像","单层对称","镜像配对","低透明度");
    private readonly ActionButton selectFiltered = new("勾选结果", Tone.Link);
    private readonly ActionButton defaults = new("只选待布", Tone.Link);
    private readonly ActionButton clear = new("取消全部选中图层",Tone.Primary);
    private readonly LayerTree layers = new();
    private readonly Label listNotice = TextLabel("打开工程后显示图层",9.5f,false,Ui.Dim);
    private readonly Label selection = TextLabel("已勾选 0 层",10,true,Ui.Accent);
    private readonly Label budget = TextLabel("",9,false,Ui.Dim);
    private readonly Label previewTitle = TextLabel("网格预览",11,true);
    private readonly ActionButton zoomOut = new("−"), zoomIn=new("+"), fit=new("适配");
    private readonly Label zoomLevel = TextLabel("—",9,false,Ui.Dim);
    private readonly MeshView canvas = new();
    private readonly Label setupTitle = TextLabel("统一参数",10,true);
    private readonly Label scope = TextLabel("",9,false,Ui.Dim);
    private readonly ActionButton reset = new("重置",Tone.Link);
    private readonly Label[] fields = new[] { "图层类型", "护边排数", "整体密度", "内部密度", "整模点数上限" }
        .Select(s => TextLabel(s,9,false,Ui.Dim)).ToArray();
    private readonly PresetChoice categoryPicker;
    private readonly ComboBox category = Choice("自动识别","面部细节","头发","身体 / 衣物","纯色皮肤","珠宝饰品","细线 / 绳带","长发","普通图层","睫毛");
    private static readonly string[] Types = ["auto","face","hair","body","skin","jewel","stroke","longHair","normal","eyelash"];
    private readonly ComboBox rows = Choice("三排","两排");
    private readonly NumericUpDown density=Profile.ByKey("density").Numeric(1), detail=Profile.ByKey("detail").Numeric(1);
    private readonly NumericUpDown limit = Profile.ByKey("limit").Numeric(0);
    private readonly Label state = TextLabel("拖入 CMO3 工程",9.5f,false,Ui.Dim);
    private readonly ProgressBar bar = new() { Maximum=1000, Visible=false };
    private readonly ActionButton preview = new("预览当前层");
    private readonly ActionButton stop = new("取消");
    private readonly ActionButton report = new("查看报告",Tone.Link);
    private readonly ToolTip tips = new() { InitialDelay=440, AutoPopDelay=14000 };
    private readonly bool smoke;
    private readonly string[] args;
    private bool refreshing, closeRequested;
    private string source="";
    private (long Length, DateTime Modified) sourceStamp;
    private string? reportPath;
    private Layer[] all=[];
    private int count;
    private CancellationTokenSource? job;
    public int Result { get; private set; }

    private static Label TextLabel(string text,float size,bool bold,Color? fore=null)
        => new() { Text=text,ForeColor=fore??Ui.Ink,Font=Ui.Font(size,bold),AutoSize=false,
                   TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true };
    private static ComboBox Choice(params string[] values)
    {
        var combo = new FocusChoice { DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.System,IntegralHeight=true };
        combo.Items.AddRange(values); combo.SelectedIndex=0;
        return combo;
    }
    public Studio(string[] args,bool smoke)
    {
        this.args=args; this.smoke=smoke;
        SuspendLayout();
        AutoScaleMode=AutoScaleMode.None;
        DoubleBuffered=true;
        Text=$"织点 测试版 {Program.VersionLabel} · CMO3 离线布点";
        StartPosition=FormStartPosition.CenterScreen;
        ShowInTaskbar=!smoke;
        if (smoke) Opacity=0;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        logo.Image=Icon?.ToBitmap();
        BackColor=Ui.Line;
        ForeColor=Ui.Ink;
        Font=Ui.Font();
        KeyPreview=true;
        Controls.AddRange([header,sidebar,center,setup,footer,locatorPanel]);
        header.Controls.AddRange([logo,title,purpose,file,open]);
        sidebar.Controls.AddRange([layersTitle,layersInfo,searchLabel,search,expand,collapse,filter,selectFiltered,defaults,clear,layers,listNotice]);
        center.Controls.AddRange([previewTitle,zoomOut,zoomLevel,zoomIn,fit,canvas]);
        setup.Controls.AddRange([setupTitle,scope,reset,category,rows,density,detail,limit]);
        setup.Controls.AddRange(fields);
        footer.Controls.AddRange([selection,budget,state,bar,preview,prepare,stop,report]);
        layersInfo.TextAlign=ContentAlignment.MiddleRight;
        listNotice.TextAlign=zoomLevel.TextAlign=ContentAlignment.MiddleCenter;
        search.AccessibleName="搜索图层、路径或 ID";
        filter.AccessibleName="图层筛选";
        searchLabel.Click+=(_,_)=>search.Focus();
        file.TextAlign=ContentAlignment.MiddleRight;
        var controls=Settings();
        for(int i=0;i<controls.Length;i++) controls[i].AccessibleName=fields[i].Text;
        tips.SetToolTip(selectFiltered,"勾选当前筛选中可编辑的全部图层，保留其他已选项");
        tips.SetToolTip(defaults,"只选未布点的可编辑图层。手动编辑和已经保存过的图层不参与自动布点。");
        tips.SetToolTip(clear,"取消所有图层勾选和待解锁标记，包括筛选外的图层。保留已布点结果。");
        tips.SetToolTip(category,"此类型用于跟随统一设置的图层。单独设置的图层按自己的类型处理。");
        tips.SetToolTip(rows,Profile.ByKey("rows").Hint);
        tips.SetToolTip(density,Profile.ByKey("density").Hint);
        tips.SetToolTip(detail,Profile.ByKey("detail").Hint);
        tips.SetToolTip(limit,Profile.ByKey("limit").Hint);
        tips.SetToolTip(preview,"在列表或画布按 ↑ / ↓ 切换预览，不改变勾选。");
        tips.SetToolTip(fit,"双击图像可恢复适配。滚轮缩放，按住左键平移。");
        tips.SetToolTip(zoomIn,"放大"); tips.SetToolTip(zoomOut,"缩小");
        open.Click += async (_,_) => await Browse();
        canvas.Click += async (_,_) => { if (canvas.OpenHint && job==null) await Browse(); };
        preview.Click += async (_,_) => await Preview();
        layers.Activated += async () => {
            if(layers.Current is {Safe:false} row) UnlockLayers(row);
            else if(preview.Enabled) await Preview();
        };
        layers.IsCustom = layer => single.ContainsKey(layer.Id);
        layers.ResultLabel = StatusLabel;
        expand.Click+=(_,_)=>layers.ExpandAll();
        collapse.Click+=(_,_)=>layers.CollapseAll();
        report.Click += (_,_) => OpenReport();
        stop.Click += (_,_) => Cancel();
        search.TextChanged += (_,_) => RefreshList();
        filter.SelectedIndexChanged += (_,_) => RefreshList();

        layers.SelectedIndexChanged += (_,_) => { if(!refreshing) Highlight(); };
        layers.ProjectLayers = () => all;
        layers.MarkChanged += SelectionChanged;
        selectFiltered.Click += (_,_) => { foreach(Layer item in layers.Items) item.Picked=item.Safe; SelectionChanged(); };
        clear.Click += (_,_) => { foreach(var item in all) item.MarkedForUnlock=item.Picked=false; SelectionChanged(); };
        defaults.Click += (_,_) => { foreach(var item in all) {item.MarkedForUnlock=false;item.Picked=Pending(item);} SelectionChanged(); };
        categoryPicker=new PresetChoice(category);
        ConnectDesktop();
        ConnectBatch();
        ConnectWorkbench();
        reset.Click += (_,_) => ResetScope();
        category.SelectedIndexChanged += (_,_) => {
            if(settingProfile)return;
            if(categoryPicker.Handle(()=>profile,updated=>{
                followDetected=false;
                SetProfile(updated);
                Inform("已应用「"+updated.Name+"」，沿用原图层类型。");
            },Types[categoryPicker.Index]))return;
            followDetected=false;
            ShowQuickSettings();
            ChangedSettings();
        };
        scope.Cursor=Cursors.Hand;
        scope.Click+=(_,_)=>{
            if(categoryPicker.Index!=0 || CurrentType=="")return;
            followDetected=!followDetected;
            ShowQuickSettings();ShowProfile();
        };
        if(!smoke)WindowPlacement.Track(this,"studio");
        rows.SelectedIndexChanged += (_,_) => ChangedSettings();
        density.ValueChanged += (_,_) => ChangedSettings();
        detail.ValueChanged += (_,_) => ChangedSettings();
        limit.ValueChanged += (_,_) => ChangedSettings();
        ConnectNavigation();
        canvas.ZoomChanged += UpdateZoom;
        canvas.FilterUnavailable+=item=>{
            if(item!=layers.Current)return;
            ForgetPreview(item);
            ShowOriginal();
            UpdateDesktop();
        };
        zoomIn.Click += (_,_) => canvas.Zoom(1.3f);
        zoomOut.Click += (_,_) => canvas.Zoom(1/1.3f);
        fit.Click += (_,_) => canvas.ResetZoom();
        KeyDown += (_,e) =>
        {
            if(e.KeyData is (Keys.Up or Keys.Down)&&meshEditor==null&&(canvas.Focused||layers.Focused))
            {
                e.SuppressKeyPress=true;
                if(job==null&&!canvas.Capture&&!layers.Capture)
                    PreviewAdjacent(e.KeyData==Keys.Up?-1:1);
                return;
            }
            if(e.KeyCode!=Keys.Escape)return;
            if(job!=null)Cancel();
            else if(previewDelay.Enabled||automaticPreview!=null)
            {
                CancelNavigation();
                Inform("已取消切层预览，可按 F5 重新生成。");
            }
        };
        KeyUp+=(_,e)=>{if(e.KeyCode==Keys.Space)meshEditor?.ReleaseOriginal();};
        Deactivate+=(_,_)=>{meshEditor?.ReleaseOriginal();};
        if (!smoke)
        {
            AllowDrop=true;
            DragEnter += (_,e) => e.Effect=job==null && meshEditor==null && Dropped(e)!=null ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += async (_,e) => { if(job==null && meshEditor==null && Dropped(e) is string path) await LoadProject(path); };
        }
        FormClosing += (_,e) =>
        {
            if(job==null) { e.Cancel=!ConfirmDiscardManual(); if(e.Cancel)closeRequested=false; return; }
            e.Cancel=true; closeRequested=true; Cancel();
        };
        FormClosed += (_,_) => {detection?.Cancel(); SaveLastSettings();};
        Shown += async (_,_) => await Startup();
        DpiChanged += (_,_) => BeginInvoke(Arrange);
        Resize += (_,_) => Arrange();
        var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(screen.Width,this.D(900)),Math.Min(screen.Height,this.D(570)));
        ClientSize = new Size(Math.Min(this.D(1390),screen.Width-this.D(48)),Math.Min(this.D(825),screen.Height-this.D(80)));
        ResumeLayout(false);
        Arrange();
        Highlight();
    }
    private Control[] Settings()=>[category,rows,density,detail,limit];
    private void Arrange()
    {
        if(WindowState==FormWindowState.Minimized || ClientSize.Width==0) return;
        int D(int n)=>this.D(n);
        int w=ClientSize.Width,h=ClientSize.Height;
        int a=D(49),f=D(61),s=D(138),edge=D(3);
        bool narrow=w<D(1130);
        int left=D(narrow?255:w<D(1300)?280:310);
        int locatorWidth=D(narrow?217:w<D(1300)?249:279);
        int right=w-left-locatorWidth-edge*2,body=h-a-f-edge-1;
        int sidebarHeight=meshEditor==null?body:h-a-edge;
        sidebar.Visible=meshEditor==null||w-left-edge>=D(604);
        if(meshEditor!=null)
        {
            int x=sidebar.Visible?left+edge:0;
            meshEditor.SetBounds(x,a+edge,w-x,sidebarHeight);
        }
        int setupWidth=narrow ? w-left-edge : right;
        header.SetBounds(0,0,w,a);
        sidebar.SetBounds(0,a+edge,left,sidebarHeight);
        center.SetBounds(left+edge,a+edge,right,body-s-edge);
        setup.SetBounds(left+edge,a+edge+body-s,setupWidth,s);
        locatorPanel.SetBounds(w-locatorWidth,a+edge,locatorWidth,narrow ? body-s-edge : body);
        footer.SetBounds(0,h-f,w,f);
        logo.SetBounds(D(12),D(10),D(29),D(29));
        title.SetBounds(D(43),0,D(53),a);
        purpose.SetBounds(D(96),0,D(51),a);
        open.SetBounds(w-D(117),D(8),D(105),D(33));
        layersTitle.SetBounds(D(10),0,D(95),D(34));
        layersInfo.SetBounds(D(87),0,left-D(192),D(34));
        unlock.SetBounds(left-D(97),D(3),D(89),D(29));
        searchLabel.SetBounds(D(11),D(35),D(36),D(25));
        search.SetBounds(D(48),D(36),left-D(58),D(26));
        filter.SetBounds(D(10),D(67),left-D(117),D(28));
        expand.SetBounds(left-D(103),D(66),D(48),D(27));
        collapse.SetBounds(left-D(55),D(66),D(48),D(27));
        int clearLeft=left-D(122),split=clearLeft/2;
        selectFiltered.SetBounds(0,D(95),split,D(28));
        defaults.SetBounds(split,D(95),clearLeft-split,D(28));
        clear.SetBounds(clearLeft,D(94),left-clearLeft-D(5),D(30));

        smallLabel.SetBounds(D(10),D(125),left-D(129),D(28));
        smallSize.SetBounds(left-D(113),D(126),D(74),D(26));
        pxLabel.SetBounds(left-D(34),D(125),D(33),D(27));
        layers.SetBounds(0,D(157),left,Math.Max(1,sidebarHeight-D(222)));
        saveReady.SetBounds(D(8),sidebarHeight-D(63),left-D(16),D(32));
        listNotice.SetBounds(0,D(165),left,D(43));
        int z=right-D(187);
        previewTitle.SetBounds(D(11),0,z-D(81),D(37));
        zoomOut.SetBounds(z,D(5),D(30),D(27));
        zoomLevel.SetBounds(z+D(30),D(5),D(54),D(27));
        zoomIn.SetBounds(z+D(84),D(5),D(30),D(27));
        fit.SetBounds(z+D(120),D(5),D(56),D(27));
        canvas.SetBounds(0,D(37),right,Math.Max(1,center.Height-D(79)));
        setupTitle.SetBounds(D(11),D(4),D(87),D(29));
        scope.SetBounds(D(98),D(4),setupWidth-D(400),D(29));
        reset.SetBounds(setupWidth-D(62),D(5),D(55),D(27));
        ArrangeDensityFilters();
        ArrangeWorkbench();
        ArrangeDesktop(z);
        var widgets=Settings();
        int xx=D(12); int available=setupWidth-D(24)-D(11)*4;
        double[] share=[.25,.16,.18,.18,.23];
        for(int i=0;i<widgets.Length;i++)
        {
            var fieldWidth=(int)Math.Round(available*share[i]);
            fields[i].SetBounds(xx,D(37),fieldWidth,D(23));
            widgets[i].SetBounds(xx,D(65),fieldWidth,D(28));
            xx+=fieldWidth+D(11);
        }
        selection.SetBounds(D(10),D(4),left-D(16),D(25));
        budget.SetBounds(D(10),D(28),left-D(16),D(24));
        int bx=w-D(443);
        int area=(report.Visible&&job==null ? bx-D(81) : bx)-left-D(23);
        if(job!=null)area=w-D(185)-left;
        state.SetBounds(left+D(11),job==null?D(5):D(4),area,job==null?D(49):D(30));
        bar.SetBounds(left+D(11),D(41),area,D(8));
        report.SetBounds(bx-D(81),D(10),D(78),D(40));
        preview.SetBounds(bx,D(10),D(102),D(40));
        prepare.SetBounds(bx+D(109),D(10),D(125),D(40));
        remaining.SetBounds(bx+D(241),D(10),D(190),D(40));
        stop.SetBounds(w-D(160),D(10),D(141),D(40));
    }

    private static string? Dropped(DragEventArgs e)
        => e.Data?.GetData(DataFormats.FileDrop) is string[] { Length:1 } paths &&
           Supported(paths[0]) ? paths[0] : null;
    private async Task Startup()
    {
        if(!smoke)
        {
            ResumeSettings();
            FirstLaunch();
            if(args.Length>0) await LoadProject(args[0]);
            return;
        }
        try
        {
            if(args.Length<3) throw new ArgumentException("--smoke <source.cmo3|-> <screenshot.png> [layer] [compact|profile|editor]");
            var mode=args.Length>4?args[4]:"";
            if(!Path.GetExtension(args[2]).Equals(".png",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("截图需为 .png");
            if(mode=="presets")
            {
                using var dialog=new PresetDialog(profile,"auto",Directory.CreateTempSubdirectory("Zhidian-test-").FullName);
                await CaptureDialog(dialog,args[2]);return;
            }
            if(mode=="learn")
            {
                using var dialog=new LearnDialog(profile);
                dialog.AddFiles(args.Skip(5));
                if(args.Length>5)
                {
                    await dialog.Analyze(true);
                    string json=Path.ChangeExtension(args[2],".json");
                    if(File.Exists(json))throw new IOException("验证配置需使用新文件名。");
                    dialog.Learned!.Write(json);
                    UseProfile(Profile.Read(json));
                }
                await CaptureDialog(dialog,args[2]);
                return;
            }
            if(mode=="about")
            {
                using var dialog=new AboutBox();
                await CaptureDialog(dialog,args[2]);return;
            }
            if(mode=="compact") ClientSize=new Size(this.D(930),this.D(550));
            if(mode=="profile" || mode=="global")
            {
                var config=Path.Combine(Profile.Folder,"portrait.json");
                using var dialog=new ProfileEditor(mode!="global" && File.Exists(config)?Profile.Read(config):profile,mode=="global"?"auto":"hair");
                await CaptureDialog(dialog,args[2]);
                return;
            }
            if(args[1]!="-")
            {
                await LoadProject(args[1]);
                var needle=args.Length>=4 ? args[3] : "";
                if(mode=="unlock")
                {
                    using var dlg=new UnlockDialog(all,null,needle=="-"?"":needle);
                    await CaptureDialog(dlg,args[2]);return;
                }
                if(mode=="rebuild")
                {
                    var chosenIds=needle.Split(',');
                    var picked=chosenIds.Select(id=>byId[id]).ToArray();
                    ApplyUnlock(picked,false);
                    if(picked.Any(x=>x.Glued&&x.Safe)||BatchIds(false).Length<2)throw new InvalidDataException("解锁选择异常");
                    smallSize.Value=65535;
                    if(BatchIds(false).Length!=0||prepare.Enabled)throw new InvalidDataException("未跳过小图层");
                    smallSize.Value=0;
                    await PreparePicked();
                    if(prepared.Count!=picked.Count(x=>x.Unlocked)||!saveReady.Enabled)throw new InvalidDataException("批量布点失败");
                    var req=RequestFor("save",prepared.Keys.ToArray(),Path.ChangeExtension(args[2],".cmo3"),true);
                    var result=await RunTask(req,"核对重布结果");
                    if(result==null||result.Records.Any(r=>r.Status!="saved"))throw new InvalidDataException("重布保存失败");
                    RecordResults(result);
                    if(unsaved.Count!=0||prepared.Count!=0)throw new InvalidDataException("保存状态异常");
                    needle=chosenIds.First(id=>byId[id].Unlocked);
                    smallSize.Value=16;
                }
                var chosen=all.First(it=>it.Safe && (it.Path.Contains(needle) || it.Id==needle || it.Name.Contains(needle)));
                layers.SelectedItem=chosen; chosen.Picked=true;
                SelectionChanged();
                if(mode=="portrait")SetProfile(Profile.Read(Path.Combine(Profile.Folder,"portrait.json")));
                if(mode=="layer-actions")await TestLayerActions(chosen,Path.GetFullPath(args[2]));
                if(mode=="single")
                {
                    using var edit=new LayerEditor(chosen,new LayerSetting(profile,"hair"));
                    await CaptureDialog(edit,args[2]);return;
                }
                if(!canvas.HasImage)throw new InvalidDataException("未显示原图");
                if(mode=="density")
                {
                    var start=await StartMesh(chosen,null)??throw new InvalidDataException("未收到局部密度网格");
                    using var dialog=new DensityDialog(chosen,start,next=>CheckMesh(chosen,next));
                    await CaptureDialog(dialog,args[2]);return;
                }
                if(mode=="navigate")
                {
                    await Preview();
                    await canvas.ArtworkReady;
                    var mesh=canvas.ResultMesh??throw new InvalidDataException("首层预览失败");
                    canvas.Zoom(1.5f);
                    int percent=canvas.Percent;
                    // Exercise a burst while the large preview is rendering,
                    // then navigate away before the next frame is published.
                    for(int i=0;i<4;i++){canvas.Zoom(2);canvas.Zoom(.5f);}
                    await canvas.ArtworkReady;
                    if(!canvas.HasImage||canvas.Percent!=percent||canvas.ResultMesh!=mesh)
                        throw new InvalidDataException("连续缩放改变了视角或预览网格");
                    canvas.Zoom(2);canvas.Zoom(.5f);
                    var marks=all.Select(it=>it.Picked).ToArray();
                    int step=chosen==layers.Items.Last()?-1:1;
                    PreviewAdjacent(step);
                    if(layers.Current==chosen)throw new InvalidDataException("切层失败");
                    PreviewAdjacent(-step);
                    await canvas.ArtworkReady;
                    if(layers.Current!=chosen||!canvas.HasImage||canvas.ResultMesh!=mesh||canvas.Percent!=percent||
                        !marks.SequenceEqual(all.Select(it=>it.Picked)))throw new InvalidDataException("切层改变了勾选、网格或视角");
                }
                if(mode=="editor")
                {
                    await EditMesh();
                    if(meshEditor==null||meshEditor.HasChanges||CanSaveCurrent()||sidebar.Enabled)
                        throw new InvalidDataException("手动编辑初始状态异常");
                }
                if(mode=="fill")
                {
                    foreach(var row in all)row.Picked=false;
                    search.Text=chosen.Id;
                    SelectionChanged();
                    int expect=all.Count(it=>it.Safe&&it.Default);
                    var selected=BatchIds(true);
                    if(!remaining.Enabled||count!=0||selected.Length!=expect||!remaining.Text.Contains(expect.ToString("N0")))
                        throw new InvalidDataException("未正确识别剩余层");
                    var target=Path.ChangeExtension(args[2],".cmo3");
                    var info=await RunTask(RequestFor("save",selected,target,true),"验证全部补布");
                    if(info==null||info.Records.Length!=expect||info.Records.Any(r=>r.Status!="saved"))
                        throw new InvalidDataException("未全部补齐");
                    RecordResults(info);
                    search.Clear();
                    if(remaining.Enabled||completed.Count!=expect||BatchIds(true).Length!=expect)
                        throw new InvalidDataException("补布后状态异常");
                    Inform(info.Message??"补布完成");
                }
                if(mode=="hand")
                {
                    var mesh=await StartMesh(chosen,null)??throw new InvalidDataException("未收到编辑网格");
                    var tri=mesh.Triangles.MaxBy(t=>t.Min(i=>t.Where(j=>j!=i).Min(j=>MeshTools.Dist2(mesh.Points[i],mesh.Points[j]))))!;
                    var draft=new MeshDraft(mesh);
                    draft.Edit(m=>MeshTools.Insert(m,[tri.Average(i=>mesh.Points[i][0]),tri.Average(i=>mesh.Points[i][1])],null));
                    foreach(int vertex in tri)draft.Edit(m=>MeshTools.Connect(m,vertex,mesh.Points.Length));
                    var validated=await draft.SaveAsync(data=>CheckMesh(chosen,data))??throw new InvalidDataException("未保存编辑网格");
                    PinMesh(chosen,validated);
                    if(!manual.ContainsKey(chosen.Id)||!BatchIds(true).Contains(chosen.Id))throw new InvalidDataException("手动网格缺失");
                    var next=all.First(it=>Pending(it)&&it.Name.Contains("刘海"));
                    var test=await RunTask(RequestFor("save",[next.Id],Path.ChangeExtension(args[2],".partial.cmo3")),"核对第一批");
                    RecordResults(test!);
                    if(Pending(next)||!unsaved.Contains(chosen.Id))throw new InvalidDataException("手动层状态异常");
                    var req=RequestFor("save",[chosen.Id,next.Id],Path.ChangeExtension(args[2],".cmo3"),true);
                    if(req.PreservedIds?.Single()!=next.Id||req.ManualMeshes?.Count!=2)throw new InvalidDataException("保留结果不符");
                    var second=await RunTask(req,"核对混合输出");
                    RecordResults(second!);
                    if(unsaved.Count!=0||completed.Count!=2||second!.Records.Any(row=>row.Status!="saved"))throw new InvalidDataException("手动或已写入网格被重排");
                }
                if(mode=="applied")
                {
                    UseProfile(Profile.Read(args[5]));
                    foreach(var row in all)row.Picked=row==chosen;
                    SelectionChanged();
                }
                if(mode=="demo"||mode=="batch"||mode=="compact")
                {
                    if(mode=="batch")foreach(var row in all)row.Picked=false;
                    var local=profile.Clone();
                    local.Params["density"]=.85m;
                    local.Overrides.Remove("hair");
                    ApplySingle(chosen,new(local,"hair"));
                }
                if(mode!="original"&&mode!="demo"&&mode!="fill"&&mode!="rebuild"&&mode!="editor"&&mode!="navigate")await Preview();
                if(mode=="batch")
                {
                    var other=all.First(x=>x.Safe&&x.Id!=chosen.Id&&x.Name.Contains("刘海"));
                    other.Picked=true;SelectionChanged();
                    string target=Path.ChangeExtension(args[2],".cmo3");
                    var info=await RunTask(RequestFor("save",[chosen.Id,other.Id],target),"测试单层及统一参数");
                    if(info==null||info.Records.Length!=2||info.Records.Any(r=>r.Status!="saved")
                        ||info.Records.Single(r=>r.Id==chosen.Id).Scope!="single"
                        ||info.Records.Single(r=>r.Id==other.Id).Scope!="global")throw new InvalidDataException("混合另存检查失败");
                    RecordResults(info);
                    Inform(info.Message??"已验证另存");
                    if(written.Count!=2)throw new InvalidDataException("另存状态未刷新");
                }
                if(mode=="focus")locator.FocusLayer();
                if(!canvas.HasImage) throw new InvalidDataException("无预览返回");
            }
            await Task.Delay(100);
            await canvas.ArtworkReady;
            using var image=new Bitmap(ClientSize.Width,ClientSize.Height);
            using(var g=Graphics.FromImage(image))
            {
                g.Clear(BackColor);
                foreach(Control item in Controls)
                {
                    if(!item.Visible)continue;
                    using var part=new Bitmap(item.Width,item.Height);
                    item.DrawToBitmap(part,item.ClientRectangle);
                    g.DrawImageUnscaled(part,item.Location);
                }
            }
            image.Save(args[2],ImageFormat.Png);
        }
        catch(Exception ex)
        {
            Result=2;
            if(args.Length>=3) File.WriteAllText(args[2]+".log",ex.ToString());
        }
        finally { Close(); }
    }
    private async Task CaptureDialog(Form dialog,string path)
    {
        dialog.Opacity=0;
        dialog.Show(this);
        await Task.Delay(150);
        using var shot=new Bitmap(dialog.ClientSize.Width,dialog.ClientSize.Height);
        using(var g=Graphics.FromImage(shot))
        {
            g.Clear(dialog.BackColor);
            foreach(Control control in dialog.Controls)
            {
                if(!control.Visible)continue;
                using var panel=new Bitmap(control.Width,control.Height);
                control.DrawToBitmap(panel,control.ClientRectangle);
                g.DrawImageUnscaled(panel,control.Location);
            }
        }
        shot.Save(path,ImageFormat.Png);
        dialog.Close();
    }
    private async Task Browse()
    {
        if (job!=null||meshEditor!=null) return;
        using var dialog = new OpenFileDialog { Title="打开 CMO3 工程", Filter="Cubism 工程 (*.cmo3)|*.cmo3", CheckFileExists=true, Multiselect=false };
        if (dialog.ShowDialog(this)==DialogResult.OK) await LoadProject(dialog.FileName);
    }
    private void Inform(string message)
    {
        state.Text=message;
        tips.SetToolTip(state,message);
    }
    private void Fail(string message)
    {
        if (smoke) throw new InvalidDataException(message);
        Inform("操作未完成，请检查工程和布点设置。");
        MessageBox.Show(this,message,"织点 · 操作未完成",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    private void OpenReport()
    {
        if(string.IsNullOrWhiteSpace(reportPath)) return;
        try
        {
            if(!File.Exists(reportPath) || !Path.GetExtension(reportPath).Equals(".html",StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("找不到本次生成的 HTML 报告。");
            Process.Start(new ProcessStartInfo(reportPath){ UseShellExecute=true });
        }
        catch(Exception ex) { Fail(ex.Message); }
    }
    private void UpdateZoom()
    {
        zoomOut.Enabled=zoomIn.Enabled=fit.Enabled=canvas.HasImage;
        zoomLevel.Text=canvas.HasImage?$"{canvas.Percent}%":"—";
    }
    private void UpdateControls()
    {
        bool idle=job==null;
        bool active=source!="" && idle;
        count=all.Count(l=>l.Picked && l.Safe);
        setup.Enabled=idle;
        open.Enabled=idle;
        search.Enabled=expand.Enabled=collapse.Enabled=filter.Enabled=layers.Enabled=active;
        selectFiltered.Enabled=active && layers.Items.Cast<Layer>().Any(x=>x.Safe && !x.Picked);
        defaults.Enabled=active && all.Any(Pending);
        int marked=all.Count(it=>it.MarkedForUnlock);
        clear.Enabled=active && (count!=0 || marked>0);
        prepare.Visible=preview.Visible=idle;
        bar.Visible=stop.Visible=!idle;
        report.Visible=idle && ClientSize.Width>=this.D(1040) && !string.IsNullOrWhiteSpace(reportPath);
        preview.Enabled=active && layers.Current is {Safe:true} canPreview&&!Small(canPreview);
        selection.Text=$"已勾选 {count:N0} 层";
        if (source!="")
        {
            int omit=all.Count(x=>x.Picked&&Small(x));
            selection.Text+=marked>0?$"  ·  待解锁 {marked} 层":omit>0?$"  ·  跳过 {omit} 层":$"   ·   {all.Where(x=>x.Picked && x.Safe).Sum(CurrentCount):N0} 点";
        }
        UpdateWorkbench();
        UpdateDesktop();
        Arrange();
    }
    private void ChangedSettings()
    {
        if(settingProfile)return;
        CopyQuickSettings(); ShowProfile();
        bool globalFilterChanged=UpdateThreshold();
        GlobalSettingsChanged(globalFilterChanged);
    }
    private CancellationTokenSource? detection;
    private async Task IdentifyCurrent(Layer? row)
    {
        detection?.Cancel();
        if(smoke||row==null||row.Detected!=""||session==null||!row.Safe||job!=null)return;
        using var own=new CancellationTokenSource();
        detection=own;
        try
        {
            await Task.Delay(240,own.Token);
            if(job!=null||layers.Current!=row||IsDisposed||session==null)return;
            var req=new Request("identify",source,null,[row.Id],session.FullName,InteractivePreview:true);
            var result=await Engine.Run(req,new Progress<Update>(),own.Token);
            if(own.IsCancellationRequested||IsDisposed||layers.Current!=row||result.Detected is not string code||
                !Profile.Categories.ContainsKey(code))return;
            row.Detected=code;
            if(followDetected)ShowQuickSettings();
            ShowProfile();layers.Invalidate();UpdateControls();
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
        finally {if(detection==own)detection=null;}
    }
    private void Highlight()
    {
        var current=layers.Current;
        previewTitle.Text=current==null?"网格预览":current.Display;
        tips.SetToolTip(previewTitle,current?.Path??"网格预览");
        canvas.OpenHint=source=="";
        (canvas.Headline,canvas.Caption) = current switch
        {
            null when source=="" => ("拖入 CMO3 工程","点击此处选择文件，可保存或另存为新工程"),
            null => ("没有匹配的图层","请修改搜索词或筛选条件"),
            {Safe:false} => ("当前图层已保护",string.IsNullOrWhiteSpace(current.Reason)?"此图层将保留原网格":current.Reason),
            _ => ("双击图层名预览","对照原画、原网格与试排效果。勾选图层后可批量保存。")
        };
        ShowOriginal();
        locator.Locate(current,canvasWidth,canvasHeight,artBounds);
        ShowQuickSettings();ShowProfile();
        _=IdentifyCurrent(current);
        UpdateControls();
    }
    private void SelectionChanged()
    {
        if (filter.SelectedIndex==3) RefreshList();
        else { layers.Invalidate(); UpdateControls(); }
    }
    private void RefreshList()
    {
        if(refreshing) return;
        refreshing=true;
        var old=layers.Current;
        var s=search.Text.Trim();
        var result=all.Where(it=>
            (s.Length==0 || it.Name.Contains(s,StringComparison.OrdinalIgnoreCase) ||
            it.Path.Contains(s,StringComparison.OrdinalIgnoreCase) || it.Id.Contains(s,StringComparison.OrdinalIgnoreCase)) &&
            (filter.SelectedIndex switch {
                1=>Pending(it), 2=>it.Safe&&!Pending(it)&&!Small(it),
                3=>it.Picked && it.Safe, 4=>!it.Safe, 5=>it.Clips.Length>0,
                6=>clipSources.ContainsKey(it.Id),
                7=>single.ContainsKey(it.Id),8=>it.Safe&&!single.ContainsKey(it.Id),
                9=>tried.Contains(it.Id),10=>written.ContainsKey(it.Id),11=>skipped.Contains(it.Id),12=>manual.ContainsKey(it.Id),
                13=>it.CanUnlock&&!it.Safe,14=>it.Unlocked,15=>it.Glued,16=>Small(it)&&!Faint(it),17=>unsaved.Contains(it.Id),
                18=>it.Symmetric,19=>it.Symmetric&&!it.Paired,20=>it.Paired,21=>Small(it)&&Faint(it), _=>true
            })).ToArray();
        try
        {
            layers.SetLayers(result, old, filtered:s.Length>0 || filter.SelectedIndex>0);
            layersInfo.Text=$"{result.Length:N0} / {all.Length:N0}";
            layers.Visible=result.Length>0;
            listNotice.Visible=result.Length==0;
            listNotice.Text=source!=""?"没有匹配的图层":"打开工程后显示图层";
        }
        finally { refreshing=false; }
        if (old==null || old!=layers.Current) Highlight(); else UpdateControls();
    }
    private async Task LoadProject(string path)
    {
        if (job!=null||meshEditor!=null) return;
        try { path=Path.GetFullPath(path); }
        catch (Exception ex) { Fail(ex.Message); return; }
        if (!File.Exists(path)||!Supported(path))
        {
            Fail("测试版仅支持已保存的 .cmo3 工程。"); return;
        }
        if(!ConfirmDiscardManual())return;
        var stamp=Stamp(path);
        var next=Directory.CreateTempSubdirectory("Weave-");
        try
        {
        var reply=await RunTask(new Request("scan",path,null,[],next.FullName,InteractivePreview:true),"正在读取工程图层…");
        if(reply==null || closeRequested) return;
        if(stamp==default || stamp!=Stamp(path)) { Fail("读取期间源工程已被改动，请重新打开。"); return; }
        if(reply.Items==null) { Fail("引擎没有返回图层列表。"); return; }
        var plan=await PrepareRecovery(path,stamp,reply.Items);
        if(plan==null)return;
        if(closeRequested||stamp!=Stamp(path))
        {
            if(plan.File!=recovery)plan.File?.Dispose();
            if(!closeRequested)Fail("源工程已被改动，请重新打开。");
            return;
        }
        OpenOverview(reply,next);
        layers.ResetTree();
        single.Clear(); tried.Clear(); written.Clear(); skipped.Clear();
        beforeAuto.Clear(); manual.Clear(); completed.Clear(); prepared.Clear(); preparedInfo.Clear(); unsaved.Clear();
        all=reply.Items;
        foreach(var item in all)if(string.IsNullOrWhiteSpace(item.Name)) item.Name=item.Id;
        ReindexClips();
        foreach(var item in all) item.Picked=Pending(item);
        source=path; sourceStamp=stamp; file.Text=Path.GetFileName(source);
        RestoreRecovery(plan);
        tips.SetToolTip(file,source);
        reportPath=null;
        budget.Text=$"原工程 {reply.Total:N0} 点   ·   已保护 {all.Count(it=>!it.Safe):N0} 层";
        refreshing=true;
        try
        {
            search.Clear(); filter.SelectedIndex=0;
        }
        finally { refreshing=false; }
        RefreshList();
        if(layers.CanFocus)layers.Focus();
        if(plan.Layers.Length>0)
        {
            if(recovery?.HasLegacyFile==true)
            {
                await SaveRecovery();
                if(closeRequested)return;
            }
            layers.SelectedItem=byId[plan.Layers[0].Id];
            Highlight();
            await Preview();
            Inform($"已恢复 {plan.Layers.Length} 层暂存网格。确认后点击「保存工程」写入文件。");
            return;
        }
        Inform(warnings.Length>0 ? $"有 {warnings.Length} 条提示，请点击上方「工程提示」查看。" : count>0 ? $"调好参数后点右下角「一键布点剩余 {count:N0} 层」，无需逐层勾选。"
            : all.Length==0 ? "工程内没有可识别的 ArtMesh。" : all.Any(x=>x.CanUnlock)?"点左上「解除保护」多选要重布的图层。":"没有待布层，可检查小图层和 Alpha 阈值，或勾选已有网格重布。");
        }
        finally { if(session!=next)RemoveSession(next); }
    }
    private Request RequestFor(string action,string[] ids,string? dest=null,bool fillRemaining=false)
    {
        var settings=new Dictionary<string,LayerSetting>();
        var meshes=new Dictionary<string,MeshData>();
        var keep=new List<string>();
        foreach(string id in ids)
        {
            if(action!="edit" && manual.TryGetValue(id,out var hand))meshes[id]=hand;
            else if(action is "preview" or "save" && prepared.TryGetValue(id,out var staged)
                    && (fillRemaining || !RecomputePrepared(id)))
            {
                meshes[id]=staged;keep.Add(id);
            }
            else if(fillRemaining && completed.TryGetValue(id,out var done))
            {
                meshes[id]=done;keep.Add(id);
            }
            else if(single.TryGetValue(id,out var config))settings[id]=config;
        }
        return new(action,source,dest,ids,session!.FullName,Types[categoryPicker.Index],profile.Clone(),
            LayerSettings:settings.Count==0?null:settings,ManualMeshes:meshes.Count==0?null:meshes,
            ConfirmedGlueIds:ids.Where(id=>byId[id].GlueConfirmed && byId[id].Unlocked).ToArray(),
            UnlockedIds:ids.Where(id=>byId[id].Unlocked).ToArray(),Remember:action=="save",PreservedIds:keep.Count==0?null:keep.ToArray());
    }
    private static (long Length,DateTime Modified) Stamp(string path)
    {
        try { var info=new FileInfo(path); return (info.Length,info.LastWriteTimeUtc); }
        catch(IOException) { return default; }
        catch(UnauthorizedAccessException) { return default; }
    }
    private void Cancel()
    {
        if(job==null || !stop.Enabled) return;
        stop.Enabled=false;
        Inform("正在取消…");
        job.Cancel();
    }
    private async Task<Reply?> RunTask(Request request,string text,PreviewImages? images=null)
    {
        detection?.Cancel();
        if (job!=null) return null;
        CancelNavigation();
        if(request.Action!="scan" && sourceStamp!=Stamp(request.Source))
        {
            Fail("源工程自打开后发生了变化或已被移走，请重新打开并核对图层。"); return null;
        }
        using var own=new CancellationTokenSource();
        job=own;
        stop.Enabled=true;
        bar.Style=ProgressBarStyle.Marquee;
        bar.Value=0;
        Inform(text); UpdateControls();
        var progress=new Progress<Update>(u=>
        {
            if (job!=own || own.IsCancellationRequested) return;
            if(u.Total>0)
            {
                bar.Style=ProgressBarStyle.Continuous;
                bar.Value=(int)Math.Clamp((double)u.Done*1000/u.Total,0,1000);
            }
            if (request.Action == "save" && u.Total>1 && u.Done>=u.Total-1) stop.Enabled=false;
            if(!string.IsNullOrWhiteSpace(u.Message)) Inform(u.Message);
        });
        try
        {
            var result=await Engine.Run(request,progress,own.Token);
            if(images!=null)await images.Read(result,own.Token);
            return result;
        }
        catch(OperationCanceledException)
        {
            Inform("已取消操作，源工程保持不变。"); return null;
        }
        catch(Exception ex)
        {
            if (!closeRequested) Fail(ex.Message);
            return null;
        }
        finally
        {
            job=null;
            UpdateControls();
            if(closeRequested) BeginInvoke(Close);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            CancelNavigation(); previewDelay.Dispose(); Engine.ClosePreview();
            recovery?.Dispose();
            RemoveSession(session); tips.Dispose(); logo.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
