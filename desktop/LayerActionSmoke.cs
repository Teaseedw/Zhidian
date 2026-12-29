namespace PointStudio;

internal sealed partial class Studio
{
    // CLI smoke mode exercises exactly the same state changes as the menu.
    private async Task TestLayerActions(Layer chosen,string output)
    {
        if(CanRestoreLayer(all.FirstOrDefault(x=>!x.Safe),true))throw new InvalidDataException("受保护层不可重置");
        string dir=Directory.CreateTempSubdirectory("Zhidian-test-").FullName;
        var baseline=profile;
        var preset=baseline.Clone();
        preset.Name="丝带 / 褶边";
        preset.SetOverride("hair","density",1.23m);
        var row=LayerPreset.Save(dir,preset);
        var copy=LayerPreset.ReadAll(dir,out var errors).Single().Value;
        if(errors!=0||copy.Effective("hair","density")!=1.23m)throw new InvalidDataException("预设读写失败");
        try{LayerPreset.Save(dir,preset);throw new InvalidOperationException("允许预设重名");}
        catch(InvalidDataException){}
        category.SelectedIndex=Array.IndexOf(Types,"hair");
        categoryPicker.Apply(copy,baseline);SetProfile(copy);
        var job=RequestFor("preview",[chosen.Id]);
        if(job.Category!="hair"||job.Profile?.Effective("hair","density")!=1.23m)
            throw new InvalidDataException("图层类型或参数错误");
        using(var editor=new LayerEditor(chosen,new LayerSetting(copy,"hair"){BeforePreset=baseline}))
        {
            var one=editor.Resolve();
            if(one.Category!="hair"||one.Profile.Effective("hair","density")!=1.23m)
                throw new InvalidDataException("单层参数错误");
        }
        category.SelectedIndex=0;
        if(profile!=baseline||categoryPicker.Active)throw new InvalidDataException("原参数未恢复");
        preset.Name="新名称";
        LayerPreset.Save(dir,preset,row).Delete();
        if(LayerPreset.ReadAll(dir,out _).Count!=0)throw new InvalidDataException("预设删除失败");
        var second=all.First(x=>x!=chosen&&Pending(x)&&x.Name.Contains("刘海"));
        foreach(var x in all)x.Picked=x==chosen||x==second;
        SelectionChanged();
        await PreparePicked();
        var staged=prepared[second.Id];
        if(!CanRestoreLayer(chosen,false)||!prepared.ContainsKey(chosen.Id))
            throw new InvalidDataException("缺少布点前快照");
        await RestoreLayer(chosen,false);
        if(prepared[second.Id]!=staged||manual[chosen.Id].Restore!="source"||Pending(chosen))
            throw new InvalidDataException("单层撤回影响其他图层");
        await RestoreLayer(second,true);
        if(manual[second.Id].Points.Length!=4||Pending(second))throw new InvalidDataException("四点重置失败");
        await RestoreLayer(second,false);
        if(manual[second.Id].Points.Length!=staged.Points.Length)throw new InvalidDataException("未恢复重置前网格");
        var result=await RunTask(RequestFor("save",[chosen.Id,second.Id],Path.ChangeExtension(output,".cmo3"),true),"验证保存");
        if(result?.CompletedMeshes?.Count!=2)throw new InvalidDataException("混合保存失败");
        RecordResults(result);
        if(unsaved.Count!=0)throw new InvalidDataException("待存状态错误");
    }
}
