using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

internal static class Rc2Profile
{
    const string Marker = ".vapepet-alive-rc2-profile";
    const string MarkerContents = "VapePet ALIVE RC2 dedicated profile";
    public static string DirectoryPath { get; private set; }
    public static bool Active => DirectoryPath != null;
    public static string MutexName => Active
        ? @"Local\VapePet_ALIVE_RC2_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DirectoryPath.ToUpperInvariant())))
        : "VapePet_SingleInstance";

    public static string DataPath(string name) => Path.Combine(DirectoryPath ??
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name);

    public static bool SetUp(string requested)
    {
        try
        {
            string root = requested ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VapePet-ALIVE-RC2");
            if (!TryAbsolutePath(root, out root) || !PlainPath(root)) return false;
            Directory.CreateDirectory(root);
            string marker = Path.Combine(root, Marker);
            if (!File.Exists(marker))
            {
                if (Directory.EnumerateFileSystemEntries(root).Any()) return false;
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream);
                writer.Write(MarkerContents);
            }
            if (!PlainPath(marker) || new FileInfo(marker).Length != MarkerContents.Length ||
                File.ReadAllText(marker) != MarkerContents ||
                Directory.EnumerateFileSystemEntries(root).Any(path => !PlainPath(path)))
                return false;
            DirectoryPath = root;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool TryAbsolutePath(string input, out string path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(input) || !Path.IsPathFullyQualified(input) || input.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            string root = Path.GetPathRoot(full);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase) || full.AsSpan(root.Length).Contains(':'))
                return false;
            path = full;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    static bool PlainPath(string path)
    {
        for (string part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return true;
    }
}
