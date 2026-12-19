namespace PointStudio;

internal sealed class LearnDialog:DeskDialog
{
    private readonly Profile basis;
    private readonly ListBox references=new(){SelectionMode=SelectionMode.MultiExtended,IntegralHeight=false,
        HorizontalScrollbar=true,BorderStyle=BorderStyle.FixedSingle,BackColor=Ui.Panel,AccessibleName="已添加的 CMO3 参考工程"};
    private readonly TextBox output=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
        BorderStyle=BorderStyle.None,BackColor=Ui.Panel,ForeColor=Ui.Ink,Font=Ui.Font(9.5f)};
    private readonly ActionButton add=new("添加工程…"),remove=new("移除"),run=new("开始学习",Tone.Dark),
        save=new("另存配置…"),apply=new("应用到统一参数",Tone.Primary),close=new("关闭");
    private readonly TextBox title=new(){Text="我的布点习惯",MaxLength=80,AccessibleName="配置名称"};
    private readonly Label heading,progress;
    private readonly ProgressBar bar=new(){Maximum=1000};
    private CancellationTokenSource? job;
    private bool closeAfter;
    public Profile? Learned {get;private set;}
    public LearnDialog(Profile basis):base("本地学习  ·  从已布点工程生成个人配置",760,575)
    {
        this.basis=basis.Clone();
        LabelAt("学习个人布点习惯",22,12,323,36,14,true,Ui.Deep);
        LabelAt("仅在本机分析   /   原工程只读",465,16,273,29,9.5f,true,Ui.Teal).TextAlign=ContentAlignment.MiddleRight;
        LabelAt("建议选同一位作者、不同角色的多个已布点 CMO3，尽量保留原始图层。只有一份也能试用。",23,53,714,29,9.5f);
        LabelAt("程序会对照原画与已有网格，按类别估算点距和密度。默认四点、重复或不可用的样本会跳过。",23,79,715,25,9,false,Ui.Dim);
        heading=LabelAt("参考工程",23,120,410,31,10,true);
        Place(add,528,116,120,33);Place(remove,654,116,84,33);
        Place(references,23,155,714,102);
        LabelAt("配置名称",23,267,81,32,9.5f,true);
        Place(title,110,271,243,28);
        LabelAt("以「"+basis.Name+"」为起点",368,266,232,34,9,false,Ui.Dim);
        Place(run,608,265,130,36);
        progress=LabelAt("",23,309,714,31,9.5f,true,Ui.Deep);
        Place(bar,23,343,714,6);
        var pad=Place(new Panel{BackColor=Ui.Panel},23,357,714,144);
        pad.Controls.Add(output);output.SetBounds(D(12),D(8),D(693),D(127));
        LabelAt("分享 JSON 即可，无需附带原画和工程。",23,514,323,40,9,false,Ui.Dim);
        Place(close,351,514,89,37);Place(save,450,514,121,37);Place(apply,581,514,157,37);
        AllowDrop=true;
        DragEnter+=(_,e)=>e.Effect=job==null&&e.Data?.GetData(DataFormats.FileDrop) is string[] files&&files.Any(IsReference)
            ?DragDropEffects.Copy:DragDropEffects.None;
        DragDrop+=(_,e)=>{if(job==null&&e.Data?.GetData(DataFormats.FileDrop) is string[] files)AddFiles(files);};
        add.Click+=(_,_)=>{
            using var dlg=new OpenFileDialog{Title="选择一份或多份已布点的工程",Filter="Cubism 工程 (*.cmo3)|*.cmo3",Multiselect=true,CheckFileExists=true};
            if(dlg.ShowDialog(this)==DialogResult.OK)AddFiles(dlg.FileNames);
        };
        remove.Click+=(_,_)=>{
            foreach(int i in references.SelectedIndices.Cast<int>().OrderDescending().ToArray())references.Items.RemoveAt(i);
            InvalidateStudy();
        };
        references.SelectedIndexChanged+=(_,_)=>Buttons();
        run.Click+=async(_,_)=>{if(job==null)await Analyze();else job.Cancel();};
        title.TextChanged+=(_,_)=>{if(Learned!=null)Learned.Name=title.Text.Trim();Buttons();};
        save.Click+=(_,_)=>SaveLearned();
        apply.Click+=(_,_)=>{if(Learned!=null)DialogResult=DialogResult.OK;};
        close.Click+=(_,_)=>Close();
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;if(job!=null)job.Cancel();else Close();}};
        FormClosing+=(_,e)=>{if(job!=null){closeAfter=true;e.Cancel=true;job.Cancel();}};
        InvalidateStudy();
    }
    private static bool IsReference(string f)=>Path.GetExtension(f).Equals(".cmo3",StringComparison.OrdinalIgnoreCase)&&File.Exists(f);
    internal void AddFiles(IEnumerable<string> files)
    {
        var old=references.Items.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        int before=old.Count;
        foreach(string f in files.Where(IsReference).Select(Path.GetFullPath))
            if(old.Add(f))references.Items.Add(f);
        if(old.Count!=before)InvalidateStudy();
    }
    private void InvalidateStudy()
    {
        Learned=null;
        heading.Text=$"参考工程   /   {references.Items.Count} 份";
        progress.Text=references.Items.Count==0?"添加或拖入已布点的 CMO3 工程":"准备学习，可继续添加其他工程";
        output.Text="学习后会在这里列出每类抽样数量与参数变化。\r\n\r\n未能可靠估算的参数会沿用当前统一配置。护边排数和整模上限保持不变。\r\n样本较少时，程序会减小调整幅度。";
        bar.Value=0;
        Buttons();
    }
    private void Buttons()
    {
        bool idle=job==null, named=!string.IsNullOrWhiteSpace(title.Text);
        add.Enabled=title.Enabled=references.Enabled=idle;
        remove.Enabled=idle&&references.SelectedIndices.Count>0;
        run.Enabled=!idle||(named&&references.Items.Count>0);
        run.Text=idle?"开始学习":"取消学习";
        save.Enabled=apply.Enabled=idle&&named&&Learned!=null;
    }
    internal async Task Analyze(bool test=false)
    {
        if(job!=null)return;
        var paths=references.Items.Cast<string>().ToArray();
        var request=new Request("learn","",null,[],"",Profile:basis.Clone(),Sources:paths,Name:title.Text.Trim());
        using var own=new CancellationTokenSource();
        job=own;
        InvalidateStudy();
        progress.Text="正在读取工程…";
        output.Text="对照样本时仍可取消。完成后可先查看结果，再选择另存或应用。";
        try
        {
            var reply=await Engine.Run(request,new Progress<Update>(u=>{
                if(job!=own || own.IsCancellationRequested)return;
                if(u.Total>0)bar.Value=(int)Math.Clamp(1000d*u.Done/u.Total,0,1000);
                progress.Text=u.Message;
            }),own.Token);
            Learned=reply.Profile??throw new InvalidDataException("未收到个人配置。");
            bar.Value=1000;
            progress.Text=$"学习完成   /   {reply.Projects} 份工程    {reply.Samples} 个有效样本";
            output.Text=(reply.Summary??reply.Message??"").ReplaceLineEndings("\r\n");
            output.SelectionStart=0;
        }
        catch(OperationCanceledException){InvalidateStudy();progress.Text="已取消，可重新开始。";}
        catch(Exception ex)
        {
            progress.Text="未生成配置";output.Text=ex.Message;
            if(test)throw;
        }
        finally{job=null;Buttons();if(closeAfter)BeginInvoke(Close);}
    }
    private void SaveLearned()
    {
        if(Learned==null)return;
        var valid=new string(Learned.Name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
        using var dlg=new SaveFileDialog{Title="保存可分享的个人参数",FileName=valid+".json",Filter="织点个人配置 (*.json)|*.json",
            DefaultExt="json",AddExtension=true,OverwritePrompt=true};
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        try{Learned.Write(dlg.FileName);progress.Text="已保存   /   "+Path.GetFileName(dlg.FileName);}
        catch(Exception e){MessageBox.Show(this,e.Message,"未能保存配置",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
}
