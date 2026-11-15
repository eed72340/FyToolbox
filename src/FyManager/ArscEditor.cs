using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FyManager;

// resources.arsc 二进制层面的字符串表读写。
// 只改「字符串资源的值」，不改资源 ID / 类型 / 条目数量，所以不需要 aapt2，
// 资源名被混淆过的 APK 也能直接改。
public sealed class ArscEntry
{
    public byte TypeId;
    public string TypeName = "";
    public int EntryId;
    public string KeyName = "";
    public uint StringIndex;
    public long ValueOffset;
    public string Value = "";
}

public sealed class ArscTable
{
    public string PackageName = "";
    public bool Utf8;
    public int OriginalCount;
    public List<ArscEntry> Entries = new();

    byte[] _src = Array.Empty<byte>();
    int _poolOff, _poolHdr, _poolSize, _stylesCount, _stringsStart, _stylesStart;
    List<string> _strings = new();

    public static bool IsTable(byte[] head) =>
        head.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(head) == 0x0002;

    public static ArscTable Load(byte[] src)
    {
        var t = new ArscTable { _src = src };
        if (!IsTable(src)) throw new Exception("不是有效的 resources.arsc");

        int hdr = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(2));
        int total = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(4));
        t._poolOff = hdr;
        int type = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(t._poolOff));
        if (type != 0x0001) throw new Exception("arsc 头部之后不是字符串池");
        t._poolHdr = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(t._poolOff + 2));
        t._poolSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 4));
        t.OriginalCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 8));
        t._stylesCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 12));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 16));
        t.Utf8 = (flags & 0x100) != 0;
        t._stringsStart = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 20));
        t._stylesStart = (int)BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(t._poolOff + 24));

        for (int i = 0; i < t.OriginalCount; i++)
            t._strings.Add(t.Decode(src, t._poolOff, i));

        t.ReadPackages(src, total);
        return t;
    }

    string Decode(byte[] d, int poolOff, int idx)
    {
        int hdr = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(poolOff + 2));
        int ss = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(poolOff + 20));
        int entryOff = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(poolOff + hdr + idx * 4));
        int p = poolOff + ss + entryOff;

        if (Utf8)
        {
            int chars; p = ReadVarLen(d, p, out chars);
            int bytes; p = ReadVarLen(d, p, out bytes);
            if (bytes < 0 || p + bytes > d.Length) return "";
            return Encoding.UTF8.GetString(d, p, bytes);
        }
        else
        {
            int units = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p));
            if ((units & 0x8000) != 0) { units = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 2)); p += 6; }
            else p += 2;
            int byteLen = units * 2;
            if (byteLen < 0 || p + byteLen > d.Length) return "";
            return Encoding.Unicode.GetString(d, p, byteLen);
        }
    }

    static int ReadVarLen(byte[] d, int p, out int value)
    {
        byte b = d[p];
        if (b < 0x80) { value = b; return p + 1; }
        int v = ((b & 0x7F) << 8) | d[p + 1];
        value = v;
        return p + 2;
    }

    void ReadPackages(byte[] d, int total)
    {
        int pkg = _poolOff + _poolSize;
        while (pkg + 8 <= total)
        {
            int type = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pkg));
            int hdr = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pkg + 2));
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pkg + 4));
            if (type != 0x0200 || size <= 0) { pkg += Math.Max(size, 8); continue; }

            int nameChars = 0;
            StringBuilder sb = new();
            for (int i = 0; i < 128; i++)
            {
                char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pkg + 12 + i * 2));
                if (c == 0) break;
                sb.Append(c); nameChars++;
            }
            if (PackageName.Length == 0) PackageName = sb.ToString();

            int typeStrings = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pkg + 268));
            int keyStrings = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pkg + 276));
            byte typeIdOffset = hdr >= 0x120 ? d[pkg + 284] : (byte)0;

            var typeNames = ReadPoolStrings(d, pkg + typeStrings);
            var keyNames = ReadPoolStrings(d, pkg + keyStrings);

            int end = pkg + size;
            int o = pkg + hdr;
            while (o + 8 <= end)
            {
                int ct = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o));
                int chdr = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 2));
                int csz = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 4));
                if (csz <= 0) break;
                if (ct == 0x0201) ReadType(d, o, chdr, pkg + typeStrings, typeNames, keyNames, typeIdOffset);
                o += csz;
            }

            pkg = end;
        }
    }

    void ReadType(byte[] d, int o, int hdr, int typePoolBase, List<string> typeNames, List<string> keyNames, byte typeIdOffset)
    {
        byte id = d[o + 8];
        byte flags = d[o + 9];
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 12));
        int entriesStart = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 16));
        int nameIdx = id - 1;
        string typeName = nameIdx >= 0 && nameIdx < typeNames.Count ? typeNames[nameIdx] : ("type" + id);

        for (int i = 0; i < count; i++)
        {
            long off = -1;
            if ((flags & 0x01) != 0)
            {
                ushort idx = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + hdr + i * 4));
                ushort ov = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + hdr + i * 4 + 2));
                if (ov == 0xFFFF) continue;
                i = idx; off = ov;
            }
            else if ((flags & 0x02) != 0)
            {
                ushort ov = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + hdr + i * 2));
                if (ov == 0xFFFF) continue;
                off = ov;
            }
            else
            {
                uint ov = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + hdr + i * 4));
                if (ov == 0xFFFFFFFF) continue;
                off = ov;
            }

            int entry = o + entriesStart + (int)off;
            if (entry + 16 > d.Length) continue;
            ushort eflags = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(entry + 2));
            if ((eflags & 0x0001) != 0) continue; // 复杂条目（bag），不是单个值

            uint keyIdx = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(entry + 4));
            byte dataType = d[entry + 11];
            uint data = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(entry + 12));
            if (dataType != 0x03) continue; // 只收字符串值
            if ((int)data >= _strings.Count) continue;

            Entries.Add(new ArscEntry
            {
                TypeId = id,
                TypeName = typeName,
                EntryId = i,
                KeyName = keyIdx < keyNames.Count ? keyNames[(int)keyIdx] : (""),
                StringIndex = data,
                ValueOffset = entry + 12,
                Value = _strings[(int)data]
            });
        }
    }

    List<string> ReadPoolStrings(byte[] d, int off)
    {
        var list = new List<string>();
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(off + 8));
        int hdr = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(off + 2));
        int ss = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(off + 20));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(off + 16));
        bool utf8 = (flags & 0x100) != 0;
        for (int i = 0; i < count; i++)
        {
            int p = off + ss + (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(off + hdr + i * 4));
            if (utf8)
            {
                p = ReadVarLen(d, p, out _);
                p = ReadVarLen(d, p, out int bytes);
                list.Add(Encoding.UTF8.GetString(d, p, Math.Max(0, bytes)));
            }
            else
            {
                int units = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p));
                if ((units & 0x8000) != 0) { units = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 2)); p += 6; }
                else p += 2;
                list.Add(Encoding.Unicode.GetString(d, p, Math.Max(0, units * 2)));
            }
        }
        return list;
    }

    // edits: 每个条目 → 新值。返回重建后的 arsc 字节。
    public byte[] Apply(IReadOnlyList<(ArscEntry Entry, string Value)> edits)
    {
        var valueToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < _strings.Count; i++)
            if (!valueToIndex.ContainsKey(_strings[i])) valueToIndex[_strings[i]] = i;

        var appended = new List<string>();
        var newIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, value) in edits)
        {
            if (valueToIndex.ContainsKey(value) || newIndex.ContainsKey(value)) continue;
            newIndex[value] = OriginalCount + appended.Count;
            appended.Add(value);
        }
        foreach (var kv in newIndex) valueToIndex[kv.Key] = kv.Value;

        int n = appended.Count;
        int oldDataLen = (_stylesCount > 0 ? _stylesStart : _poolSize) - _stringsStart;

        var enc = new List<byte>();
        var newOffsets = new List<int>();
        foreach (string s in appended)
        {
            newOffsets.Add(oldDataLen + enc.Count);
            enc.AddRange(Encode(s));
        }
        int dataLen = oldDataLen + enc.Count;
        int pad = (4 - (dataLen % 4)) % 4;
        int delta = 4 * n + enc.Count + pad;
        int newStringsStart = _stringsStart + 4 * n;
        int newStylesStart = _stylesCount > 0 ? newStringsStart + dataLen + pad : 0;
        int newSize = _poolSize + delta;

        var outp = new byte[_src.Length + delta];
        Array.Copy(_src, 0, outp, 0, _poolOff);

        // 池头
        Buffer.BlockCopy(_src, _poolOff, outp, _poolOff, _poolHdr);
        BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + 4), (uint)newSize);
        BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + 8), (uint)(OriginalCount + n));
        BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + 20), (uint)newStringsStart);
        BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + 24), (uint)newStylesStart);

        // 字符串偏移表
        for (int i = 0; i < OriginalCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + _poolHdr + i * 4),
                BinaryPrimitives.ReadUInt32LittleEndian(_src.AsSpan(_poolOff + _poolHdr + i * 4)));
        for (int i = 0; i < n; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan(_poolOff + _poolHdr + (OriginalCount + i) * 4),
                (uint)newOffsets[i]);

        // 样式偏移表（位置随字符串数后移 4n，值不变）
        int oldStyleOff = _poolOff + _poolHdr + OriginalCount * 4;
        int newStyleOff = _poolOff + _poolHdr + (OriginalCount + n) * 4;
        if (_stylesCount > 0)
            Buffer.BlockCopy(_src, oldStyleOff, outp, newStyleOff, _stylesCount * 4);

        // 字符串数据
        int oldDataStart = _poolOff + _stringsStart;
        int newDataStart = _poolOff + newStringsStart;
        Buffer.BlockCopy(_src, oldDataStart, outp, newDataStart, oldDataLen);
        Buffer.BlockCopy(enc.ToArray(), 0, outp, newDataStart + oldDataLen, enc.Count);

        // 样式数据
        if (_stylesCount > 0)
        {
            int oldStylesLen = _poolSize - _stylesStart;
            Buffer.BlockCopy(_src, _poolOff + _stylesStart, outp, _poolOff + newStylesStart, oldStylesLen);
        }

        // 池之后的内容整体后移
        Array.Copy(_src, _poolOff + _poolSize, outp, _poolOff + newSize, _src.Length - (_poolOff + _poolSize));

        // 改条目值（值索引不变则无需写）
        foreach (var (entry, value) in edits)
        {
            int idx = valueToIndex[value];
            if (idx == (int)entry.StringIndex) continue;
            long at = entry.ValueOffset + delta;
            if (at + 4 > outp.Length) continue;
            BinaryPrimitives.WriteUInt32LittleEndian(outp.AsSpan((int)at), (uint)idx);
        }
        return outp;
    }

    byte[] Encode(string s)
    {
        var list = new List<byte>();
        byte[] body = Utf8 ? Encoding.UTF8.GetBytes(s) : Encoding.Unicode.GetBytes(s);
        int units = s.Length;

        if (Utf8)
        {
            PutVar(list, units);
            PutVar(list, body.Length);
        }
        else
        {
            if (units < 0x8000)
            {
                list.Add((byte)(units & 0xFF)); list.Add((byte)(units >> 8));
            }
            else
            {
                list.Add(0); list.Add(0x80);
                uint v = (uint)units;
                list.Add((byte)(v & 0xFF)); list.Add((byte)((v >> 8) & 0xFF));
                list.Add((byte)((v >> 16) & 0xFF)); list.Add((byte)((v >> 24) & 0xFF));
            }
        }
        list.AddRange(body);
        return list.ToArray();
    }

    static void PutVar(List<byte> list, int value)
    {
        if (value < 0x80) { list.Add((byte)value); return; }
        if (value < 0x8000)
        {
            list.Add((byte)(0x80 | (value >> 8)));
            list.Add((byte)(value & 0xFF));
            return;
        }
        throw new Exception("单个字符串过长（超过 32767），暂不支持");
    }
}

