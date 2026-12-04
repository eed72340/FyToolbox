using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FyManager;

// ZIP 条目（未压缩内容），用于重打包 APK
public sealed class ApkEntry
{
    public string Name = "";
    public DateTimeOffset Time = DateTimeOffset.Now;
    public bool IsDir;
    public bool Store;             // 原包里本就是存储（不压缩）的条目，重打包时保持
    public byte[] Data = Array.Empty<byte>();
}

// 重新打包 ZIP 时保证 Android 11+ 的安装要求：
// resources.arsc 不压缩且 4 字节对齐，.so 不压缩且按页（16 KB）对齐。
public static class ApkZipWriter
{
    const ushort AlignExtraId = 0xd935;

    static readonly uint[] CrcTable = CreateCrcTable();

    public static bool ShouldStore(string name) =>
        name.Equals("resources.arsc", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".so", StringComparison.OrdinalIgnoreCase);

    public static byte[] Build(IReadOnlyList<ApkEntry> entries)
    {
        if (entries.Count > 65535) throw new Exception("条目数超过 65535，暂不支持（需要 ZIP64）");
        foreach (var check in entries)
        {
            if (check.IsDir) continue;
            // 单条目压缩后仍不能超过 4 GiB - 1（经典 ZIP 字段上限）
            if (check.Data.LongLength >= uint.MaxValue)
                throw new Exception("条目过大，超出 ZIP 单文件上限（需要 ZIP64）: " + check.Name);
        }

        using var ms = new MemoryStream();
        var central = new List<(ApkEntry Entry, long Offset, uint Crc, uint CompSize, uint Size, ushort Method)>();

        foreach (var e in entries)
        {
            long offset = ms.Position;
            // resources.arsc 必须不压缩；.so 仅当原包就是存储时才保持存储（否则沿用压缩，避免体积暴涨）
            bool store = e.IsDir || e.Store ||
                         e.Name.Equals("resources.arsc", StringComparison.OrdinalIgnoreCase);
            byte[] payload = e.IsDir ? Array.Empty<byte>()
                : store ? e.Data : Deflate(e.Data);
            uint crc = e.IsDir ? 0u : Crc32(e.Data);
            ushort method = (ushort)(store ? 0 : 8);
            byte[] name = Encoding.UTF8.GetBytes(e.Name);

            // 未压缩条目按 zipalign 规则补齐对齐字段
            int align = store ? (e.Name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) ? 16384 : 4) : 1;
            byte[] extra = Array.Empty<byte>();
            if (align > 1)
            {
                int pad = (int)((align - ((offset + 30 + name.Length) % align)) % align);
                if (pad < 4) pad += align;
                extra = new byte[pad];
                BinaryPrimitives.WriteUInt16LittleEndian(extra, AlignExtraId);
                BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), (ushort)(pad - 4));
                if (pad >= 6)
                    BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(4), (ushort)Math.Min(align, 0xFFFF));
            }

            var (dosTime, dosDate) = ToDos(e.Time);
            WriteU32(ms, 0x04034b50);
            WriteU16(ms, 20);
            WriteU16(ms, 0x0800);              // UTF-8 名称
            WriteU16(ms, method);
            WriteU16(ms, dosTime);
            WriteU16(ms, dosDate);
            WriteU32(ms, crc);
            WriteU32(ms, (uint)payload.Length);
            WriteU32(ms, (uint)e.Data.Length);
            WriteU16(ms, (ushort)name.Length);
            WriteU16(ms, (ushort)extra.Length);
            ms.Write(name);
            ms.Write(extra);
            ms.Write(payload);

            central.Add((e, offset, crc, (uint)payload.Length, (uint)e.Data.Length, method));
        }

        long cdStart = ms.Position;
        foreach (var c in central)
        {
            byte[] name = Encoding.UTF8.GetBytes(c.Entry.Name);
            var (dosTime, dosDate) = ToDos(c.Entry.Time);
            WriteU32(ms, 0x02014b50);
            WriteU16(ms, 20);                  // version made by
            WriteU16(ms, 20);                  // version needed
            WriteU16(ms, 0x0800);
            WriteU16(ms, c.Method);
            WriteU16(ms, dosTime);
            WriteU16(ms, dosDate);
            WriteU32(ms, c.Crc);
            WriteU32(ms, c.CompSize);
            WriteU32(ms, c.Size);
            WriteU16(ms, (ushort)name.Length);
            WriteU16(ms, 0);                   // extra
            WriteU16(ms, 0);                   // comment
            WriteU16(ms, 0);                   // disk
            WriteU16(ms, 0);                   // internal attrs
            WriteU32(ms, 0);                   // external attrs
            WriteU32(ms, (uint)c.Offset);
            ms.Write(name);
        }

        long cdSize = ms.Position - cdStart;
        WriteU32(ms, 0x06054b50);
        WriteU16(ms, 0);
        WriteU16(ms, 0);
        WriteU16(ms, (ushort)entries.Count);
        WriteU16(ms, (ushort)entries.Count);
        WriteU32(ms, (uint)cdSize);
        WriteU32(ms, (uint)cdStart);
        WriteU16(ms, 0);
        return ms.ToArray();
    }

    static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    static (ushort Time, ushort Date) ToDos(DateTimeOffset value)
    {
        var d = value.LocalDateTime;
        int year = Math.Clamp(d.Year, 1980, 2107);
        ushort time = (ushort)((d.Hour << 11) | (d.Minute << 5) | (d.Second / 2));
        ushort date = (ushort)(((year - 1980) << 9) | (d.Month << 5) | d.Day);
        return (time, date);
    }

    static void WriteU16(Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        s.Write(b);
    }

    static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
