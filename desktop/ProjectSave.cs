namespace PointStudio;

internal sealed class SaveChoice : DeskDialog
{
    private readonly CheckBox backup;
    public bool KeepBackup=>backup.Checked;
    private static readonly string preference=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian","backup.txt");
    public static void Remember(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
            File.WriteAllText(preference,enabled?"1":"0");
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    public SaveChoice(string file,string scope):base("保存工程",536,245)
    {
        LabelAt(scope,20,12,496,32,10,true);
        LabelAt(Path.GetFileName(file),20,45,492,26).AutoEllipsis=true;
        LabelAt("覆盖将替换原工程。未勾选备份时，原文件将无法从织点恢复。\r\n另存为会创建新的 CMO3，原工程保持不变。",20,77,496,55);
        backup=Place(new CheckBox{Text="覆盖前在原目录备份（记住选择）"},20,136,492,32);
        try{backup.Checked=File.Exists(preference)&&File.ReadAllText(preference)=="1";}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        var copy=Place(new ActionButton("另存为…",Tone.Primary){DialogResult=DialogResult.No},275,188,125,36);
        Place(new ActionButton("覆盖原文件",Tone.Dark){DialogResult=DialogResult.Yes},132,188,132,36);
        CancelButton=Place(new ActionButton("取消"){DialogResult=DialogResult.Cancel},411,188,101,36);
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
            throw new IOException("请选择 .cmo3 工程。");
        if(!StringComparer.OrdinalIgnoreCase.Equals(source,Target))
        {
            if(File.Exists(Target))throw new IOException("请另选一个新文件名。");
            return;
        }
        if((File.GetAttributes(source)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))!=0)
            throw new IOException("当前工程为只读文件或链接，请选择另存为。");
        fingerprint=Digest(source);
        stage=Path.Combine(Path.GetDirectoryName(source)!,".weave-"+Guid.NewGuid().ToString("N")+".cmo3");
    }
    public string? Commit(string? report,bool keepBackup=false)
    {
        if(!File.Exists(Output)||new FileInfo(Output).Length==0)throw new IOException("未找到写入结果。");
        if(stage==null)return report;
        if(!Digest(source).SequenceEqual(fingerprint!))
            throw new IOException("原工程已被其他程序修改，已取消覆盖。请重新打开或另存为。");
        var stem=Path.Combine(Path.GetDirectoryName(source)!,Path.GetFileNameWithoutExtension(source));
        var stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var bak=keepBackup?stem+"_备份_"+stamp+".cmo3":null;
        if(File.Exists(bak))throw new IOException("备份名称已存在，请稍后重试。");
        File.Replace(stage,source,bak);
        Backup=bak;
        if(!string.IsNullOrEmpty(report)&&File.Exists(report))
        {
            var log=stem+"_检查_"+stamp+".html";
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
        var scope=masksOnly?"仅保存剪贴蒙版，保留工程原网格":$"保存已生成的 {selected.Length} 个网格";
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
            var stem=Path.GetFileNameWithoutExtension(source)+(masksOnly?"_蒙版":"_织点");
            string name=stem+".cmo3";
            for(int i=2;File.Exists(Path.Combine(folder,name));i++)name=stem+"_"+i+".cmo3";
            using var dialog=new SaveFileDialog{Title=scope+" · 另存为",Filter="Cubism 工程 (*.cmo3)|*.cmo3",DefaultExt="cmo3",AddExtension=true,FileName=name,InitialDirectory=folder,OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            destination=Path.GetFullPath(dialog.FileName);
            if(StringComparer.OrdinalIgnoreCase.Equals(source,destination)||File.Exists(destination)){Fail("另存为需要新的文件名。更新当前工程请使用「覆盖原文件」。");return;}
        }
        try
        {
            using var writer=new ProjectWrite(source,destination);
            var result=await RunTask(RequestFor(masksOnly?"masks":"save",selected,writer.Output,true),scope+"…");
            if(result==null||closeRequested)return;
            if(writer.InPlace&&sourceStamp!=Stamp(source)){Fail("原工程已改动，取消保存。请重新打开工程。");return;}
            reportPath=writer.Commit(result.Report,keepBackup);
            if(writer.InPlace)
            {
                SaveChoice.Remember(keepBackup);
                sourceStamp=Stamp(source);
                if(result.CompletedMeshes is { } saved)
                    foreach(var layer in all)
                        if(saved.TryGetValue(layer.Id,out var mesh))
                        {
                            if(layer.Unlocked)beforeAuto.Remove(layer.Id);
                            if(manual.GetValueOrDefault(layer.Id)?.Restore!="source")layer.SourceMesh=mesh;
                            layer.Points=mesh.Points.Length;
                            if(manual.GetValueOrDefault(layer.Id)?.Restore=="quad")layer.Default=true;
                            else if(layer.Points!=4)layer.Default=false;
                        }
                budget.Text=$"当前工程 {result.Total:N0} 点   ·   已保护 {all.Count(it=>!it.Safe):N0} 层";
                
            }
            
            if(!masksOnly)
            {
                RecordResults(result);
                await SaveRecovery();
                if(closeRequested)return;
            }
            if(writer.InPlace&&layers.Current is Layer active&&result.CompletedMeshes?.ContainsKey(active.Id)==true)
                ShowOriginal();
            Inform($"已保存 {result.Total:N0} 点 · {Path.GetFileName(destination)}");
            UpdateControls();
            var text=(result.Message??"保存完成")+"\r\n\r\n"+destination;
            text+=writer.InPlace?writer.Backup==null?"\r\n已覆盖原工程，未创建备份。":"\r\n备份已保留在\r\n"+writer.Backup:"\r\n当前窗口仍使用原工程。";
            if(unsaved.Count>0)text+=$"\r\n仍有 {unsaved.Count} 层修改未写入。";
            var report=File.Exists(reportPath);
            if(report)text+="\r\n要打开本次检查报告吗？";
            if(MessageBox.Show(this,text,writer.InPlace?"已保存工程":"已另存工程",report?MessageBoxButtons.YesNo:MessageBoxButtons.OK,MessageBoxIcon.Information)==DialogResult.Yes)OpenReport();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {Fail("保存失败。"+ex.Message);}
    }
}
