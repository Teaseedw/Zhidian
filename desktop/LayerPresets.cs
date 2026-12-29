namespace PointStudio;

// Presets use the existing profile format. IDs are filenames, names never
// become paths or engine categories. An applied preset is a private copy.
internal sealed record LayerPreset(string FileName,Profile Value)
{
    public override string ToString()=>Value.Name;
    internal static readonly string Folder=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian","LayerPresets");
    internal static List<LayerPreset> ReadAll(string dir,out int invalid)
    {
        List<LayerPreset> items=[];
        invalid=0;
        if(Directory.Exists(dir))
            foreach(string path in Directory.EnumerateFiles(dir,"*.json"))
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out _))continue;
                try{items.Add(new(path,Profile.Read(path)));}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {invalid++;}
            }
        return items.OrderBy(x=>x.Value.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    internal static LayerPreset Save(string dir,Profile value,LayerPreset? prior=null)
    {
        var checkedValue=Profile.Parse(value.AsJson());
        Directory.CreateDirectory(dir);
        if(ReadAll(dir,out _).Any(p=>p.FileName!=prior?.FileName&&
           StringComparer.OrdinalIgnoreCase.Equals(p.Value.Name,checkedValue.Name)))
            throw new InvalidDataException("这个名称已使用，请换一个名称。要修改已有预设，请选中后点击「编辑」。");
        string path=prior?.FileName??Path.Combine(dir,Guid.NewGuid().ToString("N")+".json");
        string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            File.WriteAllText(temp,checkedValue.AsJson());
            if(prior!=null)prior.CheckCurrent();
            File.Move(temp,path,prior!=null);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
        return new(path,checkedValue);
    }
    private void CheckCurrent()
    {
        if(Profile.Read(FileName).AsJson()!=Value.AsJson())
            throw new IOException("预设已在其他窗口更改，请重新打开列表。");
    }
    internal void Delete(){CheckCurrent();File.Delete(FileName);}
}

