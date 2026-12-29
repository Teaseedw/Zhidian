using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PointStudio;


// Keep one wheel detent equal to the displayed step regardless of the
// operating system's text scroll setting. Ignore a scroll over an unfocused
// field in the advanced list so browsing doesn't accidentally edit a value.
internal sealed class DensityBox : NumericUpDown
{
    private int wheel;
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if(!Focused||ModifierKeys!=Keys.None)return;
        if(e is HandledMouseEventArgs handled)handled.Handled=true;
        wheel+=e.Delta;
        int step=SystemInformation.MouseWheelScrollDelta;
        while(wheel>=step){wheel-=step;UpButton();}
        while(wheel<=-step){wheel+=step;DownButton();}
    }
    protected override void OnLostFocus(EventArgs e){wheel=0;base.OnLostFocus(e);}
}

internal sealed class LimitBox : FocusNumber
{
    public override void UpButton()
    {
        if(Value<0)Value=0; else base.UpButton();
    }
    public override void DownButton()
    {
        if(Value>0 && Value<=Increment)Value=0; else base.DownButton();
    }
}

internal sealed record Setting(string Key,string Label,string Type,decimal Min,decimal Max,decimal Default,
                               decimal Step,string Unit,string Description,bool Overridable,string[] AppliesTo)
{
    [JsonIgnore] public bool IsChoice=>Key is "outlineOnly" or "symmetryMode" or "fillBlank";
    [JsonIgnore] public string Range=>$"{Min:0.####}～{Max:0.####}";
    [JsonIgnore] public string Hint=>$"{Label}　{Range} {Unit}　默认 {Default}\r\n{Description}";
    public bool Active(decimal mode)=>mode==0 || Key switch {
        "contactOffset"=>mode==2,
        "rows" or "innerDistance" or "edgeGap" or "smoothing" or "symmetryMode" or "detail"
          or "textureWeight" or "guideSensitivity" or "fillBlank" or "fillSpacing"
          or "strokeSpacing" or "strokeMargin"=>false, _=>true
    };
    public string Caption(bool two)=>Key switch {
        "contactOffset"=>two?"内排离线稿":"中排离线稿",
        "outerDistance"=>two?"外排离线稿":"外排离中排",
        "innerDistance"=>"内排离中排",
        _=>Label
    };
    public string Explain(bool two)=>Key switch {
        "contactOffset"=>two?"内排从线稿内边往里移多少。0 贴着线稿。":"中排从线稿内边往里移多少。0 贴着线稿。",
        "outerDistance"=>two?"从线稿外边到最外排的距离。0 自动。":"从中排到最外排的距离。0 自动。",
        "innerDistance"=>two?"选三排后可调。":"从中排到最内排的距离。0 自动。",
        _=>Description
    };
    public ComboBox Selector(NumericUpDown value,ToolTip tips)
    {
        var selector=new FocusChoice{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=Label};
        if(Key=="fillBlank")selector.Items.AddRange(["关闭","开启"]);
        else if(Key=="outlineOnly")selector.Items.AddRange(["关闭","单层护边","双层护边"]);
        else selector.Items.AddRange(["自动识别","强制左右","强制上下","强制双轴","关闭对称"]);
        selector.SelectedIndex=(int)value.Value;
        selector.Enabled=value.Enabled;
        selector.SelectedIndexChanged+=(_,_)=>{if(selector.SelectedIndex>=0)value.Value=selector.SelectedIndex;};
        value.ValueChanged+=(_,_)=>selector.SelectedIndex=(int)value.Value;
        value.EnabledChanged+=(_,_)=>selector.Enabled=value.Enabled;
        tips.SetToolTip(selector,Hint);
        value.Visible=false;
        return selector;
    }
    public NumericUpDown Numeric(decimal value)
    {
        NumericUpDown box=Key is "density" or "detail" ? new DensityBox() : Key=="limit" ? new LimitBox() : new FocusNumber();
        box.DecimalPlaces=Type=="integer" ? 0 : 2;
        box.TextAlign=HorizontalAlignment.Right;
        box.AccessibleName=Label;
        box.Increment=Step;
        box.ThousandsSeparator=Key=="limit";
        box.Minimum=Min; box.Maximum=Max; box.Value=value;
        return box;
    }
}