// 把一个 APK 里的 resources.arsc 换成新的，再按原压缩方式重打包。
public static class ArscRepack
{
    public static void Repack(string apkPath, byte[] newArsc, string outPath)
    {
        var entries = new List<ApkEntry>();
        using (var fs = File.OpenRead(apkPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
        {
            foreach (var e in zip.Entries)
            {
                bool dir = e.FullName.EndsWith("/");
                byte[] data = Array.Empty<byte>();
                if (!dir)
                {
                    using var s = e.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    data = ms.ToArray();
                }
                if (string.Equals(e.FullName, "resources.arsc", StringComparison.OrdinalIgnoreCase))
                    data = newArsc;
                entries.Add(new ApkEntry
                {
                    Name = e.FullName,
                    Time = e.LastWriteTime,
                    IsDir = dir,
                    Store = string.Equals(e.FullName, "resources.arsc", StringComparison.OrdinalIgnoreCase)
                            || (!dir && e.CompressedLength == e.Length),
                    Data = data
                });
            }
        }
        File.WriteAllBytes(outPath, ApkZipWriter.Build(entries));
    }

    public static byte[] ReadArsc(string apkPath)
    {
        using var fs = File.OpenRead(apkPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var e = zip.GetEntry("resources.arsc") ?? throw new Exception("APK 内没有 resources.arsc");
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
