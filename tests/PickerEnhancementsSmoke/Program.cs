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
    static object? Call(object obj,string name,params object?[] args)=>obj.GetType().GetMethods(F).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(obj,args);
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
            var folders=(string[])B.GetMethod("ReadPickerSubfolders",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{folder,false,cancellation.Token})!;
            Check(folders.Single()==Path.Combine(folder,"Child"),"Folder navigation included files or missed child directories.");
            Console.WriteLine("PASS: This PC expands/collapses to drives; directory enumeration is lazy and folder-only.");
            host.Hide();
            window.Left=-20000;window.Top=0;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();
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
                    if(step==3) { if(list.Items.Count!=0)return;timer.Stop();dialog.DialogResult=false; }
                }
                catch(Exception error) {pickerFailure=error;timer.Stop();dialog.DialogResult=false;}
            };
            timer.Start();Call(window,"ChoosePickerPaths","Search smoke",folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},null,window,true,null,null,null);timer.Stop();
            if(pickerFailure!=null)throw pickerFailure;
            Check(step==3,"Picker interaction did not finish.");
            Console.WriteLine("PASS: live picker search finds later-page names case-insensitively, clears and handles no matches.");
            return 0;
        }
        catch(Exception error) {Console.Error.WriteLine(error);return 1;}
        finally
        {
            host.Close();window.Close();app.Shutdown();
            foreach(var file in Directory.EnumerateFiles(folder))File.Delete(file);
            Directory.Delete(Path.Combine(folder,"Child","Grandchild"));Directory.Delete(Path.Combine(folder,"Child"));Directory.Delete(folder);
        }
    }
}