internal sealed class Profile
{
    public int Version { get; init; }=1;
    public string Name { get; set; }="默认";
    public Dictionary<string,decimal> Params { get; init; }=new();
    public Dictionary<string,Dictionary<string,decimal>> Overrides { get; init; }=new();
    public string? CaseLibrary { get; set; }
    [JsonIgnore] public static readonly Dictionary<string,string> Categories = new() {
        {"normal","普通图层"},{"face","面部细节"},{"hair","头发"},{"body","身体 / 衣物"},
        {"skin","纯色皮肤"},{"jewel","珠宝饰品"},{"stroke","细线 / 绳带"},{"longHair","长发"},{"eyelash","睫毛"}
    };
    public static string Folder => Path.Combine(AppContext.BaseDirectory,"profiles");
    public static Setting[] Definitions { get; private set; }=[];
    private static readonly JsonSerializerOptions Format=new() {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
        Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping,WriteIndented=true };
    public static void Initialize()
    {
        var path=Path.Combine(Folder,"parameters.json");
        if(!File.Exists(path)) throw new InvalidDataException("未找到 profiles 文件夹。请完整解压织点安装包。");
        Definitions=JsonSerializer.Deserialize<Setting[]>(File.ReadAllText(path),Format) ?? [];
        if(Definitions.Any(x=>x.Step<=0||x.Min>x.Default||x.Max<x.Default||x.AppliesTo==null) ||
           Definitions.Select(x=>x.Key).Distinct().Count()!=Definitions.Length ||
           !new[]{"outlineOnly","rows","density","detail","limit","minLayerSize","alphaThreshold","canvasAdapt","fillBlank","fillSpacing","symmetryMode","sizeContrast"}.All(key=>Definitions.Any(d=>d.Key==key)))
            throw new InvalidDataException("参数定义不完整。请检查 profiles 文件夹。");
    }
    public static Setting ByKey(string key) => Definitions.First(x=>x.Key==key);
    public static Profile Factory() => new(){Params=Definitions.ToDictionary(d=>d.Key,d=>d.Default)};
    public Profile Clone() => new(){
        Name=Name,CaseLibrary=CaseLibrary,Params=new(Params),anchors=new(anchors),
        Overrides=Overrides.ToDictionary(v=>v.Key,v=>new Dictionary<string,decimal>(v.Value)) };

    // Overrides stay absolute in JSON. Keep the user's original ratio in memory
    // so that returning from either limit restores even previously clipped values.
    private Dictionary<(string Code,string Key),(decimal Global,decimal Local)> anchors=new();

    public void SetGlobal(string key,decimal value)
    {
        decimal previous=Params[key];
        if(previous==value)return;
        if(key is "density" or "detail")
        {
            var setting=ByKey(key);
            foreach(var (code,values) in Overrides)
            {
                if(!values.TryGetValue(key,out var local))continue;
                if(!anchors.TryGetValue((code,key),out var baseline))
                    anchors[(code,key)]=baseline=(previous,local);
                decimal scaled=value==baseline.Global ? baseline.Local
                    : decimal.Round(baseline.Local*value/baseline.Global,4,MidpointRounding.AwayFromZero);
                values[key]=Math.Clamp(scaled,setting.Min,setting.Max);
            }
        }
        Params[key]=value;
    }

    public void SetOverride(string code,string key,decimal? value)
    {
        anchors.Remove((code,key));
        if(value.HasValue)
        {
            if(!Overrides.TryGetValue(code,out var group))Overrides[code]=group=new();
            group[key]=value.Value;
        }
        else if(Overrides.TryGetValue(code,out var group))
        {
            group.Remove(key);
            if(group.Count==0)Overrides.Remove(code);
        }
    }

