using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;

partial class VapePet
{
    GlobalSystemMediaTransportControlsSessionManager mediaManager;
    GlobalSystemMediaTransportControlsSession mediaSession;
    string mediaTitle = "", mediaArtist = "", mediaSource = "";
    bool mediaPlaying, mediaBusy;
    Bitmap mediaArtwork;
    TimeSpan mediaPosition, mediaDuration;
    int mediaPollT;
    bool browserMusicStarted;
    bool HasMusicSession => musicFromBrowser || mediaSession != null;

    async void MediaInit()
    {
        if (mediaBusy) return;
        mediaBusy = true;
        try
        {
            mediaManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex) { GuardLog("медиасессия", ex); }
        finally { mediaBusy = false; }
        MediaRefresh();
    }

    void MediaTick()
    {
        if (!browserMusicStarted)
        {
            browserMusicStarted = true;
            StartBrowserMusic();
        }
        if (++mediaPollT < 15) return;
        mediaPollT = 0;
        if (RefreshBrowserMusic()) return;
        if (mediaManager == null) { MediaInit(); return; }
        MediaRefresh();
    }

    GlobalSystemMediaTransportControlsSession FindMediaSession()
    {
        var current = mediaManager?.GetCurrentSession();
        if (current?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            return current;
        return mediaManager?.GetSessions().FirstOrDefault(session =>
            session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ?? current;
    }

    async void MediaRefresh()
    {
        if (mediaBusy || mediaManager == null) return;
        mediaBusy = true;
        try
        {
            var s = FindMediaSession();
            if (s == null)
            {
                mediaSession = null; mediaTitle = mediaArtist = mediaSource = "";
                mediaPlaying = false; mediaPosition = mediaDuration = TimeSpan.Zero;
                mediaArtwork?.Dispose(); mediaArtwork = null;
                BigRender(); return;
            }
            mediaSession = s;
            mediaSource = s.SourceAppUserModelId ?? "";
            var p = await s.TryGetMediaPropertiesAsync();
            if (musicFromBrowser) return;
            string title = p?.Title ?? "";
            string artist = p?.Artist ?? "";
            if (title != mediaTitle || artist != mediaArtist || p?.Thumbnail == null)
            {
                mediaArtwork?.Dispose(); mediaArtwork = null;
            }
            mediaTitle = title; mediaArtist = artist;
            if (p != null)
            {
                try
                {
                    if (p.Thumbnail != null && mediaArtwork == null)
                    {
                        using (IRandomAccessStreamWithContentType rs = await p.Thumbnail.OpenReadAsync())
                        {
                            uint len = (uint)Math.Min(rs.Size, 8 * 1024 * 1024);
                            using (DataReader dr = new DataReader(rs))
                            {
                                await dr.LoadAsync(len);
                                byte[] data = new byte[len];
                                dr.ReadBytes(data);
                                using (MemoryStream ms = new MemoryStream(data))
                                using (Image im = Image.FromStream(ms))
                                {
                                    Bitmap copy = new Bitmap(im);
                                    Bitmap old = mediaArtwork; mediaArtwork = copy;
                                    if (old != null) old.Dispose();
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            var pi = s.GetPlaybackInfo();
            mediaPlaying = pi != null && pi.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var tl = s.GetTimelineProperties();
            if (tl != null)
            {
                mediaPosition = tl.Position - tl.StartTime;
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
        if (SendBrowserMusic("toggle")) return;
        try
        {
            var session = FindMediaSession();
            if (session == null) return;
            var playback = session.GetPlaybackInfo();
            var controls = playback?.Controls;
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool accepted = controls?.IsPlayPauseToggleEnabled == true && await session.TryTogglePlayPauseAsync();
            if (!accepted)
            {
                if (playing && controls?.IsPauseEnabled == true) accepted = await session.TryPauseAsync();
                else if (!playing && controls?.IsPlayEnabled == true) accepted = await session.TryPlayAsync();
            }
            if (!accepted) LifeSay("Плеер не принял команду");
        }
        catch (Exception ex) { GuardLog("медиа: play/pause", ex); }
        MediaRefresh();
    }
    async void MediaNext()
    {
        if (SendBrowserMusic("next")) return;
        try { if (mediaSession != null) await mediaSession.TrySkipNextAsync(); }
        catch (Exception ex) { GuardLog("медиа: следующий", ex); }
        MediaRefresh();
    }
    async void MediaPrev()
    {
        if (SendBrowserMusic("previous")) return;
        try { if (mediaSession != null) await mediaSession.TrySkipPreviousAsync(); }
        catch (Exception ex) { GuardLog("медиа: предыдущий", ex); }
        MediaRefresh();
    }

    async void MediaSeek(double fraction)
    {
        if (SendBrowserMusic("seek", fraction)) return;
        var session = mediaSession;
        if (session == null || mediaDuration <= TimeSpan.Zero) return;
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline != null && session.GetPlaybackInfo()?.Controls.IsPlaybackPositionEnabled == true)
                await session.TryChangePlaybackPositionAsync(timeline.StartTime.Ticks + (long)(mediaDuration.Ticks * fraction));
        }
        catch (Exception ex) { GuardLog("медиа: перемотка", ex); }
        MediaRefresh();
    }

    static string MediaTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
