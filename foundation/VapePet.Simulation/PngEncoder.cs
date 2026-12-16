using System.IO.Compression;

namespace VapePet.Simulation;

internal static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildTable();
    public static void Write(string path, int width, int height, byte[] rgba)
    {
        if (width <= 0 || height <= 0 || rgba.Length != width * height * 4) throw new InvalidDataException("PNG bitmap invalid");
        string full = Path.GetFullPath(path); string? directory = Path.GetDirectoryName(full); if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        byte[] raw = new byte[(width * 4 + 1) * height];
        for (int y = 0; y < height; y++) { raw[y * (width * 4 + 1)] = 0; Buffer.BlockCopy(rgba, y * width * 4, raw, y * (width * 4 + 1) + 1, width * 4); }
        byte[] compressed;
        using (var memory = new MemoryStream()) { using (var zlib = new ZLibStream(memory, CompressionLevel.SmallestSize, true)) zlib.Write(raw); compressed = memory.ToArray(); }
        using var stream = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13]; WriteInt(header, 0, width); WriteInt(header, 4, height); header[8] = 8; header[9] = 6;
        Chunk(stream, "IHDR", header); Chunk(stream, "IDAT", compressed); Chunk(stream, "IEND", []); stream.Flush(true);
    }
    private static void Chunk(Stream stream, string type, byte[] data)
    {
        byte[] length = new byte[4]; WriteInt(length, 0, data.Length); stream.Write(length);
        byte[] name = System.Text.Encoding.ASCII.GetBytes(type); stream.Write(name); stream.Write(data);
        uint crc = uint.MaxValue; foreach (byte value in name) crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8); foreach (byte value in data) crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8);
        byte[] checksum = new byte[4]; WriteInt(checksum, 0, (int)(crc ^ uint.MaxValue)); stream.Write(checksum);
    }
    private static void WriteInt(byte[] target, int offset, int value)
    { target[offset] = (byte)(value >> 24); target[offset + 1] = (byte)(value >> 16); target[offset + 2] = (byte)(value >> 8); target[offset + 3] = (byte)value; }
    private static uint[] BuildTable()
    {
        var table = new uint[256]; for (uint i = 0; i < 256; i++) { uint value = i; for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320U ^ value >> 1 : value >> 1; table[i] = value; } return table;
    }
}
