using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PointStudio;

internal sealed record RecoveryLayer(string Id,MeshData Mesh,bool Manual,string? Category=null,
    Dictionary<string,int[][]>? EdgeRoles=null);
internal sealed record RecoverySnapshot(int Version,string Source,long Length,DateTime Modified,
    DateTime SavedUtc,RecoveryLayer[] Layers);

// One writer and one committed snapshot per project path. The executable
// directory is stable even when a shortcut sets a different working directory.
internal sealed class MeshRecovery:IDisposable
{
    private const int Version=1;
    private static readonly JsonSerializerOptions Json=new(){DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
    private readonly Mutex lease;
    public static string Folder=>Path.Combine(AppContext.BaseDirectory,"Recovery");
    private readonly string file,temp;
    private string? legacyFile;
    public bool HasLegacyFile=>legacyFile!=null;
    public string Source {get;}

    public MeshRecovery(string folder,string source)
    {
        Source=Path.GetFullPath(source);
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Source.ToUpperInvariant())));
        file=Path.Combine(folder,key+".json");
        temp=file+".tmp";
        // Keep the named handle alive until this window releases the project.
        lease=new Mutex(false,"Zhidian-Recovery-"+key,out bool first);
        if(!first)
        {
            lease.Dispose();
            throw new IOException("Another window is saving recovery data for this project.");
        }
    }

    public void Dispose()=>lease.Dispose();

    public void Write((long Length,DateTime Modified) stamp,RecoveryLayer[] layers)
    {
        if(layers.Length==0){Clear();return;}
        var snapshot=new RecoverySnapshot(Version,Source,stamp.Length,stamp.Modified,DateTime.UtcNow,layers);
        ValidateLayers(layers);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,snapshot,Json);
                stream.Flush(true);
            }
            File.Move(temp,file,true);
            ClearLegacy();
        }
        finally
        {
            if(File.Exists(temp))File.Delete(temp);
        }
    }

    private void ClearLegacy()
    {
        if(legacyFile==null)return;
        File.Delete(legacyFile+".tmp");
        File.Delete(legacyFile);
        legacyFile=null;
    }

    public void Clear()
    {
        if(Directory.Exists(Path.GetDirectoryName(file)))
        {
            File.Delete(temp);
            File.Delete(file);
        }
        ClearLegacy();
    }

    public RecoverySnapshot? Read((long Length,DateTime Modified) stamp,string? legacyFolder=null)
    {
        // Only consult the old location when there is no committed local file.
        // Leave it untouched until the user restores or discards this snapshot.
        legacyFile=null;
        if(!File.Exists(file)&&legacyFolder!=null)
        {
            var previous=Path.Combine(legacyFolder,Path.GetFileName(file));
            if(!StringComparer.OrdinalIgnoreCase.Equals(previous,file)&&
                (File.Exists(previous)||File.Exists(previous+".tmp")))legacyFile=previous;
        }
        string target=legacyFile??file;
        string pending=target+".tmp";
        bool committed=File.Exists(target);
        if(!committed&&!File.Exists(pending))return null;
        RecoverySnapshot? data;
        using(var input=File.OpenRead(committed?target:pending))
            data=JsonSerializer.Deserialize<RecoverySnapshot>(input,Json);
        if(data==null||data.Version!=Version||data.Layers is not { Length:>0 })
            throw new InvalidDataException("Invalid or incompatible recovery file.");
        if(!StringComparer.OrdinalIgnoreCase.Equals(Source,data.Source)||
            stamp.Length!=data.Length||stamp.Modified!=data.Modified)
            throw new InvalidDataException("The source changed since the last recovery save.");
        ValidateLayers(data.Layers);
        if(legacyFile!=null)return data;
        if(!committed)File.Move(temp,file);
        else if(File.Exists(temp))File.Delete(temp);
        return data;
    }

    private static void ValidateLayers(RecoveryLayer[] layers)
    {
        var seen=new HashSet<string>();
        foreach(var layer in layers)
        {
            if(layer==null||string.IsNullOrEmpty(layer.Id)||!seen.Add(layer.Id)||!Valid(layer))
                throw new InvalidDataException("Incomplete mesh recovery data.");
        }
    }

    private static bool Valid(RecoveryLayer layer)
    {
        var m=layer.Mesh;
        if(m==null||m.Segments!=null||m.RemovedSegments!=null||m.Width<=0||m.Height<=0||
           m.AlphaThreshold is <0 or >254||m.Points is not { Length:>=3 and <=32767 }||
           m.Triangles is not { Length:>0 })return false;
        foreach(var p in m.Points)
            if(p is not { Length:2 }||!double.IsFinite(p[0])||!double.IsFinite(p[1]))return false;
        bool Index(int i)=>(uint)i<(uint)m.Points.Length;
        foreach(var f in m.Triangles)
            if(f is not { Length:3 }||!Index(f[0])||!Index(f[1])||!Index(f[2])||
                f[0]==f[1]||f[1]==f[2]||f[2]==f[0])return false;
        if(layer.EdgeRoles!=null)
            foreach(var group in layer.EdgeRoles.Values)
                if(group==null||group.Any(e=>e is not { Length:2 }||!Index(e[0])||!Index(e[1])))return false;
        return true;
    }
}
