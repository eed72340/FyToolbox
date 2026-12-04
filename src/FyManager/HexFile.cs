using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FyManager;

public class HexFile
{
    private byte[] _data;
    public string FilePath { get; }
    public long Length => _data?.Length ?? 0;
    public string Sha256 { get; private set; } = "";

    public HexFile(byte[] data, string path = "")
    {
        _data = data;
        FilePath = path;
    }

    // 十六进制视图的载入上限：超过这个大小改为只读前 256 MiB，避免直接把内存打满
    public const long MaxLoadBytes = 256L * 1024 * 1024;

    public bool Truncated { get; private set; }

    public static HexFile Load(string path)
    {
        byte[] data = FileUtil.ReadAllBytesLimited(path, MaxLoadBytes, out bool truncated);
        var hex = new HexFile(data, path) { Truncated = truncated };
        if (truncated) hex.Sha256 = "(文件超过 " + (MaxLoadBytes / (1024 * 1024)) + " MiB，未计算完整哈希)";
        if (!truncated)
        {
            try
            {
                using var sha = SHA256.Create();
                hex.Sha256 = Convert.ToHexString(sha.ComputeHash(data)).ToLowerInvariant();
            }
            catch { }
        }
        return hex;
    }

    public void Save(string path)
    {
        if (Truncated) throw new Exception("文件超过 " + (MaxLoadBytes / (1024 * 1024)) + " MiB，已在载入时截断，不能覆盖保存，请用“另存为”");
        FileUtil.WriteAllBytesAtomic(path, _data);
    }

    public byte[] ToArray() => _data;

    public string GetBytesString(long offset, int len)
    {
        var sb = new StringBuilder(len * 3);
        for (int i = 0; i < len && (int)(offset + i) < _data.Length; i++)
            sb.Append(_data[(int)(offset + i)].ToString("X2"));
        return sb.ToString();
    }

    public bool Replace(string hexOld, string hexNew)
    {
        byte[] old = HexToBytes(hexOld);
        byte[] replacement = HexToBytes(hexNew);
        int found = FindPattern(_data, old, 0);
        if (found < 0) return false;

        var list = new List<byte>(_data.Length + (replacement.Length - old.Length));
        list.AddRange(_data[..found]);
        list.AddRange(replacement);
        list.AddRange(_data[(found + old.Length)..]);
        _data = list.ToArray();
        return true;
    }

    public static byte[] HexToBytes(string s)
    {
        s = s.Replace(" ", "").Replace("0x", "");
        if (s.Length % 2 != 0) throw new FormatException("Hex 字符串长度必须为偶数");
        var result = new byte[s.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
        return result;
    }

    public static int FindPattern(byte[] haystack, byte[] needle, int startFrom)
    {
        if (needle.Length == 0) return -1;
        for (int i = startFrom; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }

    // ---- APK / ZIP 容器操作 ----
    public static List<(string Path, long Size, long Offset)> ListApkEntries(string apkPath)
    {
        var result = new List<(string, long, long)>();
        using var fs = File.OpenRead(apkPath);
        using var reader = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in reader.Entries)
            result.Add((entry.FullName, entry.Length, entry.CompressedLength));
        return result;
    }

    public static void ExtractApkEntry(string apkPath, string entryName, string outPath)
    {
        using var fs = File.OpenRead(apkPath);
        using var reader = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
        var entry = reader.GetEntry(entryName);
        if (entry == null) throw new Exception($"找不到条目: {entryName}");
        using var src = entry.Open();
        using var dst = File.Create(outPath);
        src.CopyTo(dst);
    }

    public static void ReplaceApkEntry(string apkPath, string entryName, byte[] newContent)
    {
        // ZIP 不支持 in-place 替换，需要重写整个 zip
        using var inFs = File.OpenRead(apkPath);
        using var reader = new ZipArchive(inFs, ZipArchiveMode.Read, leaveOpen: true);
        string tmp = apkPath + ".tmp";
        using var outFs = File.Create(tmp);
        using var writer = new ZipArchive(outFs, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in reader.Entries)
        {
            var newEntry = writer.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            if (entry.FullName == entryName)
            {
                using var ms = new MemoryStream(newContent);
                ms.CopyTo(newEntry.Open());
            }
            else
            {
                using var src = entry.Open();
                src.CopyTo(newEntry.Open());
            }
        }
        outFs.Flush();
        File.Delete(apkPath);
        File.Move(tmp, apkPath);
    }

    public static string DumpStrings(byte[] data, int minLen = 5, int maxCount = 3000)
    {
        var sb = new StringBuilder();
        int count = 0;
        int i = 0;
        while (i < data.Length && count < maxCount)
        {
            // 找可打印 ASCII 序列
            int start = i;
            while (i < data.Length && data[i] >= 0x20 && data[i] < 0x7f) i++;
            int len = i - start;
            if (len >= minLen)
            {
                sb.Append("0x").Append(start.ToString("X8")).Append("  ").Append(len.ToString().PadLeft(5)).Append("\t");
                sb.Append(System.Text.Encoding.UTF8.GetString(data, start, len));
                sb.AppendLine();
                count++;
            }
            // 不可打印字节：必须前移，否则 i 停在原地形成死循环
            if (i == start) i++;
        }
        return sb.ToString();
    }
}
