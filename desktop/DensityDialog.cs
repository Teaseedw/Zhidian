namespace PointStudio;

internal sealed class DensityDialog:Form
{
    private readonly MeshSurface surface;
    private readonly TrackBar amount=new(){Minimum=-100,Maximum=100,TickFrequency=100,LargeChange=10,
        AutoSize=false,AccessibleName="Local density"};
    private readonly Label help=new(){TextAlign=ContentAlignment.MiddleLeft,
        Text="Lasso whole faces. Shift adds, Ctrl toggles. Scroll to zoom, right-drag to pan."};
    private readonly Label counts=new(){TextAlign=ContentAlignment.MiddleRight};
    private readonly Label state=new(){TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    private readonly ActionButton reset=new("Reset density"),undo=new("Undo"),redo=new("Redo"),fit=new("Fit"),
        cancel=new("Cancel"),apply=new("Apply to layer",Tone.Primary);
    private readonly Label less=new(){Text="Fewer",TextAlign=ContentAlignment.MiddleLeft},
        more=new(){Text="More",TextAlign=ContentAlignment.MiddleRight};
    private readonly System.Windows.Forms.Timer delay=new(){Interval=40};
    private bool updating,busy,adjusting;
    public MeshData? Result {get;private set;}
    private MeshDraft Draft=>surface.Draft;

    public DensityDialog(Layer layer,MeshData mesh,Func<MeshData,Task<MeshData>> validate)
    {
        Text="Local density  /  "+layer.Display;
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        AutoScaleMode=AutoScaleMode.None;
        BackColor=Ui.Header;ForeColor=Ui.Ink;Font=Ui.Font();
        surface=new MeshSurface(mesh,layer.Original){DensityOnly=true};
        surface.SetMode(MeshAction.Lasso);
        Controls.AddRange([surface,help,counts,less,more,amount,reset,undo,redo,fit,state,cancel,apply]);
        MinimumSize=new Size(this.D(770),this.D(510));
        ClientSize=new Size(this.D(960),this.D(680));
        Resize+=(_,_)=>Arrange();
        DpiChanged+=(_,_)=>Arrange();
        Shown+=(_,_)=>{surface.Fit();surface.Focus();};
        surface.Changed+=RefreshState;
        surface.Feedback+=Note;
        delay.Tick+=(_,_)=>Preview();
        amount.MouseDown+=(_,_)=>adjusting=true;
        amount.KeyDown+=(_,_)=>adjusting=true;
        amount.ValueChanged+=(_,_)=>{
            if(updating||busy)return;
            if(adjusting||amount.Capture)delay.Start();else Finish();
        };
        amount.MouseUp+=(_,_)=>Finish();
        amount.MouseCaptureChanged+=(_,_)=>{if(!amount.Capture)Finish();};
        amount.LostFocus+=(_,_)=>Finish();
        amount.KeyUp+=(_,_)=>Finish();
        undo.Click+=(_,_)=>History(-1);
        redo.Click+=(_,_)=>History(1);
        reset.Click+=(_,_)=>amount.Value=0;
        fit.Click+=(_,_)=>surface.Fit();
        cancel.Click+=(_,_)=>Close();
        apply.Click+=async(_,_)=>{
            Finish();
            if(busy||!Draft.HasChanges||surface.Dragging)return;
            busy=true;Enabled=false;
            Note("Checking mesh coverage and edges…",false);
            try{Result=await Draft.SaveAsync(validate);}
            catch(Exception e){Note("Validation failed. Edits retained."+e.Message,true);}
            finally{busy=false;Enabled=true;RefreshState();}
            if(Result!=null)DialogResult=DialogResult.OK;
        };
        FormClosing+=(_,e)=>{
            if(busy){e.Cancel=true;return;}
            if(Result==null&&Draft.HasChanges&&MessageBox.Show(this,"Discard local density changes?","Pending edits",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)e.Cancel=true;
        };
        Arrange();RefreshState();
        Note("Drag left for fewer interior points or right for more. The boundary and outside mesh stay fixed.",false);
    }
    private void Arrange()
    {
        int D(int n)=>this.D(n);
        int w=ClientSize.Width,h=ClientSize.Height;
        help.SetBounds(D(14),0,w-D(248),D(44));
        counts.SetBounds(w-D(240),0,D(226),D(44));
        counts.ForeColor=Ui.Teal;
        surface.SetBounds(0,D(44),w,Math.Max(1,h-D(154)));
        int y=h-D(101);
        less.SetBounds(D(14),y,D(55),D(36));
        amount.SetBounds(D(69),y,w-D(457),D(40));
        more.SetBounds(w-D(388),y,D(56),D(36));
        reset.SetBounds(w-D(320),y,D(94),D(34));
        undo.SetBounds(w-D(220),y,D(64),D(34));
        redo.SetBounds(w-D(150),y,D(64),D(34));
        fit.SetBounds(w-D(80),y,D(66),D(34));
        state.SetBounds(D(14),h-D(57),w-D(234),D(52));
        cancel.SetBounds(w-D(212),h-D(49),D(80),D(36));
        apply.SetBounds(w-D(124),h-D(49),D(110),D(36));
    }
    private void Note(string text,bool error){state.Text=text;state.ForeColor=error?Ui.Hex("AC3325"):Ui.Dim;}
    private void Preview()
    {
        delay.Stop();
        if(amount.Value!=surface.DensityAmount)surface.SetDensity(amount.Value);
        RefreshState();
    }
    private void Finish()
    {
        if(updating||busy||IsDisposed||Disposing)return;
        adjusting=false;
        Preview();Draft.CommitPreview();RefreshState();
    }
    private void RefreshState()
    {
        updating=true;
        amount.Enabled=surface.SelectionCount>=3;
        if(!delay.Enabled)amount.Value=surface.DensityAmount;
        reset.Enabled=surface.DensityAmount!=0;
        counts.Text=$"{surface.SelectionCount} selected   {surface.Mesh.Points.Length} total   {surface.DensityDelta:+#;-#;0} vertices";
        undo.Enabled=Draft.CanUndo;redo.Enabled=Draft.CanRedo;
        apply.Enabled=Draft.HasChanges&&Draft.Closure.Problem==null;
        updating=false;
    }
    private void History(int step){Finish();surface.History(step);surface.Focus();}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(busy)return true;
        if(keyData==Keys.Escape)
        {
            if(surface.Dragging)surface.StopDrag();
            else if(!surface.CancelSelection())Close();
            return true;
        }
        if(surface.Dragging)return base.ProcessCmdKey(ref msg,keyData);
        switch(Hotkeys.EditorAction(keyData))
        {
            case MeshAction.Undo:History(-1);return true;
            case MeshAction.Redo:case MeshAction.AltRedo:History(1);return true;
            case MeshAction.Fit:case MeshAction.AltFit:surface.Fit();return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)delay.Dispose();
        base.Dispose(disposing);
    }
}
