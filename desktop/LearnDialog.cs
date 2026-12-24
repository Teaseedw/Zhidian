namespace PointStudio;

internal sealed class LearnDialog:DeskDialog
{
    private readonly Profile basis;
    private readonly ListBox references=new(){SelectionMode=SelectionMode.MultiExtended,IntegralHeight=false,
        HorizontalScrollbar=true,BorderStyle=BorderStyle.FixedSingle,BackColor=Ui.Panel,AccessibleName="Reference projects"};
    private readonly TextBox output=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
        BorderStyle=BorderStyle.None,BackColor=Ui.Panel,ForeColor=Ui.Ink,Font=Ui.Font(9.5f)};
    private readonly ActionButton add=new("Add files…"),remove=new("Remove"),run=new("Learn",Tone.Dark),
        save=new("Save as…"),apply=new("Apply globally",Tone.Primary),close=new("Close");
    private readonly TextBox title=new(){Text="My mesh style",MaxLength=80,AccessibleName="Profile name"};
    private readonly Label heading,progress;
    private readonly ProgressBar bar=new(){Maximum=1000};
    private CancellationTokenSource? job;
    private bool closeAfter;
    public Profile? Learned {get;private set;}
    public LearnDialog(Profile basis):base("Learn a local profile from meshed projects",760,575)
    {
        this.basis=basis.Clone();
        LabelAt("Learn style",22,12,323,36,14,true,Ui.Deep);
        LabelAt("Local analysis   /   Read-only sources",465,16,273,29,9.5f,true,Ui.Teal).TextAlign=ContentAlignment.MiddleRight;
        LabelAt("Use several rigged CMO3 files by the same artist, ideally with different characters.",23,53,714,29,9.5f);
        LabelAt("Zhidian compares art with existing meshes to estimate spacing by category. Simple quads provide little information.",23,79,715,25,9,false,Ui.Dim);
        heading=LabelAt("References",23,120,410,31,10,true);
        Place(add,528,116,120,33);Place(remove,654,116,84,33);
        Place(references,23,155,714,102);
        LabelAt("Name",23,267,81,32,9.5f,true);
        Place(title,110,271,243,28);
        LabelAt("Start from "+basis.Name+" preset",368,266,232,34,9,false,Ui.Dim);
        Place(run,608,265,130,36);
        progress=LabelAt("",23,309,714,31,9.5f,true,Ui.Deep);
        Place(bar,23,343,714,6);
        var pad=Place(new Panel{BackColor=Ui.Panel},23,357,714,144);
        pad.Controls.Add(output);output.SetBounds(D(12),D(8),D(693),D(127));
        LabelAt("Share just the JSON. No artwork or projects needed.",23,514,323,40,9,false,Ui.Dim);
        Place(close,351,514,89,37);Place(save,450,514,121,37);Place(apply,581,514,157,37);
        AllowDrop=true;
        DragEnter+=(_,e)=>e.Effect=job==null&&e.Data?.GetData(DataFormats.FileDrop) is string[] files&&files.Any(IsReference)
            ?DragDropEffects.Copy:DragDropEffects.None;
        DragDrop+=(_,e)=>{if(job==null&&e.Data?.GetData(DataFormats.FileDrop) is string[] files)AddFiles(files);};
        add.Click+=(_,_)=>{
            using var dlg=new OpenFileDialog{Title="Choose meshed projects",Filter="Cubism project (*.cmo3)|*.cmo3",Multiselect=true,CheckFileExists=true};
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
        heading.Text=$"Projects   /   {references.Items.Count}";
        progress.Text=references.Items.Count==0?"Drop meshed CMO3 projects here":"Ready. Add more files or start learning.";
        output.Text="Sample counts and parameter changes will appear here.";
        bar.Value=0;
        Buttons();
    }
    private void Buttons()
    {
        bool idle=job==null, named=!string.IsNullOrWhiteSpace(title.Text);
        add.Enabled=title.Enabled=references.Enabled=idle;
        remove.Enabled=idle&&references.SelectedIndices.Count>0;
        run.Enabled=!idle||(named&&references.Items.Count>0);
        run.Text=idle?"Learn":"Stop";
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
        progress.Text="Reading projects…";
        output.Text="Cancel during analysis, or review the result before saving or applying it.";
        try
        {
            var reply=await Engine.Run(request,new Progress<Update>(u=>{
                if(job!=own || own.IsCancellationRequested)return;
                if(u.Total>0)bar.Value=(int)Math.Clamp(1000d*u.Done/u.Total,0,1000);
                progress.Text=u.Message;
            }),own.Token);
            Learned=reply.Profile??throw new InvalidDataException("Profile missing.");
            bar.Value=1000;
            progress.Text=$"Done   /   {reply.Projects} projects, {reply.Samples} samples";
            output.Text=(reply.Summary??reply.Message??"").ReplaceLineEndings("\r\n");
            output.SelectionStart=0;
        }
        catch(OperationCanceledException){InvalidateStudy();progress.Text="Cancelled. Ready to retry.";}
        catch(Exception ex)
        {
            progress.Text="No profile created";output.Text=ex.Message;
            if(test)throw;
        }
        finally{job=null;Buttons();if(closeAfter)BeginInvoke(Close);}
    }
    private void SaveLearned()
    {
        if(Learned==null)return;
        var valid=new string(Learned.Name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
        using var dlg=new SaveFileDialog{Title="Save profile",FileName=valid+".json",Filter="Zhidian profile (*.json)|*.json",
            DefaultExt="json",AddExtension=true,OverwritePrompt=true};
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        try{Learned.Write(dlg.FileName);progress.Text="Saved   /   "+Path.GetFileName(dlg.FileName);}
        catch(Exception e){MessageBox.Show(this,e.Message,"Could not save profile",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
}
