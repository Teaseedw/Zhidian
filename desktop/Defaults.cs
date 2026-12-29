namespace PointStudio;

internal sealed partial class Studio
{
    private static string LocalFile(string name)=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian",name);
    private static string DefaultFile=>LocalFile("desktop-defaults.json");
    private static string LastFile=>LocalFile("desktop-last.json");
    private sealed record LastSettings(string Category,string ProfileJson,string? BeforePreset=null);
    private LastSettings? atStartup;
    private LastSettings SnapshotSettings()=>new(Types[categoryPicker.Index],profile.AsJson(),categoryPicker.Baseline?.AsJson());
    private void ResumeSettings()
    {
        if(File.Exists(LastFile))
        {
            try
            {
                if(new FileInfo(LastFile).Length>8*1024*1024)throw new InvalidDataException();
                var last=System.Text.Json.JsonSerializer.Deserialize<LastSettings>(File.ReadAllText(LastFile))
                    ?? throw new InvalidDataException();
                var value=Profile.Parse(last.ProfileJson);
                UseProfile(value);
                category.SelectedIndex=Math.Max(0,Array.IndexOf(Types,last.Category));
                if(last.BeforePreset!=null)categoryPicker.Apply(value,Profile.Parse(last.BeforePreset));
                atStartup=SnapshotSettings();
                return;
            }
            catch(Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                Inform("上次的参数无法读取，已改用默认设置。");
            }
        }
        RestoreDefaults();
        atStartup=SnapshotSettings();
    }
    private void SaveLastSettings()
    {
        if(smoke || atStartup==null)return;
        string temp=LocalFile(Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            // Reading Value also commits a number typed immediately before closing.
            CopyQuickSettings();
            var last=SnapshotSettings();
            if(last==atStartup)return;
            Profile.Parse(last.ProfileJson);
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            File.WriteAllText(temp,System.Text.Json.JsonSerializer.Serialize(last));
            File.Move(temp,LastFile,true);
        }
        catch(Exception ex)
        {
            MessageBox.Show("未能记住本次布点参数。\\r\\n"+ex.Message,"织点",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally {try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    private void RestoreDefaults()
    {
        if(!smoke && File.Exists(DefaultFile))
        {
            try { UseProfile(Profile.Read(DefaultFile)); return; }
            catch(Exception ex)
            {
                MessageBox.Show(this,"无法读取个人默认设置，将使用茶籽默认配置。\r\n"+ex.Message,
                    "默认设置",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }
        LoadPreset("chazi.json");
    }
    private void EditDefaults()
    {
        using var dialog=new ProfileEditor(profile,"auto",true);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string temp=LocalFile(Guid.NewGuid().ToString("N")+".json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            dialog.Edited.Write(temp);
            var saved=Profile.Read(temp);
            File.Move(temp,DefaultFile,true);
            UseProfile(saved);
            Inform("已保存默认设置。点击「重置」可恢复这组参数。下次启动将继续使用关闭前的设置。");
        }
        catch(Exception ex){Fail("保存默认设置失败。"+ex.Message);}
        finally {try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    private void FirstLaunch()
    {
        var marker=LocalFile("desktop-intro-seen");
        if(File.Exists(marker))return;
        ShowIntroduction();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker,"1");
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
    private void ShowIntroduction()=>MessageBox.Show(this,
        "1　先看「配置 → 高级参数」里的参数说明。\r\n\r\n"+
        "2　打开工程，选一层，点「预览当前层」检查疏密。\r\n\r\n"+
        "3　满意后点「一键布点剩余」处理整模待布层，检查后再保存。\r\n\r\n"+
        "本软件完全免费、开源。如果你是付费购买，则为非官方渠道，请注意甄别风险。\r\n"+
        "作者　茶籽qnq（全平台同名）\r\n"+
        "QQ群　566951963\r\n"+
        "代码贡献　jiangxiaoyu1224\r\n"+
        "感谢开源　@水沝_淼\r\n"+
        "参考项目　AutoPointStandalone",
        "织点 · 快速入门",MessageBoxButtons.OK,MessageBoxIcon.Information);
}
