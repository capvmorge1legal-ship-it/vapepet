using System;
using System.IO;
using System.Text.Json;

namespace VapePetApp.Alive;

internal sealed class AliveMemoryData
{
    public int Version { get; set; }
    public float Energy { get; set; } = .80f;
    public float Joy { get; set; } = .52f;
    public float Curiosity { get; set; } = .54f;
    public float Calm { get; set; } = .65f;
    public long Completed { get; set; }
    public long Feedback { get; set; }
    public float[] Preferences { get; set; } = new float[6];
}

internal sealed class AliveMemory(string path)
{
    const int Version = 1;
    const int MaxBytes = 8192;
    string Backup => path + ".bak";
    bool readOnlyVersion;
    public string Status { get; private set; } = "Память ещё не загружена";

    public AliveMemoryData Load()
    {
        AliveMemoryData data = Read(path, out bool unsupported);
        readOnlyVersion = unsupported;
        if (unsupported)
        {
            Status = "UnsupportedVersion";
            return null;
        }
        if (data != null)
        {
            Status = "Loaded";
            return data;
        }
        data = Read(Backup, out unsupported);
        readOnlyVersion = unsupported;
        if (unsupported)
        {
            Status = "UnsupportedVersion";
            return null;
        }
        Status = data != null ? "Recovered" : File.Exists(path) || File.Exists(Backup) ? "Invalid" : "Empty";
        return data;
    }

    static AliveMemoryData Read(string file, out bool unsupported)
    {
        unsupported = false;
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length is <= 0 or > MaxBytes) return null;
            using var json = JsonDocument.Parse(stream);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            unsupported = root.TryGetProperty(nameof(AliveMemoryData.Version), out JsonElement schema) &&
                (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version > Version);
            if (unsupported) return null;
            AliveMemoryData data = root.Deserialize<AliveMemoryData>();
            if (data?.Version != Version || data.Preferences is not { Length: 6 } || data.Completed < 0 ||
                data.Feedback < 0 || !Unit(data.Energy) || !Unit(data.Joy) || !Unit(data.Curiosity) || !Unit(data.Calm))
                return null;
            foreach (float preference in data.Preferences)
                if (!float.IsFinite(preference) || Math.Abs(preference) > .25f) return null;
            return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    static bool Unit(float value) => float.IsFinite(value) && value is >= 0 and <= 1;

    public bool Save(AliveMemoryData data)
    {
        AliveMemoryData previous = Read(path, out bool unsupported);
        _ = Read(Backup, out bool unsupportedBackup);
        if (readOnlyVersion || unsupported || unsupportedBackup)
        {
            Status = "UnsupportedVersion";
            return false;
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            data.Version = Version;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(flushToDisk: true);
            }
            if (previous != null)
                File.Replace(temporary, path, Backup);
            else
                File.Move(temporary, path, true);
            Status = "Saved";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "SaveFailed";
            return false;
        }
        finally
        {
            try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public bool Reset()
    {
        try
        {
            File.Delete(Backup);
            File.Delete(path);
            readOnlyVersion = false;
            Status = "Empty";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "ResetFailed";
            return false;
        }
    }
}
