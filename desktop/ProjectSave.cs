namespace PointStudio;

internal sealed class SaveChoice : DeskDialog
{
    private readonly CheckBox backup;
    public bool KeepBackup=>backup.Checked;
    private static readonly string preference=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian-EN","backup.txt");
    public static void Remember(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
            File.WriteAllText(preference,enabled?"1":"0");
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    public SaveChoice(string file,string scope):base("Save project",536,245)
    {
        LabelAt(scope,20,12,496,32,10,true);
        LabelAt(Path.GetFileName(file),20,45,492,26).AutoEllipsis=true;
        LabelAt("Overwrite replaces the original. Without a backup you cannot restore it here.\r\nSave as creates a separate copy.",20,77,496,55);
        backup=Place(new CheckBox{Text="Back up before overwriting (remember)"},20,136,492,32);
        try{backup.Checked=File.Exists(preference)&&File.ReadAllText(preference)=="1";}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        var copy=Place(new ActionButton("Save as…",Tone.Primary){DialogResult=DialogResult.No},275,188,125,36);
        Place(new ActionButton("Overwrite",Tone.Dark){DialogResult=DialogResult.Yes},132,188,132,36);
        CancelButton=Place(new ActionButton("Cancel"){DialogResult=DialogResult.Cancel},411,188,101,36);
        AcceptButton=copy;
    }
}

// The engine only writes a fresh file. Replace the original only after its
// verified result has returned and the source has been checked again.
internal sealed class ProjectWrite : IDisposable
{
    private readonly string source;
    private readonly byte[]? fingerprint;
    private readonly string? stage;
    public string Target { get; }
    public string Output => stage??Target;
    public string? Backup {get;private set;}
    public bool InPlace=>stage!=null;
    private static byte[] Digest(string path)
    {
        using var file=File.OpenRead(path);
        return System.Security.Cryptography.SHA256.HashData(file);
    }
    public ProjectWrite(string input,string target)
    {
        source=Path.GetFullPath(input);
        Target=Path.GetFullPath(target);
        if(!Path.GetExtension(Target).Equals(".cmo3",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Select a .cmo3 file.");
        if(!StringComparer.OrdinalIgnoreCase.Equals(source,Target))
        {
            if(File.Exists(Target))throw new IOException("Choose a new filename.");
            return;
        }
        if((File.GetAttributes(source)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))!=0)
            throw new IOException("Read-only file or link. Use Save as.");
        fingerprint=Digest(source);
        stage=Path.Combine(Path.GetDirectoryName(source)!,".weave-"+Guid.NewGuid().ToString("N")+".cmo3");
    }
    public string? Commit(string? report,bool keepBackup=false)
    {
        if(!File.Exists(Output)||new FileInfo(Output).Length==0)throw new IOException("Missing output.");
        if(stage==null)return report;
        if(!Digest(source).SequenceEqual(fingerprint!))
            throw new IOException("Source changed. Reopen it or use Save as.");
        var stem=Path.Combine(Path.GetDirectoryName(source)!,Path.GetFileNameWithoutExtension(source));
        var stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var bak=keepBackup?stem+"_backup_"+stamp+".cmo3":null;
        if(File.Exists(bak))throw new IOException("Backup name already exists. Retry.");
        File.Replace(stage,source,bak);
        Backup=bak;
        if(!string.IsNullOrEmpty(report)&&File.Exists(report))
        {
            var log=stem+"_check_"+stamp+".html";
            try
            {
                var html=File.ReadAllText(report);
                File.WriteAllText(report,html.Replace(Path.GetFileName(stage),System.Net.WebUtility.HtmlEncode(Path.GetFileName(source))));
                File.Move(report,log);
                return log;
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        return report;
    }
    public void Dispose()
    {
        if(stage==null)return;
        try{File.Delete(stage);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

internal sealed partial class Studio
{

    private bool CanSaveMasks=>false;
    private bool PendingMasks=>false;
    private bool CanSaveCurrent()=>job==null&&meshEditor==null&&source!=""&&(unsaved.Count>0||completed.Count>0||CanSaveMasks);
    private Task SaveCurrent(bool saveCopy)=>SaveAs(unsaved.Count==0&&completed.Count==0,saveCopy);
    private async Task SaveAs(bool masksOnly=false,bool copy=false)
    {
        if(!CanSaveCurrent()||(masksOnly&&!CanSaveMasks))return;
        var selected=masksOnly?Array.Empty<string>():all.Where(it=>unsaved.Contains(it.Id)||completed.ContainsKey(it.Id)).Select(it=>it.Id).ToArray();
        if(!masksOnly&&selected.Length==0)return;
        var scope=masksOnly?"Save clipping masks only":$"Save {selected.Length} staged meshes";
        bool keepBackup=false;
        if(!copy&&Path.GetExtension(source).Equals(".cmo3",StringComparison.OrdinalIgnoreCase))
        {
            using var prompt=new SaveChoice(source,scope);
            var answer=prompt.ShowDialog(this);
            if(answer is not (DialogResult.Yes or DialogResult.No))return;
            copy=answer==DialogResult.No;
            keepBackup=prompt.KeepBackup;
        }
        else copy=true;
        string destination=source;
        if(copy)
        {
            var folder=Path.GetDirectoryName(source)!;
            var stem=Path.GetFileNameWithoutExtension(source)+(masksOnly?"_masks":"_Zhidian");
            string name=stem+".cmo3";
            for(int i=2;File.Exists(Path.Combine(folder,name));i++)name=stem+"_"+i+".cmo3";
            using var dialog=new SaveFileDialog{Title=scope+" · Save as",Filter="Cubism project (*.cmo3)|*.cmo3",DefaultExt="cmo3",AddExtension=true,FileName=name,InitialDirectory=folder,OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            destination=Path.GetFullPath(dialog.FileName);
            if(StringComparer.OrdinalIgnoreCase.Equals(source,destination)||File.Exists(destination)){Fail("Choose a new filename or use Overwrite.");return;}
        }
        try
        {
            using var writer=new ProjectWrite(source,destination);
            var result=await RunTask(RequestFor(masksOnly?"masks":"save",selected,writer.Output,true),scope+"…");
            if(result==null||closeRequested)return;
            if(writer.InPlace&&sourceStamp!=Stamp(source)){Fail("Source changed. Reopen it.");return;}
            reportPath=writer.Commit(result.Report,keepBackup);
            if(writer.InPlace)
            {
                SaveChoice.Remember(keepBackup);
                sourceStamp=Stamp(source);
                if(result.CompletedMeshes is { } saved)
                    foreach(var layer in all)
                        if(saved.TryGetValue(layer.Id,out var mesh))
                        {
                            layer.SourceMesh=mesh;
                            layer.Points=mesh.Points.Length;
                            if(layer.Points!=4)layer.Default=false;
                        }
                budget.Text=$"Current {result.Total:N0} pts  ·  {all.Count(it=>!it.Safe):N0} locked";
                
            }
            
            if(!masksOnly)
            {
                RecordResults(result);
                await SaveRecovery();
                if(closeRequested)return;
            }
            if(writer.InPlace&&layers.Current is Layer active&&result.CompletedMeshes?.ContainsKey(active.Id)==true)
                ShowOriginal();
            Inform($"Saved {result.Total:N0} pts · {Path.GetFileName(destination)}");
            UpdateControls();
            var text=(result.Message??"Saved")+"\r\n\r\n"+destination;
            text+=writer.InPlace?writer.Backup==null?"\r\nOverwritten without backup.":"\r\nBackup saved to\r\n"+writer.Backup:"\r\nThis window still shows the original.";
            if(unsaved.Count>0)text+=$"\r\n{unsaved.Count} layers still have unsaved changes.";
            var report=File.Exists(reportPath);
            if(report)text+="\r\nOpen the report?";
            if(MessageBox.Show(this,text,writer.InPlace?"Saved project":"Copy saved",report?MessageBoxButtons.YesNo:MessageBoxButtons.OK,MessageBoxIcon.Information)==DialogResult.Yes)OpenReport();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {Fail("Save failed."+ex.Message);}
    }
}
