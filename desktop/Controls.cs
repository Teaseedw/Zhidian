using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PointStudio;

internal static class Ui
{
    public static Color Hex(string css) => ColorTranslator.FromHtml("#" + css);
    // Neutral surfaces follow the light Cubism editor. Keep color for artwork
    // and small status indicators, including in the selected tree row.
    public static readonly Color Header = Color.White, Ink = Hex("181818"), Dim = Hex("505050"),
        Panel = Hex("F2F2F2"), Accent = Hex("383838"), Selected = Hex("D3D3D3"), Line = Hex("C2C2C2"),
        Stage = Hex("DEDEDE"), Highlight = Hex("E5E5E5"), Orange = Hex("FF612A"),
        Mist = Hex("F5F5F5"), Teal = Hex("235C42"), Deep = Hex("222222"),
        CheckerLight = Hex("7F7F7F"), CheckerDark = Hex("7B7B7B");
    public static Font Font(float size = 9.5f, bool bold = false)
        => new("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
    public static int D(this Control c, float n) => (int)Math.Round(n * c.DeviceDpi / 96f);
    public static void Draw(Graphics g, Rectangle rect, string s, Font font, Color color,
        TextFormatFlags align = TextFormatFlags.Left)
        => TextRenderer.DrawText(g,s,font,rect,color,TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
            TextFormatFlags.VerticalCenter | align);
    public static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var result = new GraphicsPath();
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        result.AddArc(bounds.X,bounds.Y,d,d,180,90);
        result.AddArc(bounds.Right-d,bounds.Y,d,d,270,90);
        result.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
        result.AddArc(bounds.X,bounds.Bottom-d,d,d,90,90);
        result.CloseFigure();
        return result;
    }
}

internal enum Tone { Normal, Primary, Dark, Link }
internal sealed class ActionButton : Button
{
    private readonly Tone tone;
    private bool hovering, pressed;
    public ActionButton(string text, Tone tone = Tone.Normal)
    {
        this.tone = tone;
        Text = text;
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Font = Ui.Font(tone == Tone.Link ? 9f : 9.5f, tone is Tone.Primary or Tone.Dark);
        Margin = Padding.Empty;
        DoubleBuffered = true;
    }
    protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovering = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var parent = Parent?.BackColor ?? Color.White;
        g.Clear(parent);
        bool primary=tone==Tone.Primary,link=tone==Tone.Link;
        var fill = !Enabled ? (link ? parent : Ui.Panel) :
            primary ? (pressed ? Ui.Ink : hovering ? Ui.Dim : Ui.Accent) :
            pressed ? Ui.Selected : hovering ? Ui.Highlight : link ? parent : Color.White;
        var ink = !Enabled ? Ui.Hex("808080") : primary ? Color.White : Ui.Ink;
        var r = new Rectangle(1,1,Width-3,Height-3);
        if(r.Width<1||r.Height<1)return;
        using var shape = Ui.Rounded(r,this.D(2));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush,shape);
        if (!link || (Focused && ShowFocusCues))
        {
            var edge=Enabled && (primary || (Focused && ShowFocusCues)) ? Ui.Accent :
                Enabled && (tone==Tone.Dark || hovering) ? Ui.Hex("858585") : Ui.Line;
            using var pen = new Pen(edge,1);
            g.DrawPath(pen,shape);
        }
        Ui.Draw(g,ClientRectangle,Text,Font,ink,TextFormatFlags.HorizontalCenter);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(r,-4,-4), ink, fill);
    }
}

// Windows may direct the wheel to the focused field even when the pointer
// has moved over another control. Only route within the active window.
internal sealed class PointerWheel : IMessageFilter
{
    private readonly Control target;
    private readonly Func<Point,int,bool> onWheel;
    internal PointerWheel(Control target,Func<Point,int,bool> onWheel)
    {
        this.target=target;
        this.onWheel=onWheel;
        target.HandleCreated+=(_,_)=>Application.AddMessageFilter(this);
        target.HandleDestroyed+=(_,_)=>Application.RemoveMessageFilter(this);
        if(target.IsHandleCreated)Application.AddMessageFilter(this);
    }
    public bool PreFilterMessage(ref Message m)
    {
        const int WM_MOUSEWHEEL=0x020A;
        if(m.Msg!=WM_MOUSEWHEEL || target.IsDisposed || !target.Visible || !target.Enabled)return false;
        var owner=target.FindForm();
        if(owner==null || !owner.Enabled || !owner.ContainsFocus || owner.ActiveControl is ComboBox { DroppedDown:true })return false;
        var xy=(long)m.LParam;
        var cursor=target.PointToClient(new Point(unchecked((short)xy),unchecked((short)(xy>>16))));
        var delta=unchecked((short)((long)m.WParam>>16));
        return delta!=0 && target.ClientRectangle.Contains(cursor) && onWheel(cursor,delta);
    }
    internal static void ZoomAtCursor(Control canvas,Action<float,Point?> zoom)
    {
        _=new PointerWheel(canvas,(point,delta)=>{
            zoom((float)Math.Pow(1.18,delta/120f),point);
            return true;
        });
    }
}

