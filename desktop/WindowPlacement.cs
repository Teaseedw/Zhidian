namespace PointStudio;

internal static class WindowPlacement
{
    public static void Track(Form form,string name)
    {
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian-EN");
        string path=Path.Combine(folder,name+".position");
        var timer=new System.Windows.Forms.Timer{Interval=400};
        bool ready=false;
        void Save()
        {
            timer.Stop();
            if(!ready||form.WindowState!=FormWindowState.Normal)return;
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path,$"{form.Left},{form.Top}");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
        form.Load+=(_,_)=>{
            try
            {
                if(File.Exists(path)&&File.ReadAllText(path).Split(',') is [string a,string b] &&
                    int.TryParse(a,out var x)&&int.TryParse(b,out var y))
                {
                    var title=new Rectangle(x,y,form.Width,32);
                    var area=Screen.AllScreens.Select(s=>s.WorkingArea).MaxBy(r=>{
                        var i=Rectangle.Intersect(title,r);return i.Width*i.Height;});
                    if(area.IntersectsWith(title))
                        form.Location=new Point(Math.Clamp(x,area.Left,Math.Max(area.Left,area.Right-form.Width)),
                            Math.Clamp(y,area.Top,Math.Max(area.Top,area.Bottom-form.Height)));
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            ready=true;
        };
        form.Move+=(_,_)=>{if(ready){timer.Stop();timer.Start();}};
        timer.Tick+=(_,_)=>Save();
        form.FormClosed+=(_,_)=>{Save();ready=false;};
        form.Disposed+=(_,_)=>timer.Dispose();
    }
}

internal sealed class FocusChoice:ComboBox
{
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if(Focused)base.OnMouseWheel(e);
        else if(e is HandledMouseEventArgs wheel)wheel.Handled=true;
    }
}

internal class FocusNumber:NumericUpDown
{
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if(ContainsFocus)base.OnMouseWheel(e);
        else if(e is HandledMouseEventArgs wheel)wheel.Handled=true;
    }
}