    public static Profile Read(string path)
    {
        if(new FileInfo(path).Length>1024*1024) throw new InvalidDataException("请选择小于 1 MB 的 JSON 配置。");
        return Parse(File.ReadAllText(path));
    }
    internal string AsJson()=>JsonSerializer.Serialize(this,Format);
    internal static Profile Parse(string text)
    {
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions { MaxDepth=12 });
        var profile=Factory();
        Dictionary<string,JsonElement> Fields(JsonElement obj,string title)
        {
            if(obj.ValueKind!=JsonValueKind.Object) throw new InvalidDataException($"{title} 应是一个对象。");
            Dictionary<string,JsonElement> values=new();
            foreach(var prop in obj.EnumerateObject())
                if(!values.TryAdd(prop.Name,prop.Value)) throw new InvalidDataException($"{title} 中有重复项 {prop.Name}。");
            return values;
        }
        Dictionary<string,decimal> ReadValues(JsonElement element,string code)
        {
            Dictionary<string,decimal> result=new();
            foreach(var (k,v) in Fields(element,"布点参数"))
            {
                var d=Definitions.FirstOrDefault(f=>f.Key==k)??throw new InvalidDataException($"无法识别参数 {k}。");
                if(code!="" && (!d.Overridable||!d.AppliesTo.Contains(code))) throw new InvalidDataException($"「{d.Label}」不支持在 {Categories[code]} 中覆盖。");
                if(v.ValueKind!=JsonValueKind.Number || !v.TryGetDecimal(out var n) || n<d.Min || n>d.Max ||
                    (d.Type=="integer"&&!v.TryGetInt32(out _))) throw new InvalidDataException($"「{d.Label}」需要 {d.Min} 到 {d.Max} 的{(d.Type=="integer"?"整数":"数值")}。");
                result[k]=n;
            }
            return result;
        }
        var fields=Fields(doc.RootElement,"配置文件");
        foreach(var key in fields.Keys)
            if(key is not ("version" or "name" or "caseLibrary" or "params" or "overrides"))
                throw new InvalidDataException($"配置中有未知字段 {key}。");
        if(!fields.TryGetValue("version",out var v)||v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out var ver)||ver!=1)
            throw new InvalidDataException("请选择版本号为 1 的织点个人配置。");
        if(!fields.TryGetValue("name",out var label)||label.ValueKind!=JsonValueKind.String ||
            string.IsNullOrWhiteSpace(label.GetString()) || label.GetString()!.Length>80)
            throw new InvalidDataException("配置名称应为 1 至 80 个字符。");
        profile.Name=label.GetString()!.Trim();
        if(fields.TryGetValue("caseLibrary",out var library))
        {
            if(library.ValueKind!=JsonValueKind.String || library.GetString()!.Length>256) throw new InvalidDataException("案例库标识长度不能超过 256 个字符。");
            profile.CaseLibrary=library.GetString();
        }
        if(!fields.TryGetValue("params",out var settings)) throw new InvalidDataException("配置缺少 params 对象。");
        foreach(var (key,val) in ReadValues(settings,"")) profile.Params[key]=val;
        if(fields.TryGetValue("overrides",out var groups))
        {
            foreach(var (k,g) in Fields(groups,"分类设置"))
            {
                if(!Categories.ContainsKey(k)) throw new InvalidDataException($"无法识别分类 {k}。");
                var values=ReadValues(g,k);
                if(values.Count>0) profile.Overrides[k]=values;
            }
        }
        if(!settings.TryGetProperty("outlineOnly",out _)&&!profile.Overrides.ContainsKey("eyelash"))
            profile.SetOverride("eyelash","density",.7m);
        return profile;
    }
    public decimal Effective(string code,string key)=>Overrides.GetValueOrDefault(code)?.GetValueOrDefault(key,Params[key])??Params[key];
    public void Write(string path)
    {
        if(!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("配置文件请使用 .json 扩展名。");
        if(new[]{"parameters.json","default.json","profile.schema.json","portrait.json","chazi.json"}.Any(name=>
                StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path),Path.Combine(Folder,name))))
            throw new InvalidDataException("请选择新的文件名，保留内置配置。");
        File.WriteAllText(path,AsJson(),new UTF8Encoding(false));
    }
}

