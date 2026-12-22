using System.Drawing.Drawing2D;

namespace PointStudio;

/// <summary>
/// A filtered view over the actual Layer instances. Expansion only affects rows
/// on screen. A folder checkbox includes its collapsed, matching descendants.
/// </summary>
internal sealed class LayerTree : Control
{
    private sealed class Node(Node? parent, string key, string title, Layer? layer = null)
    {
        public readonly Node? Parent = parent;
        public readonly string Key = key, Title = title;
        public readonly Layer? Layer = layer;
        public readonly int Depth = parent is null ? -1 : parent.Depth + 1;
        public readonly List<Node> Children = [];
        public readonly List<Layer> Members = [];
        public int Top, Height;
        public int Bottom => Top + Height;
    }

    private readonly VScrollBar scroll = new() { TabStop = false, Visible = false };
    private readonly ToolTip tip = new() { InitialDelay = 460, AutoPopDelay = 15000 };
    private readonly Font body = Ui.Font(9.4f), folder = Ui.Font(9.2f,true), small = Ui.Font(8.3f);
    private readonly HashSet<string> expanded = [], searchExpanded = [];
    private readonly Dictionary<Layer,Node> leaves = [];
    private readonly List<Node> rows = [];
    private Node root = new(null, "", "");
    private Node? selected, focus, hover, anchor;
    public Func<IReadOnlyList<Layer>>? ProjectLayers { get; set; }
    private int height, wheel;
    private bool filtering;
    private HashSet<string> Open => filtering ? searchExpanded : expanded;
    private static readonly Color Teal = Ui.Teal, Amber = Ui.Hex("794612"),
        Dim = Ui.Dim, Subtle = Ui.Hex("E3E3E3"), Hover = Ui.Highlight,
        Active = Ui.Selected, FolderFill = Ui.Panel, Disabled = Ui.Hex("848484"),
        ManualText = Ui.Hex("69416D"), ManualFill = Ui.Hex("EFE6F1"),
        ReadyFill = Ui.Hex("E6F1E9"), PendingFill = Ui.Hex("F6EDDD");
    private int D(float units) => Ui.D(this,units);

    public IReadOnlyList<Layer> Items { get; private set; } = Array.Empty<Layer>();
    public Layer? Current => selected?.Layer;
    public Func<Layer,bool> IsCustom { get; set; } = _ => false;
    public Func<Layer,int> PointCount {get;set;} = it=>it.Points;
    public Func<Layer,bool> IsSmall {get;set;} = _=>false;
    public Func<Layer,bool> IsFaint {get;set;} = _=>false;
    public Func<Layer,bool> IsPrepared {get;set;} = _=>false;
    public Func<Layer,bool> IsCompleted {get;set;} = _=>false;
    public Func<Layer,bool> IsManual { get; set; } = _ => false;
    public Func<Layer,string?> ResultLabel { get; set; } = _ => null;
    public event EventHandler? SelectedIndexChanged;
    public event Action? Activated, MarkChanged;
    public Layer? SelectedItem
    {
        get => Current;
        set
        {
            if (value is null || !leaves.TryGetValue(value, out var node)) return;
            if (ExpandParents(node)) LayoutRows();
            CenterIfOutside(node);
            MoveTo(node); anchor=node;
        }
    }

