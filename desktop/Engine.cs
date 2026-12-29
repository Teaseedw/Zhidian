using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PointStudio;

internal sealed class Layer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int Points { get; set; }
    public int Width {get;set;}
    public int Height {get;set;}
    public MeshData? SourceMesh {get;set;}
    [JsonIgnore] public PreviewView? LastView {get;set;}
    [JsonIgnore] public PreviewSnapshot? LastPreview {get;set;}
    public int Keys { get; set; }
    public bool Safe { get; set; }
    [JsonIgnore] public bool MarkedForUnlock { get; set; }
    [JsonIgnore] public bool GlueConfirmed { get; set; }
    public bool Glued { get; set; }
    public bool CanUnlock { get; set; }
    public int PaintSize { get; set; } = -1;
    public string Detected {get;set;}="";
    public int PeakAlpha { get; set; } = -1;
    public string? Symmetry { get; set; }
    public string? MirrorOf { get; set; }
    [JsonIgnore] public bool Paired => !string.IsNullOrWhiteSpace(MirrorOf);
    [JsonIgnore] public bool Symmetric => Paired || !string.IsNullOrWhiteSpace(Symmetry);
    [JsonIgnore] public string SymmetryLabel => string.IsNullOrWhiteSpace(Symmetry) && Paired ? "水平镜像" : Symmetry ?? "";
    [JsonIgnore] public string SymmetryTitle => Paired ? $"{SymmetryLabel}  ·  对应 {MirrorOf}" : SymmetryLabel;
    [JsonIgnore] public string SymmetryHint => !Symmetric ? "" :
        "识别到"+SymmetryTitle+"\r\n"+(Paired?"两层自动布点参数一致时才会镜像。\r\n":"")+
        "自动对称布点不会覆盖手动或已另存的网格。";
    [JsonIgnore] public bool Unlocked => CanUnlock && Safe;
    public bool Default { get; set; }
    public string Reason { get; set; } = "";
    public double[] Bounds { get; set; } = [];
    public bool Visible { get; set; } = true;
    public bool Approximate { get; set; }
    public bool Inverted { get; set; }
    public string[] FolderIds { get; set; } = [];
    public string[] FolderNames { get; set; } = [];
    public string? Original { get; set; }
    public string? Highlight { get; set; }
    public string[] Clips { get; set; } = [];
    [JsonIgnore] public bool Picked { get; set; }
    [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

internal record Request(string Action, string Source, string? Dest, string[] Ids,
    string Session, string Category="auto", Profile? Profile=null,
    Dictionary<string,LayerSetting>? LayerSettings=null, string[]? Sources=null, string? Name=null,
    Dictionary<string,MeshData>? ManualMeshes=null, bool EditOriginal=false,
    bool Remember=false, string[]? PreservedIds=null, string[]? UnlockedIds=null, string[]? ConfirmedGlueIds=null,
    bool InteractivePreview=false,bool NeedArtwork=false,
    bool ReuseArtwork=false,int? ReuseFilteredAlpha=null,string[]? ForceIds=null,bool ReportSkipped=false);
internal sealed record LayerSetting(Profile Profile,string Category)
{
    [JsonIgnore] public Profile? BeforePreset {get;init;}
}
internal sealed class LayerResult
{
    public string Id { get; set; }="";
    public string Scope { get; set; }="";
    public Dictionary<string,int[][]>? EdgeRoles {get;set;}
    public string Category { get; set; }="";
    public string Status { get; set; }="";
    public int? Points { get; set; }
    public string? Error { get; set; }
}
internal record Update(int Done, int Total, string? Message);
internal sealed class Reply
{
    public string? Detected {get;set;}
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public Layer[]? Items { get; set; }
    public int CanvasWidth { get; set; }
    public int CanvasHeight { get; set; }
    public double[] ArtBounds { get; set; } = [];
    public string? Overview { get; set; }
    public string? OverviewNote { get; set; }
    public int Masks { get; set; }
    public string[] Warnings { get; set; } = [];
    public Dictionary<string,JsonElement>? Stats { get; set; }
    public Profile? Profile { get; set; }
    public string? Summary { get; set; }
    public int Projects { get; set; }
    public int Samples { get; set; }
    public MeshData? Mesh {get;set;}
    public Dictionary<string,MeshData>? CompletedMeshes {get;set;}
    public LayerResult[] Records { get; set; }=[];
    public int Total { get; set; }
    public string? Report { get; set; }
    public string? Dest { get; set; }
    public string? Artwork {get;set;}
    public string? Filtered {get;set;}
    [JsonIgnore] public bool RimIsAxis {get;set;}
    public Dictionary<string,int[][]>? EdgeRoles {get;set;}
}

internal static class Engine
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly UTF8Encoding Utf8 = new(false);
    private sealed class Worker : IDisposable
    {
        private readonly Process process;
        private readonly Task<string> stderr;
        private readonly bool interactive;

        public Worker(string exe,string? job)
        {
            interactive=job==null;
            var psi=new ProcessStartInfo(exe) {
                WorkingDirectory=Path.GetDirectoryName(exe)!,
                UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=interactive,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Utf8,StandardErrorEncoding=Utf8
            };
            if(interactive)psi.StandardInputEncoding=Utf8;
            psi.ArgumentList.Add(job??"--preview-worker");
            psi.Environment["PYTHONUTF8"]="1";
            psi.Environment["PYTHONIOENCODING"]="utf-8";
            process=Process.Start(psi)??throw new InvalidOperationException("无法启动本地布点引擎。");
            stderr=process.StandardError.ReadToEndAsync();
        }
        private void Kill()
        {
            try { if(!process.HasExited)process.Kill(entireProcessTree:true); }
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                try { if(!process.HasExited)process.Kill(); } catch { }
            }
        }
        public async Task<int> Execute(string job,IProgress<Update> progress,CancellationToken cancel)
        {
            using var registration=cancel.Register(Kill);
            if(interactive)await process.StandardInput.WriteLineAsync(job).ConfigureAwait(false);
            while(await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                if(interactive&&line=="preview-done")return 0;
                if(!line.StartsWith('{'))continue;
                try
                {
                    var update=JsonSerializer.Deserialize<Update>(line,Json);
                    if(update!=null&&!cancel.IsCancellationRequested)progress.Report(update);
                }
                catch(JsonException){ }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(interactive)throw new EndOfStreamException("预览进程已退出。");
            if(!File.Exists(Path.Combine(Path.GetDirectoryName(job)!,"result.json")))
            {
                var log=(await stderr.ConfigureAwait(false)).Trim();
                throw new InvalidDataException($"引擎未返回结果（退出码 {process.ExitCode}）。"+
                    (log.Length>0?Environment.NewLine+log.Substring(Math.Max(log.Length-800,0)):""));
            }
            return process.ExitCode;
        }
        public void Dispose()
        {
            Kill();
            process.Dispose();
        }
    }

    // A running command owns its process exclusively. Only an idle worker
    // can be reused or expired, so cancellation cannot kill a later request.
    private sealed class IdlePreview
    {
        private readonly Worker worker;
        private readonly System.Threading.Timer expiry;
        public IdlePreview(Worker worker)
        {
            this.worker=worker;
            expiry=new(_=>{
                if(Interlocked.CompareExchange(ref idle,null,this)==this)Take().Dispose();
            },null,30000,Timeout.Infinite);
        }
        public Worker Take(){expiry.Dispose();return worker;}
    }
    private static IdlePreview? idle;
    public static void ClosePreview()=>Interlocked.Exchange(ref idle,null)?.Take().Dispose();

    private static async Task<int> Execute(string exe,string job,bool interactive,IProgress<Update> progress,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(interactive)
        {
            var worker=Interlocked.Exchange(ref idle,null)?.Take()??new Worker(exe,null);
            try
            {
                await worker.Execute(job,progress,cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                Interlocked.Exchange(ref idle,new IdlePreview(worker))?.Take().Dispose();
                return 0;
            }
            catch(IOException)
            {
                // A broken pipe or an older engine can still use one-shot mode.
                worker.Dispose();
                cancel.ThrowIfCancellationRequested();
            }
            catch
            {
                worker.Dispose();
                throw;
            }
        }
        else ClosePreview();
        using var single=new Worker(exe,job);
        return await single.Execute(job,progress,cancel).ConfigureAwait(false);
    }

    public static async Task<Reply> Run(Request request, IProgress<Update> progress, CancellationToken cancel)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "engine", "mesh.exe");
        if (!File.Exists(exe))
            throw new FileNotFoundException("找不到 engine\\mesh.exe。请完整解压软件，保留与织点程序同级的 engine 文件夹。");

        var temp = Directory.CreateTempSubdirectory("PointStudio-");
        try
        {
            var job = Path.Combine(temp.FullName, "request.json");
            var output = Path.Combine(temp.FullName, "result.json");
            // Large scans and batches contain meshes for the entire project.
            // Stream UTF-8 directly and close the job before starting the worker.
            await using (var stream = new FileStream(job, FileMode.Create, FileAccess.Write, FileShare.None, 16384, true))
                await JsonSerializer.SerializeAsync(stream, request, Json, cancel).ConfigureAwait(false);
            bool interactive=request.InteractivePreview&&(request.Action is "preview" or "identify");
            int exitCode=await Execute(exe,job,interactive,progress,cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            Reply? reply;
            await using (var stream = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, true))
                reply = await JsonSerializer.DeserializeAsync<Reply>(stream, Json, cancel).ConfigureAwait(false);
            if (reply == null || !reply.Ok || exitCode != 0)
                throw new InvalidDataException(reply?.Error ?? reply?.Message ?? "处理工程失败，请检查源文件和布点设置。");
            if(interactive&&request.Action=="preview")
            {
                if(reply.Mesh==null)throw new InvalidDataException("引擎未返回预览网格。");
                // Only unmarked artwork needs to outlive the request. The
                // project session owns the files, not the active bitmap.
                string? Keep(string? path,string name)
                {
                    if(path==null)return null;
                    string output=Path.Combine(request.Session,Path.GetRandomFileName());
                    File.Move(Path.Combine(temp.FullName,name),output);
                    return output;
                }
                reply.Artwork=Keep(reply.Artwork,"artwork.png");
                reply.Filtered=Keep(reply.Filtered,"filtered.png");
            }
            return reply;
        }
        finally
        {
            // Only the unique, per-request scratch directory belongs to this invocation.
            try { temp.Delete(recursive:true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
