namespace PointStudio;

internal sealed partial class Studio
{
    private static string LocalFile(string name)=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian",name);
    private static string DefaultFile=>LocalFile("desktop-defaults.json");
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
            Inform("已保存默认设置。下次启动和点击「重置」时将使用这些参数。");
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
        "3　满意后点「一键布点剩余」处理整模待布层，检查后再保存。",
        "织点 · 快速入门",MessageBoxButtons.OK,MessageBoxIcon.Information);
}
