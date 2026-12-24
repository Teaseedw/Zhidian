using System.Drawing.Drawing2D;
using Edge = PointStudio.MeshTools.Edge;
using static PointStudio.Hotkeys;

namespace PointStudio;

internal sealed class MeshEditor:UserControl
{
    private readonly Func<MeshData,Task<MeshData>> validate;
    private readonly Label title=Caption(10f,true), draftState=Caption(9f,true), saveNote=Caption(8.5f);
    private readonly MeshSurface surface;
    private readonly Panel tools=new(){BackColor=Ui.Header};
    private readonly Panel footer=new(){BackColor=Ui.Panel};
    private readonly Label stats=Caption(9f,true), zoom=Caption(), hint=Caption(), status=Caption();
    private readonly RadioButton[] modes;
    private readonly CheckBox snap=new(){Text=EditorCaption(MeshAction.Snap),Checked=true,Cursor=Cursors.Hand};
    private readonly ComboBox mirror=Options(EditorCaption(MeshAction.Mirror,"关闭镜像"),
        EditorCaption(MeshAction.Mirror,"左右镜像"),EditorCaption(MeshAction.Mirror,"上下镜像"));
    private readonly string lockText=EditorCaption(MeshAction.Lock,"锁定选点"),unlockText=EditorCaption(MeshAction.Lock,"解锁选点");
    private readonly ActionButton axis=new("选点设轴"),lockPoints=new(""),unlock=new("全部解锁");
    private static ComboBox Options(params string[] labels)
    {
        var combo=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,BackColor=Ui.Panel};
        combo.Items.AddRange(labels);combo.SelectedIndex=0;
        return combo;
    }
    private readonly ToolTip tips=new(){AutoPopDelay=14000};
    private readonly ActionButton undo=new(EditorCaption(MeshAction.Undo)),redo=new(EditorCaption(MeshAction.Redo)),
        minus=new("−"),plus=new("+"),fit=new(EditorCaption(MeshAction.Fit,"适配"));
    private readonly ActionButton cancel=new("取消编辑"), save=new("保存修改",Tone.Primary);
    private static readonly (MeshAction Action,string Hint)[] Modes=[
        (MeshAction.Move,"拖动顶点移动，拖动空白处圈选。按住 Ctrl 可增减选中的点。"),
        (MeshAction.Lasso,"按住左键自由圈选，松开自动闭合。Shift 追加。拖动选点可整组移动。"),
        (MeshAction.Add,"单击加点，靠近顶点可复用，靠近边可拆分。Shift 暂停吸附。"),
        (MeshAction.Draw,"逐点绘制并连线，点击起点闭合。右键或 Esc 结束。"),
        (MeshAction.Connect,"依次点击已有顶点连续连线，点击起点闭合。右键单击或 Esc 结束。"),
        (MeshAction.DeletePoint,"单击删除顶点和相连的边。"),
        (MeshAction.DeleteEdge,"单击高亮的边，只删除这条边并保留两端顶点。"),
        (MeshAction.Flip,"单击相邻三角形的共用边，切换为另一条对角线。仅限凸四边形。")];
    public bool HasChanges=>surface.Draft.HasChanges;
    public bool Saving=>surface.Draft.Saving;
    public event Action<MeshData>? Saved;
    public event Action? Cancelled;
    private static Label Caption(float size=9f,bool bold=false)=>new(){
        AutoSize=false,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,
        Font=Ui.Font(size,bold),ForeColor=Ui.Ink,UseMnemonic=false};
    public MeshEditor(Layer layer,MeshData mesh,Func<MeshData,Task<MeshData>> validate,Color background)
    {
        this.validate=validate;
        AutoScaleMode=AutoScaleMode.None;
        Font=Ui.Font();ForeColor=Ui.Ink;BackColor=Ui.Panel;DoubleBuffered=true;
        title.Text="手动编辑   /   "+layer.Display;
        tips.SetToolTip(title,layer.Path+"\r\n"+layer.Id);
        draftState.TextAlign=ContentAlignment.MiddleRight;
        surface=new MeshSurface(mesh,layer.Original){BackColor=background};
        modes=Modes.Select(tool=>
        {
            var key=EditorLabel(tool.Action);
            var help=tool.Hint;
            if(tool.Action is MeshAction.Lasso or MeshAction.DeletePoint)
                help+="  "+EditorCaption(MeshAction.DeleteSelected,"批量删除");
            var button=new RadioButton {Text=EditorCaption(tool.Action),Appearance=Appearance.Button,FlatStyle=FlatStyle.Flat,
                BackColor=Ui.Header,ForeColor=Ui.Ink,Cursor=Cursors.Hand,TextAlign=ContentAlignment.MiddleCenter};
            button.FlatAppearance.BorderColor=Ui.Line;
            button.FlatAppearance.CheckedBackColor=Ui.Accent;
            button.FlatAppearance.MouseOverBackColor=Ui.Highlight;
            button.CheckedChanged+=(_,_)=>{
                button.ForeColor=button.Checked?Color.White:Ui.Ink;
                button.FlatAppearance.MouseOverBackColor=button.Checked?Ui.Accent:Ui.Highlight;
                if(!button.Checked)return;
                surface.SetMode(tool.Action);
                hint.Text=help;
                tips.SetToolTip(hint,hint.Text);
                UpdateView();
            };
            tips.SetToolTip(button,key+"    "+help);
            return button;
        }).ToArray();
        tools.Controls.AddRange(modes);
        tools.Controls.AddRange([title,draftState,undo,redo,minus,plus,zoom,fit,stats,hint]);
        tools.Controls.AddRange([snap,mirror,axis,lockPoints,unlock]);
        tips.SetToolTip(snap,"加点和连线时吸附到已有顶点。按住 Shift 暂停吸附。    "+EditorLabel(MeshAction.Snap));
        tips.SetToolTip(mirror,"在本层同步编辑两侧，切换方向时恢复图层中轴。    "+EditorLabel(MeshAction.Mirror));
        tips.SetToolTip(axis,"用选中的一个点或两个点的中点设置对称轴。");
        tips.SetToolTip(lockPoints,"本次编辑中防止选中的顶点被移动或删除。    "+EditorLabel(MeshAction.Lock));
        tips.SetToolTip(unlock,"解除本次编辑中的所有顶点锁定。");
        snap.CheckedChanged+=(_,_)=>surface.SetSnap(snap.Checked);
        mirror.SelectedIndexChanged+=(_,_)=>surface.SetMirror(mirror.SelectedIndex-1);
        axis.Click+=(_,_)=>surface.SetAxis();
        lockPoints.Click+=(_,_)=>surface.ToggleLocks();
        unlock.Click+=(_,_)=>surface.ToggleLocks(true);
        footer.Controls.AddRange([status,saveNote,cancel,save]);
        Controls.AddRange([tools,surface,footer]);
        hint.BackColor=Ui.Panel;
        zoom.TextAlign=ContentAlignment.MiddleCenter;stats.TextAlign=ContentAlignment.MiddleRight;
        tips.SetToolTip(undo,"撤销上次操作    "+EditorLabel(MeshAction.Undo));tips.SetToolTip(redo,"重做    "+EditorLabel(MeshAction.Redo));
        tips.SetToolTip(fit,"适配画布    "+EditorLabel(MeshAction.Fit));tips.SetToolTip(plus,"放大");tips.SetToolTip(minus,"缩小");
        tips.SetToolTip(save,"网格须覆盖有效原画。闭合后自动划分三角面，保留手动连线。校验通过后应用到本层。");
        tips.SetToolTip(cancel,"放弃这次编辑，恢复进入编辑前的预览。");
        undo.Click+=(_,_)=>surface.History(-1);redo.Click+=(_,_)=>surface.History(1);
        minus.Click+=(_,_)=>surface.Zoom(1/1.25f);plus.Click+=(_,_)=>surface.Zoom(1.25f);
        fit.Click+=(_,_)=>surface.Fit();
        save.Click+=async(_,_)=>await SaveChanges();
        cancel.Click+=(_,_)=>CancelEdit();
        surface.Changed+=UpdateView;
        surface.Feedback+=Notify;
        modes[0].Checked=true;
        Resize+=(_,_)=>Arrange();
        DpiChangedAfterParent+=(_,_)=>Arrange();
        Arrange();
        Notify(surface.HasPicture?"滚轮缩放    右键或中键平移    按住空格查看原画":"未找到图层原画，当前仅显示网格。",!surface.HasPicture);
    }
    private void Arrange()
    {
        int D(int n)=>this.D(n);
        int w=ClientSize.Width,h=ClientSize.Height;
        int gap=D(4),left=D(10),right=w-D(12);
        int TextWidth(string text)=>TextRenderer.MeasureText(text,Font,Size.Empty,
            TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width;
        int ButtonWidth(Control c)=>TextWidth(c.Text)+D(16);
        int fitWidth=Math.Max(D(60),ButtonWidth(fit)),z=right-fitWidth-D(124);
        title.SetBounds(D(12),0,Math.Max(1,z-D(267)),D(38));
        stats.SetBounds(z-D(248),0,D(136),D(38));
        draftState.SetBounds(z-D(110),0,D(98),D(38));
        minus.SetBounds(z,D(4),D(30),D(30));zoom.SetBounds(z+D(30),0,D(62),D(38));
        plus.SetBounds(z+D(92),D(4),D(30),D(30));fit.SetBounds(z+D(124),D(4),fitWidth,D(30));

        // Keep configured shortcuts visible. Give the history buttons space
        // beside the hint when they cannot fit beside the editing modes.
        int x=left,y=D(42);
        void NextRow(){x=left;y+=D(36);}
        void Place(Control c,int width)
        {
            if(x!=left&&x+width>right)NextRow();
            int offset=c is ComboBox?D(3):c is RadioButton?D(1):0;
            c.SetBounds(x,y+offset,width,D(32)-offset*2);
            x+=width+gap;
        }
        int undoWidth=ButtonWidth(undo),redoWidth=ButtonWidth(redo);
        int historyX=right-undoWidth-gap-redoWidth;
        int modesWidth=modes.Sum(ButtonWidth)+(modes.Length-1)*gap;
        bool compact=left+modesWidth+D(10)>historyX;
        int extra=Math.Clamp(((compact?right:historyX-D(10))-left-modesWidth)/modes.Length,0,D(22));
        foreach(var button in modes)Place(button,ButtonWidth(button)+extra);
        NextRow();
        Place(snap,snap.GetPreferredSize(Size.Empty).Width+D(2));
        Place(mirror,mirror.Items.Cast<string>().Max(TextWidth)+D(32));
        Place(axis,ButtonWidth(axis));
        Place(lockPoints,Math.Max(TextWidth(lockText),TextWidth(unlockText))+D(16));
        Place(unlock,ButtonWidth(unlock));
        int hintY=y+D(40);
        hint.Padding=new Padding(D(12),0,compact?w-historyX+D(6):D(12),0);
        hint.SetBounds(0,hintY,w,D(36));
        int historyY=compact?hintY+D(2):D(42);
        undo.SetBounds(historyX,historyY,undoWidth,D(32));
        redo.SetBounds(right-redoWidth,historyY,redoWidth,D(32));
        tools.SetBounds(0,0,w,hint.Bottom);
        footer.SetBounds(0,h-D(64),w,D(64));
        surface.SetBounds(0,tools.Bottom+1,w,Math.Max(1,footer.Top-tools.Bottom-2));
        status.SetBounds(D(12),D(3),Math.Max(1,w-D(238)),D(30));
        saveNote.SetBounds(D(12),D(32),Math.Max(1,w-D(238)),D(25));
        cancel.SetBounds(w-D(214),D(13),D(91),D(38));
        save.SetBounds(w-D(114),D(13),D(102),D(38));
        UpdateView();
    }
    private void UpdateView()
    {
        var m=surface.Mesh;
        undo.Enabled=surface.Draft.CanUndo;redo.Enabled=surface.Draft.CanRedo;
        axis.Enabled=mirror.SelectedIndex>0&&surface.SelectionCount is 1 or 2;
        lockPoints.Enabled=surface.SelectionCount>0;
        lockPoints.Text=surface.SelectionLocked?unlockText:lockText;
        unlock.Enabled=m.Locked.Count>0;
        var problem=surface.Draft.Closure.Problem;
        save.Enabled=HasChanges&&!Saving&&problem==null;
        string note=problem??"网格须覆盖有效原画。「保存修改」应用到本层，点击「保存工程」后写入文件。";
        if(saveNote.Text!=note)
        {
            saveNote.Text=note;
            saveNote.ForeColor=problem==null?Ui.Dim:Ui.Hex("AC3325");
            tips.SetToolTip(saveNote,note);
        }
        draftState.Text=Saving?"正在校验…":HasChanges?"草稿未保存":"暂无修改";
        draftState.ForeColor=HasChanges?Ui.Hex("A34710"):Ui.Dim;
        stats.Text=surface.SelectionCount>1?$"已选 {surface.SelectionCount:N0} / {m.Points.Length:N0} 点":$"{m.Points.Length:N0} 点    {m.Lines.Count:N0} 边";
        zoom.Text=$"{surface.Percent}%";
    }
    private void Notify(string message,bool error)
    {
        status.Text=message;status.ForeColor=error?Ui.Hex("AC3325"):Ui.Dim;
        tips.SetToolTip(status,message);
    }
    public void FocusCanvas()=>surface.Focus();
    public void ReleaseOriginal()=>surface.ShowOriginal(false);
    private void CancelEdit()
    {
        if(Saving)return;
        if(HasChanges&&MessageBox.Show(this,"放弃本次手动修改？图层会恢复到进入编辑前的状态。",
            "草稿未保存",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Cancelled?.Invoke();
    }
    private async Task SaveChanges()
    {
        if(Saving||!HasChanges||surface.Dragging)return;
        ReleaseOriginal();
        tools.Enabled=surface.Enabled=save.Enabled=cancel.Enabled=false;
        Notify("正在划分三角面并检查网格…",false);
        MeshData? result;
        try
        {
            var check=surface.Draft.SaveAsync(validate);
            UpdateView();
            result=await check;
        }
        catch(Exception e)
        {
            tools.Enabled=surface.Enabled=cancel.Enabled=true;
            UpdateView();
            Notify("校验失败，草稿已保留。"+e.Message,true);
            surface.Focus();
            return;
        }
        if(result!=null)Saved?.Invoke(result);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if(Saving)return base.ProcessCmdKey(ref msg,key);
        if(key==Keys.Escape)
        {
            if(surface.Dragging)surface.StopDrag();
            else if(!surface.CancelSelection())CancelEdit();
            return true;
        }
        if(key==Keys.Space){surface.ShowOriginal(true);return true;}
        if(surface.Dragging)return base.ProcessCmdKey(ref msg,key);
        var action=EditorAction(key);
        int tool=Array.FindIndex(Modes,m=>m.Action==action);
        if(tool>=0){modes[tool].Checked=true;return true;}
        switch(action)
        {
            case MeshAction.Snap:snap.Checked=!snap.Checked;break;
            case MeshAction.Mirror:mirror.SelectedIndex=(mirror.SelectedIndex+1)%mirror.Items.Count;break;
            case MeshAction.Lock:surface.ToggleLocks();break;
            case MeshAction.DeleteSelected:surface.DeleteSelected();break;
            case MeshAction.Undo:surface.History(-1);break;
            case MeshAction.Redo:case MeshAction.AltRedo:surface.History(1);break;
            case MeshAction.Fit:case MeshAction.AltFit:surface.Fit();break;
            default:
                if(key is (Keys.Control|Keys.S) or (Keys.Control|Keys.Shift|Keys.S))
                    Notify("请先点击「保存修改」或「取消编辑」，再保存工程。",false);
                else return base.ProcessCmdKey(ref msg,key);
                break;
        }
        return true;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){tips.Dispose();}
        base.Dispose(disposing);
    }
}

internal sealed class MeshSurface:Control
{
    private readonly Bitmap? image;
    private Bitmap? backdrop;
    private RectangleF backdropRect;
    private int backdropDpi;
    private PointF[] projected=[];
    public MeshDraft Draft {get;}
    private MeshAction mode;
    private int hover=-1;
    private readonly List<int> chain=[];
    private readonly HashSet<int> selected=[];
    private MeshLasso? lasso;
    private bool moving,appendSelection,panned;
    private bool snapping=true;
    private MeshMirror? mirror;
    private MeshTools.DensitySelection? densitySelection;
    public int DensityAmount {get;private set;}
    public int DensityDelta=>densitySelection==null?0:Mesh.Points.Length-densitySelection.OriginalCount;
    public bool DensityOnly {get;init;}
    private Dictionary<int,int>? dragDirections;
    public int SelectionCount=>selected.Count;
    public bool SelectionLocked=>selected.Count>0&&selected.IsSubsetOf(Mesh.Locked);
    private bool Drawing=>mode is MeshAction.Draw or MeshAction.Connect;
    private bool Selecting=>mode is MeshAction.Move or MeshAction.Lasso;
    private Edge? nearby;
    private double[]? ghost;
    private bool valid=true,pan,raw;
    private Point pressed,at;
    private float scale=1,baseScale=1,x,y;
    private float minX,minY,maxX,maxY;
    private bool fitted=true;
    public MeshGraph Mesh=>Draft.Current;
    public bool Dragging=>moving||lasso!=null||pan;
    public bool HasPicture=>image!=null;
    public int Percent=>(int)Math.Round(scale*100);
    public event Action? Changed;
    public event Action<string,bool>? Feedback;
    public MeshSurface(MeshData mesh,string? file)
    {
        PointerWheel.ZoomAtCursor(this,Zoom);
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|
            ControlStyles.AllPaintingInWmPaint|ControlStyles.Selectable|ControlStyles.SupportsTransparentBackColor,true);
        AccessibleName="编辑图层网格";BackColor=Ui.Stage;TabStop=true;
        Draft=new MeshDraft(mesh);
        if(File.Exists(file))
        {
            try{using var input=new Bitmap(file);image=new Bitmap(input);}
            catch(Exception e) when(e is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException){}
        }
    }
    public void ShowOriginal(bool on){raw=on&&HasPicture;Invalidate();}
    public void SetMode(MeshAction next)
    {
        bool wasSelecting=Selecting;
        mode=next;
        chain.Clear();
        if(!wasSelecting||!Selecting){selected.Clear();}
        StopDrag();
        if(selected.Count==0)
            Feedback?.Invoke("滚轮缩放    右键或中键平移    按住空格查看原画",false);
    }
    private void ClearHover()
    {
        hover=-1;nearby=null;ghost=null;valid=true;
    }
    public void StopDrag()=>StopDrag(repaint:true);
    private void StopDrag(bool repaint)
    {
        pan=moving=false;lasso=null;dragDirections=null;
        ClearHover();
        Capture=false;
        Cursor=mode==MeshAction.Move?Cursors.Default:Cursors.Cross;
        if(repaint)Invalidate();
    }
    public void History(int direction)
    {
        if(Dragging||!Draft.History(direction))return;
        // Each active stroke step after the start corresponds to one edit.
        if(direction<0&&chain.Count>1)chain.RemoveAt(chain.Count-1);
        else chain.Clear();
        selected.Clear();FinishEdit();
        Feedback?.Invoke(direction<0?"已撤销上一步。":"已重做。",false);
    }
    private void ResetDensity()
    {
        Draft.CommitPreview();
        densitySelection=null;DensityAmount=0;
    }
    private void FinishEdit(bool keepDensity=false)
    {
        if(!keepDensity)ResetDensity();
        if(mirror!=null)mirror=new MeshMirror(Mesh.Points,mirror.Axis,mirror.Center);
        StopDrag();Changed?.Invoke();
    }
    private bool Edit(Action<MeshGraph> change,string note,bool keepSelection=false)
    {
        try{Draft.Edit(change);}
        catch(InvalidOperationException e){Feedback?.Invoke(e.Message,true);StopDrag();return false;}
        if(!keepSelection)selected.Clear();
        FinishEdit();
        Feedback?.Invoke(note,false);
        return true;
    }
    public void DeleteSelected()
    {
        if(Dragging||selected.Count==0)return;
        DeleteVertices(selected);
    }
    private void DeleteVertices(HashSet<int> ids)
    {
        HashSet<int> targets;
        try { targets=mirror?.Expand(ids)??ids; }
        catch(InvalidOperationException e){Feedback?.Invoke(e.Message,true);return;}
        if(targets.Overlaps(Mesh.Locked)){Feedback?.Invoke(MeshTools.LockedMessage,true);return;}
        if(targets.Count>1&&MessageBox.Show(this,$"将删除 {targets.Count} 个顶点及相连的边。确定删除吗？",
            "确认批量删除",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Edit(m=>MeshTools.DeleteMany(m,targets),"已删除顶点和相连的边。");
    }
    public void SetSnap(bool on)
    {
        snapping=on;ClearHover();Invalidate();
        Feedback?.Invoke(on?"自动吸附已开启。按住 Shift 可临时关闭。":"已关闭自动吸附。",false);
    }
    public void SetMirror(int axis)
    {
        mirror=axis<0?null:new MeshMirror(Mesh.Points,axis,(axis==0?Mesh.Width:Mesh.Height)/2.0);
        chain.Clear();StopDrag();Changed?.Invoke();
        Feedback?.Invoke(axis<0?"已关闭镜像。":"已开启本层镜像。选中一个点或两个点可设置对称轴。",false);
    }
    public void SetAxis()
    {
        if(mirror==null||selected.Count is <1 or >2)return;
        int axis=mirror.Axis;
        mirror=new MeshMirror(Mesh.Points,axis,selected.Average(i=>Mesh.Points[i][axis]));
        ClearHover();Invalidate();
        Feedback?.Invoke("已根据选点设置对称轴，切换镜像方向可恢复默认位置。",false);
    }
    public void ToggleLocks(bool all=false)
    {
        if(Dragging)return;
        if(all&&Mesh.Locked.Count==0)return;
        if(!all&&selected.Count==0){Feedback?.Invoke("请先选择要锁定或解锁的顶点。",true);return;}
        bool release=all||SelectionLocked;
        chain.Clear();
        Edit(m=>{
            if(all)m.Locked.Clear();
            else if(release)m.Locked.ExceptWith(selected);
            else m.Locked.UnionWith(selected);
        },all?"已解除全部顶点锁定。":release?"已解锁选中的顶点。":"已锁定选点，本次编辑中不能移动或删除。",true);
    }
    public void SetDensity(int amount)
    {
        if(Dragging||Draft.Saving||selected.Count<3)return;
        try
        {
            densitySelection??=new MeshTools.DensitySelection(Mesh,selected,mirror);
            if(densitySelection.Target(amount)==densitySelection.Target(DensityAmount))
            {
                DensityAmount=amount;
                return;
            }
            ApplyDensity(densitySelection,amount);
            int delta=DensityDelta;
            Feedback?.Invoke(delta==0?"已恢复圈选时的网格。":
                $"已在选区内{(delta>0?"增加":"减少")} {Math.Abs(delta)} 个点。拖回中间或点击点数可恢复原样。",false);
        }
        catch(InvalidOperationException e)
        {
            // Fast drags can skip zero. When the other side is unavailable
            // (e.g. only boundary points), stop at the original mesh.
            if(amount*DensityAmount<0&&densitySelection!=null)ApplyDensity(densitySelection,0);
            else Changed?.Invoke();
            Feedback?.Invoke(e.Message,true);
        }
    }
    private void ApplyDensity(MeshTools.DensitySelection region,int amount)
    {
        var (candidate,picked)=region.At(amount);
        Draft.PreviewDensity(candidate);
        DensityAmount=amount;
        selected.Clear();selected.UnionWith(picked);
        FinishEdit(keepDensity:true);
    }
    public void Fit()
    {
        if(Draft==null||Width<1||Height<1)return;
        var p=Mesh.Points;
        minX=minY=0;maxX=Mesh.Width;maxY=Mesh.Height;
        foreach(var point in p)
        {
            minX=Math.Min(minX,(float)point[0]);maxX=Math.Max(maxX,(float)point[0]);
            minY=Math.Min(minY,(float)point[1]);maxY=Math.Max(maxY,(float)point[1]);
        }
        float gap=this.D(40);
        scale=baseScale=Math.Max(.001f,Math.Min((Width-gap)/(maxX-minX),(Height-gap)/(maxY-minY)));
        x=(Width-(minX+maxX)*scale)/2;y=(Height-(minY+maxY)*scale)/2;
        fitted=true;ClearHover();Changed?.Invoke();Invalidate();
    }
    private void LimitPan()
    {
        float mx=Math.Min(Width/2f,this.D(45)),my=Math.Min(Height/2f,this.D(45));
        x=Math.Clamp(x,mx-maxX*scale,Width-mx-minX*scale);
        y=Math.Clamp(y,my-maxY*scale,Height-my-minY*scale);
    }
    public void Zoom(float multiplier,Point? anchor=null)
    {
        if(Dragging)return;
        var p=anchor??new Point(Width/2,Height/2);
        var old=scale;
        scale=Math.Clamp(old*multiplier,.45f*baseScale,Math.Max(24*baseScale,48));
        x=p.X+(x-p.X)*scale/old;y=p.Y+(y-p.Y)*scale/old;
        fitted=false;ClearHover();LimitPan();Changed?.Invoke();Invalidate();
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if(fitted)Fit();else LimitPan();
    }
    private PointF ScreenPoint(double[] p)=>new(x+(float)p[0]*scale,y+(float)p[1]*scale);
    private double[] Source(Point p)=>[(p.X-x)/(double)scale,(p.Y-y)/(double)scale];
    private int ClosestPoint(double[] cursor,int pixels=9)
        =>MeshTools.Nearest(Mesh.Points,cursor,Math.Pow(this.D(pixels)/scale,2));
    private Edge? ClosestEdge(double[] cursor,int pixels)
    {
        double radius=Math.Pow(this.D(pixels)/scale,2);
        Edge? found=null;
        foreach(var edge in Mesh.Lines)
        {
            var a=Mesh.Points[edge.A];var b=Mesh.Points[edge.B];
            double dx=b[0]-a[0],dy=b[1]-a[1],ux=cursor[0]-a[0],uy=cursor[1]-a[1];
            double t=Math.Clamp((ux*dx+uy*dy)/Math.Max(1e-16,dx*dx+dy*dy),0,1);
            double d=(ux-t*dx)*(ux-t*dx)+(uy-t*dy)*(uy-t*dy);
            if(d<radius){radius=d;found=edge;}
        }
        return found;
    }
    private bool Closing(int end)=>chain.Count>=3&&end==chain[0];
    private void PointAt(Point location,bool mouseMove=false)
    {
        int oldHover=hover;
        var oldEdge=nearby;
        var oldGhost=ghost;
        ClearHover();
        var cursor=Source(location);
        var p=Mesh.Points;
        bool snap=snapping&&!ModifierKeys.HasFlag(Keys.Shift);
        bool adding=mode is MeshAction.Draw or MeshAction.Add;
        if(Selecting||mode==MeshAction.DeletePoint)hover=ClosestPoint(cursor);
        else if(adding&&snap||mode==MeshAction.Connect)hover=ClosestPoint(cursor,snap?14:5);
        if(mode is MeshAction.Flip or MeshAction.DeleteEdge)nearby=ClosestEdge(cursor,7);
        else if(hover<0&&adding)
        {
            if(snap)nearby=ClosestEdge(cursor,6);
            ghost=nearby is Edge e?MeshTools.Project(cursor,p[e.A],p[e.B]):cursor;
            if(snap&&mirror!=null)ghost=mirror.SnapToAxis(Mesh,ghost,nearby,this.D(6)/scale);
            if(chain.Count>0)valid=MeshTools.ExtensionError(Mesh,chain[^1],ghost,nearby)==null;
        }
        else if(Drawing&&chain.Count>0)
        {
            ghost=hover<0?cursor:p[hover];
            if(hover>=0&&hover!=chain[^1])
                valid=Closing(hover)&&Mesh.Lines.Contains(new(chain[^1],hover))||
                      MeshTools.ConnectionError(Mesh,chain[^1],hover)==null;
        }
        if(valid&&mirror!=null&&chain.Count>0&&ghost!=null&&hover!=chain[^1])
            valid=MeshTools.MirrorStrokeAllowed(Mesh,mirror,chain[^1],hover,ghost,nearby);
        Cursor=hover>=0?Cursors.Hand:mode==MeshAction.Move?Cursors.Default:Cursors.Cross;
        if(!mouseMove||chain.Count>0){Invalidate();return;}
        if(hover==oldHover&&nearby==oldEdge&&ghost==null&&oldGhost==null)return;

        // A hover changes only the old and new highlights. Include the
        // snapping ring, the whole highlighted edge and both mirror dots.
        int pad=this.D(13);
        void Dirty(double[] a,double[]? b=null)
        {
            var u=ScreenPoint(a);var v=b==null?u:ScreenPoint(b);
            var bounds=Rectangle.FromLTRB((int)Math.Min(u.X,v.X)-pad,(int)Math.Min(u.Y,v.Y)-pad,
                                         (int)Math.Max(u.X,v.X)+pad+1,(int)Math.Max(u.Y,v.Y)+pad+1);
            Invalidate(bounds);
        }
        void Highlight(int vertex,Edge? edge,double[]? marker)
        {
            if(vertex>=0)Dirty(p[vertex]);
            if(edge is Edge e)Dirty(p[e.A],p[e.B]);
            if(vertex<0&&marker!=null)
            {
                Dirty(marker);
                if(mirror!=null)Dirty(mirror.Reflect(marker));
            }
        }
        Highlight(oldHover,oldEdge,oldGhost);
        Highlight(hover,nearby,ghost);
    }
    private void EndChain(bool closed=false)
    {
        chain.Clear();ClearHover();Invalidate();
        Feedback?.Invoke(closed?"已闭合轮廓。":"已结束连续绘制。",false);
    }
    public bool CancelSelection()
    {
        if(chain.Count>0){EndChain();return true;}
        if(selected.Count==0)return false;
        selected.Clear();ResetDensity();ClearHover();Invalidate();Changed?.Invoke();
        Feedback?.Invoke("已取消选择。",false);
        return true;
    }
    private void DrawStep()
    {
        int previous=chain.Count>0?chain[^1]:-1;
        int end=hover;
        if(end<0)
        {
            if(mode==MeshAction.Connect)
            {
                if(chain.Count>0)EndChain();
                else Feedback?.Invoke("请点击已有顶点，或切换到连续加点。",false);
                return;
            }
            end=Mesh.Points.Length;
            if(!Edit(m=>MeshTools.DrawPoint(m,mirror,previous,ghost!,nearby),"已添加顶点。"))return;
        }
        else if(previous>=0)
        {
            if(end==previous){EndChain();return;}
            if(Closing(end)&&Mesh.Lines.Contains(new(previous,end))){EndChain(true);return;}
            if(!Edit(m=>MeshTools.DrawLine(m,mirror,previous,end),"已连接两个顶点。"))return;
        }
        if(Closing(end)){EndChain(true);return;}
        chain.Add(end);
        ClearHover();Invalidate();
        Feedback?.Invoke(chain.Count==1?"已选起点，继续点击绘制。":$"已连接 {chain.Count-1} 段。点击起点闭合，右键结束。",false);
    }

    private void InvalidateVertex(int vertex)
    {
        var p=Point.Round(ScreenPoint(Mesh.Points[vertex]));
        int pad=this.D(9);
        Invalidate(new Rectangle(p.X-pad,p.Y-pad,2*pad+1,2*pad+1));
    }
    private void InvalidateSelection()
    {
        if(selected.Count==1)InvalidateVertex(selected.First());
        else if(selected.Count>1)Invalidate();
    }
    private void InvalidateLasso(MeshLasso path)
    {
        // The outline only grows. Include a possible click on a nearby
        // vertex (hit radius plus marker) outside the stroke itself.
        int pad=this.D(16);
        Invalidate(Rectangle.Inflate(path.Bounds,pad,pad));
    }
    // A single moving point changes only its marker and incident lines.
    // Include both positions, even when a move becomes invalid or snaps back.
    private bool SingleMove=>moving&&dragDirections==null&&selected.Count==1;
    private void InvalidateMove(Point previous)
    {
        int v=selected.First();
        var origin=ScreenPoint(Mesh.Points[v]);
        var a=origin+new Size(previous.X-pressed.X,previous.Y-pressed.Y);
        var b=origin+new Size(at.X-pressed.X,at.Y-pressed.Y);
        float left=Math.Min(a.X,b.X),right=Math.Max(a.X,b.X);
        float top=Math.Min(a.Y,b.Y),bottom=Math.Max(a.Y,b.Y);
        foreach(var edge in Mesh.Lines)
        {
            if(!edge.Has(v))continue;
            var p=ScreenPoint(Mesh.Points[edge.Other(v)]);
            left=Math.Min(left,p.X);right=Math.Max(right,p.X);
            top=Math.Min(top,p.Y);bottom=Math.Max(bottom,p.Y);
        }
        int pad=this.D(9);
        Invalidate(Rectangle.Inflate(Rectangle.Ceiling(RectangleF.FromLTRB(left,top,right,bottom)),pad,pad));
    }
    private void ReportSelection()
    {
        ResetDensity();
        Changed?.Invoke();
        if(DensityOnly)
        {
            Feedback?.Invoke(selected.Count<3?"请圈选至少一个完整三角面。":$"已选 {selected.Count} 个顶点。拖动滑块调整圈内密度。",false);
            return;
        }
        int locked=selected.Count(Mesh.Locked.Contains);
        Feedback?.Invoke(locked>0?$"已选 {selected.Count} 个顶点，其中 {locked} 个已锁定。":
            selected.Count>0?$"已选 {selected.Count} 个顶点。按 {EditorLabel(MeshAction.Lock)} 锁定，按 {EditorLabel(MeshAction.DeleteSelected)} 删除。":"已取消选择。",false);
    }
    private void StartSelection(MouseEventArgs e)
    {
        bool ctrl=ModifierKeys.HasFlag(Keys.Control);
        appendSelection=ctrl||ModifierKeys.HasFlag(Keys.Shift);
        if(hover>=0&&ctrl)
        {
            if(!selected.Add(hover))selected.Remove(hover);
            InvalidateVertex(hover);
            ReportSelection();return;
        }
        if(!DensityOnly&&hover>=0&&(mode==MeshAction.Move||selected.Contains(hover)))
        {
            if(!selected.Contains(hover))
            {
                if(!appendSelection)
                {
                    InvalidateSelection();
                    selected.Clear();
                }
                selected.Add(hover);
                InvalidateVertex(hover);
                ReportSelection();
            }
            try
            {
                if(Mesh.Locked.Overlaps(selected))throw new InvalidOperationException(MeshTools.LockedMessage);
                dragDirections=mirror?.Directions(Mesh,selected,hover);
            }
            catch(InvalidOperationException error){Feedback?.Invoke(error.Message,true);return;}
            moving=true;Cursor=Cursors.SizeAll;
            if(SingleMove)InvalidateMove(pressed);else Invalidate();
        }
        else if(e.Clicks>1&&hover<0){Fit();return;}
        else
        {
            lasso=new(Mesh.Points.Length);lasso.Add(pressed);Cursor=Cursors.Cross;
            if(!appendSelection)InvalidateSelection();
            InvalidateLasso(lasso);
        }
        Capture=true;
    }
    private void FinishSelection(MeshLasso path)
    {
        path.Add(at);
        if(!appendSelection)selected.Clear();
        if(hover>=0&&path.Count<3&&Math.Abs(at.X-pressed.X)<this.D(3)&&Math.Abs(at.Y-pressed.Y)<this.D(3))
            selected.Add(hover);
        else
            for(int i=0;i<Mesh.Points.Length;i++)
                if(path.Contains(i,ScreenPoint(Mesh.Points[i])))selected.Add(i);
        InvalidateLasso(path);
        StopDrag(repaint:false);ReportSelection();
    }
    // Treat small cursor jitter as selection, even when zoomed far out.
    private bool PassedDragThreshold(Point p)=>
        Math.Abs(p.X-pressed.X)>=this.D(4)||Math.Abs(p.Y-pressed.Y)>=this.D(4);
    private void FinishMove(Point previous)
    {
        if(!PassedDragThreshold(at))
        {
            bool local=SingleMove;
            if(local){at=pressed;InvalidateMove(previous);}
            StopDrag(!local);return;
        }
        double dx=(at.X-pressed.X)/(double)scale,dy=(at.Y-pressed.Y)/(double)scale;
        if(dragDirections!=null&&(mirror!.Axis==0?dy:dx)==0&&dragDirections.Values.All(sign=>sign==0))
        {
            StopDrag();return;
        }
        int count=dragDirections?.Count??selected.Count;
        Edit(m=>{
            if(dragDirections!=null)MeshTools.MoveMirrored(m,mirror!,dragDirections,dx,dy);
            else if(selected.Count==1)
            {
                int v=selected.First();
                MeshTools.Move(m,v,[m.Points[v][0]+dx,m.Points[v][1]+dy]);
            }
            else MeshTools.Translate(m,selected,dx,dy);
        },$"已移动 {count} 个顶点。",keepSelection:true);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);Focus();
        if(Dragging)return;
        at=pressed=e.Location;
        if(e.Button is MouseButtons.Right or MouseButtons.Middle)
        {
            ClearHover();pan=true;panned=false;Capture=true;Cursor=Cursors.SizeAll;return;
        }
        if(e.Button!=MouseButtons.Left||raw||(!Selecting&&e.Clicks>1))return;
        PointAt(e.Location,mouseMove:Selecting);
        if(Selecting)StartSelection(e);
        else if(Drawing)DrawStep();
        else if(mode==MeshAction.Add)
        {
            int vertex=hover;
            if(vertex<0)
            {
                vertex=Mesh.Points.Length;
                if(!Edit(m=>MeshTools.DrawPoint(m,mirror,-1,ghost!,nearby),"已添加顶点。"))return;
            }
            else Feedback?.Invoke("已吸附到现有顶点。按住 Shift 可在附近另加点。",false);
            selected.Clear();selected.Add(vertex);Changed?.Invoke();Invalidate();
        }
        else if(mode==MeshAction.DeletePoint)
        {
            if(hover<0)Feedback?.Invoke("请单击要删除的顶点。",false);
            else DeleteVertices([hover]);
        }
        else if(nearby is Edge edge)
        {
            bool erase=mode==MeshAction.DeleteEdge;
            Edit(m=>MeshTools.EditEdge(m,mirror,edge,erase),erase?"已删除连线，两个端点保留。":"已切换两个三角形之间的对角线。");
        }
        else Feedback?.Invoke("请单击要操作的边。",false);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(pan)
        {
            if(!panned&&Math.Abs(e.X-pressed.X)<this.D(3)&&Math.Abs(e.Y-pressed.Y)<this.D(3))return;
            panned=true;
            x+=e.X-at.X;y+=e.Y-at.Y;at=e.Location;LimitPan();
            fitted=false;Invalidate();
        }
        else if(moving||lasso!=null)
        {
            var previous=at;
            at=moving&&!PassedDragThreshold(e.Location)?pressed:e.Location;
            if(lasso!=null)
            {
                int count=lasso.Count;
                lasso.Add(at,this.D(2));
                if(lasso.Count!=count)InvalidateLasso(lasso);
            }
            else if(SingleMove)
            {
                int v=selected.First();
                var p=Mesh.Points[v];
                valid=MeshTools.MoveAllowed(Mesh,v,[p[0]+(at.X-pressed.X)/(double)scale,p[1]+(at.Y-pressed.Y)/(double)scale]);
                InvalidateMove(previous);
            }
            else Invalidate();
        }
        else if(!raw)PointAt(e.Location,mouseMove:true);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(pan&&e.Button is MouseButtons.Middle or MouseButtons.Right)
        {
            StopDrag();
            if(e.Button==MouseButtons.Right&&!panned&&chain.Count>0)EndChain();
        }
        else if(e.Button==MouseButtons.Left)
        {
            var previous=at;
            at=e.Location;
            if(lasso!=null)FinishSelection(lasso);
            else if(moving)FinishMove(previous);
        }
        base.OnMouseUp(e);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        if(!Dragging){ClearHover();Invalidate();}
        base.OnMouseLeave(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if(!Capture&&Dragging)StopDrag();
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Zoom((float)Math.Pow(1.18,e.Delta/120f),e.Location);
        base.OnMouseWheel(e);
    }
    private void PaintArtwork(Graphics g,RectangleF rect)
    {
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.DrawImage(image!,rect);
    }
    private void DrawBackdrop(Graphics g)
    {
        var rect=new RectangleF(x,y,Mesh.Width*scale,Mesh.Height*scale);
        if(backdrop!=null&&backdrop.Size!=ClientSize)
        {
            backdrop.Dispose();backdrop=null;
        }
        // Limit the cache to one viewport (32 MiB), independent of zoom.
        // Panning changes the transform every frame and cannot reuse it.
        if(pan||(long)Width*Height>8*1024*1024||Width==0||Height==0)
        {
            PaintArtwork(g,rect);
            return;
        }
        if(backdrop==null||backdropRect!=rect||backdropDpi!=DeviceDpi)
        {
            backdrop??=new Bitmap(Width,Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var buffer=Graphics.FromImage(backdrop);
            buffer.Clear(Color.Transparent);
            PaintArtwork(buffer,rect);
            backdropRect=rect;backdropDpi=DeviceDpi;
        }
        g.DrawImageUnscaled(backdrop,0,0);
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        if(image!=null)
        {
            DrawBackdrop(g);
            if(raw)return;
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(projected.Length!=Mesh.Points.Length)projected=new PointF[Mesh.Points.Length];
        var pts=projected;
        for(int i=0;i<pts.Length;i++)pts[i]=ScreenPoint(Mesh.Points[i]);
        if(mirror!=null)
        {
            using var guide=new Pen(Ui.Hex("19749A"),this.D(1)){DashStyle=DashStyle.Dash};
            if(mirror.Axis==0)
            {
                float cx=x+(float)mirror.Center*scale;
                g.DrawLine(guide,cx,0,cx,Height);
            }
            else
            {
                float cy=y+(float)mirror.Center*scale;
                g.DrawLine(guide,0,cy,Width,cy);
            }
        }
        if(moving)
        {
            int dx=at.X-pressed.X,dy=at.Y-pressed.Y;
            if(dragDirections!=null)
                foreach(var (i,sign) in dragDirections)
                    pts[i]+=mirror!.Axis==0?new Size(dx*sign,dy):new Size(dx,dy*sign);
            else foreach(int i in selected)pts[i]+=new Size(dx,dy);
        }
        bool Moving(int v)=>moving&&(dragDirections?.ContainsKey(v)??selected.Contains(v));
        using var normal=new Pen(Color.FromArgb(165,25,25,25),Math.Max(1,this.D(.85f)));
        using var focus=new Pen(valid?Ui.Orange:Ui.Hex("E31515"),this.D(2));
        using var rim=new Pen(Ui.Ink,Math.Max(1,this.D(.9f)));
        using var hot=new SolidBrush(focus.Color);
        using var open=new Pen(Ui.Hex("D72626"),this.D(2));
        using var painter=new MeshPainter(g);
        var visible=Rectangle.Inflate(e.ClipRectangle,this.D(3),this.D(3));
        foreach(var edge in Mesh.Lines)
        {
            var a=pts[edge.A];var b=pts[edge.B];
            if(Math.Max(a.X,b.X)<visible.Left||Math.Min(a.X,b.X)>visible.Right||
               Math.Max(a.Y,b.Y)<visible.Top||Math.Min(a.Y,b.Y)>visible.Bottom)continue;
            bool active=edge==nearby||Moving(edge.A)||Moving(edge.B);
            var pen=active?focus:Draft.Closure.Bridges.Contains(edge)?open:normal;
            painter.Line(pen,a,b);
        }
        painter.Flush();
        if(chain.Count>0)
        {
            if(ghost!=null)
            {
                focus.DashStyle=DashStyle.Dash;
                g.DrawLine(focus,pts[chain[^1]],ScreenPoint(ghost));
                if(mirror!=null)
                    g.DrawLine(focus,ScreenPoint(mirror.Reflect(Mesh.Points[chain[^1]])),ScreenPoint(mirror.Reflect(ghost)));
                focus.DashStyle=DashStyle.Solid;
            }
            float r=this.D(7);
            var start=pts[chain[0]];
            using var marker=new Pen(Ui.Teal,this.D(2));
            g.DrawEllipse(marker,start.X-r,start.Y-r,2*r,2*r);
        }
        if(lasso is {Count:>=2})
        {
            var path=lasso.Outline();
            using var fill=new SolidBrush(Color.FromArgb(36,Ui.Orange));
            if(path.Length>=3)g.FillPolygon(fill,path,FillMode.Alternate);
            g.DrawLines(focus,path);
            focus.DashStyle=DashStyle.Dash;
            g.DrawLine(focus,path[^1],path[0]);
        }
        int size=this.D(2.35f);
        void Dot(PointF p,bool active,bool incomplete=false)
        {
            float r=active||incomplete?this.D(4):size;
            if(p.X< -r||p.Y< -r||p.X>Width+r||p.Y>Height+r)return;
            painter.Dot(incomplete?open:rim,active?hot:Brushes.White,p,r);
        }
        using var pin=new Pen(Ui.Hex("155C8E"),this.D(2));
        var dotBounds=Rectangle.Inflate(e.ClipRectangle,this.D(9),this.D(9));
        for(int k=0;k<pts.Length;k++)
        {
            var point=pts[k];
            if(point.X<dotBounds.Left||point.X>dotBounds.Right||point.Y<dotBounds.Top||point.Y>dotBounds.Bottom)continue;
            bool picked=lasso!=null?lasso.Contains(k,pts[k])||appendSelection&&selected.Contains(k):selected.Contains(k)||k==hover;
            Dot(pts[k],picked||Moving(k)||chain.Count>0&&k==chain[^1],Draft.Closure.Open[k]);
            if(Mesh.Locked.Contains(k))
            {
                painter.Flush();
                float r=this.D(6);
                g.DrawRectangle(pin,pts[k].X-r,pts[k].Y-r,2*r,2*r);
            }
        }
        if(hover<0&&mode is (MeshAction.Add or MeshAction.Draw)&&ghost!=null)
        {
            Dot(ScreenPoint(ghost),true);
            if(mirror!=null)Dot(ScreenPoint(mirror.Reflect(ghost)),true);
        }
        painter.Flush();
        if(hover>=0&&(Drawing||mode==MeshAction.Add)&&snapping&&!ModifierKeys.HasFlag(Keys.Shift))
        {
            float r=this.D(10);
            var target=pts[hover];
            g.DrawEllipse(valid?pin:open,target.X-r,target.Y-r,2*r,2*r);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){backdrop?.Dispose();image?.Dispose();}
        base.Dispose(disposing);
    }
}