internal sealed class PresetDialog:DeskDialog
{
    private readonly ListBox list=new(){IntegralHeight=false,BorderStyle=BorderStyle.FixedSingle,
        HorizontalScrollbar=true,AccessibleName="自定义预设列表"};
    private readonly Label summary;
    private readonly ActionButton apply,edit,remove;
    private readonly string folder;
    internal Profile? Result;
    internal PresetDialog(Profile current,string code,string? directory=null):base("自定义预设",546,376)
    {
        folder=directory??LayerPreset.Folder;
        var type=Profile.Categories.GetValueOrDefault(code,"自动识别");
        LabelAt("自定义预设",20,12,490,32,13,true,Ui.Deep);
        LabelAt("沿用「"+type+"」的布点方式。预设只保存参数，可跨工程使用。",20,45,510,28);
        Place(list,20,82,355,181);
        var create=Place(new ActionButton("从当前参数新建"),386,82,140,36);
        edit=Place(new ActionButton("编辑 / 改名"),386,127,140,36);
        remove=Place(new ActionButton("删除"),386,172,140,36);
        summary=LabelAt("",20,267,506,44,9,false,Ui.Teal);
        CancelButton=Place(new ActionButton("关闭"){DialogResult=DialogResult.Cancel},306,322,95,36);
        apply=Place(new ActionButton("使用预设",Tone.Primary),411,322,115,36);
        AcceptButton=apply;
        list.SelectedIndexChanged+=(_,_)=>UpdateSummary();
        list.DoubleClick+=(_,_)=>apply.PerformClick();
        apply.Click+=(_,_)=>{if(list.SelectedItem is LayerPreset p){Result=p.Value.Clone();DialogResult=DialogResult.OK;}};
        create.Click+=(_,_)=>Change(null);
        edit.Click+=(_,_)=>{if(list.SelectedItem is LayerPreset p)Change(p);};
        remove.Click+=(_,_)=>{
            if(list.SelectedItem is not LayerPreset p||MessageBox.Show(this,
                "删除本机预设「"+p.Value.Name+"」？已经应用的参数保持不变。","删除预设",
                MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            try{p.Delete();Reload(null);}catch(Exception ex){Error(ex);}
        };
        Reload(current.Name);
        void Change(LayerPreset? previous)
        {
            var basis=(previous?.Value??current).Clone();
            if(previous==null)basis.Name="新预设";
            using var dialog=new ProfileEditor(basis,code,preset:true);
            while(dialog.ShowDialog(this)==DialogResult.OK)
            {
                try
                {
                    var saved=LayerPreset.Save(folder,dialog.Edited,previous);
                    Reload(saved.Value.Name);
                    return;
                }
                catch(Exception ex){Error(ex);}
            }
        }
    }
    private void Error(Exception ex)=>MessageBox.Show(this,ex.Message,"自定义预设",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    private void Reload(string? name)
    {
        list.Items.Clear();
        var all=LayerPreset.ReadAll(folder,out int bad);
        foreach(var p in all)list.Items.Add(p);
        if(all.Count>0)list.SelectedIndex=Math.Max(0,all.FindIndex(p=>p.Value.Name==name));
        UpdateSummary();
        if(bad>0)summary.Text=$"有 {bad} 份预设无法读取，已保留原文件。";
    }
    private void UpdateSummary()
    {
        var p=(list.SelectedItem as LayerPreset)?.Value;
        edit.Enabled=remove.Enabled=apply.Enabled=p!=null;
        summary.Text=p==null?"点击「从当前参数新建」，填写名称并调整参数。":
            $"全局密度 {p.Params["density"]:0.##}　内部密度 {p.Params["detail"]:0.##}　{p.Overrides.Count} 类有覆盖\r\n切换到内置类型可退出预设。编辑与删除会立即保存到本机。";
    }
}

// A virtual row displays the active preset. Only the last built-in index
// reaches classification, the settings editor or a request to the engine.
internal sealed class PresetChoice
{
    private readonly ComboBox box;
    private readonly int count;
    private bool switching;
    private Profile? previous;
    internal int Index {get;private set;}
    internal Profile? Baseline=>previous;
    internal bool Active=>previous!=null;
    internal PresetChoice(ComboBox control)
    {
        box=control;count=box.Items.Count;Index=box.SelectedIndex;
        box.Items.Add("自定义预设…");
        box.DropDownWidth=Math.Max(box.DropDownWidth,box.D(245));
    }
    internal void Reset(int index)
    {
        switching=true;
        try
        {
            Index=index;box.SelectedIndex=index;
            if(Active)box.Items.RemoveAt(count);
            previous=null;
        }
        finally{switching=false;}
    }
    internal void Apply(Profile preset,Profile baseline)
    {
        switching=true;
        try
        {
            previous??=baseline;
            var label="自定义 · "+preset.Name;
            if(box.Items.Count==count+1)box.Items.Insert(count,label);
            else box.Items[count]=label;
            box.SelectedIndex=count;
        }
        finally{switching=false;}
    }
    internal bool Handle(Func<Profile> current,Action<Profile> use,string code)
    {
        if(switching||box.SelectedIndex<0)return true;
        if(box.SelectedIndex<count)
        {
            Index=box.SelectedIndex;
            if(previous==null)return false;
            var baseline=previous;
            Reset(Index);
            use(baseline);
            return true;
        }
        if(Active&&box.SelectedIndex==count)return true;
        switching=true;
        try{box.SelectedIndex=Active?count:Index;}
        finally{switching=false;}
        try
        {
            var baseline=current();
            using var dialog=new PresetDialog(baseline,code);
            if(dialog.ShowDialog(box.FindForm())==DialogResult.OK&&dialog.Result is {} value)
            {
                Apply(value,baseline);
                use(value);
            }
        }
        catch(Exception ex){MessageBox.Show(box.FindForm(),ex.Message,"自定义预设",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        return true;
    }
}
