using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

static class Program
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static readonly Type B=Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow",true)!;
    sealed record Preset(string Id,string Label);
    static object Field(object obj,string name)=>obj.GetType().GetField(name,F)!.GetValue(obj)!;
    static object? Call(object obj, string name, params object?[] args)
    {
        var method = obj.GetType().GetMethods(F).Where(candidate => candidate.Name == name &&
            candidate.GetParameters().Length >= args.Length && candidate.GetParameters().Skip(args.Length).All(parameter => parameter.IsOptional))
            .OrderBy(candidate => candidate.GetParameters().Length).First();
        return method.Invoke(obj, args.Concat(method.GetParameters().Skip(args.Length).Select(parameter => parameter.DefaultValue)).ToArray());
    }
    static void Check(bool value,string message) { if(!value)throw new InvalidOperationException(message); }
    static void Pump(int ms) { var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(ms)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame); }
    static System.Collections.Generic.IEnumerable<DependencyObject> Children(DependencyObject p) { yield return p; for(int i=0;i<VisualTreeHelper.GetChildrenCount(p);i++) foreach(var child in Children(VisualTreeHelper.GetChild(p,i)))yield return child; }
    [STAThread] static int Main()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window=(Window)B.GetConstructors(F).Single(c=>c.GetParameters().Length==4).Invoke(new object?[]{"picker-smoke",true,null,false});
        var host=new Window{Left=-20000,Top=0,Width=450,Height=300,ShowActivated=false,ShowInTaskbar=false};
        var folder=Path.Combine(Path.GetTempPath(),"Fylr-picker-enhancements-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder,"Child","Grandchild"));
        for(int i=0;i<180;i++)File.WriteAllText(Path.Combine(folder,$"File {i:000}.txt"),"sample");
        File.WriteAllText(Path.Combine(folder,"ZZ target.txt"),"target");
        var elsewhere=folder+"-elsewhere";
        Directory.CreateDirectory(Path.Combine(elsewhere,"A"));Directory.CreateDirectory(Path.Combine(elsewhere,"B"));
        var outside=Path.Combine(elsewhere,"Anywhere report.txt");File.WriteAllText(outside,"outside current folder");
        File.WriteAllText(Path.Combine(elsewhere,"A","Same name.txt"),"first");File.WriteAllText(Path.Combine(elsewhere,"B","Same name.txt"),"second");
        for(int i=0;i<30;i++)File.WriteAllText(Path.Combine(elsewhere,$"Anywhere image {i:00}.png"),"sample metadata");
        try
        {
            Call(window,"BuildFrame");Call(window,"InitializeViewportWork");
            var combo=new ComboBox{Style=(Style)app.FindResource("FylrSettingsComboBox"),DisplayMemberPath="Label",ItemsSource=new[]{new Preset("a","Graphite Mint"),new Preset("b","Violet Glass")},SelectedIndex=0};
            host.Content=combo;host.Show();Pump(250);
            Check(Children(combo).OfType<ContentPresenter>().Any(p=>Equals(p.Content,"Graphite Mint")),"Selected settings choice leaked record text.");
            combo.IsDropDownOpen=true;Pump(250);
            var container=(ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);container.ApplyTemplate();
            Check(Children(container).OfType<ContentPresenter>().Any(p=>Equals(p.Content,"Violet Glass")),"Dropdown item did not respect DisplayMemberPath.");
            combo.IsDropDownOpen=false;combo.SelectedIndex=1;Pump(100);
            Check(Children(combo).OfType<ContentPresenter>().Any(p=>Equals(p.Content,"Violet Glass")),"Settings label did not update after selection.");
            Console.WriteLine("PASS: shared settings template renders model labels in selected and dropdown states.");
            using var cancellation=new CancellationTokenSource();
            string? navigated=null;
            var tree=(TreeView)Call(window,"BuildPickerFolderTree",true,new Action<string?>(path=>navigated=path),cancellation.Token)!;
            host.Content=tree;var root=(TreeViewItem)tree.Items[0];root.IsExpanded=true;Pump(300);
            Check(root.Items.OfType<TreeViewItem>().Any(item=>item.Tag is string path&&Path.GetPathRoot(path)==path),"This PC did not expand to drives.");
            root.IsExpanded=false;Check(!root.IsExpanded,"This PC did not collapse.");
            root.IsExpanded=true;
            var drive=root.Items.OfType<TreeViewItem>().First(item=>StringComparer.OrdinalIgnoreCase.Equals(item.Tag as string,Path.GetPathRoot(Environment.SystemDirectory)));
            Check(drive.Items.Count==1,"Drive eagerly scanned descendants before expansion.");
            drive.IsExpanded=true;
            for(int i=0;i<20&&!drive.Items.OfType<TreeViewItem>().Any(n=>n.Tag is string);i++)Pump(100);
            var windows=drive.Items.OfType<TreeViewItem>().Single(n=>StringComparer.OrdinalIgnoreCase.Equals(n.Tag as string,Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            windows.IsExpanded=true;
            for(int i=0;i<20&&!windows.Items.OfType<TreeViewItem>().Any(n=>n.Tag is string);i++)Pump(100);
            Check(windows.Items.OfType<TreeViewItem>().Any(n=>n.Tag is string),"Nested folder expansion did not load its children.");
            var visibilityType=B.Assembly.GetType("Fylr.ExplorerFileVisibility",true)!;
            object Filter(bool hidden,bool system)=>Activator.CreateInstance(visibilityType,hidden,system)!;
            var readFolders=B.GetMethod("ReadPickerSubfolders",BindingFlags.Static|BindingFlags.NonPublic)!;
            var treeEntry=readFolders.ReturnType.GetElementType()!;
            var folderPath=treeEntry.GetProperty("Path")!;
            var isHidden=treeEntry.GetProperty("Hidden")!;
            object[] FolderEntries(bool hidden,bool system)=>((Array)readFolders.Invoke(null,new object[]{folder,Filter(hidden,system),cancellation.Token})!).Cast<object>().ToArray();
            string[] Subfolders(bool hidden,bool system)=>FolderEntries(hidden,system).Select(entry=>(string)folderPath.GetValue(entry)!).ToArray();
            var folders=Subfolders(false,false);
            Check(folders.Single()==Path.Combine(folder,"Child"),"Folder navigation included files or missed child directories.");
            var hiddenFolder = Directory.CreateDirectory(Path.Combine(folder,"Hidden child"));
            var systemFolder = Directory.CreateDirectory(Path.Combine(folder,"Protected child"));
            try
            {
                hiddenFolder.Attributes |= FileAttributes.Hidden;
                systemFolder.Attributes |= FileAttributes.Hidden | FileAttributes.System;
                var ordinary = Subfolders(true, false);
                var protectedFolders = Subfolders(false, true);
                Check(ordinary.Contains(hiddenFolder.FullName) && !ordinary.Contains(systemFolder.FullName),
                    "Picker tree exposed protected folders with ordinary hidden items.");
                Check(protectedFolders.Contains(systemFolder.FullName) && !protectedFolders.Contains(hiddenFolder.FullName),
                    "Picker tree did not honor independent protected-folder visibility.");
                Check(FolderEntries(true, true).Where(entry => (bool)isHidden.GetValue(entry)!).Select(entry => (string)folderPath.GetValue(entry)!)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals([hiddenFolder.FullName, systemFolder.FullName]),
                    "Picker tree did not preserve the hidden attribute on ordinary and protected folders.");
                Console.WriteLine("PASS: picker tree treats ordinary and protected hidden folders independently.");
            }
            finally
            {
                hiddenFolder.Attributes &= ~FileAttributes.Hidden;
                systemFolder.Attributes &= ~(FileAttributes.Hidden | FileAttributes.System);
                hiddenFolder.Delete();
                systemFolder.Delete();
            }
            Console.WriteLine("PASS: This PC expands/collapses to drives; directory enumeration is lazy and folder-only.");
            host.Hide();
            window.Left=-20000;window.Top=0;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();
            var paths=Directory.GetFiles(elsewhere,"*",SearchOption.AllDirectories).OrderBy(path=>Path.GetExtension(path)==".txt").ToArray();
            var entryType=B.GetNestedType("SearchEntry",BindingFlags.NonPublic)!;
            var batchType=B.GetNestedType("SearchBatch",BindingFlags.NonPublic)!;
            var indexedEntries=Array.CreateInstance(entryType,paths.Length);
            for(int i=0;i<paths.Length;i++)indexedEntries.SetValue(Activator.CreateInstance(entryType,new object[]{paths[i],false}),i);
            ((IList)Field(window,"indexed")).Add(Activator.CreateInstance(batchType,new object[]{indexedEntries}));
            B.GetField("indexCount",F)!.SetValue(window,paths.Length);B.GetField("indexRevision",F)!.SetValue(window,1);
            var prefs=Field(window,"prefs");prefs.GetType().GetProperty("SearchLimit")!.SetValue(prefs,25);
            Exception? pickerFailure=null;int step=0,ticks=0;var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=(_,_)=>
            {
                var dialog=app.Windows.Cast<Window>().FirstOrDefault(w=>w!=host&&w!=window&&w.IsVisible);
                if(dialog==null)return;
                dialog.Left=-20000;dialog.Top=0;dialog.ShowInTaskbar=false;
                try
                {
                    if(++ticks>80)throw new TimeoutException("Picker search test timed out.");
                    var list=Children(dialog).OfType<ListBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="FylrPickerItems");
                    var search=Children(dialog).OfType<TextBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="FylrPickerSearch");
                    if(step==0) { if(list.Items.Count==0)return; search.Text="ZZ TARGET";step++;return; }
                    if(step==1)
                    {
                        if(list.Items.Count!=1)return;
                        Check(list.Items[0].GetType().GetProperty("Name")!.GetValue(list.Items[0])!.Equals("ZZ target.txt"),"Search did not find an item beyond the first page.");
                        search.Clear();step++;return;
                    }
                    if(step==2) { if(list.Items.Count<100)return;search.Text="No such file";step++;return; }
                    if(step==3) { if(list.Items.Count!=0)return;search.Text="Anywhere";step++;return; }
                    if(step==4)
                    {
                        if(list.Items.Count!=1)return;
                        Check(Equals(list.Items[0].GetType().GetProperty("Path")!.GetValue(list.Items[0]),outside),"Cross-folder index search returned the wrong location or violated the file-type filter.");
                        search.Text="Same name";step++;return;
                    }
                    if(step==5)
                    {
                        if(list.Items.Count!=2)return;
                        Check(list.Items.Cast<object>().Select(item=>item.GetType().GetProperty("Path")!.GetValue(item)).Distinct().Count()==2,"Duplicate filenames lost their separate full paths.");
                        timer.Stop();dialog.DialogResult=false;
                    }
                }
                catch(Exception error) {pickerFailure=error;timer.Stop();dialog.DialogResult=false;}
            };
            timer.Start();Call(window,"ChoosePickerPaths","Search smoke",folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},null,window,true,null,null,null);timer.Stop();
            if(pickerFailure!=null)throw pickerFailure;
            Check(step==5,"Picker interaction did not finish.");
            Console.WriteLine("PASS: PC-wide indexed picker search finds another folder, applies caller filters before result limits, preserves duplicate full paths and clears back to browsing.");
            int acceptStep=0;pickerFailure=null;ticks=0;
            var acceptTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            acceptTimer.Tick+=(_,_)=>
            {
                var dialog=app.Windows.Cast<Window>().FirstOrDefault(w=>w!=host&&w!=window&&w.IsVisible);if(dialog==null)return;
                try
                {
                    if(++ticks>80)throw new TimeoutException("Cross-folder acceptance test timed out.");
                    var list=Children(dialog).OfType<ListBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="FylrPickerItems");
                    var search=Children(dialog).OfType<TextBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="FylrPickerSearch");
                    if(acceptStep==0) {if(list.Items.Count==0)return;search.Text="Anywhere";acceptStep++;return;}
                    if(list.Items.Count!=1)return;
                    list.SelectedIndex=0;acceptTimer.Stop();
                    Children(dialog).OfType<Button>().Single(button=>AutomationProperties.GetAutomationId(button)=="FylrPickerAccept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception error) {pickerFailure=error;acceptTimer.Stop();dialog.DialogResult=false;}
            };
            acceptTimer.Start();
            var accepted=(string[]?)Call(window,"ChoosePickerPaths","External file request",folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},"",window,false,IntPtr.Zero,null,"Open");acceptTimer.Stop();
            if(pickerFailure!=null)throw pickerFailure;
            Check(accepted is [var acceptedPath]&&acceptedPath==outside,"The caller received the current-folder path instead of the selected indexed file's full path.");
            Console.WriteLine("PASS: a caller-style picker returns the exact full path of a file found outside its starting folder.");
            return 0;
        }
        catch(Exception error) {Console.Error.WriteLine(error);return 1;}
        finally
        {
            host.Close();window.Close();app.Shutdown();
            foreach(var file in Directory.EnumerateFiles(folder))File.Delete(file);
            Directory.Delete(Path.Combine(folder,"Child","Grandchild"));Directory.Delete(Path.Combine(folder,"Child"));Directory.Delete(folder);
            foreach(var file in Directory.GetFiles(elsewhere,"*",SearchOption.AllDirectories))File.Delete(file);
            Directory.Delete(Path.Combine(elsewhere,"A"));Directory.Delete(Path.Combine(elsewhere,"B"));Directory.Delete(elsewhere);
        }
    }
}
