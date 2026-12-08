using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
    sealed class NavigationTestPresentation : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
    static void VerifyNavigationPanel(Window window)
    {
        var preferences = Field(window, "prefs");
        var mode = preferences.GetType().GetProperty("NavigationPanelMode")!;
        var browserWidth = preferences.GetType().GetProperty("SidebarWidth")!;
        var pickerWidth = preferences.GetType().GetProperty("PickerSidebarWidth")!;
        var pins = preferences.GetType().GetProperty("QuickAccessFolders")!;
        browserWidth.SetValue(preferences, 214d);
        var fixture = Directory.CreateTempSubdirectory("Fylr-picker-nav-");
        var first = fixture.CreateSubdirectory(Path.Combine("One", "Duplicate folder")).FullName;
        var second = fixture.CreateSubdirectory(Path.Combine("Two", "Duplicate folder")).FullName;
        pins.SetValue(preferences, new System.Collections.Generic.List<string> { first, second });
        using var cancellation = new CancellationTokenSource();
        var host = new Window { Width = 1024 };
        try
        {
            string? browsed = null;
            var body = (Grid)Call(window, "BuildPickerNavigationPanel", host, new Border(),
                new Action<string?>(path => browsed = path), cancellation.Token)!;
            var navigation = body.Children.OfType<DockPanel>().Single();
            var scroll = navigation.Children.OfType<ScrollViewer>().Single();
            var display = navigation.Children.OfType<Button>().Single();
            var restore = body.Children.OfType<Button>().Single();
            var divider = body.Children.OfType<GridSplitter>().Single();
            var panels = ((Grid)scroll.Content).Children.OfType<StackPanel>().ToArray();
            var full = panels.Single(panel => AutomationProperties.GetAutomationId(panel) == "FylrPickerFullPlaces");
            var compact = panels.Single(panel => AutomationProperties.GetAutomationId(panel) == "FylrPickerCompactPlaces");
            Layout(body, 1016);
            Check(body.ColumnDefinitions[0].Width.Value == 214 && scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto &&
                divider.Focusable && divider.KeyboardIncrement == 16 && AutomationProperties.GetName(divider) == "Resize navigation panel",
                "Full did not inherit the browser width or expose an accessible automatically scrollable panel.");
            var trees = full.Children.OfType<TreeView>().ToArray();
            Check(trees.Length == 2 && trees.Any(tree => AutomationProperties.GetAutomationId(tree) == "FylrPickerThisPcTree"),
                "Full navigation lost a picker folder tree.");
            var treeRoot = (TreeViewItem)trees.First().Items[0];
            treeRoot.IsExpanded = true;

            Resize(320);
            Check(pickerWidth.GetValue(preferences) is double wide && wide > 500 && (double)browserWidth.GetValue(preferences)! == 214,
                "The divider did not save a wider picker-only width independently of the browser sidebar.");
            var draggedWidth = body.ColumnDefinitions[0].Width.Value;
            var presentation = new NavigationTestPresentation();
            divider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent });
            divider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, Key.Right) { RoutedEvent = Keyboard.KeyUpEvent });
            Layout(body, 1016);
            Check(body.ColumnDefinitions[0].Width.Value == draggedWidth + 16 &&
                Equals(pickerWidth.GetValue(preferences), draggedWidth + 16), "The divider did not resize and persist using the arrow keys.");
            var saved = (double)pickerWidth.GetValue(preferences)!;
            Layout(body, 500);
            Check(body.ColumnDefinitions[0].Width.Value <= 252 && body.ColumnDefinitions[2].ActualWidth >= 239 &&
                (double)pickerWidth.GetValue(preferences)! == saved, "A narrower picker did not protect its file area or remembered width.");
            Layout(body, 1016);
            Check(body.ColumnDefinitions[0].Width.Value == saved, "Expanding the picker did not restore its remembered navigation width.");

            ChooseMode("Icons only");
            Check((string)mode.GetValue(preferences)! == "Icons only" && body.ColumnDefinitions[0].Width.Value == 82 &&
                compact.Visibility == Visibility.Visible && full.Visibility == Visibility.Collapsed && divider.Visibility == Visibility.Collapsed,
                "Icons only did not use the shared preference or compact width.");
            var shortcuts = compact.Children.OfType<Button>().Where(button => Equals(button.Tag, first) || Equals(button.Tag, second)).ToArray();
            Check(shortcuts.Length == 2 && shortcuts.Select(button => ((StackPanel)button.Content).Children.OfType<TextBlock>().Last().Text)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2 &&
                shortcuts.All(button => AutomationProperties.GetName(button) == "Duplicate folder"),
                "Custom folders do not have distinct compact identifiers and complete accessible labels.");
            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
            var drive = compact.Children.OfType<Button>().Single(button => Equals(button.Tag, systemRoot));
            Check(((StackPanel)drive.Content).Children.OfType<TextBlock>().Last().Text == systemRoot!.TrimEnd(Path.DirectorySeparatorChar),
                "The compact drive identity lost its drive letter.");
            shortcuts[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Equals(browsed, shortcuts[1].Tag), "A compact shortcut did not browse its exact path.");
            var updateLocation = (Action<string?>)body.GetType().GetProperty("SelectLocation", F)!.GetValue(body)!;
            updateLocation((string)shortcuts[1].Tag);
            if (!SystemParameters.HighContrast)
            {
                var selected = shortcuts[1];
                selected.ApplyTemplate();
                var accent = (SolidColorBrush)selected.Resources["FylrActionAccent"];
                var selectedWash = (Border)selected.Template.FindName("SidebarWash", selected);
                Check(((StackPanel)selected.Content).Children.OfType<Image>().Single().Source is DrawingImage &&
                    selectedWash.Visibility == Visibility.Visible && ((SolidColorBrush)selectedWash.Background).Color == accent.Color &&
                    selectedWash.Opacity == .40, "The picker selected shortcut did not use its own detailed artwork color.");
            }
            updateLocation(null);
            Check(Equals(browsed, shortcuts[1].Tag), "Refreshing the picker's selected path started a second navigation.");

            ChooseMode("Hidden");
            Check((string)mode.GetValue(preferences)! == "Hidden" && body.ColumnDefinitions[0].Width.Value == 0 &&
                restore.Visibility == Visibility.Visible && navigation.Visibility == Visibility.Collapsed &&
                divider.Visibility == Visibility.Collapsed, "Hidden did not give the list the whole width and keep a restore button.");
            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check((string)mode.GetValue(preferences)! == "Full" && body.ColumnDefinitions[0].Width.Value == saved &&
                full.Visibility == Visibility.Visible && treeRoot.IsExpanded,
                "Restoring navigation lost its prior width or expanded tree.");
            if (!SystemParameters.HighContrast)
            {
                treeRoot.ApplyTemplate();
                var header = (Grid)treeRoot.Template.FindName("Header", treeRoot);
                var treeWash = (Border)header.Children[0];
                var treeOutline = (Border)header.Children[1];
                var treeAccent = (SolidColorBrush)treeRoot.Resources["FylrActionAccent"];
                Check(treeRoot.IsSelected && treeWash.Visibility == Visibility.Visible &&
                    ((SolidColorBrush)treeWash.Background).Color == treeAccent.Color &&
                    ((SolidColorBrush)treeOutline.BorderBrush).Color == treeAccent.Color && treeWash.Opacity == .40,
                    "The full picker folder tree did not highlight the current location using its artwork color.");
            }

            var next = (Grid)Call(window, "BuildPickerNavigationPanel", host, new Border(),
                new Action<string?>(_ => { }), cancellation.Token)!;
            Layout(next, 1016);
            Check(next.ColumnDefinitions[0].Width.Value == saved, "Another picker did not use the remembered navigation width.");
            Console.WriteLine("PASS: picker navigation shares modes, keeps its trees and shortcuts, resizes with a file minimum, and remembers its width.");

            void ChooseMode(string choice) => display.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, choice))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            void Resize(double delta)
            {
                divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                divider.RaiseEvent(new DragDeltaEventArgs(delta, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                divider.RaiseEvent(new DragCompletedEventArgs(delta, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                Layout(body, 1016);
            }
        }
        finally
        {
            host.Close();
            Directory.Delete(first);
            Directory.Delete(second);
            Directory.Delete(Path.GetDirectoryName(first)!);
            Directory.Delete(Path.GetDirectoryName(second)!);
            fixture.Delete();
        }

        static void Layout(Grid grid, double width)
        {
            grid.Measure(new Size(width, 420));
            grid.Arrange(new Rect(0, 0, width, 420));
            grid.UpdateLayout();
        }
    }

    static void VerifyAddress(Window window)
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("Fylr-picker-address-");
        var child = fixture.CreateSubdirectory("Child");
        var grandchild = child.CreateSubdirectory("Grandchild");
        var archive = Path.Combine(fixture.FullName, "Package.ZIP");
        var text = Path.Combine(fixture.FullName, "Example.txt");
        File.WriteAllText(archive, "archive suffix fixture");
        File.WriteAllText(text, "ordinary file");
        try
        {
            var read = B.GetMethod("ReadBreadcrumbBranch", Static)!;
            var entryType = read.ReturnType.GetElementType()!;
            var filter = Activator.CreateInstance(B.Assembly.GetType("Fylr.ExplorerFileVisibility", true)!, false, false)!;
            var entries = ((Array)read.Invoke(null, [fixture.FullName, filter, CancellationToken.None])!).Cast<object>().ToArray();
            var names = entries.Select(entry => (string)entryType.GetProperty("Name")!.GetValue(entry)!).ToArray();
            Check(names.SequenceEqual(["Child", "Package.ZIP"]), "Picker breadcrumbs must enumerate direct folders and archives only.");

            var pickerCrumbs = new StackPanel();
            var childActionType = typeof(Action<>).MakeGenericType(entryType);
            var childParameter = System.Linq.Expressions.Expression.Parameter(entryType);
            var ignoreChild = System.Linq.Expressions.Expression.Lambda(childActionType, System.Linq.Expressions.Expression.Empty(), childParameter).Compile();
            string? navigated = null;
            Call(window, "FillAddressBreadcrumbs", pickerCrumbs, fixture.FullName, new Action<string>(path => navigated = path), ignoreChild, false);
            var label = pickerCrumbs.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Go to " + fixture.Name);
            label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(navigated == fixture.FullName && !label.AllowDrop, "Picker breadcrumb label did not navigate its own picker path.");
            var driveBranch = pickerCrumbs.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Browse This PC");
            var chevron = (TextBlock)driveBranch.Content;
            Check(chevron.Text == "\uE76C", "Picker chevron did not point right when closed.");
            var menu = driveBranch.ContextMenu!;
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Check(chevron.Text == "\uE70D" && menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled),
                "Opening the picker This PC chevron did not display its drives.");
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            Check(chevron.Text == "\uE76C", "Closing the picker menu did not restore its right chevron.");

            var pathHistory = B.GetNestedType("AddressHistory", BindingFlags.NonPublic)!;
            var editor = new TextBox();
            var history = Activator.CreateInstance(pathHistory, F, null, [window, editor, new Grid(), new Action<string>(_ => { })], null)!;
            var recent = (ListBox)Field(history, "recent");
            Check(ScrollViewer.GetVerticalScrollBarVisibility(recent) == ScrollBarVisibility.Auto && recent.MaxHeight == 250 && !recent.Focusable,
                "The shared picker history needs bounded scrolling and should preserve editor focus.");
            var historyPaths = B.GetMethod("AddressHistoryPaths", Static)!;
            var saved = Enumerable.Range(0, 30).Select(index => Path.Combine(fixture.FullName, "History-" + index)).ToArray();
            var display = (string[])historyPaths.Invoke(null, [saved.Concat([saved[0].ToUpperInvariant()]), null])!;
            Check(display.SequenceEqual(saved), "The shared path history should keep and deduplicate all 30 fixture paths.");

            var canSelect = B.GetMethod("CanSelectPickerArchive", Static)!;
            Check(canSelect.Invoke(null, [archive, false, false, new[] { ".zip" }]) is true &&
                canSelect.Invoke(null, [archive, false, false, new[] { ".txt" }]) is false &&
                canSelect.Invoke(null, [archive, true, false, Array.Empty<string>()]) is false &&
                canSelect.Invoke(null, [archive, false, true, Array.Empty<string>()]) is false,
                "Only Open mode should allow choosing an archive that matches the caller's filter.");
            var matches = B.GetMethod("PickerOpenFileMatches", Static)!;
            Check(matches.Invoke(null, [text, new[] { ".txt" }]) is true && matches.Invoke(null, [archive, new[] { ".txt" }]) is false &&
                matches.Invoke(null, [Path.Combine(fixture.FullName, "Missing.txt"), new[] { ".txt" }]) is false,
                "Open must reject missing files and respect the selected file type.");
            var resolve = B.GetMethod("ResolvePickerEnteredPath", Static)!;
            Check(Equals(resolve.Invoke(null, ["\"Example.txt\"", fixture.FullName]), text) &&
                resolve.Invoke(null, ["Example.txt", null]) == null && Equals(resolve.Invoke(null, [text, null]), text),
                "The picker should resolve quoted relative paths against its folder and accept absolute paths from This PC.");
            Console.WriteLine("PASS: shared picker breadcrumbs, chevron state, scrollable history, archive scope, and typed Open validation.");
        }
        finally
        {
            File.Delete(archive);
            File.Delete(text);
            grandchild.Delete();
            child.Delete();
            fixture.Delete();
        }
    }

    [STAThread] static int Main(string[] args)
    {
        if (args.Length != 0 && args is not (["--navigation-panel"] or ["--address"]))
        {
            Console.Error.WriteLine("Use --navigation-panel or --address for headless checks.");
            return 2;
        }
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window=(Window)B.GetConstructors(F).Single(c=>c.GetParameters().Length==4).Invoke(new object?[]{"picker-smoke",true,null,false});
        if (args is ["--navigation-panel"] or ["--address"])
        {
            try
            {
                if (args[0] == "--navigation-panel") VerifyNavigationPanel(window);
                else VerifyAddress(window);
                return 0;
            }
            finally { window.Close(); app.Shutdown(); }
        }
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
                        timer.Stop();dialog.Close();
                    }
                }
                catch(Exception error) {pickerFailure=error;timer.Stop();dialog.Close();}
            };
            timer.Start();WaitForPicker("Search smoke",folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},null,window,true,null,null,null);timer.Stop();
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
                catch(Exception error) {pickerFailure=error;acceptTimer.Stop();dialog.Close();}
            };
            acceptTimer.Start();
            var accepted=WaitForPicker("External file request",folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},"",window,false,IntPtr.Zero,null,"Open",false,0,null,null,false,false);acceptTimer.Stop();
            if(pickerFailure!=null)throw pickerFailure;
            Check(accepted is [var acceptedPath]&&acceptedPath==outside,"The caller received the current-folder path instead of the selected indexed file's full path.");
            Console.WriteLine("PASS: a caller-style picker returns the exact full path of a file found outside its starting folder.");
            return 0;

            string[]? WaitForPicker(params object?[] input)
            {
                var task = (System.Threading.Tasks.Task)Call(window, "ChoosePickerPathsAsync", input)!;
                var timeout = DateTime.UtcNow.AddSeconds(25);
                while (!task.IsCompleted && DateTime.UtcNow < timeout) Pump(20);
                Check(task.IsCompleted, "The modeless picker did not finish.");
                task.GetAwaiter().GetResult();
                var outcome = task.GetType().GetProperty("Result")!.GetValue(task)!;
                return (string[]?)outcome.GetType().GetProperty("Paths")!.GetValue(outcome);
            }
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
