namespace PointStudio;

internal sealed partial class Studio
{
    private static string LocalFile(string name)=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian-EN",name);
    private static string DefaultFile=>LocalFile("desktop-defaults.json");
    private static string LastFile=>LocalFile("desktop-last.json");
    private sealed record LastSettings(string Category,string ProfileJson);
    private LastSettings? atStartup;
    private LastSettings SnapshotSettings()=>new(Types[category.SelectedIndex],profile.AsJson());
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
                atStartup=SnapshotSettings();
                return;
            }
            catch(Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                Inform("Unable to load last settings. Defaults applied.");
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
            MessageBox.Show("Could not remember settings.\r\n"+ex.Message,"Zhidian",MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
                MessageBox.Show(this,"Unable to load your defaults. Using Chazi.\r\n"+ex.Message,
                    "Defaults",MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
            Inform("Defaults saved. Reset restores these settings. Zhidian also remembers your settings on exit.");
        }
        catch(Exception ex){Fail("Could not save defaults."+ex.Message);}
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
        "1   Read the tips under Settings → Advanced.\r\n\r\n"+
        "2   Open a CMO3, select one layer and click Preview to check spacing.\r\n\r\n"+
        "3   Click Mesh remaining, inspect the results, then save.\r\n\r\n"+
        "Zhidian is free and open source. Paid copies come from unofficial sources.\r\n"+
        "By Chazi (茶籽qnq)\r\n"+
        "QQ group   566951963\r\n"+
        "Thanks to @水沝_淼\r\n"+
        "Inspired by AutoPointStandalone",
        "Zhidian · Quick start",MessageBoxButtons.OK,MessageBoxIcon.Information);
}
