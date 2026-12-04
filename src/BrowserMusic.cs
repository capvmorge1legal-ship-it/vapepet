using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

partial class VapePet
{
    sealed record BrowserTrack(string Tab, string Title, string Artist, bool Playing,
        double Position, double Duration, string Cover, long Received);
    sealed record BrowserCommand(string Tab, string Action, double Fraction);

    readonly object browserMusicLock = new object();
    BrowserTrack browserTrack;
    long browserMusicGeneration;
    BrowserCommand browserCommand;
    HttpListener browserMusicListener;
    bool musicFromBrowser;
    string browserCover;

    void StartBrowserMusic()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VapePet_music_bridge.key");
        if (!File.Exists(path)) return;
        try
        {
            string key = File.ReadAllText(path).Trim();
            if (key.Length != 64) return;
            var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:37196/");
            try { listener.Start(); }
            catch { listener.Close(); throw; }
            browserMusicListener = listener;
            FormClosed += delegate { listener.Close(); };
            _ = ReadBrowserMusic(listener, key);
        }
        catch (Exception ex) { GuardLog("браузерный плеер", ex); }
    }

    async Task ReadBrowserMusic(HttpListener listener, string key)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            try
            {
                var request = context.Request;
                if (request.HttpMethod != "POST" || request.Url.AbsolutePath != "/music" ||
                    request.Headers["Authorization"] != "Bearer " + key)
                {
                    context.Response.StatusCode = 403;
                    continue;
                }
                if (request.ContentLength64 < 1 || request.ContentLength64 > 262144)
                {
                    context.Response.StatusCode = 400;
                    continue;
                }
                byte[] body = new byte[(int)request.ContentLength64];
                await request.InputStream.ReadExactlyAsync(body).ConfigureAwait(false);
                var state = JsonSerializer.Deserialize<BrowserTrack>(body);
                if (state == null || string.IsNullOrWhiteSpace(state.Title) || string.IsNullOrWhiteSpace(state.Tab))
                {
                    context.Response.StatusCode = 400;
                    continue;
                }
                BrowserCommand command = null;
                lock (browserMusicLock)
                {
                    bool fresh = browserTrack != null && Environment.TickCount64 - browserTrack.Received < 5000;
                    if (!fresh || browserTrack.Tab == state.Tab || (state.Playing && !browserTrack.Playing))
                    {
                        if (browserTrack?.Tab != state.Tab) browserCommand = null;
                        browserTrack = state with { Received = Environment.TickCount64 };
                        browserMusicGeneration++;
                    }
                    if (browserCommand?.Tab == state.Tab && browserTrack.Tab == state.Tab)
                    {
                        command = browserCommand;
                        browserCommand = null;
                    }
                }
                byte[] reply = JsonSerializer.SerializeToUtf8Bytes(command);
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = reply.Length;
                await context.Response.OutputStream.WriteAsync(reply).ConfigureAwait(false);
            }
            catch (Exception) { try { context.Response.StatusCode = 400; } catch { } }
            finally { try { context.Response.Close(); } catch { } }
        }
    }

    long BrowserMusicGeneration()
    {
        lock (browserMusicLock) return browserMusicGeneration;
    }

    bool FreshBrowserMusic()
    {
        lock (browserMusicLock)
            return browserTrack != null && Environment.TickCount64 - browserTrack.Received < 5000;
    }

    bool RefreshBrowserMusic()
    {
        lock (browserMusicLock)
        {
        BrowserTrack track = browserTrack;
        if (track == null || Environment.TickCount64 - track.Received >= 5000)
        {
            if (musicFromBrowser)
            {
                lock (browserMusicLock) browserCommand = null;
                musicFromBrowser = false;
                mediaSession = null; mediaPlaying = false;
                mediaTitle = mediaArtist = mediaSource = "";
                mediaPosition = mediaDuration = TimeSpan.Zero;
                browserCover = null;
                mediaArtwork?.Dispose();
                mediaArtwork = null;
            }
            return false;
        }

        musicFromBrowser = true;
        mediaGenreStyle = 0; mediaIsMusic = true;
        mediaTitle = track.Title;
        mediaArtist = track.Artist ?? "";
        mediaSource = "YandexMusic";
        mediaPlaying = track.Playing;
        mediaPosition = BrowserMusicTime(track.Position);
        mediaDuration = BrowserMusicTime(track.Duration);
        if (browserCover != track.Cover || mediaArtwork == null)
        {
            if (browserCover != track.Cover) { mediaArtwork?.Dispose(); mediaArtwork = null; }
            browserCover = track.Cover;
            if (mediaArtwork == null && !string.IsNullOrEmpty(browserCover))
            {
                try
                {
                    using var stream = new MemoryStream(Convert.FromBase64String(browserCover));
                    using var image = Image.FromStream(stream);
                    if (image.Width <= 512 && image.Height <= 512) mediaArtwork = new Bitmap(image);
                }
                catch (ArgumentException) { }
                catch (FormatException) { }
            }
        }
        musicFloat?.Invalidate();
        return true;
        }
    }

    static TimeSpan BrowserMusicTime(double seconds) =>
        TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 86400) : 0);

    bool SendBrowserMusic(string action, double fraction = 0)
    {
        if (!musicFromBrowser) return false;
        lock (browserMusicLock)
        {
            if (browserTrack == null || Environment.TickCount64 - browserTrack.Received >= 5000) return false;
            browserCommand = new BrowserCommand(browserTrack.Tab, action, Math.Clamp(fraction, 0, 1));
            return true;
        }
    }
}
