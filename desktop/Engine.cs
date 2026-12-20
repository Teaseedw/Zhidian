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
    public int Keys { get; set; }
    public bool Safe { get; set; }
    [JsonIgnore] public bool MarkedForUnlock { get; set; }
    [JsonIgnore] public bool GlueConfirmed { get; set; }
    public bool Glued { get; set; }
    public bool CanUnlock { get; set; }
    public int PaintSize { get; set; } = -1;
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

internal sealed class MeshData
{
    public double[][] Points {get;set;}=[];
    public int[][] Triangles {get;set;}=[];
    public int Width {get;set;}
    public int Height {get;set;}
    public int AlphaThreshold {get;set;}
    public MeshData Clone()=>new(){
        Width=Width, Height=Height, AlphaThreshold=AlphaThreshold,
        Points=Array.ConvertAll(Points,p=>(double[])p.Clone()),
        Triangles=Array.ConvertAll(Triangles,t=>(int[])t.Clone())};
}

internal record Request(string Action, string Source, string? Dest, string[] Ids,
    string Session, string Category="auto", Profile? Profile=null,
    Dictionary<string,LayerSetting>? LayerSettings=null, string[]? Sources=null, string? Name=null,
    Dictionary<string,MeshData>? ManualMeshes=null, bool EditOriginal=false,
    bool Remember=false, string[]? PreservedIds=null, string[]? UnlockedIds=null, string[]? ConfirmedGlueIds=null);
internal sealed record LayerSetting(Profile Profile,string Category);
internal sealed class LayerResult
{
    public string Id { get; set; }="";
    public string Scope { get; set; }="";
    public string Category { get; set; }="";
    public string Status { get; set; }="";
    public int? Points { get; set; }
    public string? Error { get; set; }
}
internal record Update(int Done, int Total, string? Message);
internal sealed class Reply
{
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
    public string? Preview { get; set; }
    [JsonIgnore] public Bitmap? Image { get; set; }
}

internal static class Engine
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly UTF8Encoding Utf8 = new(false);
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
            await File.WriteAllTextAsync(job, JsonSerializer.Serialize(request, Json), Utf8, cancel);
            var psi = new ProcessStartInfo(exe) {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            psi.ArgumentList.Add(job);
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            using var process = new Process { StartInfo=psi };
            if (!process.Start()) throw new InvalidOperationException("无法启动本地布点引擎。");
            using var registration = cancel.Register(() => {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }
            });
            var stderr = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is string line)
            {
                if (!line.StartsWith('{')) continue;
                try
                {
                    var update = JsonSerializer.Deserialize<Update>(line, Json);
                    if (update != null && !cancel.IsCancellationRequested) progress.Report(update);
                }
                catch (JsonException) { }
            }
            await process.WaitForExitAsync();
            var log = (await stderr).Trim();
            cancel.ThrowIfCancellationRequested();
            if (!File.Exists(output))
                throw new InvalidDataException($"引擎未返回结果（退出码 {process.ExitCode}）。" +
                    (log.Length > 0 ? Environment.NewLine + log.Substring(Math.Max(log.Length - 800, 0)) : ""));
            var reply = JsonSerializer.Deserialize<Reply>(await File.ReadAllTextAsync(output, Utf8, cancel), Json);
            if (reply == null || !reply.Ok || process.ExitCode != 0)
                throw new InvalidDataException(reply?.Error ?? reply?.Message ?? "处理工程失败，请检查源文件和布点设置。");
            if (request.Action == "preview")
            {
                if (!File.Exists(reply.Preview)) throw new InvalidDataException("未收到预览图。");
                using var source = new Bitmap(reply.Preview);
                reply.Image = new Bitmap(source);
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
