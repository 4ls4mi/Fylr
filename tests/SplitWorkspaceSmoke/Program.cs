using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class Program
{
 const BindingFlags F = BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 static readonly Type B = Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow", true)!;
 static object Field(object w,string n) => w.GetType().GetField(n,F)!.GetValue(w)!;
 static object? Call(object w,string n,params object?[] args)
 {
  var methods=w.GetType().GetMethods(F).Where(m=>m.Name==n).ToArray();
  var method=methods.FirstOrDefault(m=>m.GetParameters().Length==args.Length)??methods.First(m=>m.GetParameters().Skip(args.Length).All(p=>p.IsOptional));
  return method.Invoke(w,args.Concat(method.GetParameters().Skip(args.Length).Select(p=>p.DefaultValue)).ToArray());
 }
 static void Check(bool ok,string message) {if(!ok)throw new InvalidOperationException(message);}
 static void Pump(int ms=500) {var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(ms)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
 static List<object> Leaves(object window) => ((IEnumerable)B.GetMethod("SplitLeaves",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new[]{Field(window,"splitTree")})!).Cast<object>().ToList();
 static IEnumerable<DependencyObject> Children(DependencyObject node) {yield return node;for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)foreach(var c in Children(VisualTreeHelper.GetChild(node,i)))yield return c;}
 [STAThread] static int Main(string[] args)
 {
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")});
  System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
  var ctor=B.GetConstructors(F).Single(c=>c.GetParameters().Length==4);
  var window=(Window)ctor.Invoke(new object?[]{"split-smoke",true,null,false});
  Call(window,"BuildFrame");Call(window,"InitializeViewportWork");Call(window,"RenderAll");
  window.Left=-20000;window.Top=0;window.Width=1400;window.Height=900;window.ShowActivated=false;window.ShowInTaskbar=false;
  var folder=Path.Combine(Path.GetTempPath(),"Fylr-split-smoke-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"Sample.txt"),"sample");
  try
  {
   window.Show();Pump();Call(window,"Navigate",folder);
   Call(window,"AddSplit",window,Orientation.Horizontal);Pump();Check(Leaves(window).Count==2,"Initial split did not create two panes.");
   var divider=Children(window).OfType<GridSplitter>().First(splitter=>AutomationProperties.GetName(splitter)=="Resize split panes");
   var layout=(Grid)divider.Parent;
   layout.ColumnDefinitions[0].Width=new GridLength(.3,GridUnitType.Star);layout.ColumnDefinitions[2].Width=new GridLength(.7,GridUnitType.Star);Pump();
   divider.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0,0,false){RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragCompletedEvent});
   var ratio=(double)Field(Field(window,"splitTree"),"Ratio");Check(ratio>.28&&ratio<.32,"Divider ratio was not saved.");
   var child=Field(Leaves(window)[1],"Browser");Call(child,"Navigate","@home");Call(child,"SetBrowserView","Small icons");Pump();
   Check((string)B.GetProperty("Location",F)!.GetValue(window)! ==folder,"Navigating another pane changed the primary location.");
   Check((string)B.GetProperty("CurrentView",F)!.GetValue(child)! =="Small icons","Pane view was not retained.");
   var owned=(Window)Call(child,"PickerWindow","Owner check",new Grid(),500d,300d,child,false,IntPtr.Zero)!;
   Check(ReferenceEquals(owned.Owner,window),"A pane dialog was not owned by the visible host.");owned.Close();
   if(args.Length>0)
   {
    Directory.CreateDirectory(args[0]);var root=(FrameworkElement)window.Content;root.UpdateLayout();
    var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(root);
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(args[0],"split-workspace.png"));encoder.Save(file);
   }
   var prefs=Field(window,"prefs");Call(window,"SaveSplitWorkspace");
   var state=prefs.GetType().GetProperty("SplitWorkspace")!.GetValue(prefs)!;
   var json=JsonSerializer.Serialize(state,state.GetType());Check(json.Contains("Small icons")&&json.Contains("@home"),"Split state lost its view or folder.");
   var restored=JsonSerializer.Deserialize(json,state.GetType());
   Call(window,"ClearSplits");prefs.GetType().GetProperty("SplitWorkspace")!.SetValue(prefs,restored);Call(window,"RestoreSplitWorkspace");Pump();Check(Leaves(window).Count==2,"Saved split did not restore.");
   for(int i=2;i<10;i++)Call(window,"AddSplit",Field(Leaves(window).Last(),"Browser"),i%2==0?Orientation.Vertical:Orientation.Horizontal);
   Pump();Check(Leaves(window).Count==10,"Could not create ten panes.");Call(window,"AddSplit",window,Orientation.Horizontal);Check(Leaves(window).Count==10,"Pane limit was not enforced.");
   Call(window,"CloseSplit",Field(Leaves(window).Last(),"Browser"));Check(Leaves(window).Count==9,"Closing a pane failed.");
   Call(window,"ClearSplits");Check(B.GetField("splitTree",F)!.GetValue(window)==null,"Return to one pane failed.");
   Console.WriteLine("PASS: independent split navigation, pane views, JSON restore, ten-pane limit and cleanup.");
   void Choose(bool reopening)
   {
    const string title = "Persistence smoke";
    Window? dialog = null;
    Exception? pickerError = null;
    var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(700)};
    timer.Tick+=(_,_)=>
    {
     dialog=app.Windows.Cast<Window>().FirstOrDefault(w=>w!=window&&w.IsVisible&&w.Title==title);
     if(dialog==null)return;
     try
     {
      var view=Children(dialog).OfType<Button>().First(b=>AutomationProperties.GetName(b)=="View"&&b.ContextMenu!=null);
      if(!reopening)
      {
       var small=view.ContextMenu!.Items.OfType<MenuItem>().First(item=>item.Header?.ToString()=="Small icons");
       small.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));dialog.Width=900;dialog.Height=640;
      }
      else
      {
       var list=Children(dialog).OfType<ListBox>().First(l=>AutomationProperties.GetAutomationId(l)=="FylrPickerItems");
       Check((string)list.GetType().GetField("layout",F)!.GetValue(list)! =="Small icons","Picker view reset on reopen.");
       Check(Math.Abs(dialog.Width-900)<2&&Math.Abs(dialog.Height-640)<2,"Picker dimensions reset on reopen.");
      }
     }
     catch(Exception ex){pickerError=ex;}
     finally{timer.Stop();dialog.Close();}
    };
    timer.Start();
    try
    {
     var picker = (Task)Call(window,"ChoosePickerPathsAsync",title,folder,new (string Label,string[] Extensions)[]{("Text",new[]{".txt"})},null,window,true)!;
     var deadline = DateTime.UtcNow.AddSeconds(20);
     while (!picker.IsCompleted && DateTime.UtcNow < deadline) Pump(25);
     Check(picker.IsCompleted, "The modeless picker did not close in time.");
     picker.GetAwaiter().GetResult();
     if (pickerError != null) throw pickerError;
     Check(dialog != null, "The picker closed before its view and dimensions could be checked.");
    }
    finally
    {
     timer.Stop();
     foreach (var open in app.Windows.Cast<Window>().Where(w=>w!=window&&w.IsVisible&&w.Title==title).ToArray()) open.Close();
    }
   }
   Choose(reopening: false);
   Choose(reopening: true);
   Console.WriteLine("PASS: picker view and dimensions persist across close/reopen.");
   var cue=B.Assembly.GetType("Fylr.FeedbackCue")!;var wave=B.GetMethod("FeedbackWave",BindingFlags.NonPublic|BindingFlags.Static)!;
   foreach(var set in new[]{"Soft","Glass","Digital","Warm","Wood","Arcade"})
   {
    using var stream=(MemoryStream)wave.Invoke(null,new object[]{Enum.Parse(cue,"Click"),set,65})!;
    Check(stream.Length>44,"Missing PCM samples for "+set);
    using var silent=(MemoryStream)wave.Invoke(null,new object[]{Enum.Parse(cue,"Click"),set,0})!;
    Check(silent.ToArray().Skip(44).All(value=>value==0),"Zero volume did not silence "+set);
   }
   Console.WriteLine("PASS: six sound sets produce PCM, with silent zero-volume samples.");return 0;
  }
  catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  finally{Call(window,"ClearSplits");window.Close();app.Shutdown();Directory.Delete(folder,true);}
 }
}
