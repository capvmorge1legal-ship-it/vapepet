using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;

sealed record BrowserCommand(string Id, string Tab, string Action, double Fraction, long ExpiresAtUnixMs);

// Очередь не зависит от WinForms и HTTP: её поведение проверяется в headless-тестах.
sealed class BrowserCommandQueue
{
    public const int Capacity = 16;
    public const long LifetimeMs = 10000;
    sealed class Entry
    {
        public BrowserCommand Command;
        public long ExpiresAt;
        public bool Delivered;
    }

    readonly List<Entry> entries = new List<Entry>();
    readonly string session = Guid.NewGuid().ToString("N");
    long sequence;
    public int Count => entries.Count;
    public long Expired { get; private set; }
    public long Rejected { get; private set; }
    public long Unknown { get; private set; }
    public long Observed { get; private set; }
    public long Unobserved { get; private set; }
    public long UnconfirmedLegacy { get; private set; }

    public BrowserCommand Enqueue(string tab, string action, double fraction, long now)
    {
        Expire(now);
        if (string.IsNullOrWhiteSpace(tab) || entries.Count >= Capacity) { Rejected++; return null; }
        string id = "vp3-" + session + "-" + (++sequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var command = new BrowserCommand(id, tab, action, Math.Clamp(fraction, 0, 1),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + LifetimeMs);
        entries.Add(new Entry { Command = command, ExpiresAt = now + LifetimeMs });
        return command;
    }

    public void Expire(long now)
    {
        foreach (Entry entry in entries.Where(item => item.ExpiresAt <= now))
        {
            if (entry.Delivered) Unknown++;
            else Expired++;
        }
        entries.RemoveAll(entry => entry.ExpiresAt <= now);
    }

    public BrowserCommand Next(string tab, bool durable, long now)
    {
        Expire(now);
        Entry entry = entries.FirstOrDefault(item => item.Command.Tab == tab);
        if (entry == null || (!durable && entry.Delivered)) return null;
        entry.Delivered = true;
        return entry.Command;
    }

    public bool Acknowledge(string id, string tab, string status, bool observed)
    {
        int index = entries.FindIndex(entry => entry.Delivered && entry.Command.Id == id && entry.Command.Tab == tab);
        if (index < 0) return false;
        switch (status)
        {
            case "clicked":
            case "invoked":
            case "seeked":
                if (observed) Observed++; else Unobserved++;
                break;
            case "rejected": Rejected++; break;
            case "unknown": Unknown++; break;
            case "expired": Expired++; break;
            default: return false;
        }
        entries.RemoveAt(index);
        return true;
    }

    public void ResponseFinished(string id, bool durable)
    {
        // Protocols 1 and 2 cannot deduplicate across extension or script restarts.
        if (durable) return;
        UnconfirmedLegacy++;
        entries.RemoveAll(entry => entry.Command.Id == id);
    }

    public void Clear()
    {
        entries.Clear();
    }
}

partial class VapePet
{
    sealed record BrowserTrack(string Tab, string Title, string Artist, bool Playing,
        double Position, double Duration, string Cover, long Received,
        int Protocol = 0, string CommandId = null, string CommandStatus = null, string CommandDetail = null,
        bool CommandObserved = false);

    readonly object browserMusicLock = new object();
    readonly BrowserCommandQueue browserCommands = new BrowserCommandQueue();
    BrowserTrack browserTrack;
    long browserMusicGeneration;
    HttpListener browserMusicListener;
    bool musicFromBrowser;
    string browserCover;

    internal static string BrowserMusicKeyPath(string legacyDirectory = null)
    {
        const string fileName = "VapePet_music_bridge.key";
        string path = Rc2Profile.DataPath(fileName);
        if (!Rc2Profile.Active || File.Exists(path)) return path;
        return Path.Combine(legacyDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), fileName);
    }

    void StartBrowserMusic()
    {
        try
        {
            string path = BrowserMusicKeyPath();
            if (!File.Exists(path))
            {
                path = Rc2Profile.DataPath("VapePet_music_bridge.key");
                try
                {
                    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var writer = new StreamWriter(stream);
                    writer.Write(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
                }
                catch (IOException) when (File.Exists(path)) { }  // another instance created the key
            }
            string key = File.ReadAllText(path).Trim();
            if (key.Length != 64 || !key.All(Uri.IsHexDigit)) return;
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
            BrowserCommand command = null;
            bool durable = false;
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
                durable = state.Protocol == 3;
                lock (browserMusicLock)
                {
                    long now = Environment.TickCount64;
                    if (durable && !string.IsNullOrEmpty(state.CommandId))
                        browserCommands.Acknowledge(state.CommandId, state.Tab, state.CommandStatus, state.CommandObserved);
                    bool fresh = browserTrack != null && now - browserTrack.Received < 5000;
                    if (!fresh || browserTrack.Tab == state.Tab || (state.Playing && !browserTrack.Playing))
                    {
                        browserTrack = state with { Received = now };
                        browserMusicGeneration++;
                    }
                    if (browserTrack?.Tab == state.Tab)
                        command = browserCommands.Next(state.Tab, durable, now);
                }
                byte[] reply = JsonSerializer.SerializeToUtf8Bytes(command);
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = reply.Length;
                await context.Response.OutputStream.WriteAsync(reply).ConfigureAwait(false);
            }
            catch (Exception) { try { context.Response.StatusCode = 400; } catch { } }
            finally
            {
                if (command != null)
                    lock (browserMusicLock) browserCommands.ResponseFinished(command.Id, durable);
                try { context.Response.Close(); } catch { }
            }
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
                browserCommands.Clear();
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
            return browserCommands.Enqueue(browserTrack.Tab, action, fraction, Environment.TickCount64) != null;
        }
    }
}