internal sealed partial class MeshView : Control
{
    private Bitmap? picture;
    private float factor=1, ox, oy;
    private Point drag;
    private bool panning;
    public string Headline { get; set; }="";
    public string Caption { get; set; }="";
    public bool HasImage => picture != null;
    public bool Original {get;set;}
    public bool OpenHint { get; set; }
    public event Action? ZoomChanged;
    private readonly Font heading = Ui.Font(14f,true);
    private float FitScale => picture == null ? 1 : Math.Max(.01f, Math.Min(
        (Width-this.D(28))/(float)picture.Width,(Height-this.D(28))/(float)picture.Height));
    public int Percent => (int)Math.Round(factor*FitScale*100);
    public MeshView()
    {
        SetStyle(ControlStyles.ResizeRedraw|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint,true);
        BackColor=Ui.Stage;
        Font=Ui.Font(9.5f);
        PointerWheel.ZoomAtCursor(this,Zoom);
        AccessibleName="网格预览，滚轮缩放，按住左键平移";
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { picture?.Dispose(); marker?.Dispose(); heading.Dispose(); }
        base.Dispose(disposing);
    }
    public void ShowImage(Bitmap? image)
    {
        picture?.Dispose(); picture=image; ResetZoom();
        Cursor = image==null ? OpenHint ? Cursors.Hand : Cursors.Default : Cursors.Hand;
    }
    public void ResetZoom()
    {
        factor=1; ox=oy=0; ZoomChanged?.Invoke(); Invalidate();
    }
    private void Clamp()
    {
        if (picture==null) return;
        var mx = Math.Max(0,(picture.Width*FitScale*factor-Width)/2+this.D(16));
        var my = Math.Max(0,(picture.Height*FitScale*factor-Height)/2+this.D(16));
        ox=Math.Clamp(ox,-mx,mx); oy=Math.Clamp(oy,-my,my);
    }
    public void Zoom(float scale,Point? anchor=null)
    {
        if (picture==null) return;
        var old=factor;
        factor=Math.Clamp(old*scale,.5f,Math.Max(Locator?64:12,4/FitScale));
        var dx=(anchor?.X??Width/2)-Width/2;
        var dy=(anchor?.Y??Height/2)-Height/2;
        ox=dx-(dx-ox)*factor/old; oy=dy-(dy-oy)*factor/old;
        Clamp(); Invalidate(); ZoomChanged?.Invoke();
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e); Clamp(); ZoomChanged?.Invoke();
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Zoom((float)Math.Pow(1.18, e.Delta/120f),e.Location);
        base.OnMouseWheel(e);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        ResetZoom(); base.OnMouseDoubleClick(e);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (picture!=null && e.Button==MouseButtons.Left)
        {
            drag=e.Location; Capture=true; panning=true; Cursor=Cursors.SizeAll;
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (panning && Capture)
        {
            ox += e.X - drag.X; oy += e.Y - drag.Y;
            drag=e.Location; Clamp(); Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        panning=false;
        if (picture!=null) Cursor=Cursors.Hand;
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(BackColor);
        if (picture != null)
        {
            var w = picture.Width*FitScale*factor; var h=picture.Height*FitScale*factor;
            var rect=new RectangleF((Width-w)/2+ox,(Height-h)/2+oy,w,h);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            if(Locator)g.FillRectangle(Brushes.White,rect);
            else if(Original)
            {
                // Restrict the transparency grid to the image bounds.
                int size=Math.Max(4,this.D(10));
                using var patch=new Bitmap(size*2,size*2);
                using(var tile=Graphics.FromImage(patch))
                {
                    tile.Clear(Ui.CheckerLight);
                    using var shade=new SolidBrush(Ui.CheckerDark);
                    tile.FillRectangle(shade,0,0,size,size);
                    tile.FillRectangle(shade,size,size,size,size);
                }
                using var surface=new TextureBrush(patch);
                g.FillRectangle(surface,rect);
            }
            g.DrawImage(picture,rect);
            if(Locator)DrawMarker(g,rect);
            else if(Original)g.DrawRectangle(Pens.DimGray,rect.X,rect.Y,rect.Width,rect.Height);
            return;
        }
        if(Locator)
        {
            Ui.Draw(g,ClientRectangle,Headline,Font,Ui.Dim,TextFormatFlags.HorizontalCenter);
            return;
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int cx=Width/2, cy=Height/2-this.D(38);
        if (Height>this.D(180))
        {
            var points=new List<Point[]>();
            using var line=new Pen(Ui.Accent,this.D(1.45f));
            using var fill=new SolidBrush(Ui.Highlight);
            for(var r=0;r<3;r++)
            {
                var row=new List<Point>();
                for(var c=0;c<5;c++)
                {
                    int x=(c-2)*25+(r==1?12:0)-4;
                    int y=(int)Math.Round((r-1)*19-11*Math.Sin(x/27.0));
                    row.Add(new Point(cx+this.D(x),cy+this.D(y)));
                }
                points.Add(row.ToArray());
            }
            for (int j=0;j<2;j++)
            {
                var a=points[j]; var b=points[j+1];
                for (int i=0;i<4;i++)
                {
                    g.FillPolygon(fill, new Point[] { a[i],a[i+1], b[i+1], b[i] });
                    g.DrawLine(line,a[i+1-j],b[i+j]);
                }
                for (int i=0;i<5;i++) g.DrawLine(line,a[i],b[i]);
            }
            foreach (var row in points)
            {
                g.DrawLines(line,row);
                foreach(var p in row)
                {
                    var circle=new Rectangle(p.X-this.D(3),p.Y-this.D(3),this.D(6),this.D(6));
                    g.FillEllipse(Brushes.White,circle); g.DrawEllipse(line,circle);
                }
            }
        }
        else cy=Height/2-this.D(76);
        Ui.Draw(g,new Rectangle(12,cy+this.D(46),Width-24,this.D(31)),Headline,heading,Ui.Ink,TextFormatFlags.HorizontalCenter);
        Ui.Draw(g,new Rectangle(12,cy+this.D(82),Width-24,this.D(24)),Caption,Font,Ui.Dim,TextFormatFlags.HorizontalCenter);
    }
}
