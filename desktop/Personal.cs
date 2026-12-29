namespace PointStudio;

internal abstract class DeskDialog:Form
{
    protected int D(int n)=>Ui.D(this,n);
    protected Label LabelAt(string text,int x,int y,int w,int h,float size=9f,bool bold=false,Color? color=null)
    {
        var label=new Label{Text=text,AutoSize=false,Font=Ui.Font(size,bold),ForeColor=color??Ui.Ink,UseMnemonic=false,
            TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        Place(label,x,y,w,h);return label;
    }
    protected T Place<T>(T c,int x,int y,int w,int h) where T:Control
    {
        c.SetBounds(D(x),D(y),D(w),D(h));Controls.Add(c);return c;
    }
    protected DeskDialog(string title,int w,int h)
    {
        Text=title;Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;AutoScroll=true;
        Font=Ui.Font();ForeColor=Ui.Ink;BackColor=Ui.Mist;
        MaximizeBox=MinimizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
        var bounds=Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize=new(Math.Min(D(w),bounds.Width-D(34)),Math.Min(D(h),bounds.Height-D(62)));
    }
}
internal sealed class AboutBox:DeskDialog
{
    public AboutBox():base("关于织点",454,357)
    {
        LabelAt("织点",24,16,81,42,21,true,Ui.Deep);
        LabelAt(Program.VersionLabel+"  测试版  /  CMO3 离线布点",108,23,306,36,10,true,Ui.Teal);
        LabelAt("作者",26,80,86,26,10,false,Ui.Dim);
        LabelAt("茶籽qnq（全平台同名）",113,80,323,26,10,true);
        LabelAt("QQ 群",26,117,86,26,10,false,Ui.Dim);
        LabelAt("566951963",113,117,195,26,11,true,Ui.Accent);
        var copy=Place(new ActionButton("复制群号"),320,113,109,33);
        copy.Click+=(_,_)=>{try{Clipboard.SetText("566951963");copy.Text="已复制";}catch(System.Runtime.InteropServices.ExternalException){copy.Text="请手动复制";}};
        LabelAt("代码贡献",26,154,86,26,10,false,Ui.Dim);
        LabelAt("jiangxiaoyu1224",113,154,315,26,10,true);
        LabelAt("切层、网格编辑、局部密度、恢复与布点加速",113,181,328,24,9,false,Ui.Dim);
        LabelAt("感谢开源",26,220,86,26,10,false,Ui.Dim);
        LabelAt("@水沝_淼",113,220,315,26,10,true);
        LabelAt("AutoPointStandalone    /    本地几何布点思路参考",26,252,407,34,9,false,Ui.Dim);
        AcceptButton=CancelButton=Place(new ActionButton("关闭",Tone.Primary){DialogResult=DialogResult.OK},323,300,106,35);
    }
}
internal sealed class LayerEditor:DeskDialog
{
    private readonly ToolTip tips=new(){AutoPopDelay=12000};
    private readonly LayerSetting start;
    private Profile active;
    private readonly PresetChoice picker;
    private readonly ComboBox kind=new FocusChoice(){DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly string[] codes=["auto",..Profile.Categories.Keys];
    private readonly List<(Setting def, NumericUpDown num,Label caption)> values=[];
    private readonly HashSet<string> changed=[];
    private bool updating;
    private string Code=>codes[picker.Index];
    public LayerSetting Result{get;private set;}
    public LayerEditor(Layer item,LayerSetting basis):base("单层参数  ·  "+item.Display,824,606)
    {
        WindowPlacement.Track(this,"layer");
        Result=start=basis;active=basis.Profile;
        LabelAt(item.Display,22,9,615,37,13,true,Ui.Deep);
        LabelAt(item.Path+"    /    "+item.Id,23,45,612,23,9,false,Ui.Dim);
        LabelAt("图层类型",23,85,94,26,9.5f,true);
        kind.Items.Add("自动识别");kind.Items.AddRange(Profile.Categories.Values.Cast<object>().ToArray());
        kind.SelectedIndex=Math.Max(0,Array.IndexOf(codes,basis.Category));
        Place(kind,123,84,265,28);
        picker=new PresetChoice(kind);
        if(basis.BeforePreset!=null)picker.Apply(active,basis.BeforePreset);
        LabelAt("阈值、大小区分度、画布降密与上限沿用统一参数。",427,80,358,34,9,false,Ui.Teal);
        var help=LabelAt("把鼠标放在参数上查看说明。绿色数字是可调范围。",23,455,785,35,9.5f,true,Ui.Teal);
        var fields=Profile.Definitions.Where(d=>d.Key is not ("limit" or "minLayerSize" or "alphaThreshold" or "canvasAdapt" or "sizeContrast")).ToArray();
        int rows=(fields.Length+1)/2;
        for(int i=0;i<fields.Length;i++)
        {
            var def=fields[i];int x=i<rows?23:427,y=122+36*(i%rows);
            var cap=LabelAt(def.Label,x,y,121,27,9.5f);
            var num=Place(def.Numeric(basis.Profile.Params[def.Key]),x+125,y,110,29);
            var range=LabelAt(def.Range,x+273,y,107,27,9,false,Ui.Teal);
            void Explain(object? sender,EventArgs e)
            {
                var two=values.First(v=>v.def.Key=="rows").num.Value==2;
                help.Text=cap.Text+"    "+def.Explain(two);
            }
            void Describe(Control c)
            {
                tips.SetToolTip(c,def.Hint);
                c.MouseEnter+=Explain;
                c.Enter+=Explain;
            }
            values.Add((def,num,cap));
            if(def.IsChoice)Describe(Place(def.Selector(num,tips),x+125,y,134,29));
            else Describe(LabelAt(def.Unit,x+241,y,31,27,9,false,Ui.Dim));
            Describe(cap);Describe(num);Describe(range);
            if(def.Key is "outlineOnly" or "rows" or "fillBlank")num.ValueChanged+=(_,_)=>{if(!updating)UpdateDistances();};
            num.ValueChanged+=(_,_)=>{if(!updating){changed.Add(def.Key);cap.ForeColor=Ui.Accent;cap.Text=cap.Text.TrimEnd(' ','*');Explain(null,EventArgs.Empty);}};
        }
        kind.SelectedIndexChanged+=(_,_)=>{
            if(!picker.Handle(()=>Resolve().Profile,p=>{
                active=p;changed.Clear();Sync();
            },Code))Sync();
        };
        Sync();
        LabelAt("自动识别时，带 * 的项目按分类取值。手动修改的项目优先于分类设置。\r\n确认后会复制本层设置并勾选此层。要重新跟随统一参数，可点「恢复统一」。",
            23,490,775,45,9,false,Ui.Dim);
        var reset=Place(new ActionButton("撤销本次修改",Tone.Link),15,552,125,35);
        reset.Click+=(_,_)=>{changed.Clear();active=start.Profile;picker.Reset(Math.Max(0,Array.IndexOf(codes,start.Category)));
            if(start.BeforePreset!=null)picker.Apply(active,start.BeforePreset);
            Sync();};
        CancelButton=Place(new ActionButton("取消"){DialogResult=DialogResult.Cancel},562,551,91,36);
        var save=Place(new ActionButton("应用到该层",Tone.Primary),663,551,136,36);
        AcceptButton=save;
        save.Click+=(_,_)=>{Result=Resolve();DialogResult=DialogResult.OK;};
    }
    private void Sync()
    {
        updating=true;
        foreach(var (def,num,cap) in values)
        {
            bool auto=Code=="auto";
            bool supported=auto||def.AppliesTo.Contains(Code);
            bool custom=changed.Contains(def.Key);
            num.Enabled=supported;
            cap.ForeColor=!supported?Ui.Dim:custom?Ui.Accent:Ui.Ink;
            cap.Text=def.Label+(auto&&!custom&&active.Overrides.Values.Any(g=>g.ContainsKey(def.Key))?" *":"");
            if(!custom)num.Value=active.Overrides.GetValueOrDefault(Code)?.GetValueOrDefault(def.Key,active.Params[def.Key])??active.Params[def.Key];
        }
        updating=false;
        UpdateDistances();
    }
    private void UpdateDistances()
    {
        decimal guard=values.First(v=>v.def.Key=="outlineOnly").num.Value;
        bool two=guard!=0||values.First(v=>v.def.Key=="rows").num.Value==2;
        bool fill=values.First(v=>v.def.Key=="fillBlank").num.Value!=0;
        foreach(var (def,num,cap) in values)
        {
            bool supported=Code=="auto"||def.AppliesTo.Contains(Code);
            var star=Code=="auto"&&!changed.Contains(def.Key)&&active.Overrides.Values.Any(g=>g.ContainsKey(def.Key));
            cap.Text=def.Caption(two)+(star?" *":"");
            num.AccessibleName=def.Caption(two);
            num.Enabled=supported && def.Active(guard) && !(def.Key=="innerDistance"&&two || def.Key=="fillSpacing"&&!fill);
            cap.ForeColor=num.Enabled?Ui.Ink:Ui.Dim;
        }
    }
    internal LayerSetting Resolve()
    {
        var local=active.Clone();
        foreach(var (def,num,_) in values.Where(v=>v.num.Enabled&&changed.Contains(v.def.Key)))
        {
            local.Params[def.Key]=num.Value;
            foreach(var group in local.Overrides.Values)group.Remove(def.Key);
        }
        return new(local,Code){BeforePreset=picker.Baseline};
    }
    protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}
