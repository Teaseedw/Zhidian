namespace PointStudio;

internal sealed partial class Studio
{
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
    private readonly System.Windows.Forms.Timer previewDelay=new(){Interval=150};
    private CancellationTokenSource? automaticPreview;
    private Layer? navigationTarget;
    private const string refreshMessage="Generating preview. Esc cancels.";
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
        previous.Cancel();
        if(!IsDisposed&&!Disposing&&state.Text==refreshMessage)Inform("Layer preview cancelled.");
    }
    private bool CanAutoPreview(Layer item)=>!closeRequested&&!IsDisposed&&job==null&&meshEditor==null
        &&session!=null&&item==layers.Current&&item.Safe
        &&!Small(item);

    private void PreviewAdjacent(int step)
    {
        // Highlight immediately restores artwork, view and any valid result.
        // Only a missing right pane needs work after key repeat stops.
        if(session==null||meshEditor!=null||job!=null)return;
        if(sourceStamp!=Stamp(source)){Inform("Source changed. Reopen the project.");return;}
        if(layers.StepPreview(step) is not {} item)return;
        Inform($"{item.Display}    ↑ Previous    ↓ Next");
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

    private async Task RunBackgroundPreview(Layer target)
    {
        if(layers.Current is not {} current||target!=current||!CanAutoPreview(current))return;
        CancelNavigation();
        using var own=new CancellationTokenSource();
        automaticPreview=own;
        try
        {
            if(sourceStamp!=Stamp(source))throw new InvalidDataException("Source changed or moved. Reopen the project.");
            var request=PreviewRequest(current);
            Inform(refreshMessage);
            // Unlike an explicit F5, background work must leave the controls
            // enabled. Each new edit cancels the worker and supersedes its reply.
            var result=await Task.Run(()=>Engine.Run(request,new Progress<Update>(),own.Token),own.Token);
            if(automaticPreview!=own||!CanAutoPreview(current))
            {
                DiscardPreviewFiles(result);
                return;
            }
            if(sourceStamp!=Stamp(source))
            {
                DiscardPreviewFiles(result);
                throw new InvalidDataException("Source changed or moved. Reopen the project.");
            }
            DisplayPreview(current,result,true);
        }
        catch(Exception ex)
        {
            if(automaticPreview==own&&!IsDisposed)Inform("Auto preview incomplete."+ex.Message);
        }
        finally
        {
            if(automaticPreview==own)automaticPreview=null;
        }
    }
    private async Task Preview()
    {
        if(job!=null||meshEditor!=null||layers.Current is not {Safe:true} current||Small(current))return;
        var result=await RunTask(PreviewRequest(current),"Generating preview…");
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
            const string error="Could not read the artwork. Previous preview retained.";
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
        canvas.LoadResult(result,art,mask,keepMask);
        if(!automatic)canvas.Focus();
        UpdateDesktop();
        layers.Invalidate();
        if(result.Stats?.TryGetValue("category",out var active)==true && !single.ContainsKey(current.Id))ShowProfile(categoryName);
        Inform(result.Message ?? "Scroll to zoom, drag to pan, double-click to fit.");
    }
}
