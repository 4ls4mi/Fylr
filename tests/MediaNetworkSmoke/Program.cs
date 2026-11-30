using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Forms.Integration;
using System.Windows.Threading;

static class Program
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static readonly Type B=Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow",true)!;
    static object Field(object obj,string name)=>obj.GetType().GetField(name,F)!.GetValue(obj)!;
    static object? Call(object obj,string name,params object?[] args)=>obj.GetType().GetMethods(F).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(obj,args);
    static object? Static(string name,params object?[] args)=>B.GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)!.Invoke(null,args);
    static void Check(bool value,string message) { if(!value)throw new InvalidOperationException(message); }
    static void Pump(int milliseconds) { var frame=new DispatcherFrame();var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(milliseconds) };timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame); }
    [STAThread] static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        var window=(Window)B.GetConstructors(F).Single(c=>c.GetParameters().Length==4).Invoke(new object?[]{"media-network-smoke",true,null,false});
        Window? preview=null;
        try
        {
            Call(window,"BuildFrame");
            foreach(var description in new[]{"Realtek-Npcap Packet Driver","Realtek-WFP 802.3 MAC Layer Lightweight Filter","Hyper-V Virtual Ethernet Adapter","Realtek-QoS Packet Scheduler","VirtualBox Host-Only Ethernet Adapter"})
                Check((bool)Static("IsAdapterFilter",description)!,"Filter adapter leaked: "+description);
            Check(!(bool)Static("IsAdapterFilter","Realtek Gaming 2.5GbE Family Controller")!,"Physical adapter rejected.");
            foreach(var alias in new[]{"shell:ConnectionsFolder","shell:::{7007ACC7-3202-11D1-AAD2-00805FC1270E}"})
                Check(Static("ControlPanelAppletAt","@windows:"+alias)!=null,"Network alias did not route to Fylr.");
            Console.WriteLine("PASS: adapter filters and shell aliases.");
            var prefs=Field(window,"prefs");var type=prefs.GetType();
            type.GetProperty("SidebarWidth")!.SetValue(prefs,220d);
            foreach(var (mode,width) in new[]{("Icons only",82d),("Hidden",0d),("Full",220d)})
            {
                type.GetProperty("NavigationPanelMode")!.SetValue(prefs,mode);Call(window,"RenderSidebar");
                Check(Math.Abs(((ColumnDefinition)Field(window,"layoutSidebarColumn")).Width.Value-width)<.1,"Incorrect width for "+mode);
                var json=JsonSerializer.Serialize(prefs,type);var restored=JsonSerializer.Deserialize(json,type)!;
                Check((string)type.GetProperty("NavigationPanelMode")!.GetValue(restored)! == mode,"Panel mode was not serialized.");
            }
            Check((double)type.GetProperty("SidebarWidth")!.GetValue(prefs)! == 220d,"Full sidebar width was lost.");
            Console.WriteLine("PASS: panel modes, persistence and preserved full width.");
            var assembly=B.Assembly;
            var choiceType=assembly.GetType("Fylr.MediaPlayerChoice",true)!;
            var playersType=assembly.GetType("Fylr.MediaPlayers",true)!;
            var custom=Activator.CreateInstance(choiceType,new object?[]{"test","Test player",@"C:\Program Files\Player\player.exe",null})!;
            var start=(System.Diagnostics.ProcessStartInfo)playersType.GetMethod("StartInfo",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new[]{custom,@"C:\Media folder\one & two.mp4"})!;
            Check(start.ArgumentList.Count==1&&start.ArgumentList[0]==@"C:\Media folder\one & two.mp4","Media file was not passed as a single argument.");
            var discovered=(System.Collections.IEnumerable)playersType.GetMethod("Installed",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{Array.CreateInstance(choiceType,0)})!;
            Check(discovered.Cast<object>().Any(),"No player choices were returned.");
            Console.WriteLine("PASS: player discovery and filenames containing spaces/shell characters.");
            if(args.Length>0)
            {
                var mediaPath=System.IO.Path.GetFullPath(args[0]);
                // Exercise the actual right-pane Quick view action before hosting playback.
                type.GetProperty("Preview")!.SetValue(prefs,true);
                Call(window,"InitializeViewportWork");
                Call(window,"RenderAll");
                ((System.Collections.Generic.HashSet<string>)Field(window,"selection")).Add(mediaPath);
                Call(window,"UpdatePreview");
                var pane=(StackPanel)((ContentControl)Field(window,"preview")).Content;
                var quick=pane.Children.OfType<Button>().Single(button=>AutomationProperties.GetName(button)=="Quick view");
                quick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var mediaHost=pane.Children.OfType<StackPanel>().Single(host=>Equals(host.Tag,"playing"));
                Check(mediaHost.Children.OfType<Grid>().Any(),"Right-pane Quick view did not start inline playback.");
                Console.WriteLine("PASS: right-pane Quick view starts inline without a popup.");
                var content=(Grid)Call(window,"CreateMediaPreview",mediaPath,true)!;
                preview=new Window { Content=content,Width=420,Height=280,Left=-20000,Top=0,ShowActivated=false,ShowInTaskbar=false };
                preview.Show();Pump(3500);
                if(content.Children.OfType<WindowsFormsHost>().SingleOrDefault() is { } host)
                {
                    dynamic player=host.Child!.GetType().GetProperty("Player",F)!.GetValue(host.Child)!;
                    Check((bool)player.settings.mute,"Quick View video was not muted by default.");
                    Check((double)player.controls.currentPosition>.1,"Embedded player did not advance playback.");
                }
                else
                {
                    var fallback=content.Children.OfType<MediaElement>().Single();
                    Check(fallback.IsMuted&&fallback.Position.TotalSeconds>.1,"Fallback video did not play muted.");
                }
                preview.Close();Pump(200);Check(content.Children.Count==0,"Preview did not release its player on close.");
                Console.WriteLine("PASS: muted inline playback advances and releases its host on close.");
            }
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error);return 1; }
        finally { preview?.Close();window.Close();app.Shutdown(); }
    }
}
