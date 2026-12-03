using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
namespace Fylr;
sealed partial class FylrWindow
{
    List<MediaPlayerChoice>? installedMediaPlayers;
    async Task<List<MediaPlayerChoice>> DiscoverMediaPlayers()
    {
        var custom = prefs.CustomMediaPlayers.ToArray();
        return installedMediaPlayers ??= await Task.Run(() => MediaPlayers.Installed(custom));
    }
    async void PlayInMediaPlayer(string path)
    {
        try
        {
            var players = await DiscoverMediaPlayers();
            var player = prefs.MediaPlayerId == "windows-media-player"
                ? players.FirstOrDefault(p => p.AppId?.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase) == true || p.AppId?.Contains("WindowsMediaPlayer", StringComparison.OrdinalIgnoreCase) == true) ?? players.FirstOrDefault(p => p.Id == "wmplayer.exe")
                : players.FirstOrDefault(p => p.Id == prefs.MediaPlayerId);
            if (player == null) { Notify("The selected player is unavailable. Choose an installed player in Settings → Files & folders → Media player."); return; }
            MediaPlayers.Open(player, path);
            PlayFeedback(FeedbackCue.Open);
            TrackRecent(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception)
        { Notify("Could not open the video: " + error.Message); }
    }
    FrameworkElement MediaPlayerOptions()
    {
        var panel = new StackPanel();
        var choice = new ComboBox { MinWidth=240, HorizontalAlignment=HorizontalAlignment.Left, DisplayMemberPath="Name", SelectedValuePath="Id" };
        AutomationProperties.SetName(choice,"Video playback application");
        panel.Children.Add(Text("Pictures and videos open in the built-in viewer and player. The Open video buttons send the file to the application chosen here.",12,Muted));
        panel.Children.Add(choice);
        choice.SelectionChanged += (_,_) => { if(choice.SelectedValue is string id) { prefs.MediaPlayerId=id; Save(); } };
        async void Refresh()
        {
            choice.IsEnabled=false; installedMediaPlayers=null;
            try
            {
                var players=await DiscoverMediaPlayers();
                var selected=prefs.MediaPlayerId;
                choice.ItemsSource=new[] { new MediaPlayerChoice("windows-media-player","Windows Media Player (automatic)") }.Concat(players).ToArray();
                choice.SelectedValue=selected;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            { Notify("Could not detect media players. " + error.Message); }
            finally { choice.IsEnabled=true; }
        }
        panel.Loaded += (_,_) => Refresh();
        panel.Children.Add(Capsule("\uE72C","Detect installed players",Refresh));
        panel.Children.Add(Capsule("\uE710","Add player…",()=>
        {
            var file=ChoosePath("Choose media player executable",Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),("Applications",new[]{".exe"}));
            if(file==null)return;
            var player=new MediaPlayerChoice("custom:"+Path.GetFullPath(file),Path.GetFileNameWithoutExtension(file),Path.GetFullPath(file));
            prefs.CustomMediaPlayers.RemoveAll(p=>string.Equals(p.Id,player.Id,StringComparison.OrdinalIgnoreCase));prefs.CustomMediaPlayers.Add(player);prefs.MediaPlayerId=player.Id;Save();Refresh();
        }));
        panel.Children.Add(Toggle("Open pictures and videos in the built-in viewer and player",prefs.UseBuiltInViewers,value=>{prefs.UseBuiltInViewers=value;Save();}));
        panel.Children.Add(Toggle("Enable sound in thumbnail and Quick View videos",prefs.ThumbnailSoundEnabled,value=>{prefs.ThumbnailSoundEnabled=value;prefs.MuteVideoPreviews=!value;}));
        return panel;
    }
}
