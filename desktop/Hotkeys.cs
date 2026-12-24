using System.Text.Json;

namespace PointStudio;

internal enum MeshAction
{
    Move, Lasso, Add, Draw, Connect, DeletePoint, DeleteEdge, Flip,
    DeleteSelected, Undo, Redo, AltRedo, Fit, AltFit, Snap, Mirror, Lock
}

internal static class Hotkeys
{
    private sealed record Command(string Id, string Label, Keys Default, ToolStripMenuItem? Menu=null);
    private static readonly List<Command> main=[];
    private static readonly Dictionary<MeshAction,Command> editor=new(){
        [MeshAction.Move]=new("mesh.move","Move",Keys.V),
        [MeshAction.Lasso]=new("mesh.box","Lasso",Keys.B),
        [MeshAction.Add]=new("mesh.add","Add",Keys.A),
        [MeshAction.Draw]=new("mesh.draw","Draw chain",Keys.P),
        [MeshAction.Connect]=new("mesh.connect","Link chain",Keys.L),
        [MeshAction.DeletePoint]=new("mesh.remove","Delete",Keys.D),
        [MeshAction.DeleteEdge]=new("mesh.erase","Erase edge",Keys.X),
        [MeshAction.Flip]=new("mesh.flip","Flip",Keys.F),
        [MeshAction.DeleteSelected]=new("mesh.delete","Delete selected vertices",Keys.Delete),
        [MeshAction.Undo]=new("mesh.undo","Undo",Keys.Control|Keys.Z),
        [MeshAction.Redo]=new("mesh.redo","Redo",Keys.Control|Keys.Y),
        [MeshAction.AltRedo]=new("mesh.altredo","Redo (alt)",Keys.Control|Keys.Shift|Keys.Z),
        [MeshAction.Fit]=new("mesh.fit","Fit",Keys.D0),
        [MeshAction.AltFit]=new("mesh.altfit","Fit (alt)",Keys.NumPad0),
        [MeshAction.Snap]=new("mesh.snap","Snap",Keys.S),
        [MeshAction.Mirror]=new("mesh.mirror","Change mirror axis",Keys.M),
        [MeshAction.Lock]=new("mesh.lock","Lock or unlock selection",Keys.K),
    };
    private static readonly string file=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Zhidian-EN","hotkeys.json");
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
        if(item.Text=="Exit" || item.ShortcutKeyDisplayString=="Alt+F4")return;
        string name=item.Text??"";
        string id=name.StartsWith("Open",StringComparison.Ordinal)?"open":name;
        // Keep shortcuts assigned before the staging and save actions were separated.
        id=id switch {"Mesh selected"=>"Mesh batch without saving","Mesh remaining"=>"Mesh remaining and save…",_=>id};
        var command=new Command("main."+id,name,keys,item);
        item.ShortcutKeyDisplayString="";
        var key=Get(command);
        item.ShortcutKeys=main.Any(c=>c.Menu!.ShortcutKeys==key) ? Keys.None : key;
        main.Add(command);
        item.Disposed+=(_,_)=>main.Remove(command);
    }
    public static string Label(Keys key) => key==Keys.None?"None":new KeysConverter().ConvertToString(key)??key.ToString();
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
            Text="Shortcuts";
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
            Btn("Save",Commit,true);
            CancelButton=Btn("Cancel",Close);
            Btn("Reset all",()=>{for(int i=0;i<values!.Length;i++) Assign(i,commands[i].Default);Hint();});
            Btn("Clear",()=>{if(Selected>=0)Assign(Selected,Keys.None);Hint();});
            Btn("Record",Record);
            list.Columns.Add("Window",106);
            list.Columns.Add("Action",292);
            list.Columns.Add("Shortcut",192);
            values=commands.Select(c=>c.Menu?.ShortcutKeys??Get(c)).ToArray();
            for(int i=0;i<commands.Length;i++)
            {
                var c=commands[i];
                list.Items.Add(new ListViewItem(new[]{c.Menu==null?"Editor":"Main",c.Label,Label(values[i])}));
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
            info.Text=msg??"Double-click an action and press a shortcut. Use function keys or Ctrl / Alt with a letter or number.\r\nSingle keys also work in the editor. Esc and Space are reserved.";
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
            info.Text="Press keys for "+commands[recording].Label+". Esc cancels.";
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
                Hint("Reserved key. Try another shortcut.",true);
                return true;
            }
            int conflict=Array.FindIndex(commands,c=>c!=commands[i]&&(c.Menu==null)==(commands[i].Menu==null)
                && values[Array.IndexOf(commands,c)]==key);
            if(conflict>=0)Hint(Label(key)+" is assigned to "+commands[conflict].Label+". Clear it first or choose another.",true);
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
                Hint("Could not save shortcuts."+ex.Message,true);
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