internal sealed class ProfileEditor : Form
{
    public Profile Edited { get; }
    private readonly Dictionary<string,ComboBox> choices=[];
    private readonly Dictionary<string,Label> ranges=[];
    private readonly Dictionary<string,Label> headers=[];
    private readonly ComboBox group=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly TextBox name=new(){MaxLength=80}, library=new(){MaxLength=256};
    private readonly Panel scroll=new(){AutoScroll=true,BackColor=Color.White};
    private readonly ToolTip tips=new();
    private readonly List<(Setting d, CheckBox check, NumericUpDown value, Label key, Label unit, Label note)> fields=[];
    private readonly Label title=Caption("统一设置用于未单独配置的图层。分类中可为某一项指定单独数值。",false);
    private readonly ActionButton reset=new("重置本组");
    private readonly ActionButton apply=new("应用设置",Tone.Primary){DialogResult=DialogResult.OK};
    private readonly ActionButton cancel=new("取消"){DialogResult=DialogResult.Cancel};
    private readonly Label categoryLabel=Caption("适用范围"),nameLabel=Caption("配置名称"),libraryLabel=Caption("案例库标识");
    private readonly Label bottom=Caption("点击空白处后滚轮翻页。点击数字后，滚轮调值。",false);
    private bool refreshing;
    private string Code=>group.SelectedIndex<=0 ? "" : Profile.Categories.Keys.ElementAt(group.SelectedIndex-1);
    private static Label Caption(string s,bool bold=true) => new Label {
        Text=s, ForeColor=bold?Ui.Ink:Ui.Dim, TextAlign=ContentAlignment.MiddleLeft,
        AutoEllipsis=true,UseMnemonic=false,Font=Ui.Font(9,bold) };
    public ProfileEditor(Profile src,string active,bool defaults=false,bool preset=false)
    {
        Edited=src.Clone();
        WindowPlacement.Track(this,"parameters");
        Text=defaults?"更改默认设置":"高级参数与分类配置";
        if(defaults)
        {
            apply.Text="保存默认";
            bottom.Text="保存后立即应用，重启后仍有效。整模上限 -1 自动，0 不限。";
        }
        if(preset)
        {
            Text="自定义预设 · 名称与参数";
            apply.Text="保存预设";
            nameLabel.Text="预设名称";
            bottom.Text="保存到本机。单层使用时，整模上限等统一参数仍随工程设置。";
        }
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode=AutoScaleMode.None; DoubleBuffered=true;
        StartPosition=FormStartPosition.CenterParent; ShowInTaskbar=false;
        Font=Ui.Font(9f); BackColor=Ui.Mist;
        name.Text=src.Name; library.Text=src.CaseLibrary??"";
        name.AccessibleName="配置名称"; library.AccessibleName="案例库标识";
        library.PlaceholderText="可选，例如 artist-01";
        tips.SetToolTip(library,"可选的案例库引用名。标识会随配置保存，不加载外部文件。");
        group.Items.Add("全局设置");
        foreach(var item in Profile.Categories.Values) group.Items.Add(item);
        group.AccessibleName="参数适用范围";
        Controls.AddRange([nameLabel,name,libraryLabel,library,group,categoryLabel,title,reset,scroll,bottom,cancel,apply]);
        AcceptButton=apply; CancelButton=cancel;
        foreach(var d in Profile.Definitions)
        {
            var box=d.Numeric(Edited.Params[d.Key]);
            var check=new CheckBox { AccessibleName="单独使用"+d.Label };
            var key=Caption(d.Label);
            var unit=Caption(d.Unit,false);
            unit.Visible=!d.IsChoice;
            var note=Caption(d.Description,false);
            fields.Add((d,check,box,key,unit,note));
            var values=new Control[]{key,box,unit,note,check};
            scroll.Controls.AddRange(values);
            var range=Caption(d.Range,false);
            ranges[d.Key]=range;
            range.ForeColor=Ui.Teal;
            scroll.Controls.Add(range);
            if(d.IsChoice)
            {
                var selector=d.Selector(box,tips);
                choices[d.Key]=selector;
                scroll.Controls.Add(selector);
            }
            var heading=d.Key switch {
                "outlineOnly"=>"护边", "symmetryMode"=>"对称", "density"=>"密度与内部纹理",
                "strokeSpacing"=>"细线和绳带", "limit"=>"整个工程", _=>null
            };
            if(heading!=null)
            {
                var header=Caption("   "+heading);
                header.ForeColor=Ui.Teal;
                header.BackColor=Ui.Hex("EBF1EE");
                headers[d.Key]=header;
                scroll.Controls.Add(header);
            }
            foreach(var el in values.Append(range))tips.SetToolTip(el,d.Hint);
            check.CheckedChanged+=(_,_)=>{
                if(refreshing||Code=="") return;
                Edited.SetOverride(Code,d.Key,check.Checked?box.Value:null);
                if(!check.Checked)box.Value=Edited.Params[d.Key];
                box.Enabled=check.Checked;key.ForeColor=check.Checked?Ui.Accent:Ui.Dim;
                RefreshDistances();
                UpdateTitle();
            };
            box.ValueChanged+=(_,_)=>{
                if(refreshing)return;
                if(Code=="")Edited.SetGlobal(d.Key,box.Value);
                else if(check.Checked)Edited.SetOverride(Code,d.Key,box.Value);
                if(d.Key is "outlineOnly" or "rows" or "fillBlank")RefreshDistances();
            };
        }
        MouseDown+=UseWheelForPage;
        scroll.MouseDown+=UseWheelForPage;
        foreach(var label in Controls.OfType<Label>().Concat(scroll.Controls.OfType<Label>()))
            label.MouseDown+=UseWheelForPage;
        _=new PointerWheel(this,ScrollParameters);
        reset.Click+=(_,_)=>{
            foreach(var d in Profile.Definitions)
                if(Code=="")Edited.SetGlobal(d.Key,d.Default);
                else Edited.SetOverride(Code,d.Key,null);
            Populate();
        };
        group.SelectedIndexChanged+=(_,_)=>Populate();
        group.SelectedIndex=Array.IndexOf(Profile.Categories.Keys.ToArray(),active)+1;
        FormClosing+=(_,e)=>{
            if(DialogResult!=DialogResult.OK)return;
            if(string.IsNullOrWhiteSpace(name.Text))
            {
                MessageBox.Show(this,"请给这份个人配置命名。","配置名称",MessageBoxButtons.OK,MessageBoxIcon.Information);
                name.Focus();e.Cancel=true;return;
            }
            Edited.Name=name.Text.Trim();
            Edited.CaseLibrary=string.IsNullOrWhiteSpace(library.Text)?null:library.Text.Trim();
        };
        var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize=new(Math.Min(this.D(650),screen.Width),Math.Min(this.D(435),screen.Height));
        ClientSize=new(Math.Min(this.D(928),screen.Width-this.D(48)),Math.Min(this.D(732),screen.Height-this.D(80)));
        Resize+=(_,_)=>Arrange();
        DpiChanged+=(_,_)=>BeginInvoke(Arrange);
        Arrange();
    }
    private double pendingScroll;
    private bool ScrollParameters(Point pointer,int delta)
    {
        if(group.DroppedDown || choices.Values.Any(c=>c.DroppedDown))return false;
        // Keep wheel editing only on the field the user is actually editing.
        var screen=PointToScreen(pointer);
        if(fields.Any(f=>f.value.ContainsFocus && f.value.Visible &&
            f.value.RectangleToScreen(f.value.ClientRectangle).Contains(screen)))return false;
        if(!scroll.VerticalScroll.Visible)return true;
        int lines=SystemInformation.MouseWheelScrollLines;
        int distance=lines<0?scroll.ClientSize.Height:this.D(24)*Math.Max(1,lines);
        pendingScroll+=distance*(double)delta/SystemInformation.MouseWheelScrollDelta;
        var offset=(int)Math.Truncate(pendingScroll);
        pendingScroll-=offset;
        var pos=scroll.AutoScrollPosition;
        int max=scroll.VerticalScroll.Maximum-scroll.VerticalScroll.LargeChange+1;
        scroll.AutoScrollPosition=new Point(0,Math.Clamp(-pos.Y-offset,0,Math.Max(0,max)));
        return true;
    }
    private void UseWheelForPage(object? sender,MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Left)ActiveControl=null;
    }
    private void RefreshDistances()
    {
        var guard=Edited.Effective(Code,"outlineOnly");
        bool two=guard!=0||Edited.Effective(Code,"rows")==2;
        bool fill=fields.First(f=>f.d.Key=="fillBlank").value.Value!=0;
        foreach(var (d,check,box,key,_,note) in fields)
        {
            key.Text=d.Caption(two);
            var supported=Code==""||d.AppliesTo.Contains(Code);
            bool active=supported && d.Active(guard) && !(d.Key=="innerDistance"&&two || d.Key=="fillSpacing"&&!fill);
            check.Enabled=active;
            box.Enabled=active&&(Code==""||check.Checked);
            note.Text=!d.Active(guard)?"仅外轮廓下不使用此项。":!supported?"这类图层不用这个设置。":
                d.Key=="fillSpacing"&&!fill?"已关闭空白处补点。":d.Explain(two);
            box.AccessibleName=key.Text;
            string hint=key.Text+"　"+d.Range+" "+d.Unit+"　默认 "+d.Default+"\r\n"+note.Text;
            foreach(var c in new Control[]{key,box,note})tips.SetToolTip(c,hint);
        }
    }
    private void UpdateTitle()
    {
        var n=Edited.Overrides.GetValueOrDefault(Code)?.Count??0;
        title.Text=Code=="" ? "全局密度调整时，分类密度按比例联动。各项可切换到分类单独调整。" :
            $"已覆盖 {n} 项。勾选左侧方框后单独调整，其他项沿用全局值。";
    }
    private void Populate()
    {
        refreshing=true;
        foreach(var (d,check,box,key,unit,note) in fields)
        {
            decimal val=Edited.Params[d.Key];
            bool custom=Code!=""&&Edited.Overrides.TryGetValue(Code,out var g)&&g.ContainsKey(d.Key);
            if(custom)val=Edited.Overrides[Code][d.Key];
            check.Visible=Code!=""&&d.Overridable&&d.AppliesTo.Contains(Code);
            note.Text=Code!=""&&!d.AppliesTo.Contains(Code)?"此分类不使用该参数。":d.Description;
            check.Checked=custom;
            if(box is DensityBox)box.DecimalPlaces=decimal.Round(val,2)==val?2:4;
            box.Value=val;
            box.Enabled=Code==""||custom;
            key.ForeColor=custom?Ui.Accent:Code==""?Ui.Ink:Ui.Dim;
        }
        refreshing=false;
        RefreshDistances();
        UpdateTitle();
    }
    private void Arrange()
    {
        if(WindowState==FormWindowState.Minimized)return;
        int D(int n)=>this.D(n);
        int w=ClientSize.Width,h=ClientSize.Height;
        nameLabel.SetBounds(D(15),D(12),D(70),D(26)); name.SetBounds(D(88),D(13),w/2-D(107),D(26));
        libraryLabel.SetBounds(w/2,D(12),D(87),D(26)); library.SetBounds(w/2+D(87),D(13),w/2-D(105),D(26));
        categoryLabel.SetBounds(D(15),D(53),D(70),D(26));group.SetBounds(D(88),D(54),D(132),D(26));
        title.SetBounds(D(237),D(42),w-D(361),D(48));
        reset.SetBounds(w-D(112),D(50),D(96),D(30));
        scroll.SetBounds(D(1),D(92),w-D(2),h-D(152));
        int row=D(w<D(770)?62:39);
        int width=w-D(435)-SystemInformation.VerticalScrollBarWidth;
        scroll.SuspendLayout();
        var prior=scroll.AutoScrollPosition;
        scroll.AutoScrollPosition=Point.Empty;
        int y=D(3);
        foreach(var (def,check,box,key,unit,note) in fields)
        {
            if(headers.TryGetValue(def.Key,out var header))
            {
                header.SetBounds(0,y,w-D(2)-SystemInformation.VerticalScrollBarWidth,D(27));
                y+=D(28);
            }
            check.SetBounds(D(14),y+(row-D(22))/2,D(20),D(22));
            key.SetBounds(D(40),y,D(116),row);
            box.SetBounds(D(156),y+(row-box.Height)/2,D(113),D(25));
            if(choices.TryGetValue(def.Key,out var choice))choice.SetBounds(D(156),y+(row-D(27))/2,D(132),D(27));
            unit.SetBounds(D(276),y,D(26),row);
            ranges[def.Key].SetBounds(D(303),y,D(109),row);
            note.SetBounds(D(419),y,width,row);
            y+=row;
        }
        scroll.AutoScrollMinSize=new(0,y+D(5));
        scroll.ResumeLayout();
        scroll.AutoScrollPosition=new(-prior.X,-prior.Y);
        bottom.SetBounds(D(16),h-D(58),w-D(270),D(54));
        apply.SetBounds(w-D(125),h-D(48),D(108),D(35));
        cancel.SetBounds(w-D(232),h-D(48),D(98),D(35));
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)tips.Dispose();base.Dispose(disposing);
    }
}
