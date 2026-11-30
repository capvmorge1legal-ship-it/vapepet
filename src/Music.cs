using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Control;

partial class VapePet
{
    GlobalSystemMediaTransportControlsSessionManager mediaManager;
    GlobalSystemMediaTransportControlsSession mediaSession;
    string mediaTitle = "", mediaArtist = "", mediaSource = "";
    bool mediaPlaying, mediaBusy;
    TimeSpan mediaPosition, mediaDuration;
    int mediaPollT;

    async void MediaInit()
    {
        if (mediaBusy) return;
        mediaBusy = true;
        try
        {
            mediaManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            MediaRefresh();
        }
        catch (Exception ex) { GuardLog("медиасессия", ex); }
        finally { mediaBusy = false; }
    }

    void MediaTick()
    {
        if (++mediaPollT < 30) return;
        mediaPollT = 0;
        if (mediaManager == null) { MediaInit(); return; }
        MediaRefresh();
    }

    async void MediaRefresh()
    {
        if (mediaBusy || mediaManager == null) return;
        mediaBusy = true;
        try
        {
            GlobalSystemMediaTransportControlsSession s = mediaManager.GetCurrentSession();
            if (s == null)
            {
                mediaSession = null; mediaTitle = mediaArtist = mediaSource = "";
                mediaPlaying = false; mediaPosition = mediaDuration = TimeSpan.Zero;
                BigRender(); return;
            }
            mediaSession = s;
            mediaSource = s.SourceAppUserModelId ?? "";
            var p = await s.TryGetMediaPropertiesAsync();
            if (p != null)
            {
                mediaTitle = p.Title ?? "";
                mediaArtist = p.Artist ?? "";
            }
            var pi = s.GetPlaybackInfo();
            mediaPlaying = pi != null && pi.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var tl = s.GetTimelineProperties();
            if (tl != null)
            {
                mediaPosition = tl.Position;
                mediaDuration = tl.EndTime > tl.StartTime ? tl.EndTime - tl.StartTime : TimeSpan.Zero;
            }
            BigRender();
        }
        catch (Exception ex) { GuardLog("медиа: обновление", ex); }
        finally { mediaBusy = false; }
    }

    bool MediaIsYandex
    {
        get
        {
            string s = (mediaSource + " " + mediaTitle + " " + mediaArtist).ToLowerInvariant();
            return s.Contains("yandex") || s.Contains("яндекс");
        }
    }

    async void MediaToggle()
    {
        try { if (mediaSession != null) await mediaSession.TryTogglePlayPauseAsync(); }
        catch (Exception ex) { GuardLog("медиа: play/pause", ex); }
        MediaRefresh();
    }
    async void MediaNext()
    {
        try { if (mediaSession != null) await mediaSession.TrySkipNextAsync(); }
        catch (Exception ex) { GuardLog("медиа: следующий", ex); }
        MediaRefresh();
    }
    async void MediaPrev()
    {
        try { if (mediaSession != null) await mediaSession.TrySkipPreviousAsync(); }
        catch (Exception ex) { GuardLog("медиа: предыдущий", ex); }
        MediaRefresh();
    }

    static string MediaTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
