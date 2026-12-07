using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed record ReleaseVersion(Version Base, int Candidate, int Revision) : IComparable<ReleaseVersion>
{
    static readonly Regex Tag = new Regex(
        @"^v?(?<major>[0-9]+)\.(?<minor>[0-9]+)(?:\.(?<patch>[0-9]+))?(?:-alive-rc(?<rc>[1-9][0-9]*)(?:\.(?<rev>[0-9]+))?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public bool IsCandidate => Candidate > 0;
    public static bool TryParse(string text, out ReleaseVersion version)
    {
        version = null;
        if (text == null) return false;
        var match = Tag.Match(text);
        if (!match.Success) return false;
        var numbers = new int[5];
        string[] groups = { "major", "minor", "patch", "rc", "rev" };
        for (int i = 0; i < groups.Length; i++)
            if (match.Groups[groups[i]].Success &&
                !int.TryParse(match.Groups[groups[i]].Value, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        version = new ReleaseVersion(new Version(numbers[0], numbers[1], numbers[2]), numbers[3], numbers[4]);
        return true;
    }

    public int CompareTo(ReleaseVersion other)
    {
        int basis = Base.CompareTo(other.Base);
        if (basis != 0) return basis;
        if (IsCandidate != other.IsCandidate) return IsCandidate ? -1 : 1;
        int candidate = Candidate.CompareTo(other.Candidate);
        return candidate == 0 ? Revision.CompareTo(other.Revision) : candidate;
    }

    public override string ToString() => IsCandidate
        ? Base + "-ALIVE-RC" + Candidate + (Revision == 0 ? "" : "." + Revision)
        : Base.ToString();
}

internal static class ReleaseUpdate
{
    internal const string Repository = "capvmorge1legal-ship-it/vapepet";
    const string Manifest = "SHA256SUMS.txt";
    const string ApplicationName = "VapePet.exe";
    const string HelperName = "VapePet-update.exe";
    const string StagePrefix = ".vapepet-update-";
    const string ReadyVariable = "VAPEPET_UPDATE_READY_EVENT";
    const string NoticeVariable = "VAPEPET_UPDATE_NOTICE";
    const string CleanupVariable = "VAPEPET_UPDATE_CLEANUP";
    const long MaxDownload = 512L * 1024 * 1024;
    static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    public static ReleaseVersion Current { get; } = ReadCurrent();
    public static string StartupNotice { get; private set; }

    internal sealed record Asset(string Name, Uri Url);
    internal sealed record Release(ReleaseVersion Version, Asset Manifest, Asset Executable, Asset Archive);
    internal sealed record Stage(string Path, string Hash);

    static ReleaseUpdate()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("VapePet-Updater/4.0");
    }

    static ReleaseVersion ReadCurrent()
    {
        string build = typeof(ReleaseUpdate).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!ReleaseVersion.TryParse(build?.Split('+')[0], out var version))
            throw new InvalidOperationException("Неверная версия сборки VapePet.");
        return version;
    }

    internal static Release SelectRelease(JsonElement list, ReleaseVersion current)
    {
        Release best = null;
        foreach (var item in list.EnumerateArray())
        {
            string tag = item.GetProperty("tag_name").GetString();
            if (item.GetProperty("draft").GetBoolean() ||
                item.GetProperty("prerelease").GetBoolean() != current.IsCandidate ||
                !ReleaseVersion.TryParse(tag, out var version) || version.IsCandidate != current.IsCandidate ||
                version.CompareTo(current) <= 0 || (best != null && version.CompareTo(best.Version) <= 0))
                continue;

            Asset manifest = null, executable = null, archive = null;
            foreach (var entry in item.GetProperty("assets").EnumerateArray())
            {
                string name = entry.GetProperty("name").GetString();
                if (!Uri.TryCreate(entry.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url) ||
                    url.Scheme != "https" || url.Host != "github.com" || !url.IsDefaultPort ||
                    url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
                    url.AbsolutePath != "/" + Repository + "/releases/download/" + Uri.EscapeDataString(tag) + "/" +
                        Uri.EscapeDataString(name))
                    continue;
                var asset = new Asset(name, url);
                if (name == Manifest) manifest = asset;
                else if (name == ApplicationName) executable = asset;
                else if (name == "VapePet-install.zip" || (version.IsCandidate &&
                    (string.Equals(name, "VapePet-" + tag.TrimStart('v', 'V') + ".zip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "VapePet-" + version + ".zip", StringComparison.OrdinalIgnoreCase)))) archive = asset;
            }
            best = new Release(version, manifest, executable, archive);
        }
        return best;
    }

    public static async Task<Release> FindAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Release best = null;
        for (int page = 1; ; page++)
        {
            string url = "https://api.github.com/repos/" + Repository + "/releases?per_page=100&page=" + page;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var data = await JsonDocument.ParseAsync(stream, cancellationToken: limit.Token);
            var next = SelectRelease(data.RootElement, Current);
            if (next != null && (best == null || next.Version.CompareTo(best.Version) > 0)) best = next;
            if (data.RootElement.GetArrayLength() < 100) return best;
        }
    }

    internal static string ManifestHash(string manifest, string file)
    {
        string result = null;
        using var lines = new StringReader(manifest);
        string line;
        while ((line = lines.ReadLine()) != null)
        {
            var entry = Regex.Match(line, @"^(?<hash>[0-9A-Fa-f]{64})[ \t]+\*?(?<file>[^\r\n]+)$");
            if (!entry.Success || entry.Groups["file"].Value != file) continue;
            if (result != null) throw new InvalidDataException("Повторная запись SHA-256 в манифесте.");
            result = entry.Groups["hash"].Value;
        }
        return result;
    }

    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void Verify(string path, string expected)
    {
        if (!string.Equals(Hash(path), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Файл обновления не прошёл проверку SHA-256.");
    }

    internal static void ExtractExecutable(string archive, string destination)
    {
        using var zip = ZipFile.OpenRead(archive);
        var executables = zip.Entries.Where(entry => string.Equals(entry.FullName, ApplicationName,
            StringComparison.OrdinalIgnoreCase)).ToArray();
        if (executables.Length != 1 || executables[0].Length <= 0 || executables[0].Length > MaxDownload)
            throw new InvalidDataException("Архив должен содержать один VapePet.exe в корне.");
        using var input = executables[0].Open();
        using var output = new FileStream(destination, FileMode.CreateNew);
        CopyBoundedAsync(input, output, MaxDownload, CancellationToken.None).GetAwaiter().GetResult();
    }

    static async Task CopyBoundedAsync(Stream input, Stream output, long maxBytes, CancellationToken cancellation)
    {
        byte[] buffer = new byte[128 * 1024];
        long total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > maxBytes) throw new InvalidDataException("Файл обновления превышает допустимый размер.");
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
        }
        if (total == 0) throw new InvalidDataException("Файл обновления пуст.");
    }

    static async Task Download(Asset asset, Stream output, long maxBytes, CancellationToken cancellation)
    {
        using var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException("Файл обновления превышает допустимый размер.");
        using var input = await response.Content.ReadAsStreamAsync(cancellation);
        await CopyBoundedAsync(input, output, maxBytes, cancellation);
    }

    public static async Task<Stage> PrepareAsync(Release release, string executable, Action<string> progress)
    {
        if (release.Manifest == null)
            throw new InvalidDataException("В выпуске нет SHA256SUMS.txt. Установите его вручную.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var data = new MemoryStream();
        await Download(release.Manifest, data, 65536, limit.Token);
        data.Position = 0;
        using var reader = new StreamReader(data);
        string manifest = await reader.ReadToEndAsync(limit.Token);
        string exeHash = ManifestHash(manifest, ApplicationName);
        string zipHash = release.Archive == null ? null : ManifestHash(manifest, release.Archive.Name);
        bool useExe = release.Executable != null && exeHash != null;
        if (!useExe && zipHash == null)
            throw new InvalidDataException("В выпуске нет ZIP или EXE с контрольной суммой.");

        string stage = Path.Combine(Path.GetDirectoryName(executable), StagePrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string candidate = Path.Combine(stage, ApplicationName);
            string downloadPath = useExe ? candidate : Path.Combine(stage, "download.zip");
            progress("Скачиваю VapePet " + release.Version + "…");
            using (var output = new FileStream(downloadPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await Download(useExe ? release.Executable : release.Archive, output, MaxDownload, limit.Token);
            progress("Проверяю SHA-256 обновления…");
            Verify(downloadPath, useExe ? exeHash : zipHash);
            if (!useExe)
            {
                ExtractExecutable(downloadPath, candidate);
                File.Delete(downloadPath);
                if (exeHash != null) Verify(candidate, exeHash);
            }
            var info = FileVersionInfo.GetVersionInfo(candidate);
            if (!ReleaseVersion.TryParse(info.ProductVersion?.Split('+')[0], out var version) ||
                version != release.Version || info.OriginalFilename != "VapePet.dll")
                throw new InvalidDataException("Версия или имя EXE не совпадает с выпуском.");
            File.Copy(executable, Path.Combine(stage, HelperName));
            return new Stage(stage, exeHash ?? Hash(candidate));
        }
        catch
        {
            RemoveStage(stage);
            throw;
        }
    }

    internal static void RemoveStage(string stage)
    {
        foreach (string name in new[] { ApplicationName, HelperName, "download.zip" })
            try { File.Delete(Path.Combine(stage, name)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(stage); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static string EventName(string token, string purpose) => @"Local\VapePet_Update_" + token + "_" + purpose;
    public static void BeginReplacement(Stage stage, string profile, Action exit)
    {
        string token = Path.GetFileName(stage.Path).Substring(StagePrefix.Length);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "helper"));
        using var proceed = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "proceed"));
        using var current = Process.GetCurrentProcess();
        var helper = new ProcessStartInfo(Path.Combine(stage.Path, HelperName))
        {
            WorkingDirectory = Path.GetDirectoryName(stage.Path), UseShellExecute = false, CreateNoWindow = true
        };
        helper.ArgumentList.Add("--apply-release-update");
        helper.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
        helper.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        helper.ArgumentList.Add(stage.Hash);
        helper.ArgumentList.Add(profile ?? "");
        using var child = Process.Start(helper) ?? throw new IOException("Не удалось запустить помощник обновления.");
        if (!ready.WaitOne(TimeSpan.FromSeconds(8))) throw new IOException("Помощник обновления не ответил.");
        proceed.Set();
        exit();
    }

    internal static bool Replace(string target, string candidate, string backup, string expected, Action<string, string> move,
        Func<bool> launchAndConfirm)
    {
        Verify(candidate, expected);
        string oldHash = Hash(target);
        File.Copy(target, backup);
        Verify(backup, oldHash);
        try
        {
            move(candidate, target);
            Verify(target, expected);
            if (!launchAndConfirm()) throw new IOException("Обновлённый VapePet не подтвердил запуск.");
            return true;
        }
        catch
        {
            if (!File.Exists(target) || !string.Equals(Hash(target), oldHash, StringComparison.OrdinalIgnoreCase))
            {
                Verify(backup, oldHash);
                string restoring = backup + ".restore";
                File.Copy(backup, restoring, true);
                File.Move(restoring, target, true);
            }
            Verify(target, oldHash);
            return false;
        }
    }

    static Process Launch(string target, string profile, string notice, string token, string readyEvent = null)
    {
        var info = new ProcessStartInfo(target) { WorkingDirectory = Path.GetDirectoryName(target), UseShellExecute = false };
        if (!string.IsNullOrEmpty(profile))
        {
            info.ArgumentList.Add("--rc2-isolated");
            info.ArgumentList.Add(profile);
        }
        info.Environment[NoticeVariable] = notice;
        info.Environment[CleanupVariable] = token + ":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        info.Environment.Remove(ReadyVariable);
        if (readyEvent != null) info.Environment[ReadyVariable] = readyEvent;
        return Process.Start(info) ?? throw new IOException("Не удалось перезапустить VapePet.");
    }

    static bool LaunchConfirmed(string target, string profile, string token)
    {
        string eventName = EventName(token, "application");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        using var child = Launch(target, profile, "updated", token, eventName);
        for (int i = 0; i < 45 && !child.HasExited; i++)
            if (ready.WaitOne(1000)) return !child.HasExited;
        if (!child.HasExited)
        {
            child.Kill();
            if (!child.WaitForExit(10000)) throw new IOException("Обновлённый VapePet не завершился для отката.");
        }
        return false;
    }

    public static bool TryRunHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || args[0] != "--apply-release-update") return false;
        exitCode = 2;
        string ownPath = Environment.ProcessPath;
        string stage = Path.GetDirectoryName(ownPath);
        string directory = Path.GetFileName(stage);
        if (args.Length != 5 || Path.GetFileName(ownPath) != HelperName || !directory.StartsWith(StagePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(directory.Substring(StagePrefix.Length), "N", out _) ||
            !int.TryParse(args[1], out int id) || !long.TryParse(args[2], out long started) ||
            !Regex.IsMatch(args[3], @"\A[0-9A-Fa-f]{64}\z")) return true;

        string token = directory.Substring(StagePrefix.Length);
        string target = null;
        string backup = Path.Combine(stage, "previous.exe");
        bool parentExited = false, committed = false;
        string profile = args[4];
        try
        {
            using var parent = Process.GetProcessById(id);
            if (parent.StartTime.ToUniversalTime().Ticks != started) return true;
            target = parent.MainModule.FileName;
            if (!string.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(stage), StringComparison.OrdinalIgnoreCase))
                return true;
            using var ready = EventWaitHandle.OpenExisting(EventName(token, "helper"));
            using var proceed = EventWaitHandle.OpenExisting(EventName(token, "proceed"));
            ready.Set();
            if (!proceed.WaitOne(15000) || !parent.WaitForExit(45000)) return true;
            parentExited = true;
            committed = Replace(target, Path.Combine(stage, ApplicationName), backup, args[3],
                (from, to) => File.Move(from, to, true), () => LaunchConfirmed(target, profile, token));
            if (committed)
            {
                try { File.Move(backup, Path.Combine(Path.GetDirectoryName(target), "VapePet-prev.exe"), true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                exitCode = 0;
            }
            else
            {
                using var restarted = Launch(target, profile, "rollback", token);
            }
        }
        catch (Exception ex)
        {
            // A verified backup remains available even if Windows also refuses the rollback.
            LogHelper(profile, ex);
            if (parentExited && !committed && target != null && File.Exists(target))
            {
                try
                {
                    Verify(target, Hash(ownPath));
                    using var restarted = Launch(target, profile, "rollback", token);
                }
                catch (Exception restartError) { LogHelper(profile, restartError); }
            }
        }
        return true;
    }

    static void LogHelper(string profile, Exception error)
    {
        try
        {
            string path = string.IsNullOrEmpty(profile) ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : profile;
            File.WriteAllText(Path.Combine(path, "VapePet_update.log"), error.Message);
        }
        catch { }
    }

    public static void MarkApplicationReady()
    {
        StartupNotice = Environment.GetEnvironmentVariable(NoticeVariable);
        string marker = Environment.GetEnvironmentVariable(ReadyVariable);
        string cleanup = Environment.GetEnvironmentVariable(CleanupVariable);
        Environment.SetEnvironmentVariable(ReadyVariable, null);
        Environment.SetEnvironmentVariable(NoticeVariable, null);
        Environment.SetEnvironmentVariable(CleanupVariable, null);
        if (!string.IsNullOrEmpty(marker))
        {
            try { using var ready = EventWaitHandle.OpenExisting(marker); ready.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
        }
        string[] fields = cleanup?.Split(':');
        if (fields?.Length == 2 && Guid.TryParseExact(fields[0], "N", out _) && int.TryParse(fields[1], out int updater))
            _ = Task.Run(() =>
            {
                try
                {
                    using var helper = Process.GetProcessById(updater);
                    if (!helper.WaitForExit(30000)) return;
                }
                catch (ArgumentException) { } // The helper has already exited.
                string stage = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath), StagePrefix + fields[0]);
                if (StartupNotice == "rollback")
                {
                    string backup = Path.Combine(stage, "previous.exe");
                    try
                    {
                        if (File.Exists(backup)) { Verify(backup, Hash(Environment.ProcessPath)); File.Delete(backup); }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                RemoveStage(stage);
            });
    }
}
