extern alias Foundation;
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
using System.Text;
using System.Threading.Tasks;

internal sealed record ReleaseVersion(Version Base, int Candidate, int Revision, int Alpha = 0) : IComparable<ReleaseVersion>
{
    static readonly Regex Tag = new Regex(
        @"^v?(?<major>[0-9]+)\.(?<minor>[0-9]+)(?:\.(?<patch>[0-9]+))?(?:-alive-rc(?<rc>[1-9][0-9]*)(?:\.(?<rev>[0-9]+))?|-alpha\.(?<alpha>[1-9][0-9]*))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public bool IsCandidate => Candidate > 0;
    public bool IsAlpha => Alpha > 0;
    public bool IsPrerelease => IsAlpha || IsCandidate;
    public string Channel => IsAlpha ? "Alpha" : IsCandidate ? "RC" : "Stable";
    public static bool TryParse(string text, out ReleaseVersion version)
    {
        version = null;
        if (text == null) return false;
        var match = Tag.Match(text);
        if (!match.Success) return false;
        var numbers = new int[6];
        string[] groups = { "major", "minor", "patch", "rc", "rev", "alpha" };
        for (int i = 0; i < groups.Length; i++)
            if (match.Groups[groups[i]].Success &&
                !int.TryParse(match.Groups[groups[i]].Value, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        version = new ReleaseVersion(new Version(numbers[0], numbers[1], numbers[2]), numbers[3], numbers[4], numbers[5]);
        return true;
    }

    public int CompareTo(ReleaseVersion other)
    {
        int basis = Base.CompareTo(other.Base);
        if (basis != 0) return basis;
        if (IsAlpha || other.IsAlpha) return IsAlpha == other.IsAlpha ? Alpha.CompareTo(other.Alpha) : IsAlpha ? -1 : 1;
        if (IsCandidate != other.IsCandidate) return IsCandidate ? -1 : 1;
        int candidate = Candidate.CompareTo(other.Candidate);
        return candidate == 0 ? Revision.CompareTo(other.Revision) : candidate;
    }

    public override string ToString() => IsAlpha ? Base + "-Alpha." + Alpha : IsCandidate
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
                item.GetProperty("prerelease").GetBoolean() != current.IsPrerelease ||
                !ReleaseVersion.TryParse(tag, out var version) || version.Channel != current.Channel ||
                version.CompareTo(current) <= 0 || current.IsAlpha && version == RejectedAlpha() || (best != null && version.CompareTo(best.Version) <= 0))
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
                else if (name == "VapePet-install.zip" || (version.IsAlpha && name == "VapePet-5.0-Alpha2-candidate.zip") ||
                    (version.IsCandidate &&
                    (string.Equals(name, "VapePet-" + tag.TrimStart('v', 'V') + ".zip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "VapePet-" + version + ".zip", StringComparison.OrdinalIgnoreCase)))) archive = asset;
            }
            if (version.IsAlpha && (manifest == null || executable == null)) continue;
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

    public static Task<Stage> PrepareAsync(Release release,string executable,Action<string> progress) =>
        PrepareAsync(release,executable,progress,Download);

    internal static async Task<Stage> PrepareAsync(Release release,string executable,Action<string> progress,
        Func<Asset,Stream,long,CancellationToken,Task> download)
    {
        if (release.Version.Channel != Current.Channel || release.Version.CompareTo(Current) <= 0 ||
            (Current.IsAlpha && release.Version == RejectedAlpha()))
            throw new InvalidDataException("Версия не подходит для обновления этого канала.");
        if (release.Manifest == null)
            throw new InvalidDataException("В выпуске нет SHA256SUMS.txt. Установите его вручную.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var data = new MemoryStream();
        await download(release.Manifest, data, 65536, limit.Token);
        data.Position = 0;
        using var reader = new StreamReader(data);
        string manifest = await reader.ReadToEndAsync(limit.Token);
        string exeHash = ManifestHash(manifest, ApplicationName);
        string zipHash = release.Archive == null ? null : ManifestHash(manifest, release.Archive.Name);
        bool useExe = release.Executable != null && exeHash != null;
        if (Current.IsAlpha && !useExe) throw new InvalidDataException("Alpha требует EXE с SHA-256.");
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
                await download(useExe ? release.Executable : release.Archive, output, MaxDownload, limit.Token);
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
            if (Current.IsAlpha)
            {
                foreach (string dependency in AlphaDependencies)
                {
                    string path=Path.Combine(Path.GetDirectoryName(executable),dependency);
                    string expected=ManifestHash(manifest,dependency);
                    if (expected==null || !Rc2Profile.PlainPath(path))
                        throw new InvalidDataException("Используйте полный архив Alpha для смены зависимостей.");
                    Verify(path,expected);
                    string helperDependency=Path.Combine(stage,dependency);
                    File.Copy(path,helperDependency);
                    Verify(helperDependency,expected);
                }
            }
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
        foreach (string name in new[] { ApplicationName, HelperName, "download.zip" }.Concat(AlphaDependencies))
            try { File.Delete(Path.Combine(stage, name)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(stage); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static string EventName(string token, string purpose) => @"Local\VapePet_Update_" + token + "_" + purpose;
    public static void BeginReplacement(Stage stage, string profile, Action exit) => BeginReplacement(stage,profile,exit,null);

    internal static void BeginReplacement(Stage stage,string profile,Action exit,string probe)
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
        if (probe != null) helper.ArgumentList.Add(probe);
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

    static Process Launch(string target,string profile,string notice,string token,string readyEvent=null,string probe=null)
    {
        var info = new ProcessStartInfo(target) { WorkingDirectory = Path.GetDirectoryName(target), UseShellExecute = false };
        if (!string.IsNullOrEmpty(profile))
        {
            info.ArgumentList.Add(probe!=null ? "--alpha-delivery-child" : Current.IsAlpha ? "--alpha-profile" : "--rc2-isolated");
            info.ArgumentList.Add(profile);
        }
        if (probe!=null)
        {
            info.ArgumentList.Add(probe);
            info.CreateNoWindow=true;
        }
        info.Environment[NoticeVariable] = notice;
        info.Environment[CleanupVariable] = token + ":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        info.Environment.Remove(ReadyVariable);
        if (readyEvent != null) info.Environment[ReadyVariable] = readyEvent;
        return Process.Start(info) ?? throw new IOException("Не удалось перезапустить VapePet.");
    }

    static bool LaunchConfirmed(string target,string profile,string token,string probe=null)
    {
        string eventName = EventName(token, "application");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        using var child = Launch(target,profile,"updated",token,eventName,probe);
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
        if (args.Length is not (5 or 6) || args.Length==6 && (!Current.IsAlpha || args[5] is not ("pass" or "fail")) ||
            Path.GetFileName(ownPath) != HelperName || !directory.StartsWith(StagePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(directory.Substring(StagePrefix.Length), "N", out _) ||
            !int.TryParse(args[1], out int id) || !long.TryParse(args[2], out long started) ||
            !Regex.IsMatch(args[3], @"\A[0-9A-Fa-f]{64}\z")) return true;

        string token = directory.Substring(StagePrefix.Length);
        string target = null;
        string backup = Path.Combine(stage, "previous.exe");
        bool parentExited = false, committed = false;
        string profile = args[4];
        string probe=args.Length==6 ? args[5] : null;
        string profileHint=Path.Combine(Path.GetDirectoryName(stage),AlphaProfileHint);
        byte[] previousHint=null;
        string snapshot=null;
        ReleaseVersion incoming=null;
        Mutex updateGuard=null;
        bool snapshotReady=false;
        try
        {
            using var parent = Process.GetProcessById(id);
            if (parent.StartTime.ToUniversalTime().Ticks != started) return true;
            target = parent.MainModule.FileName;
            if (!string.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(stage), StringComparison.OrdinalIgnoreCase))
                return true;
            if (Current.IsAlpha)
            {
                if (!Rc2Profile.IsAlphaProfile(profile) || Path.GetFileName(target)!=ApplicationName ||
                    !Rc2Profile.PlainPath(stage) || !Rc2Profile.PlainPath(target) || !Rc2Profile.PlainPath(profileHint) ||
                    probe!=null && !IsProbeProfile(profile,Path.GetDirectoryName(target))) return true;
                Verify(target,Hash(ownPath));
                var candidate=Path.Combine(stage,ApplicationName);
                Verify(candidate,args[3]);
                if (!Rc2Profile.PlainPath(candidate) || !ReleaseVersion.TryParse(FileVersionInfo.GetVersionInfo(candidate)
                        .ProductVersion?.Split('+')[0],out incoming) || !incoming.IsAlpha ||
                    incoming.CompareTo(Current)<=0 || incoming==RejectedAlpha())return true;
                updateGuard=new Mutex(false,AlphaUpdateMutexName(),out bool created);
                if(!created)return true;
            }
            using var ready = EventWaitHandle.OpenExisting(EventName(token, "helper"));
            using var proceed = EventWaitHandle.OpenExisting(EventName(token, "proceed"));
            ready.Set();
            if (!proceed.WaitOne(15000) || !parent.WaitForExit(45000)) return true;
            parentExited = true;
            if(Current.IsAlpha)
            {
                previousHint=File.Exists(profileHint)?File.ReadAllBytes(profileHint):null;
                snapshot=Path.Combine(stage,"profile-before");
                using(var writer=Rc2Profile.LockExistingAlphaProfile(profile))CopyProfile(profile,snapshot,false);
                snapshotReady=true;
            }
            committed = Replace(target, Path.Combine(stage, ApplicationName), backup, args[3],
                (from, to) => File.Move(from, to, true), () =>
                {
                    if(Current.IsAlpha) WriteAtomic(profileHint,Encoding.UTF8.GetBytes(profile));
                    return LaunchConfirmed(target,profile,token,probe);
                });
            if (committed)
            {
                try { File.Move(backup, Path.Combine(Path.GetDirectoryName(target), "VapePet-prev.exe"), true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if(Current.IsAlpha) DeleteProfileSnapshot(snapshot);
                exitCode = 0;
            }
            else
            {
                if(Current.IsAlpha) RollbackAlpha(profile,snapshot,profileHint,previousHint,incoming);
                using var restarted = Launch(target,profile,"rollback",token,probe:probe);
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
                    if(Current.IsAlpha && snapshotReady && Directory.Exists(snapshot))
                        RollbackAlpha(profile,snapshot,profileHint,previousHint,incoming);
                    using var restarted = Launch(target,profile,"rollback",token,probe:probe);
                }
                catch (Exception restartError) { LogHelper(profile, restartError); }
            }
        }
        finally { updateGuard?.Dispose(); }
        return true;
    }

    static void LogHelper(string profile, Exception error)
    {
        try
        {
            if(Current.IsAlpha)
            {
                if(!Rc2Profile.IsAlphaProfile(profile))return;
                string log=Path.Combine(profile,"logs","update.log");
                if(Rc2Profile.PlainPath(log))File.WriteAllText(log,error.Message);
                return;
            }
            string path = string.IsNullOrEmpty(profile) ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : profile;
            File.WriteAllText(Path.Combine(path, "VapePet_update.log"), error.Message);
        }
        catch { }
    }

    const string AlphaProfileHint="VapePet-alpha-profile.txt";
    const string AlphaRejected="VapePet-alpha-rejected.txt";
    static readonly string[] AlphaDependencies=["D3DCompiler_47_cor3.dll","PenImc_cor3.dll","PresentationNative_cor3.dll",
        "vcruntime140_cor3.dll","wpfgfx_cor3.dll"];
    static readonly string[] ProfileSections=["settings","checkpoint","backup","memory"];

    static string InstallDirectory()
    {
        string directory=Path.GetDirectoryName(Environment.ProcessPath);
        return Path.GetFileName(Environment.ProcessPath)==HelperName ? Path.GetDirectoryName(directory) : directory;
    }

    static string AlphaUpdateMutexName() => @"Local\VapePet_AlphaUpdate_" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(InstallDirectory().ToUpperInvariant())));

    internal static bool AlphaUpdateBlocksStartup()
    {
        if(!Current.IsAlpha||!Mutex.TryOpenExisting(AlphaUpdateMutexName(),out var marker))return false;
        using(marker)
        {
            string cleanup=Environment.GetEnvironmentVariable(CleanupVariable);
            string[] fields=cleanup?.Split(':');
            if(fields?.Length!=2||!Guid.TryParseExact(fields[0],"N",out _)||
                !int.TryParse(fields[1],out int helperId))return true;
            try
            {
                using var helper=Process.GetProcessById(helperId);
                string expected=Path.Combine(InstallDirectory(),StagePrefix+fields[0],HelperName);
                return !string.Equals(helper.MainModule.FileName,expected,StringComparison.OrdinalIgnoreCase);
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return true; }
        }
    }

    internal static string PinnedAlphaProfile()
    {
        string hint=Path.Combine(InstallDirectory(),AlphaProfileHint);
        if (!File.Exists(hint) || !Rc2Profile.PlainPath(hint) || new FileInfo(hint).Length>32768) return null;
        string profile=File.ReadAllText(hint);
        if(!Rc2Profile.IsAlphaProfile(profile))throw new InvalidDataException("Закреплённый профиль Alpha недоступен.");
        return profile;
    }

    static ReleaseVersion RejectedAlpha()
    {
        string file=Path.Combine(InstallDirectory(),AlphaRejected);
        return File.Exists(file)&&Rc2Profile.PlainPath(file)&&new FileInfo(file).Length<=80&&
            ReleaseVersion.TryParse(File.ReadAllText(file),out var version)&&version.IsAlpha ? version : null;
    }

    static void WriteAtomic(string path,byte[] content)
    {
        if(!Rc2Profile.PlainPath(path))throw new IOException("Недопустимый путь обновления.");
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(content);output.Flush(true);}
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }

    static void CopyProfile(string profile,string snapshot,bool restore)
    {
        foreach(string name in ProfileSections)
        {
            string source=Path.Combine(restore?snapshot:profile,name);
            string target=Path.Combine(restore?profile:snapshot,name);
            if(!Rc2Profile.PlainPath(source)||!Rc2Profile.PlainPath(target)||
                Directory.EnumerateDirectories(source).Any())throw new IOException("Недопустимая структура профиля Alpha.");
            Directory.CreateDirectory(target);
            if(Directory.EnumerateDirectories(target).Any())throw new IOException("Недопустимая структура каталога назначения.");
            var files=Directory.EnumerateFiles(source).ToArray();
            foreach(string file in files)
            {
                if(!Rc2Profile.PlainPath(file))throw new IOException("Недопустимый файл профиля Alpha.");
                WriteAtomic(Path.Combine(target,Path.GetFileName(file)),File.ReadAllBytes(file));
            }
            if(restore)
            {
                foreach(string file in Directory.EnumerateFiles(target))
                {
                    if(!Rc2Profile.PlainPath(file))throw new IOException("Недопустимый файл профиля Alpha.");
                    if(!File.Exists(Path.Combine(source,Path.GetFileName(file))))File.Delete(file);
                }
            }
        }
    }

    static void DeleteProfileSnapshot(string snapshot)
    {
        foreach(string section in ProfileSections)
        {
            string directory=Path.Combine(snapshot,section);
            foreach(string file in Directory.EnumerateFiles(directory))File.Delete(file);
            Directory.Delete(directory);
        }
        Directory.Delete(snapshot);
    }

    static void RollbackAlpha(string profile,string snapshot,string hint,byte[] previousHint,ReleaseVersion attempted)
    {
        using(var writer=Rc2Profile.LockExistingAlphaProfile(profile))CopyProfile(profile,snapshot,true);
        if(previousHint==null)File.Delete(hint);
        else WriteAtomic(hint,previousHint);
        WriteAtomic(Path.Combine(InstallDirectory(),AlphaRejected),Encoding.UTF8.GetBytes(attempted.ToString()));
        DeleteProfileSnapshot(snapshot);
    }

    internal static bool IsProbeProfile(string profile,string directory) =>
        string.Equals(Path.GetDirectoryName(profile),directory,StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(directory,"alpha-headless.fixture")) &&
        Rc2Profile.PlainPath(Path.Combine(directory,"alpha-headless.fixture"));

    internal static bool TryDeliveryProbe(string[] args,out int exit)
    {
        exit=2;
        if(args.Length!=3||args[0] is not ("--alpha-delivery-test" or "--alpha-delivery-child" or "--alpha-delivery-blocked"))return false;
        string profile=args[1];
        string outcome=args[2];
        string directory=InstallDirectory();
        if(!Current.IsAlpha||outcome is not ("pass" or "fail")||!IsProbeProfile(profile,directory))return true;
        try
        {
            if(args[0]=="--alpha-delivery-child")
            {
                using var owner=Rc2Profile.Open(profile,out var error)??throw new IOException(error);
                var store=Rc2Profile.Checkpoints();
                if(store.Load().PendingInputs.Length!=1||
                    File.ReadAllText(Rc2Profile.PathIn("settings","VapePet.txt"))!="synthetic settings")
                    throw new IOException("Synthetic profile data lost.");
                if(Environment.GetEnvironmentVariable(NoticeVariable)=="rollback")
                {
                    File.WriteAllText(Path.Combine(directory,"probe-rollback.txt"),Hash(Environment.ProcessPath));
                    exit=0;
                    return true;
                }
                if(outcome=="fail")
                {
                    File.WriteAllText(Rc2Profile.PathIn("settings","VapePet.txt"),"partial write");
                    File.WriteAllText(Rc2Profile.PathIn("settings","new.txt"),"created before confirmation");
                    return true;
                }
                using(var ready=EventWaitHandle.OpenExisting(Environment.GetEnvironmentVariable(ReadyVariable)))ready.Set();
                File.WriteAllText(Path.Combine(directory,"probe-ready.txt"),Hash(Environment.ProcessPath));
                // The helper verifies the child is still alive when readiness is observed.
                for(int i=0;i<100 && !File.Exists(Path.Combine(directory,"VapePet-prev.exe"));i++)Thread.Sleep(30);
                exit=0;
                return true;
            }

            var targetVersion=new ReleaseVersion(new Version(5,0,0),0,0,2);
            var fixture=Path.Combine(directory,"fixture");
            string prefix="https://github.com/"+Repository+"/releases/download/";
            string Manifest="SHA256SUMS.txt";
            var examples=new[] {
                new { tag_name="v5.0.0-alpha.2", draft=false, prerelease=true },
                new { tag_name="v5.0.0-alpha.1", draft=false, prerelease=true },
                new { tag_name="v5.0.0-alpha.3", draft=true, prerelease=true },
                new { tag_name="v8.0.0-ALIVE-RC1", draft=false, prerelease=true },
                new { tag_name="v7.0.0", draft=false, prerelease=false }
            }.Select(e=>new { e.tag_name,e.draft,e.prerelease,assets=new[]{"VapePet.exe",Manifest}
                .Select(name=>new {name,browser_download_url=prefix+e.tag_name+"/"+name}).ToArray()});
            var releases=JsonSerializer.SerializeToElement(examples);
            var release=SelectRelease(releases,Current);
            if(args[0]=="--alpha-delivery-blocked")
            {
                exit=release==null && RejectedAlpha()==targetVersion ? 0 : 2;
                return true;
            }
            if(release?.Version!=targetVersion ||
                SelectRelease(releases,targetVersion)!=null ||
                SelectRelease(releases,new(new Version(4,1,0),1,0))?.Version.Channel!="RC" ||
                SelectRelease(releases,new(new Version(4,1,0),0,0))?.Version.Channel!="Stable")
                throw new IOException("Alpha channel isolation or version selection failed.");

            using(var owner=Rc2Profile.Open(profile,out var error)??throw new IOException(error))
            {
                var store=Rc2Profile.Checkpoints();
                var twin=new Foundation::VapePet.Simulation.DigitalTwin();
                twin.Life.Enqueue(new(1000,"diagnostic","pending Alpha input"));
                Rc2Profile.SaveSettingsText("VapePet.txt","synthetic settings");
                if(!store.Save(twin.CreateDocument()).Success)throw new IOException("Could not save synthetic profile.");
                string before=Hash(Environment.ProcessPath);
                async Task Reader(Asset asset,Stream stream,long max,CancellationToken cancel)
                {
                    using var payload=File.OpenRead(Path.Combine(fixture,asset.Name));
                    await CopyBoundedAsync(payload,stream,max,cancel);
                }
                async Task Corrupt(Asset asset,Stream stream,long max,CancellationToken cancel)
                {
                    if(asset.Name!=ApplicationName)await Reader(asset,stream,max,cancel);
                    else await stream.WriteAsync(new byte[]{1,2,3},cancel);
                }
                try
                {
                    PrepareAsync(release,Environment.ProcessPath,_=>{},Corrupt).GetAwaiter().GetResult();
                    throw new IOException("A corrupt download was accepted.");
                }
                catch(InvalidDataException) { }
                if(Hash(Environment.ProcessPath)!=before)throw new IOException("Corrupt download touched current EXE.");
                var stage=PrepareAsync(release,Environment.ProcessPath,_=>{},Reader).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(directory,"probe-stage.txt"),stage.Path);
                BeginReplacement(stage,profile,()=>{},outcome);
                exit=0;
            }
        }
        catch(Exception ex){File.WriteAllText(Path.Combine(directory,"probe-error.txt"),ex.ToString());}
        return true;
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
