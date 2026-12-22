using System.Text.Json;

namespace PointStudio;

internal enum MeshAction
{
    Move, Lasso, Add, Draw, Connect, DeletePoint, DeleteEdge, Flip,
    DeleteSelected, Undo, Redo, AltRedo, Fit, AltFit, Snap, Mirror, Lock, Remesh
}

internal static class Hotkeys
{
    private sealed record Command(string Id, string Label, Keys Default, ToolStripMenuItem? Menu=null);
    private static readonly List<Command> main=[];
    private static readonly Dictionary<MeshAction,Command> editor=new(){
        [MeshAction.Move]=new("mesh.move","移点",Keys.V),
        [MeshAction.Lasso]=new("mesh.box","圈选",Keys.B),
        [MeshAction.Add]=new("mesh.add","加点",Keys.A),
        [MeshAction.Draw]=new("mesh.draw","连续加点",Keys.P),
        [MeshAction.Connect]=new("mesh.connect","连续连线",Keys.L),
        [MeshAction.DeletePoint]=new("mesh.remove","删点",Keys.D),
        [MeshAction.DeleteEdge]=new("mesh.erase","删边",Keys.X),
        [MeshAction.Flip]=new("mesh.flip","换边",Keys.F),
        [MeshAction.DeleteSelected]=new("mesh.delete","删除选中的顶点",Keys.Delete),
        [MeshAction.Undo]=new("mesh.undo","撤销",Keys.Control|Keys.Z),
        [MeshAction.Redo]=new("mesh.redo","重做",Keys.Control|Keys.Y),
        [MeshAction.AltRedo]=new("mesh.altredo","重做（备用）",Keys.Control|Keys.Shift|Keys.Z),
        [MeshAction.Fit]=new("mesh.fit","适配画布",Keys.D0),
        [MeshAction.AltFit]=new("mesh.altfit","适配画布（备用）",Keys.NumPad0),
        [MeshAction.Snap]=new("mesh.snap","自动吸附",Keys.S),
        [MeshAction.Mirror]=new("mesh.mirror","切换镜像方向",Keys.M),
        [MeshAction.Lock]=new("mesh.lock","锁定或解锁选点",Keys.K),
        [MeshAction.Remesh]=new("mesh.remesh","局部密度",Keys.R)
    };
    private static readonly string file=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian","hotkeys.json");
    private static readonly Dictionary<string,Keys> saved=Read();
    private static Dictionary<string,Keys> Read()
    {
        try
        {
            if(File.Exists(file))
                return JsonSerializer.Deserialize<Dictionary<string,Keys>>(File.ReadAllText(file))??new();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }
    private static bool Allowed(Keys keys,bool mesh)
    {
        var code=keys&Keys.KeyCode;
        if((keys&~(Keys.KeyCode|Keys.Control|Keys.Alt|Keys.Shift))!=0) return false;
        if(code is >=Keys.F1 and <=Keys.F24)
            return keys!=(Keys.Alt|Keys.F4);
        if(mesh && code==Keys.Delete)return keys!=(Keys.Control|Keys.Alt|Keys.Delete);
        if(code is not (>=Keys.A and <=Keys.Z or >=Keys.D0 and <=Keys.D9 or >=Keys.NumPad0 and <=Keys.NumPad9))return false;
        if(!mesh)
        {
            if(!keys.HasFlag(Keys.Control) && !keys.HasFlag(Keys.Alt))return false;
            if((keys&Keys.Modifiers)==Keys.Alt && code is Keys.F or Keys.L or Keys.V or Keys.P or Keys.H)return false;
            if((keys&Keys.Modifiers)==Keys.Control && code is Keys.X or Keys.C or Keys.V or Keys.Z or Keys.Y or Keys.A)return false;
        }
        return true;
    }
    private static Keys Get(Command item)
    {
        bool mesh=item.Menu==null;
        var val=saved.GetValueOrDefault(item.Id,item.Default);
        return val==Keys.None || Allowed(val,mesh) ? val : item.Default;
    }
    public static void Register(ToolStripMenuItem item,Keys keys)
    {
        if(item.Text=="退出织点" || item.ShortcutKeyDisplayString=="Alt+F4")return;
        string name=item.Text??"";
        string id=name.StartsWith("打开",StringComparison.Ordinal)?"open":name;
        // Keep shortcuts assigned before the staging and save actions were separated.
        id=id switch {"布点勾选层"=>"批量布点，暂不保存","一键布点剩余图层"=>"一键布点剩余图层并保存…",_=>id};
        var command=new Command("main."+id,name,keys,item);
        item.ShortcutKeyDisplayString="";
        var key=Get(command);
        item.ShortcutKeys=main.Any(c=>c.Menu!.ShortcutKeys==key) ? Keys.None : key;
        main.Add(command);
        item.Disposed+=(_,_)=>main.Remove(command);
    }
    public static string Label(Keys key) => key==Keys.None?"未设置":new KeysConverter().ConvertToString(key)??key.ToString();
    public static string EditorCaption(MeshAction action,string? title=null)
    {
        var command=editor[action];
        var key=Get(command);
        title??=command.Label;
        return key==Keys.None?title:title+" "+Label(key);
    }
    public static string EditorLabel(MeshAction action)=>Label(Get(editor[action]));
    public static MeshAction? EditorAction(Keys key)
    {
        foreach(var (action,command) in editor)
            if(key!=Keys.None&&Get(command)==key)return action;
        return null;
    }

    public static void Configure(Form owner)
    {
        using var dlg=new ShortcutDialog();
        dlg.ShowDialog(owner);
    }

    private sealed class ShortcutDialog:Form
    {
        readonly Command[] commands=main.Concat(editor.Values).ToArray();
        readonly ListView list=new(){View=View.Details,MultiSelect=false,FullRowSelect=true,HideSelection=false,
            HeaderStyle=ColumnHeaderStyle.Nonclickable,Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle};
        readonly Label info=new(){AutoSize=false,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
        readonly Keys[] values;
        int recording=-1;
        int Selected=>list.SelectedIndices.Count==0?-1:list.SelectedIndices[0];

        public ShortcutDialog()
        {
            Text="快捷键设置";
            StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;
            Font=Ui.Font();
            ForeColor=Ui.Ink;
            BackColor=Ui.Panel;
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScaleDimensions=new SizeF(96,96);
            ClientSize=new Size(670,510);
            MinimumSize=new Size(615,365);
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,Padding=new Padding(14)};
            layout.ColumnStyles.Add(new(SizeType.Percent,100));
            layout.RowStyles.Add(new(SizeType.Percent,100));
            layout.RowStyles.Add(new(SizeType.Absolute,55));
            layout.RowStyles.Add(new(SizeType.Absolute,44));
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,FlowDirection=FlowDirection.RightToLeft};
            ActionButton Btn(string name,Action action,bool primary=false)
            {
                var button=primary?new ActionButton(name,Tone.Primary):new ActionButton(name);
                button.Size=new Size(98,33);
                button.Click+=(_,_)=>action();
                buttons.Controls.Add(button);
                return button;
            }
            Btn("保存",Commit,true);
            CancelButton=Btn("取消",Close);
            Btn("恢复全部默认",()=>{for(int i=0;i<values!.Length;i++) Assign(i,commands[i].Default);Hint();});
            Btn("清除",()=>{if(Selected>=0)Assign(Selected,Keys.None);Hint();});
            Btn("录入按键",Record);
            list.Columns.Add("窗口",106);
            list.Columns.Add("操作",292);
            list.Columns.Add("快捷键",192);
            values=commands.Select(c=>c.Menu?.ShortcutKeys??Get(c)).ToArray();
            for(int i=0;i<commands.Length;i++)
            {
                var c=commands[i];
                list.Items.Add(new ListViewItem(new[]{c.Menu==null?"网格编辑":"主窗口",c.Label,Label(values[i])}));
            }
            list.DoubleClick+=(_,_)=>Record();
            list.SelectedIndexChanged+=(_,_)=>Hint();
            Deactivate+=(_,_)=>Hint();
            layout.Controls.Add(list,0,0);
            layout.Controls.Add(info,0,1);
            layout.Controls.Add(buttons,0,2);
            Controls.Add(layout);
            list.Items[0].Selected=true;
            Hint();
        }
        void Hint(string? msg=null,bool error=false)
        {
            recording=-1;
            info.ForeColor=error?Color.Firebrick:Ui.Dim;
            info.Text=msg??"双击操作后按下新组合。主窗口支持功能键或 Ctrl / Alt 搭配字母、数字。\r\n网格编辑还支持单键。Esc 和按住空格查看原画保留。";
        }
        void Assign(int i,Keys key)
        {
            values[i]=key;
            list.Items[i].SubItems[2].Text=Label(key);
        }
        void Record()
        {
            if(Selected<0)return;
            recording=Selected;
            info.ForeColor=Ui.Teal;
            info.Text="请按下「"+commands[recording].Label+"」的新快捷键，Esc 取消录入。";
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key)
        {
            int i=recording;
            if(i<0)return base.ProcessCmdKey(ref msg,key);
            var code=key&Keys.KeyCode;
            if(code is Keys.Menu or Keys.ShiftKey or Keys.ControlKey)return true;
            if(code==Keys.Escape){Hint();return true;}
            if(!Allowed(key,commands[i].Menu==null))
            {
                Hint("该按键受保留或可能影响输入，请重新录入其他组合。",true);
                return true;
            }
            int conflict=Array.FindIndex(commands,c=>c!=commands[i]&&(c.Menu==null)==(commands[i].Menu==null)
                && values[Array.IndexOf(commands,c)]==key);
            if(conflict>=0)Hint(Label(key)+" 已用于「"+commands[conflict].Label+"」。先清除原绑定或更换按键。",true);
            else {Assign(i,key);Hint();}
            return true;
        }
        void Commit()
        {
            if(recording>=0){Hint();return;}
            var next=new Dictionary<string,Keys>(saved);
            for(int i=0;i<commands.Length;i++)next[commands[i].Id]=values[i];
            var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(tmp,JsonSerializer.Serialize(next));
                File.Move(tmp,file,true);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                Hint("无法保存快捷键。"+ex.Message,true);
                return;
            }
            saved.Clear();
            foreach(var entry in next)saved.Add(entry.Key,entry.Value);
            foreach(var c in main)c.Menu!.ShortcutKeys=Keys.None;
            foreach(var c in main)c.Menu!.ShortcutKeys=Get(c);
            DialogResult=DialogResult.OK;
        }
    }
}
