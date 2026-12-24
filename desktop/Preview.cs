namespace PointStudio;

internal sealed partial class Studio
{
    internal static Bitmap? ReadArtwork(string? path)
    {
        if(!File.Exists(path))return null;
        try
        {
            // A superseded preview may be deleted during a background decode.
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            using var sourceImage=new Bitmap(file);
            return new Bitmap(sourceImage);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or
            OutOfMemoryException or System.Runtime.InteropServices.ExternalException){return null;}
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
    private readonly System.Windows.Forms.Timer previewDelay=new(){Interval=150};
    private CancellationTokenSource? automaticPreview;
    private Layer? navigationTarget;
    private const string refreshMessage="正在生成图层预览，按 Esc 取消。";
    private void ConnectNavigation()
    {
        previewDelay.Tick+=async(_,_)=>{
            previewDelay.Stop();
            if(navigationTarget is {} target)await RunBackgroundPreview(target);
        };
    }
    private void CancelNavigation()
    {
        previewDelay.Stop();
        navigationTarget=null;
        var previous=automaticPreview;
        automaticPreview=null;
        if(previous==null)return;
        // Mark the reply stale immediately. Let the cancellation callbacks
        // stop the worker process without blocking the layer click.
        _=previous.CancelAsync();
        if(!IsDisposed&&!Disposing&&state.Text==refreshMessage)Inform("已取消切层预览。");
    }
    private bool CanAutoPreview(Layer item)=>!closeRequested&&!IsDisposed&&job==null&&meshEditor==null
        &&session!=null&&item==layers.Current&&item.Safe
        &&!Small(item);

    private void PreviewAdjacent(int step)
    {
        // Highlight immediately restores artwork, view and any valid result.
        // Only a missing right pane needs work after key repeat stops.
        if(session==null||meshEditor!=null||job!=null)return;
        if(sourceStamp!=Stamp(source)){Inform("源工程已改变，请重新打开。");return;}
        if(layers.StepPreview(step) is not {} item)return;
        Inform($"正在查看「{item.Display}」    ↑ 上一图层    ↓ 下一图层");
        QueueMissingPreview(item);
    }
    private void QueueMissingPreview(Layer item)
    {
        if(previewDelay.Enabled||automaticPreview!=null||!CanAutoPreview(item)||HasCurrentPreview(item))return;
        navigationTarget=item;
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

    // Decode before releasing the explicit job or accepting an automatic
    // preview. A superseded reply owns its images until the UI takes them.
    private sealed class PreviewImages : IDisposable
    {
        public Bitmap? Art,Mask;
        public async Task Read(Reply reply,CancellationToken token)
        {
            if(reply.Artwork==null&&reply.Filtered==null)return;
            try
            {
                await Task.Run(()=>{
                    Art=ReadArtwork(reply.Artwork);
                    if(!token.IsCancellationRequested)Mask=ReadArtwork(reply.Filtered);
                },token);
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                DiscardPreviewFiles(reply);
                throw;
            }
        }
        public void Dispose(){Art?.Dispose();Mask?.Dispose();}
    }

    private async Task RunBackgroundPreview(Layer target)
    {
        if(layers.Current is not {} current||target!=current||!CanAutoPreview(current))return;
        CancelNavigation();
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
            using var images=new PreviewImages();
            await images.Read(result,own.Token);
            if(automaticPreview!=own||!CanAutoPreview(current))
            {
                DiscardPreviewFiles(result);
                return;
            }
            if(sourceStamp!=Stamp(source))
            {
                DiscardPreviewFiles(result);
                throw new InvalidDataException("源工程已改变或被移走，请重新打开。");
            }
            DisplayPreview(current,result,images,true);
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
    private async Task Preview()
    {
        if(job!=null||meshEditor!=null||layers.Current is not {Safe:true} current||Small(current))return;
        using var images=new PreviewImages();
        var result=await RunTask(PreviewRequest(current),"正在生成图层预览…",images);
        if(result==null)return;
        if(closeRequested||layers.Current!=current){DiscardPreviewFiles(result);return;}
        DisplayPreview(current,result,images,false);
    }
    private void DisplayPreview(Layer current,Reply result,PreviewImages images,bool automatic)
    {
        if(result.Artwork!=null&&images.Art==null||result.Filtered!=null&&images.Mask==null)
        {
            DiscardPreviewFiles(result);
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
        if(category.SelectedIndex==0&&!single.ContainsKey(current.Id)&&categoryName!=null&&Profile.Categories.ContainsKey(categoryName))
        {
            current.Detected=categoryName;
            if(followDetected)ShowQuickSettings();
        }
        result.RimIsAxis=categoryName=="stroke";
        tried.Add(current.Id);
        ForgetPreview(current);
        current.LastPreview=new PreviewSnapshot(GeometryKey(current.Id),PreviewInput(current),result);
        canvas.LoadResult(result,images.Art,images.Mask,keepMask);
        images.Art=images.Mask=null;
        if(!automatic)canvas.Focus();
        UpdateDesktop();
        layers.Invalidate();
        if(result.Stats?.TryGetValue("category",out var active)==true && !single.ContainsKey(current.Id))ShowProfile(categoryName);
        Inform(result.Message ?? "滚轮缩放，按住左键拖动，双击恢复适配。");
    }
}
