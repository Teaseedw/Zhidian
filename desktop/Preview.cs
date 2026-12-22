namespace PointStudio;

internal sealed partial class Studio
{
    private readonly ActionButton pixelSize=new("1:1"),displayButton=new("显示"){DropArrow=true},
        backgroundButton=new("背景色…"){Swatch=Ui.Stage};
    private readonly TrackBar backgroundOpacity=new(){Minimum=0,Maximum=100,TickStyle=TickStyle.None,
        AutoSize=false,AccessibleName="背景不透明度",LargeChange=10};
    private readonly Label opacityLabel=TextLabel("不透明度",9,false,Ui.Dim),opacityValue=TextLabel("",9,false,Ui.Dim);
    private readonly CheckBox showPoints=new(){Text="点",Checked=true},showLines=new(){Text="线",Checked=true};
    private readonly ContextMenuStrip displayMenu=new();
    private readonly ActionButton layoutButton=new("只看新网格");
    private readonly ToolStripMenuItem resultMenu=new("单独查看新网格");

    private void UpdateBackground()
    {
        int amount=backgroundOpacity.Value;
        canvas.BackColor=amount==0?Color.Transparent:Color.FromArgb((amount*255+50)/100,backgroundButton.Swatch);
        opacityValue.Text=amount==0?"透明":amount+"%";
        backgroundButton.Invalidate();
    }
    private void PickBackground()
    {
        using var picker=new ColorDialog{Color=backgroundButton.Swatch,FullOpen=true,AnyColor=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        backgroundButton.Swatch=picker.Color;
        if(backgroundOpacity.Value==0)backgroundOpacity.Value=100;
        else UpdateBackground();
        canvas.Focus();
    }
    private static Bitmap? ReadArtwork(string? path)
    {
        if(!File.Exists(path))return null;
        try{using var sourceImage=new Bitmap(path);return new Bitmap(sourceImage);}
        catch(Exception e) when(e is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException){return null;}
    }
    private MeshData? PreviewInput(Layer item)=>manual.GetValueOrDefault(item.Id)??
        (prepared.TryGetValue(item.Id,out var staged)&&!RecomputePrepared(item.Id)?staged:null);
    private bool PreviewValid(Layer item,PreviewSnapshot snapshot)=>item.Safe&&!Small(item)
        &&snapshot.Input==PreviewInput(item)&&(snapshot.Input!=null||snapshot.Settings==GeometryKey(item.Id));
    private static void ForgetPreview(Layer item)
    {
        if(item.LastPreview is not {} saved)return;
        item.LastPreview=null;
        DiscardPreviewFiles(saved.Reply);
    }
    private static void DiscardPreviewFiles(Reply reply)
    {
        foreach(var path in new[]{reply.Artwork,reply.Filtered})
            if(path!=null)
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
    private readonly System.Windows.Forms.Timer previewDelay=new(){Interval=300};
    private CancellationTokenSource? automaticPreview;
    private Layer? navigationTarget;
    private NumericUpDown? typedSetting;
    private const string refreshMessage="正在刷新当前层预览，可继续调整参数或按 Esc 取消。";

    private void ConnectParameterPreview()
    {
        void Watch(NumericUpDown field,string key,bool shared=false)
        {
            field.ValueChanged+=(_,_)=>ChangedSettings();
            // Arrow and wheel changes already update the profile via ValueChanged.
            // Wait for a pause before committing text typed without pressing Enter.
            field.TextChanged+=(_,_)=>{
                if(settingProfile||!field.ContainsFocus||layers.Current is not {} current)return;
                if(!shared&&single.ContainsKey(current.Id))return;
                if(decimal.TryParse(field.Text,out var value)&&value==profile.Params[key])return;
                CancelParameterPreview();
                typedSetting=field;
                previewDelay.Start();
            };
        }
        Watch(density,"density");Watch(detail,"detail");Watch(limit,"limit");
        Watch(smallSize,"minLayerSize",true);Watch(alphaThreshold,"alphaThreshold",true);Watch(canvasAdapt,"canvasAdapt",true);
        previewDelay.Tick+=async(_,_)=>{
            previewDelay.Stop();
            if(typedSetting is {} field)
            {
                typedSetting=null;
                if(!decimal.TryParse(field.Text,out var value)||value<field.Minimum||value>field.Maximum)return;
                // Reading Value runs the same change handler as the arrows.
                // If it queued a preview, skip a second 300 ms wait.
                _=field.Value;
                if(!previewDelay.Enabled)return;
                previewDelay.Stop();
            }
            await RunBackgroundPreview(navigationTarget);
        };
    }
    private void CancelParameterPreview()
    {
        previewDelay.Stop();
        previewDelay.Interval=300;
        navigationTarget=null;
        typedSetting=null;
        var previous=automaticPreview;
        automaticPreview=null;
        if(previous==null)return;
        previous.Cancel();
        if(!IsDisposed&&!Disposing&&state.Text==refreshMessage)Inform("已取消自动预览。");
    }
    private bool CanAutoPreview(Layer item,bool navigation=false)=>!closeRequested&&!IsDisposed&&job==null&&meshEditor==null
        &&session!=null&&item==layers.Current&&item.Safe
        &&(navigation ? !Small(item) : !manual.ContainsKey(item.Id)&&!BelowThreshold(item));

    private void PreviewAdjacent(int step)
    {
        // Highlight immediately restores artwork, view and any valid result.
        // Only a missing right pane needs work after key repeat stops.
        if(layers.StepPreview(step) is not {} item)return;
        Inform($"正在查看「{item.Display}」    ↑ 上一图层    ↓ 下一图层");
        QueueMissingPreview(item);
    }
    private void QueueMissingPreview(Layer item)
    {
        if(previewDelay.Enabled||automaticPreview!=null||!CanAutoPreview(item,true)||HasCurrentPreview(item))return;
        navigationTarget=item;
        previewDelay.Interval=150;
        previewDelay.Start();
    }
    private void QueueParameterPreview(Layer item)
    {
        CancelParameterPreview();
        if(!CanAutoPreview(item))return;
        previewDelay.Start();
    }
    private Request PreviewRequest(Layer item)
    {
        var last=item.LastPreview?.Reply;
        return RequestFor("preview",[item.Id]) with
        {
            InteractivePreview=true,NeedArtwork=!canvas.HasImage,
            ReuseArtwork=canvas.HasImage&&File.Exists(last?.Artwork),
            ReuseFilteredAlpha=File.Exists(last?.Filtered)?last?.Mesh?.AlphaThreshold:null
        };
    }
    private bool HasCurrentPreview(Layer item)=>canvas.ResultMesh!=null&&item.LastPreview is {} last&&PreviewValid(item,last);

    private async Task RunBackgroundPreview(Layer? target)
    {
        bool navigation=target!=null;
        if(layers.Current is not {} current||navigation&&target!=current||!CanAutoPreview(current,navigation))return;
        CancelParameterPreview();
        using var own=new CancellationTokenSource();
        automaticPreview=own;
        try
        {
            if(sourceStamp!=Stamp(source))throw new InvalidDataException("源工程已改变或被移走，请重新打开。");
            var request=PreviewRequest(current);
            Inform(refreshMessage);
            // Unlike an explicit F5, background work must leave the controls
            // enabled. Each new edit cancels the worker and supersedes its reply.
            var result=await Task.Run(()=>Engine.Run(request,new Progress<Update>(),own.Token),own.Token);
            if(automaticPreview!=own||!CanAutoPreview(current,navigation))
            {
                DiscardPreviewFiles(result);
                return;
            }
            if(sourceStamp!=Stamp(source))
            {
                DiscardPreviewFiles(result);
                throw new InvalidDataException("源工程已改变或被移走，请重新打开。");
            }
            DisplayPreview(current,result,true);
        }
        catch(Exception ex)
        {
            if(automaticPreview==own&&!IsDisposed)Inform("自动预览未完成。"+ex.Message);
        }
        finally
        {
            if(automaticPreview==own)automaticPreview=null;
        }
    }
    private void CommitTypedSetting()
    {
        // Keyboard shortcuts may run before the focused number field loses focus.
        if(typedSetting is {} field)_=field.Value;
    }
    private async Task Preview()
    {
        CommitTypedSetting();
        if(job!=null||meshEditor!=null||layers.Current is not {Safe:true} current||Small(current))return;
        var result=await RunTask(PreviewRequest(current),"正在生成图层预览…");
        if(result==null)return;
        if(closeRequested||layers.Current!=current){DiscardPreviewFiles(result);return;}
        DisplayPreview(current,result,false);
    }
    private void DisplayPreview(Layer current,Reply result,bool automatic)
    {
        var art=ReadArtwork(result.Artwork);
        var mask=ReadArtwork(result.Filtered);
        if(result.Artwork!=null&&art==null||result.Filtered!=null&&mask==null)
        {
            art?.Dispose();mask?.Dispose();DiscardPreviewFiles(result);
            const string error="未能读取图层原画，保留上次预览。";
            if(automatic)Inform(error);else Fail(error);
            return;
        }
        // Move unchanged session files to the new snapshot. The canvas
        // keeps its decoded bitmaps, including a matching alpha mask.
        bool keepMask=false;
        if(current.LastPreview?.Reply is {} old)
        {
            if(result.Artwork==null){result.Artwork=old.Artwork;old.Artwork=null;}
            if(result.Filtered==null&&old.Filtered!=null&&old.Mesh?.AlphaThreshold==result.Mesh?.AlphaThreshold)
            {
                result.Filtered=old.Filtered;old.Filtered=null;
                keepMask=true;
            }
        }
        // A preserved result passed through manual validation, which only returns geometry.
        // Reuse the labels belonging to that exact batch, never those of a previous preview.
        string? categoryName=result.Stats?.GetValueOrDefault("category").ToString();
        if(categoryName=="preserved"&&preparedInfo.TryGetValue(current.Id,out var batch))
        {
            result.EdgeRoles=batch.Record.EdgeRoles;
            categoryName=batch.Record.Category;
        }
        result.RimIsAxis=categoryName=="stroke";
        tried.Add(current.Id);
        ForgetPreview(current);
        current.LastPreview=new PreviewSnapshot(GeometryKey(current.Id),PreviewInput(current),result);
        canvas.LoadResult(result,art,mask,keepMask);
        if(!automatic)canvas.Focus();
        UpdateDesktop();
        layers.Invalidate();
        if(result.Stats?.TryGetValue("category",out var active)==true && !single.ContainsKey(current.Id))ShowProfile(active.GetString());
        Inform(result.Message ?? "滚轮缩放，按住左键拖动，双击恢复适配。");
    }
    private void UpdateLayoutButton()
    {
        string action=canvas.ResultOnly?"返回三栏":"只看新网格";
        string key=resultMenu.ShortcutKeys==Keys.None?"":Hotkeys.Label(resultMenu.ShortcutKeys);
        string caption=!canvas.ResultOnly&&center.Width<this.D(510)?"单栏预览":action;
        layoutButton.Text=key.Length is >0 and <=3?caption+" "+key:caption;
        tips.SetToolTip(layoutButton,action+(key==""?"":"（"+key+"）")+"。两种视图分别记住缩放和位置。");
        resultMenu.Checked=canvas.ResultOnly;
    }
    private void ConnectPreview()
    {
        center.Controls.AddRange([layoutButton,pixelSize,backgroundButton,opacityLabel,backgroundOpacity,opacityValue,displayButton,showPoints,showLines]);
        layoutButton.Click+=(_,_)=>{
            canvas.ToggleResultOnly();
            UpdateLayoutButton();
            canvas.Focus();
            if(canvas.ResultOnly&&layers.Current is {} item)QueueMissingPreview(item);
        };
        resultMenu.Click+=(_,_)=>{if(meshEditor==null)layoutButton.PerformClick();};
        tips.SetToolTip(backgroundButton,"打开取色器。背景色同时用于预览和手动编辑。");
        tips.SetToolTip(backgroundOpacity,"背景不透明度。滑到最左侧可完全透明，不影响原画或网格。");
        tips.SetToolTip(displayButton,"设置网格下的原画、点线样式和细长面提示。");
        backgroundButton.Click+=(_,_)=>PickBackground();
        backgroundOpacity.ValueChanged+=(_,_)=>UpdateBackground();
        backgroundOpacity.MouseUp+=(_,_)=>canvas.Focus();
        UpdateBackground();
        tips.SetToolTip(pixelSize,"按原图像素显示。");
        tips.SetToolTip(showPoints,"显示网格顶点");tips.SetToolTip(showLines,"显示网格连线");
        tips.SetToolTip(fit,"滚轮缩放，拖动平移，双击适配。按住空格临时隐藏网格。");
        foreach(var control in new Control[]{pixelSize,zoomIn,zoomOut,fit,showPoints,showLines})
            control.Click+=(_,_)=>canvas.Focus();
        pixelSize.Click+=(_,_)=>canvas.ActualSize();
        showPoints.CheckedChanged+=(_,_)=>{canvas.ShowPoints=showPoints.Checked;canvas.Invalidate();};
        showLines.CheckedChanged+=(_,_)=>{canvas.ShowLines=showLines.Checked;canvas.Invalidate();};
        displayButton.Click+=(_,_)=>displayMenu.Show(displayButton,0,displayButton.Height);
        canvas.ContextMenuStrip=displayMenu;
        displayMenu.Opening+=(_,e)=>e.Cancel=!canvas.HasImage;
        displayMenu.Closed+=(_,_)=>{if(canvas.Visible&&canvas.CanFocus)canvas.Focus();};
        Disposed+=(_,_)=>displayMenu.Dispose();
        void Options(string title,string[] labels,Func<int> read,Action<int> change)
        {
            var group=new ToolStripMenuItem(title);
            for(int i=0;i<labels.Length;i++)
            {
                int index=i;
                var item=new ToolStripMenuItem(labels[i]);
                group.DropDownOpening+=(_,_)=>item.Checked=index==read();
                item.Click+=(_,_)=>{change(index);canvas.Invalidate();};
                group.DropDownItems.Add(item);
            }
            displayMenu.Items.Add(group);
        }
        int[] alpha=[100,75,50,25,0];
        Options("网格下的原画不透明度",["100%","75%","50%","25%","隐藏原画"],()=>Array.IndexOf(alpha,canvas.ArtOpacity),n=>canvas.ArtOpacity=alpha[n]);
        displayMenu.Items.Add(new ToolStripSeparator());
        Options("网格颜色",["按网格类型","黑色","白色","青色","橙色","自定义颜色…"],()=>canvas.LineColor,n=>{
            if(n==5)
            {
                using var dialog=new ColorDialog{Color=canvas.CustomColor,FullOpen=true};
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                canvas.CustomColor=dialog.Color;
            }
            canvas.LineColor=n;
        });
        void Slider(string name,int min,int max,Func<int> read,Action<int> set,Func<int,string> format)
        {
            var label=new ToolStripMenuItem(name);
            var slider=new TrackBar{Minimum=min,Maximum=max,TickStyle=TickStyle.None,AutoSize=false,
                Width=this.D(175),Height=this.D(30),AccessibleName=name};
            var host=new ToolStripControlHost(slider);
            label.DropDownItems.Add(host);
            void RefreshLabel()=>label.Text=name+"    "+format(read());
            slider.ValueChanged+=(_,_)=>{set(slider.Value);RefreshLabel();canvas.Invalidate();};
            displayMenu.Opening+=(_,_)=>{slider.Value=read();RefreshLabel();};
            displayMenu.Items.Add(label);
        }
        Slider("网格不透明度",0,100,()=>canvas.MeshOpacity,n=>canvas.MeshOpacity=n,n=>n+"%");
        Slider("线条宽度",1,10,()=>(int)(canvas.LineWidth*2),n=>canvas.LineWidth=n/2f,n=>$"{n/2f:0.#} px");
        Slider("顶点半径",2,16,()=>(int)(canvas.PointRadius*2),n=>canvas.PointRadius=n/2f,n=>$"{n/2f:0.#} px");
        var thin=new ToolStripMenuItem("高亮细长面（最小角 < 10°）"){CheckOnClick=true};
        thin.CheckedChanged+=(_,_)=>{canvas.ShowThin=thin.Checked;canvas.Invalidate();};
        displayMenu.Items.Add(thin);
        displayMenu.Items.Add(new ToolStripSeparator());
        displayMenu.Items.Add("恢复默认显示",null,(_,_)=>{
            backgroundButton.Swatch=Ui.Stage;
            backgroundOpacity.Value=0;
            UpdateBackground();
            canvas.LineColor=0;
            canvas.MeshOpacity=85;canvas.ArtOpacity=100;canvas.LineWidth=1;canvas.PointRadius=2.5f;
            thin.Checked=false;showPoints.Checked=showLines.Checked=true;canvas.Invalidate();
        });
    }
    private void ArrangePreview(int z)
    {
        int D(int n)=>this.D(n);
        int w=center.Width;
        pixelSize.SetBounds(z-D(54),D(5),D(48),D(27));
        int buttonWidth=D(w>=D(510)?108:84);
        layoutButton.SetBounds(pixelSize.Left-D(6)-buttonWidth,D(5),buttonWidth,D(27));
        previewTitle.SetBounds(D(11),0,Math.Max(1,layoutButton.Left-D(17)),D(37));
        UpdateLayoutButton();
        int y=D(39);
        backgroundButton.SetBounds(D(8),y,D(92),D(29));
        opacityLabel.Visible=w>=D(490);
        opacityLabel.SetBounds(D(110),y,D(58),D(29));
        int left=opacityLabel.Visible?D(166):D(104);
        backgroundOpacity.SetBounds(left,y+D(2),Math.Clamp(w-left-D(210),D(48),D(160)),D(25));
        opacityValue.SetBounds(backgroundOpacity.Right+D(3),y,D(47),D(29));
        showPoints.SetBounds(w-D(152),y,D(40),D(29));
        showLines.SetBounds(w-D(111),y,D(40),D(29));
        displayButton.SetBounds(w-D(70),y,D(62),D(29));
        canvas.SetBounds(0,D(73),w,Math.Max(1,center.Height-D(115)));
    }
    private void UpdatePreview()
    {
        resultMenu.Enabled=layoutButton.Enabled=canvas.ResultOnly||canvas.ResultMesh!=null||preview.Enabled;
        pixelSize.Enabled=backgroundButton.Enabled=backgroundOpacity.Enabled=canvas.HasImage;
        displayButton.Enabled=showLines.Enabled=showPoints.Enabled=canvas.HasImage;
    }
}
