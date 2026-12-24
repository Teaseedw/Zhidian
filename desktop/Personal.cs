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
    public AboutBox():base("About Zhidian",454,310)
    {
        LabelAt("Zhidian",24,16,81,42,21,true,Ui.Deep);
        LabelAt(Program.VersionLabel+"  Beta  /  Offline CMO3 meshing",108,23,306,36,10,true,Ui.Teal);
        LabelAt("Author",26,80,86,26,10,false,Ui.Dim);
        LabelAt("Chazi (茶籽qnq)",113,80,323,26,10,true);
        LabelAt("QQ group",26,117,86,26,10,false,Ui.Dim);
        LabelAt("566951963",113,117,195,26,11,true,Ui.Accent);
        var copy=Place(new ActionButton("Copy ID"),320,113,109,33);
        copy.Click+=(_,_)=>{try{Clipboard.SetText("566951963");copy.Text="Copied";}catch(System.Runtime.InteropServices.ExternalException){copy.Text="Copy manually";}};
        LabelAt("Thanks",26,154,86,26,10,false,Ui.Dim);
        LabelAt("@水沝_淼",113,154,315,26,10,true);
        LabelAt("AutoPointStandalone    /    Geometry reference",26,192,407,34,9,false,Ui.Dim);
        AcceptButton=CancelButton=Place(new ActionButton("Close",Tone.Primary){DialogResult=DialogResult.OK},323,253,106,35);
    }
}
internal sealed class LayerEditor:DeskDialog
{
    private readonly ToolTip tips=new(){AutoPopDelay=12000};
    private readonly LayerSetting start;
    private readonly ComboBox kind=new FocusChoice(){DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly string[] codes=["auto",..Profile.Categories.Keys];
    private readonly List<(Setting def, NumericUpDown num,Label caption)> values=[];
    private readonly HashSet<string> changed=[];
    private bool updating;
    private string Code=>codes[Math.Max(0,kind.SelectedIndex)];
    public LayerSetting Result{get;private set;}
    public LayerEditor(Layer item,LayerSetting basis):base("Layer settings  ·  "+item.Display,824,606)
    {
        WindowPlacement.Track(this,"layer");
        Result=start=basis;
        LabelAt(item.Display,22,9,615,37,13,true,Ui.Deep);
        LabelAt(item.Path+"    /    "+item.Id,23,45,612,23,9,false,Ui.Dim);
        LabelAt("Layer type",23,85,94,26,9.5f,true);
        kind.Items.Add("Auto");kind.Items.AddRange(Profile.Categories.Values.Cast<object>().ToArray());
        kind.SelectedIndex=Math.Max(0,Array.IndexOf(codes,basis.Category));
        Place(kind,123,84,162,28);
        LabelAt("Uses global thresholds, scaling and limit.",427,80,358,34,9,false,Ui.Teal);
        var help=LabelAt("Hover for help. Green numbers show the allowed range.",23,455,785,35,9.5f,true,Ui.Teal);
        var fields=Profile.Definitions.Where(d=>d.Key is not ("limit" or "minLayerSize" or "alphaThreshold" or "canvasAdapt" or "sizeContrast")).ToArray();
        int rows=(fields.Length+1)/2;
        for(int i=0;i<fields.Length;i++)
        {
            var def=fields[i];int x=i<rows?23:427,y=122+36*(i%rows);
            var cap=LabelAt(def.Label,x,y,121,27,9.5f);
            var num=Place(def.Numeric(basis.Profile.Params[def.Key]),x+125,y,110,29);
            var range=LabelAt(def.Range,x+279,y,101,27,9,false,Ui.Teal);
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
            else Describe(LabelAt(def.Unit,x+239,y,37,27,9,false,Ui.Dim));
            Describe(cap);Describe(num);Describe(range);
            if(def.Key is "outlineOnly" or "rows" or "fillBlank")num.ValueChanged+=(_,_)=>{if(!updating)UpdateDistances();};
            num.ValueChanged+=(_,_)=>{if(!updating){changed.Add(def.Key);cap.ForeColor=Ui.Accent;cap.Text=cap.Text.TrimEnd(' ','*');Explain(null,EventArgs.Empty);}};
        }
        kind.SelectedIndexChanged+=(_,_)=>Sync();
        Sync();
        LabelAt("* uses a category override in Auto. Manual values take priority.",
            23,490,775,45,9,false,Ui.Dim);
        var reset=Place(new ActionButton("Revert",Tone.Link),15,552,125,35);
        reset.Click+=(_,_)=>{changed.Clear();kind.SelectedIndex=Math.Max(0,Array.IndexOf(codes,start.Category));Sync();};
        CancelButton=Place(new ActionButton("Cancel"){DialogResult=DialogResult.Cancel},562,551,91,36);
        var save=Place(new ActionButton("Apply",Tone.Primary),663,551,136,36);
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
            cap.Text=def.Label+(auto&&!custom&&start.Profile.Overrides.Values.Any(g=>g.ContainsKey(def.Key))?" *":"");
            if(!custom)num.Value=start.Profile.Overrides.GetValueOrDefault(Code)?.GetValueOrDefault(def.Key,start.Profile.Params[def.Key])??start.Profile.Params[def.Key];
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
            var star=Code=="auto"&&!changed.Contains(def.Key)&&start.Profile.Overrides.Values.Any(g=>g.ContainsKey(def.Key));
            cap.Text=def.Caption(two)+(star?" *":"");
            num.AccessibleName=def.Caption(two);
            num.Enabled=supported && def.Active(guard) && !(def.Key=="innerDistance"&&two || def.Key=="fillSpacing"&&!fill);
            cap.ForeColor=num.Enabled?Ui.Ink:Ui.Dim;
        }
    }
    internal LayerSetting Resolve()
    {
        var local=start.Profile.Clone();
        foreach(var (def,num,_) in values.Where(v=>v.num.Enabled&&changed.Contains(v.def.Key)))
        {
            local.Params[def.Key]=num.Value;
            foreach(var group in local.Overrides.Values)group.Remove(def.Key);
        }
        return new(local,Code);
    }
    protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}
