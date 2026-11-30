using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using Forms=System.Windows.Forms;
namespace Fylr;
sealed partial class FylrWindow
{
    sealed class WindowsPlayerHost : Forms.AxHost
    {
        internal WindowsPlayerHost() : base("6BF52A52-394A-11D3-B153-00C04F79FAA6") { }
        internal dynamic Player => GetOcx() ?? throw new InvalidOperationException("Windows Media Player is unavailable.");
        internal void StopPlayback() { try { Player.controls.stop(); Player.URL=""; } catch(Exception ex) when(ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { } }
    }
    FrameworkElement CreateMediaPreview(string path,bool video)
    {
        var surface=new Grid { Height=video?210:70, Background=System.Windows.Media.Brushes.Black, ClipToBounds=true };
        WindowsFormsHost? native=null;
        WindowsPlayerHost? player=null;
        Forms.Panel? viewport=null;
        double aspect=16d/9;
        void SizeVideo()
        {
            if(video && viewport != null && player != null)
                player.Bounds = VideoPreviewBounds(viewport.ClientSize.Width,viewport.ClientSize.Height,aspect);
        }
        var health = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        var disposed=false;
        void Fallback()
        {
            if(disposed)return;
            health.Stop();player?.StopPlayback();native?.Dispose();native=null;player=null;viewport=null;surface.Children.Clear();
            var movie=new MediaElement { Source=new Uri(path),LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,
                IsMuted=video&&!prefs.ThumbnailSoundEnabled,Stretch=video?Stretch.UniformToFill:Stretch.Uniform,ScrubbingEnabled=true };
            movie.Loaded+=(_,_)=>movie.Play();movie.Unloaded+=(_,_)=>movie.Close();
            movie.MediaEnded+=(_,_)=>{movie.Position=TimeSpan.Zero;movie.Play();};
            movie.MediaFailed+=(_,_)=>{surface.Children.Clear();surface.Children.Add(Text("This video needs a codec or an installed player. Use Play video to open it.",11,Muted));};
            surface.Children.Add(movie);
        }
        health.Tick+=(_,_)=>
        {
            try
            {
                if(player != null && player.Player.error.errorCount > 0) { Fallback(); return; }
                if(video && player?.Player.currentMedia is { } media)
                {
                    int width=media.imageSourceWidth, height=media.imageSourceHeight;
                    if(width>0 && height>0) { aspect=(double)width/height;SizeVideo(); }
                }
            }
            catch(Exception ex) when(ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { Fallback(); }
        };
        surface.Loaded+=(_,_)=>
        {
            disposed=false;
            try
            {
                player=new WindowsPlayerHost();((ISupportInitialize)player).BeginInit();
                if(video)
                {
                    viewport=new Forms.Panel { BackColor=System.Drawing.Color.Black };
                    viewport.Controls.Add(player);viewport.Resize+=(_,_)=>SizeVideo();
                    native=new WindowsFormsHost { Child=viewport };
                }
                else { player.Dock=Forms.DockStyle.Fill;native=new WindowsFormsHost { Child=player }; }
                surface.Children.Add(native);((ISupportInitialize)player).EndInit();
                player.CreateControl();
                player.Player.uiMode=video?"none":"mini";player.Player.stretchToFit=true;
                if(video) { player.Player.enableContextMenu=false;player.Player.enableErrorDialogs=false; }
                player.Player.settings.autoStart=true;player.Player.settings.mute=video&&!prefs.ThumbnailSoundEnabled;
                player.Player.settings.setMode("loop",true);player.Player.URL=path;
                player.Player.controls.play();
                SizeVideo();
                health.Start();
            }
            catch(Exception ex) when(ex is COMException or InvalidOperationException or System.ComponentModel.Win32Exception or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            { Fallback(); }
        };
        surface.Unloaded+=(_,_)=>{disposed=true;health.Stop();player?.StopPlayback();native?.Dispose();native=null;player=null;viewport=null;surface.Children.Clear();};
        return surface;
    }

    static System.Drawing.Rectangle VideoPreviewBounds(int width,int height,double aspect)
    {
        if(width<=0 || height<=0) return System.Drawing.Rectangle.Empty;
        if(!double.IsFinite(aspect) || aspect<=0) aspect=16d/9;
        var filledWidth=Math.Max(width,(int)Math.Ceiling(height*aspect));
        var filledHeight=Math.Max(height,(int)Math.Ceiling(width/aspect));
        return new System.Drawing.Rectangle((width-filledWidth)/2,(height-filledHeight)/2,filledWidth,filledHeight);
    }
}