    public LayerTree()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.Selectable | ControlStyles.StandardDoubleClick, true);
        BackColor = Color.White;
        AccessibleRole = AccessibleRole.Outline;
        AccessibleName = "工程图层。单击单选，文件夹包含折叠子层。Ctrl 增减勾选，Shift 连选，Ctrl+Shift 追加范围。上下键切换预览图层，左右键折叠或展开文件夹，空格切换勾选，回车预览。";
        TabStop = true;
        scroll.ValueChanged += (_,_) => { HoverNode(null); Invalidate(); };
        Controls.Add(scroll);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tip.Dispose(); body.Dispose(); folder.Dispose(); small.Dispose(); }
        base.Dispose(disposing);
    }

    public void ResetTree()
    {
        expanded.Clear();
        SetLayers([], null);
    }

    public void SetLayers(Layer[] result, Layer? old, bool filtered = false)
    {
        HoverNode(null);
        var directories = new Dictionary<string,Node>(StringComparer.Ordinal);
        root = new(null, "", "");
        Items = result;
        leaves.Clear();
        filtering = filtered;
        searchExpanded.Clear();
        foreach (var item in result)
        {
            var parent = root;
            var names = item.FolderNames;
            if (names.Length == 0 && item.Path != item.Name)
            {
                // Compatibility with scans made before folder GUIDs were available.
                int end = item.Path.EndsWith("/"+item.Name, StringComparison.Ordinal)
                    ? item.Path.Length-item.Name.Length-1 : item.Path.LastIndexOf('/');
                if (end > 0) names = item.Path[..end].Split('/',StringSplitOptions.RemoveEmptyEntries);
            }
            for (int i=0; i<names.Length; i++)
            {
                var id = i<item.FolderIds.Length ? item.FolderIds[i] : "";
                string key = id.Length > 0 ? "id:"+id : parent.Key+"/"+names[i];
                if (!directories.TryGetValue(key, out var group))
                {
                    var title = string.IsNullOrWhiteSpace(names[i]) ? "未命名分组" : names[i];
                    group = new(parent,key,title);
                    directories.Add(key,group);
                    parent.Children.Add(group);
                    if (filtering) searchExpanded.Add(key);
                }
                group.Members.Add(item);
                parent = group;
            }
            var leaf = new Node(parent,item.Id,string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name,item);
            parent.Children.Add(leaf);
            leaves.Add(item,leaf);
        }
        var next = old != null && leaves.ContainsKey(old) ? old :
            result.FirstOrDefault(it=>it.Picked && it.Safe) ?? result.FirstOrDefault(it=>it.Safe) ?? result.FirstOrDefault();
        selected = next == null ? null : leaves[next];
        if (selected != null) ExpandParents(selected);
        anchor = focus = selected;
        LayoutRows();
        CenterIfOutside(focus);
    }

    // Walk the filtered tree in display order, including folded branches.
    // SelectedItem reveals the target without changing any checkboxes.
    public Layer? StepPreview(int step)
    {
        var node=selected;
        while(node?.Parent is Node parent)
        {
            int next=parent.Children.IndexOf(node)+step;
            if(next>=0&&next<parent.Children.Count)
            {
                node=parent.Children[next];
                while(node.Layer==null)node=step>0?node.Children[0]:node.Children[^1];
                SelectedItem=node.Layer;
                return node.Layer;
            }
            node=parent;
        }
        return null;
    }

    private bool ExpandParents(Node node)
    {
        bool changed = false;
        for (var p=node.Parent; p!=null && p!=root; p=p.Parent) changed |= Open.Add(p.Key);
        return changed;
    }
    public void ExpandAll()
    {
        foreach (var node in leaves.Values) ExpandParents(node);
        focus = selected;
        LayoutRows();
        CenterIfOutside(focus);
    }
    public void CollapseAll()
    {
        Open.Clear();
        focus = selected;
        while (focus?.Parent is Node p && p!=root) focus = p;
        LayoutRows();
        CenterIfOutside(focus);
    }
    private void ToggleFolder(Node node)
    {
        if (!Open.Remove(node.Key)) Open.Add(node.Key);
        focus=node;
        LayoutRows();
        EnsureVisible(node);
    }

    // Positions are accumulated once per expansion/filter/DPI change. Scrolling
    // and repainting only traverse the visible range, even in very large files.
    private void LayoutRows()
    {
        HoverNode(null);
        height=0;
        rows.Clear();
        void Visit(Node parent)
        {
            foreach (var child in parent.Children)
            {
                child.Top=height;
                child.Height=D(child.Layer==null ? 33 : 47);
                height=child.Bottom;
                rows.Add(child);
                if (child.Layer==null && Open.Contains(child.Key)) Visit(child);
            }
        }
        Visit(root);
        ResizeScroll();
        Invalidate();
    }
    private void ResizeScroll()
    {
        int page=Math.Max(ClientSize.Height,1);
        scroll.Value=Math.Min(scroll.Value,Math.Max(0,height-page));
        scroll.Maximum=Math.Max(0,height-1);
        scroll.LargeChange=page;
        scroll.SmallChange=D(33);
        scroll.Visible=height>page;
        int w=SystemInformation.VerticalScrollBarWidth;
        scroll.SetBounds(Math.Max(0,ClientSize.Width-w),0,w,page);
    }
    private void ScrollTo(int value)
        => scroll.Value=Math.Clamp(value,0,Math.Max(0,height-Math.Max(1,ClientSize.Height)));
    private void CenterIfOutside(Node? node)
    {
        if (node==null || (node.Top>=scroll.Value && node.Bottom<=scroll.Value+ClientSize.Height)) return;
        int index=FindRow(node.Top-Math.Max(0,ClientSize.Height-node.Height)/2);
        ScrollTo(rows[index].Top);
        EnsureVisible(node);
    }
    private void EnsureVisible(Node? node)
    {
        if (node == null) return;
        if (node.Top < scroll.Value) ScrollTo(node.Top);
        else if (node.Bottom > scroll.Value+ClientSize.Height)
            ScrollTo(Math.Min(node.Top,node.Bottom-ClientSize.Height));
    }
    private int FindRow(int y)
    {
        int lo=0, hi=rows.Count;
        while (lo<hi)
        {
            int mid=(lo+hi)/2;
            if (rows[mid].Bottom<=y) lo=mid+1;
            else hi=mid;
        }
        return lo;
    }
    private Node? At(int y)
    {
        int i=FindRow(y+scroll.Value);
        return i<rows.Count && y>=0 ? rows[i] : null;
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); ResizeScroll(); }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutRows();
        EnsureVisible(focus);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int lines=SystemInformation.MouseWheelScrollLines;
        int speed=lines<0 ? ClientSize.Height : D(19)*Math.Min(20,lines);
        wheel+=e.Delta*speed;
        ScrollTo(scroll.Value-wheel/120);
        wheel%=120;
        if (e is HandledMouseEventArgs handled) handled.Handled=true;
        base.OnMouseWheel(e);
    }
    private static (int picked, int safe) Count(Node node)
        => node.Layer is {} row ? (row.Safe && row.Picked ? 1 : 0, row.Safe ? 1 : 0) : Count(node.Members);

    private static (int picked, int safe) Count(IReadOnlyList<Layer> members)
    {
        int picked=0,safe=0;
        foreach (var member in members)
            if (member.Safe) { safe++; if (member.Picked) picked++; }
        return (picked,safe);
    }
    private static CheckState? MarkState(int picked,int safe)
        => safe==0 ? null : picked==0 ? CheckState.Unchecked :
            picked==safe ? CheckState.Checked : CheckState.Indeterminate;

    public CheckState? FilteredState
    {
        get
        {
            var (picked,safe)=Count(Items);
            return MarkState(picked,safe);
        }
    }
    public void SetFilteredMarks(bool value)
    {
        // Items includes matching layers inside folded folders. Leave unlock marks alone.
        foreach(var item in Items)if(item.Safe)item.Picked=value;
        HoverNode(null);
        Invalidate();
        MarkChanged?.Invoke();
    }
    private void ToggleMark(Node node)
    {
        var (picked,safe)=Count(node);
        if(node.Layer is {Safe:false,CanUnlock:true} locked)
        {
            locked.MarkedForUnlock=!locked.MarkedForUnlock;
            Invalidate();
            MarkChanged?.Invoke();
            return;
        }
        if (safe==0) { if(node.Layer!=null) Activated?.Invoke(); return; }
        if (node.Layer!=null) node.Layer.Picked=picked==0;
        else foreach (var item in node.Members) if (item.Safe) item.Picked=picked<safe;
        HoverNode(null);
        Invalidate();
        MarkChanged?.Invoke();
    }
    private void MoveTo(Node node)
    {
        focus=node;
        EnsureVisible(node);
        Invalidate();
        if (node.Layer!=null && selected!=node)
        {
            selected=node;
            SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
        }
    }
    private void HoverNode(Node? node)
    {
        if (hover==node) return;
        hover=node;
        tip.RemoveAll();
        Invalidate();
        if (node==null) return;
        if (node.Layer is Layer it)
        {
            string label=it.Safe ? (IsCustom(it) ? "单独设置" : "统一设置") : it.Reason;
            var result=ResultLabel(it);
            var details = new[] { it.Path, $"{it.Id}  ·  原网格 {it.Points:N0} 点  ·  {it.Keys} 个关键形",
                it.SymmetryHint,
                it.PaintSize>=0?$"可见长边 {it.PaintSize} px":"",
                it.PeakAlpha>=0?$"最高 Alpha {it.PeakAlpha}":"",
                "单击单选  ·  Ctrl 增减  ·  Shift 连选  ·  Ctrl+Shift 追加",
                label, IsManual(it) ? "已手动编辑网格，导出时优先使用手动结果" : "",
                string.IsNullOrWhiteSpace(result) ? "" : "本次操作  "+result,
                it.Visible ? "" : "原图层已隐藏", it.Clips.Length>0 ? $"使用 {it.Clips.Length} 个剪贴蒙版" : "" };
            tip.SetToolTip(this,string.Join("\r\n",details.Where(s=>!string.IsNullOrWhiteSpace(s))));
        }
        else
        {
            var (picked,safe)=Count(node);
            string scope=filtering ? "仅作用于当前筛选结果" : "包含所有子文件夹";
            tip.SetToolTip(this,$"{node.Title}\r\n已选 {picked} / 可编辑 {safe}  ·  保护 {node.Members.Count-safe}\r\n{scope}。单击选中子层，Shift 连选包含折叠子层。箭头展开或收起。");
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HoverNode(At(e.Y));
        Cursor = hover!=null && (hover.Layer==null || e.X<D(33)) ? Cursors.Hand : Cursors.Default;
    }
    protected override void OnMouseLeave(EventArgs e) { HoverNode(null); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left || At(e.Y) is not Node node) return;
        Focus();
        if (e.Clicks>1)
        {
            if (node.Layer!=null && node==selected && e.X>=D(33)) Activated?.Invoke();
            return;
        }
        int arrow=D(36+Math.Min(node.Depth,5)*11);
        if (node.Layer==null && e.X>=arrow-D(3) && e.X<arrow+D(14))
        {
            ToggleFolder(node);
            return;
        }
        SelectRow(node,e.X<D(33),ModifierKeys);
    }

    private static IEnumerable<Layer> Targets(Node node)
        => node.Layer is Layer leaf ? [leaf] : node.Members;

    private static void Mark(Layer item,bool value)
    {
        if (item.Safe) item.Picked=value;
        else if (item.CanUnlock) item.MarkedForUnlock=value;
    }

    private void SelectRow(Node node,bool checkbox,Keys modifiers)
    {
        bool ctrl=modifiers.HasFlag(Keys.Control);
        bool shift=modifiers.HasFlag(Keys.Shift);
        var start=anchor ?? focus;
        // If the anchor was collapsed, start from its visible ancestor.
        while (start!=null && !rows.Contains(start)) start=start.Parent;
        anchor=shift ? start ?? node : node;
        MoveTo(node);
        if (!shift && (checkbox || (ctrl && node.Layer!=null)))
        {
            if (!ctrl || node.Layer is not {Safe:false,CanUnlock:false}) ToggleMark(node);
            return;
        }
        if (!ctrl)
        {
            foreach (var item in ProjectLayers?.Invoke() ?? Items)
                item.Picked=item.MarkedForUnlock=false;
        }
        if (shift)
        {
            int a=rows.IndexOf(anchor),b=rows.IndexOf(node);
            // Members includes all matching descendants, even in collapsed branches.
            for (int i=Math.Min(a,b);i<=Math.Max(a,b);i++)
                foreach (var item in Targets(rows[i])) Mark(item,true);
        }
        else
        {
            bool add=!ctrl || node.Members.Any(x=>x.Safe ? !x.Picked : x.CanUnlock && !x.MarkedForUnlock);
            foreach (var item in Targets(node)) Mark(item,add);
        }
        HoverNode(null);
        Invalidate();
        MarkChanged?.Invoke();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys key)
        => (key & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Enter
            or Keys.Space or Keys.PageUp or Keys.PageDown || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(focus!=null && e.Shift && !e.Alt && e.KeyCode is Keys.Up or Keys.Down)
        {
            int step=e.KeyCode==Keys.Up?-1:1;
            for(int j=rows.IndexOf(focus)+step;j>=0&&j<rows.Count;j+=step)
                if(rows[j].Layer is null or {Safe:true} or {CanUnlock:true}) { SelectRow(rows[j],false,e.Modifiers);break; }
            e.Handled=true;
            return;
        }
        if (focus is not Node node || e.Modifiers!=Keys.None) { base.OnKeyDown(e); return; }
        int index=rows.IndexOf(node);
        switch(e.KeyCode)
        {
            case Keys.Space: ToggleMark(node); break;
            case Keys.Enter: if (node.Layer==null) ToggleFolder(node); else Activated?.Invoke(); break;
            case Keys.Up: MoveTo(rows[Math.Max(index-1,0)]); break;
            case Keys.Down: MoveTo(rows[Math.Min(index+1,rows.Count-1)]); break;
            case Keys.Left:
                if (node.Layer==null && Open.Contains(node.Key)) ToggleFolder(node);
                else if (node.Parent!=root && node.Parent!=null) MoveTo(node.Parent);
                break;
            case Keys.Right:
                if (node.Layer!=null) break;
                if (!Open.Contains(node.Key)) ToggleFolder(node); else MoveTo(node.Children[0]);
                break;
            case Keys.Home: MoveTo(rows[0]); break;
            case Keys.End: MoveTo(rows[^1]); break;
            case Keys.PageUp: MoveTo(rows[FindRow(node.Top-ClientSize.Height)]); break;
            case Keys.PageDown: MoveTo(rows[Math.Min(rows.Count-1,FindRow(node.Top+ClientSize.Height))]); break;
            default: base.OnKeyDown(e); return;
        }
        anchor=focus;
        e.SuppressKeyPress=true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int width=ClientSize.Width-(scroll.Visible ? scroll.Width : 0);
        if (width<D(100)) return;
        int offset=scroll.Value;
        for(int i=FindRow(offset); i<rows.Count && rows[i].Top<offset+ClientSize.Height; i++)
        {
            var node=rows[i];
            var rect=new Rectangle(0,node.Top-offset,width,node.Height);
            bool active=node==focus;
            var fill=active ? Active : node==hover ? Hover : node.Layer==null ? FolderFill :
                node.Layer.MarkedForUnlock ? PendingFill : node.Layer.Safe && node.Layer.Picked ? Ui.Hex("F0F8F6") : BackColor;
            using var bg=new SolidBrush(fill);
            g.FillRectangle(bg,rect);
            if (active)
            {
                using var left=new SolidBrush(Ui.Accent);
                g.FillRectangle(left,0,rect.Top,D(3),rect.Height);
            }
            using var separator=new Pen(Subtle);
            int indent=Math.Min(node.Depth,5), x=D(36+indent*11);
            for(int depth=0; depth<indent;depth++)
            {
                int at=D(40+depth*11);
                g.DrawLine(separator,at,rect.Top,at,rect.Bottom);
            }
            int mid=rect.Top+rect.Height/2;
            var (picked,safe)=Count(node);
            var mark=node.Layer is {MarkedForUnlock:true} ? CheckState.Checked : MarkState(picked,safe);
            DrawCheck(this,g,mid,mark);
            if (node.Layer==null) DrawFolder(g,rect,node,x,mid,picked,safe);
            else DrawLeaf(g,rect,node,x,node.Layer,active);
            g.DrawLine(separator,node.Layer==null ? 0 : x,rect.Bottom-1,width,rect.Bottom-1);
            if (node==focus && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(rect,-2,-2),Ui.Accent,fill);
        }
    }
    internal static void DrawCheck(Control owner,Graphics g,int mid,CheckState? state)
    {
        int D(float value)=>Ui.D(owner,value);
        bool filled=state is CheckState.Checked or CheckState.Indeterminate;
        var box=new Rectangle(D(10),mid-D(7),D(14),D(14));
        using var path=Ui.Rounded(box,D(1.5f));
        using var paper=new SolidBrush(filled ? Ui.Accent : state==null ? Subtle : Color.White);
        using var border=new Pen(filled ? Ui.Accent : state==null ? Ui.Line : Disabled,D(1));
        g.FillPath(paper,path);
        g.DrawPath(border,path);
        using var mark=new Pen(state==null ? Disabled : Color.White,D(2)) { LineJoin=LineJoin.Round };
        if (state is null or CheckState.Indeterminate) g.DrawLine(mark,D(13),mid,D(21),mid);
        else if (state==CheckState.Checked) g.DrawLines(mark,new Point[] {new(D(13),mid),new(D(16),mid+D(3)),new(D(21),mid-D(3))});
    }
    private void DrawFolder(Graphics g, Rectangle r, Node node, int x,int mid, int picked,int safe)
    {
        bool open=Open.Contains(node.Key);
        using var line=new Pen(Dim,Math.Max(1,D(1.4f))) {LineJoin=LineJoin.Round};
        g.DrawLines(line,open
            ? new Point[]{new(x,mid-D(2)),new(x+D(4),mid+D(2)),new(x+D(8),mid-D(2))}
            : new Point[]{new(x+D(2),mid-D(4)),new(x+D(6),mid),new(x+D(2),mid+D(4))});
        x+=D(14);
        using var back=new SolidBrush(open ? Ui.Accent : Dim);
        using var face=new SolidBrush(open ? Ui.Hex("838383") : Ui.Hex("A3A3A3"));
        g.FillPolygon(back,new Point[]{new(x,mid-D(6)), new(x+D(6),mid-D(6)),new(x+D(8),mid-D(4)),
            new(x+D(15),mid-D(4)),new(x+D(15),mid+D(6)),new(x,mid+D(6))});
        g.FillPolygon(face,new Point[]{new(x+(open?D(3):0),mid-D(2)),new(x+D(open?18:15),mid-D(2)),
            new(x+D(15),mid+D(6)),new(x,mid+D(6))});
        x+=D(23);
        string count=safe>0 ? $"{picked} / {safe}" : $"{node.Members.Count} 保护";
        int w=TextRenderer.MeasureText(g,count,small,Size.Empty,TextFormatFlags.NoPadding).Width+D(4);
        Ui.Draw(g,new Rectangle(x,r.Top,Math.Max(1,r.Width-x-D(15)-w),r.Height),node.Title,folder,Ui.Ink);
        Ui.Draw(g,new Rectangle(r.Right-D(10)-w,r.Top,w,r.Height),count,small,picked>0?Ui.Accent:Dim,TextFormatFlags.Right);
    }
    private void DrawLeaf(Graphics g,Rectangle r,Node node,int x,Layer it,bool active)
    {
        int end=r.Right-D(9);
        bool pending=it.Default&&!IsCompleted(it)&&!IsManual(it);
        var text=it.Glued ? "胶水" : !it.Safe ? (it.CanUnlock?"已保护":"只读") :
            IsPrepared(it)?"待保存":IsSmall(it)?(IsFaint(it)?"低透明":"小图层"):pending&&!it.Unlocked ? "待布点" : "已布点";
        var color=!it.Safe ? Dim : pending ? Amber : Teal;
        var tint=!it.Safe ? Subtle : pending ? PendingFill : ReadyFill;
        int right=end;
        void Badge(string value,int width,Color ink,Color fill)
        {
            var badge=new Rectangle(right-D(width),r.Y+D(5),D(width),D(17));
            using var shape=Ui.Rounded(badge,D(2));
            using var bg=new SolidBrush(fill);
            g.FillPath(bg,shape);
            Ui.Draw(g,badge,value,small,ink,TextFormatFlags.HorizontalCenter);
            right=badge.Left-D(4);
        }
        // Keep the original mesh state visible beside a pending manual edit.
        Badge(text,47,color,tint);
        if(it.Safe && IsManual(it)) Badge("手动",34,ManualText,ManualFill);
        else if(it.Unlocked) Badge("解锁",34,Teal,ReadyFill);
        Ui.Draw(g,new Rectangle(x,r.Y+D(2),Math.Max(1,right-x),D(22)),node.Title,body,
            !it.Safe ? Dim : active ? Color.Black : Ui.Ink);
        int y=r.Y+D(23);
        int WidthOf(string s) => TextRenderer.MeasureText(g,s,small,Size.Empty,TextFormatFlags.NoPadding).Width+D(2);
        void Detail(string s,Color c)
        {
            int width=Math.Min(end-x,WidthOf(s));
            if (width<=0) return;
            Ui.Draw(g,new Rectangle(x,y,width,D(19)),s,small,c);
            x+=width+D(7);
        }
        Detail($"{PointCount(it):N0} 点",Dim);
        if(it.Symmetric)
        {
            // Reserve room for per-layer settings and the last operation on narrow rows.
            var mark=it.Paired?"镜像":"对称";
            var label=x+WidthOf(it.SymmetryLabel)+D(88)<=end?it.SymmetryLabel:mark;
            if(x+WidthOf(label)<=end)Detail(label,it.Safe?Teal:Dim);
        }
        if (it.Safe)
        {
            bool custom=IsCustom(it);
            if(!IsManual(it)) Detail(custom ? "单独" : "统一",custom ? Ui.Accent : Dim);
            if (ResultLabel(it) is string result && result.Length>0)
                Detail(result,result=="已跳过" ? Amber : result=="已预览" ? Ui.Accent : Teal);
        }
        else Detail(it.MarkedForUnlock?"待解锁":it.CanUnlock?"双击解锁":"不可重布",Dim);
        if (!it.Visible && x+WidthOf("隐藏")<=end) Detail("隐藏",Dim);
        if (it.Clips.Length>0 && x+WidthOf("剪贴")<=end) Detail("剪贴",Dim);
    }
}

internal sealed class LayerSelectAll : CheckBox
{
    public LayerSelectAll()
    {
        Text="全选";
        AccessibleName="全选或取消勾选当前列表的可编辑图层";
        AutoCheck=false;
        ThreeState=true;
        AutoSize=false;
        DoubleBuffered=true;
        Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        LayerTree.DrawCheck(this,g,Height/2,Enabled?CheckState:null);
        int x=this.D(32);
        Ui.Draw(g,new Rectangle(x,0,Width-x,Height),Text,Font,Enabled?Ui.Ink:Ui.Dim);
        if(Focused&&ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-2,-2));
    }
}
