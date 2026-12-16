extern alias Foundation;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Foundation::VapePet.Simulation;

internal static class Rc2Profile
{
    const string Alpha1 = "VapePet-5.0-Alpha1";
    const string Alpha2 = "VapePet-5.0-Alpha2";
    internal static string ProfileName => ReleaseUpdate.Current.Alpha == 1 ? Alpha1 : Alpha2;
    static string Marker(string path) => string.Equals(Path.GetFileName(path),Alpha1,StringComparison.OrdinalIgnoreCase)
        ? ".vapepet-alpha1" : ".vapepet-alpha2";
    static string MarkerText(string path) => Marker(path) == ".vapepet-alpha1"
        ? "VapePet Alpha 1 profile\n" : "VapePet Alpha 2 profile\n";
    public static string DirectoryPath { get; private set; }
    internal static bool Shadow { get; set; }
    public static bool Active => DirectoryPath != null;
    public static string MutexName => @"Local\VapePet_Alpha2_" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DirectoryPath.ToUpperInvariant())));

    internal static string PathIn(string section, string name)
    {
        if (!Active || Path.GetFileName(name) != name || name.Contains(':') || name is "" or "." or ".." ||
            section is not ("settings" or "memory" or "logs" or "checkpoint" or "backup" or "temporary" or "locks"))
            throw new InvalidOperationException("Invalid Alpha profile path");
        string path = Path.Combine(DirectoryPath, section, name);
        if (section != "locks" && !PlainPath(path)) throw new IOException("Aliased Alpha profile path");
        return path;
    }

    public static string DataPath(string name) => PathIn(
        name.EndsWith(".log",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".flag",StringComparison.OrdinalIgnoreCase)
            ? "logs" : name == "VapePet_alive_memory.json" ? "memory" : "settings", name);

    internal static void SaveSettingsText(string name,string text)
    {
        string path=PathIn("settings",name);
        string temporary=PathIn("temporary",name+"."+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(Encoding.UTF8.GetBytes(text));
                file.Flush(true);
            }
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }

    internal static TwinStore Checkpoints() => new(PathIn("checkpoint","twin.json"),
        PathIn("backup","twin.json.bak"),PathIn("temporary","checkpoint"));

    // The returned handle is held from before profile I/O until the owning process exits.
    internal static FileStream Open(string request, out string error)
    {
        FileStream owner = null;
        error = "Expected an absolute local Alpha profile path named " + ProfileName + " without junctions or symlinks.";
        try
        {
            if (Active || !TryAbsolutePath(request,out var root) ||
                (!string.Equals(Path.GetFileName(root),ProfileName,StringComparison.OrdinalIgnoreCase) &&
                    !(ReleaseUpdate.Current.Alpha > 1 && IsAlphaProfile(root))) || !PlainPath(root))
                return null;
            string[] oldRoots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VapePet-ALIVE-RC2"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"VapePet")
            ];
            error = "The Alpha profile path overlaps a legacy data directory.";
            if (oldRoots.Any(old => !string.IsNullOrEmpty(old) && Within(root,old))) return null;

            error = "Could not open the dedicated Alpha profile.";
            Directory.CreateDirectory(root);
            string marker = Path.Combine(root,Marker(root));
            string lockDir = Path.Combine(root,"locks");
            string lockPath = Path.Combine(lockDir,"writer.lock");
            if (!PlainPath(marker) || !PlainPath(lockPath)) return null;
            if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(root).Any(p =>
                !string.Equals(p,lockDir,StringComparison.OrdinalIgnoreCase))) return null;
            Directory.CreateDirectory(lockDir);
            if (Directory.EnumerateFileSystemEntries(lockDir).Any(p =>
                !string.Equals(p,lockPath,StringComparison.OrdinalIgnoreCase))) return null;
            error = "Could not acquire the Alpha profile's writer lock.";
            owner = new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);

            error = "The Alpha profile marker or a profile data path is invalid.";
            if (!File.Exists(marker))
            {
                using var stream = new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                stream.Write(Encoding.UTF8.GetBytes(MarkerText(root)));
                stream.Flush(true);
            }
            if (File.ReadAllText(marker) != MarkerText(root)) return null;
            if (!PlainContents(root,lockPath)) return null;
            foreach (string section in new[] {"settings","memory","logs","checkpoint","backup","temporary"})
                Directory.CreateDirectory(Path.Combine(root,section));
            DirectoryPath = root;
            var acquired = owner;
            owner = null;
            return acquired;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { error += " " + ex.Message; return null; }
        finally { owner?.Dispose(); }
    }

    internal static bool IsAlphaProfile(string request)
    {
        if(!TryAbsolutePath(request,out var root) || !string.Equals(root,request,StringComparison.OrdinalIgnoreCase) ||
            !new[]{Alpha1,Alpha2}.Contains(Path.GetFileName(root),StringComparer.OrdinalIgnoreCase))return false;
        string marker=Path.Combine(root,Marker(root));
        return File.Exists(marker)&&PlainPath(marker)&&new FileInfo(marker).Length<=64&&File.ReadAllText(marker)==MarkerText(root);
    }

    internal static FileStream LockExistingAlphaProfile(string profile)
    {
        if(!IsAlphaProfile(profile))throw new IOException("Ожидался существующий профиль Alpha.");
        string path=Path.Combine(profile,"locks","writer.lock");
        if(!PlainPath(path))throw new IOException("Недопустимый путь блокировки.");
        return new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    }

    internal static void WriteStartupFailure(string defaultProfile, System.Collections.Generic.IEnumerable<string> stages)
    {
        try
        {
            if (!TryAbsolutePath(defaultProfile, out var profile)) return;
            string directory = Path.Combine(Path.GetDirectoryName(profile)!, ProfileName + "-diagnostics");
            string log = Path.Combine(directory, "startup-error.log");
            if (!PlainPath(log)) return;
            Directory.CreateDirectory(directory);
            File.WriteAllLines(log, stages, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Console.Error.WriteLine(ex.Message); }
    }

    // Legacy preview entry points are unreachable from the Alpha executable.
    public static bool SetUp(string requested) => false;

    static bool Within(string path,string root) =>
        string.Equals(path,root,StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    public static bool TryAbsolutePath(string input,out string path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(input) || !Path.IsPathFullyQualified(input) || input.StartsWith(@"\\",StringComparison.Ordinal)) return false;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            string root = Path.GetPathRoot(full);
            if (string.Equals(full,root,StringComparison.OrdinalIgnoreCase) || full.AsSpan(root.Length).Contains(':')) return false;
            path = full;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    static bool PlainContents(string directory,string heldLock)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            if (string.Equals(path,heldLock,StringComparison.OrdinalIgnoreCase)) continue;
            if (!PlainPath(path) || (Directory.Exists(path) && !PlainContents(path,heldLock))) return false;
        }
        return true;
    }

    internal static bool PlainPath(string path)
    {
        for (string part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                var attributes = File.GetAttributes(part);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                if (part == path && !attributes.HasFlag(FileAttributes.Directory))
                {
                    using var file = File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    if (!GetFileInformationByHandle(file,out var info) || info.Links != 1) return false;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out FileInformation info);
}
