using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Compressors.Lzw;
using SCCompression = SharpCompress.Compressors.CompressionMode;

namespace FyManager;

public enum ArchiveKind
{
    None,
    Zip,            // zip / apk / jar / docx / ...
    Tar,
    GZip,
    TarGz,
    Brotli,
    Asar,           // Electron ASAR
    Pak,            // Quake PAK
    SevenZip,
    Rar,
    Arc,
    Arj,
    Ace,
    TarXz,
    TarBz2,
    TarZst,
    TarLz,
    Xz,
    BZip2,
    Zstd,
    LZip,
    Lzma,
    Lzw,            // Unix compress (.Z)
    LibArchive      // ISO / CAB / XAR / RPM / CPIO / AR / LHA —— 交给系统 bsdtar
}

public class ArchiveEntryInfo
{
    public string Name { get; set; } = "";
    public long Size { get; set; } = -1;        // -1 表示未知
    public long CompressedSize { get; set; } = -1;
    public DateTime Modified { get; set; }
    public bool IsDirectory { get; set; }
    public string Method { get; set; } = "";
    public long Offset { get; set; } = -1;      // ASAR / PAK 的数据偏移
    public bool Unpacked { get; set; }          // ASAR unpacked 条目（数据不在归档内）

    public bool HasSize => Size >= 0;
    public bool HasCompressed => CompressedSize >= 0;
}

// 压缩包只读浏览 / 解包。
// ZIP/TAR/GZIP 走 .NET 内置；7z/RAR/XZ/ZSTD/BZ2/LZIP/ARC/ARJ/ACE 等走 SharpCompress（纯托管）；
// ISO/CAB/XAR/RPM/CPIO/AR/LHA 走 Windows 自带 bsdtar（libarchive）。
public static class ArchiveUtil
{
    static readonly HashSet<string> ZipExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".zipx", ".apk", ".apks", ".xapk", ".apkm", ".aab", ".aar", ".jar", ".war", ".ear",
        ".ipa", ".mtz", ".kmz", ".epub", ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xltx",
        ".pptx", ".pptm", ".potx", ".odt", ".ods", ".odp", ".odg", ".vsix", ".nupkg", ".whl",
        ".crx", ".xpi", ".sb3", ".love", ".sketch", ".fig", ".kra", ".ora", ".pages", ".numbers",
        ".key", ".cbz", ".osz", ".phar", ".pk3", ".pk4", ".appx", ".appxbundle", ".msix",
        ".msixbundle", ".xap", ".jmod", ".xlsx", ".sdc", ".wmz", ".xpi"
    };

    static readonly HashSet<string> LibArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".cab", ".xar", ".pkg", ".rpm", ".cpio", ".ar", ".deb", ".lha", ".lzh", ".warc",
        ".sar", ".alz"
    };

    // ---------------- 格式识别 ----------------

    public static bool TryDetect(string path, out ArchiveKind kind)
    {
        kind = ArchiveKind.None;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

        string fileName = Path.GetFileName(path);
        string lower = fileName.ToLowerInvariant();
        string ext = Path.GetExtension(fileName);

        if (lower.EndsWith(".tar.gz") || ext.Equals(".tgz", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".taz", StringComparison.OrdinalIgnoreCase)) { kind = ArchiveKind.TarGz; return true; }
        if (lower.EndsWith(".tar.xz") || ext.Equals(".txz", StringComparison.OrdinalIgnoreCase)) { kind = ArchiveKind.TarXz; return true; }
        if (lower.EndsWith(".tar.bz2") || ext.Equals(".tbz", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".tbz2", StringComparison.OrdinalIgnoreCase)) { kind = ArchiveKind.TarBz2; return true; }
        if (lower.EndsWith(".tar.zst") || lower.EndsWith(".tar.zstd") || ext.Equals(".tzst", StringComparison.OrdinalIgnoreCase))
        { kind = ArchiveKind.TarZst; return true; }
        if (lower.EndsWith(".tar.lz") || ext.Equals(".tlz", StringComparison.OrdinalIgnoreCase)) { kind = ArchiveKind.TarLz; return true; }

        switch (ext.ToLowerInvariant())
        {
            case ".tar": kind = ArchiveKind.Tar; return true;
            case ".gz":
            case ".gzip": kind = ArchiveKind.GZip; return true;
            case ".br": kind = ArchiveKind.Brotli; return true;
            case ".xz": kind = ArchiveKind.Xz; return true;
            case ".bz2": kind = ArchiveKind.BZip2; return true;
            case ".zst":
            case ".zstd": kind = ArchiveKind.Zstd; return true;
            case ".lz": kind = ArchiveKind.LZip; return true;
            case ".lzma": kind = ArchiveKind.Lzma; return true;
            case ".z":
                if (HasLzwMagic(path)) { kind = ArchiveKind.Lzw; return true; }
                break;
            case ".7z":
            case ".cb7": kind = ArchiveKind.SevenZip; return true;
            case ".rar":
            case ".cbr": kind = ArchiveKind.Rar; return true;
            case ".arc": kind = ArchiveKind.Arc; return true;
            case ".arj": kind = ArchiveKind.Arj; return true;
            case ".ace": kind = ArchiveKind.Ace; return true;
            case ".asar": kind = ArchiveKind.Asar; return true;
        }

        if (ZipExts.Contains(ext)) { kind = ArchiveKind.Zip; return true; }
        if (LibArchiveExts.Contains(ext)) { kind = ArchiveKind.LibArchive; return true; }

        // 扩展名不可靠时按文件头识别
        return DetectByMagic(path, out kind);
    }

    static bool HasLzwMagic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 0x1F && fs.ReadByte() == 0x9D;
        }
        catch { return false; }
    }

    static bool DetectByMagic(string path, out ArchiveKind kind)
    {
        kind = ArchiveKind.None;
        byte[] head;
        try
        {
            using var fs = File.OpenRead(path);
            head = new byte[512];
            int n = fs.Read(head, 0, head.Length);
            if (n < 4) return false;
            if (n < head.Length) Array.Resize(ref head, n);

            if (head.Length >= 16 && BitConverter.ToUInt32(head, 0) == 4 && head[12] == (byte)'{')
            { kind = ArchiveKind.Asar; return true; }
            if (head.Length >= 4 && head[0] == (byte)'P' && head[1] == (byte)'A' && head[2] == (byte)'C' && head[3] == (byte)'K')
            { kind = ArchiveKind.Pak; return true; }

            if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B &&
                (head[2] == 0x03 || head[2] == 0x05 || head[2] == 0x07) &&
                (head[3] == 0x04 || head[3] == 0x06 || head[3] == 0x08))
            { kind = ArchiveKind.Zip; return true; }
            if (head.Length >= 7 && head[0] == 0x52 && head[1] == 0x61 && head[2] == 0x72 &&
                head[3] == 0x21 && head[4] == 0x1A && head[5] == 0x07)
            { kind = ArchiveKind.Rar; return true; }
            if (head.Length >= 6 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC &&
                head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
            { kind = ArchiveKind.SevenZip; return true; }
            if (head.Length >= 2 && head[0] == 0x1F && head[1] == 0x8B) { kind = ArchiveKind.GZip; return true; }
            if (head.Length >= 3 && head[0] == 0x42 && head[1] == 0x5A && head[2] == 0x68) { kind = ArchiveKind.BZip2; return true; }
            if (head.Length >= 6 && head[0] == 0xFD && head[1] == 0x37 && head[2] == 0x7A &&
                head[3] == 0x58 && head[4] == 0x5A && head[5] == 0x00) { kind = ArchiveKind.Xz; return true; }
            if (head.Length >= 4 && head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD)
            { kind = ArchiveKind.Zstd; return true; }
            if (head.Length >= 4 && head[0] == 0x4C && head[1] == 0x5A && head[2] == 0x49 && head[3] == 0x50)
            { kind = ArchiveKind.LZip; return true; }
            if (head.Length >= 2 && head[0] == 0x1F && head[1] == 0x9D) { kind = ArchiveKind.Lzw; return true; }
            if (head.Length >= 262 && head[257] == (byte)'u' && head[258] == (byte)'s' &&
                head[259] == (byte)'t' && head[260] == (byte)'a' && head[261] == (byte)'r')
            { kind = ArchiveKind.Tar; return true; }

            if (head.Length >= 8 && head[0] == (byte)'!' && head[1] == (byte)'<' &&
                head[2] == (byte)'a' && head[3] == (byte)'r' && head[4] == (byte)'c' &&
                head[5] == (byte)'h' && head[6] == (byte)'>') { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 6 && head[0] == (byte)'0' && head[1] == (byte)'7' &&
                head[2] == (byte)'0' && head[3] == (byte)'7' && head[4] == (byte)'0' &&
                (head[5] == (byte)'1' || head[5] == (byte)'2' || head[5] == (byte)'7'))
            { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 4 && head[0] == 0x4D && head[1] == 0x53 && head[2] == 0x43 && head[3] == 0x46)
            { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 4 && head[0] == 0x78 && head[1] == 0x61 && head[2] == 0x72 && head[3] == 0x21)
            { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 4 && head[0] == 0xED && head[1] == 0xAB && head[2] == 0xEE && head[3] == 0xDB)
            { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 6 && head[2] == (byte)'-' && head[3] == (byte)'l' &&
                (head[4] == (byte)'h' || head[4] == (byte)'z') &&
                head[5] >= (byte)'0' && head[5] <= (byte)'7') { kind = ArchiveKind.LibArchive; return true; }
            if (head.Length >= 7 && head[0] == (byte)'*' && head[1] == (byte)'*' &&
                head[2] == (byte)'A' && head[3] == (byte)'C' && head[4] == (byte)'E' &&
                head[5] == (byte)'*' && head[6] == (byte)'*') { kind = ArchiveKind.Ace; return true; }
            if (head.Length >= 2 && head[0] == 0x60 && head[1] == 0xEA) { kind = ArchiveKind.Arj; return true; }
            if (head.Length >= 2 && head[0] == 0x1A && (head[1] == 0x08 || head[1] == 0x09)) { kind = ArchiveKind.Arc; return true; }

            // ISO9660 / UDF：magic 在 0x8001
            if (fs.Length >= 32774)
            {
                fs.Seek(32769, SeekOrigin.Begin);
                var iso = new byte[5];
                int m = fs.Read(iso, 0, iso.Length);
                if (m == 5)
                {
                    string sig = Encoding.ASCII.GetString(iso);
                    if (sig == "CD001" || sig == "BEA01" || sig == "NSR02" || sig == "NSR03")
                    { kind = ArchiveKind.LibArchive; return true; }
                }
            }
        }
        catch { return false; }
        return false;
    }

    public static string KindName(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Zip => "ZIP 容器（ZIP/APK/JAR/DOCX…）",
        ArchiveKind.Tar => "TAR 归档",
        ArchiveKind.GZip => "GZIP 单文件压缩",
        ArchiveKind.TarGz => "TAR.GZ / TGZ 归档",
        ArchiveKind.Brotli => "Brotli 单文件压缩",
        ArchiveKind.Asar => "Electron ASAR 归档",
        ArchiveKind.Pak => "Quake PAK 归档",
        ArchiveKind.SevenZip => "7-Zip 归档",
        ArchiveKind.Rar => "RAR 归档",
        ArchiveKind.Arc => "ARC 归档",
        ArchiveKind.Arj => "ARJ 归档",
        ArchiveKind.Ace => "ACE 归档",
        ArchiveKind.TarXz => "TAR.XZ 归档",
        ArchiveKind.TarBz2 => "TAR.BZ2 归档",
        ArchiveKind.TarZst => "TAR.ZST 归档",
        ArchiveKind.TarLz => "TAR.LZ (LZip) 归档",
        ArchiveKind.Xz => "XZ 单文件压缩",
        ArchiveKind.BZip2 => "BZip2 单文件压缩",
        ArchiveKind.Zstd => "Zstandard 单文件压缩",
        ArchiveKind.LZip => "LZip 单文件压缩",
        ArchiveKind.Lzma => "LZMA 单文件压缩",
        ArchiveKind.Lzw => "Unix compress (.Z)",
        ArchiveKind.LibArchive => "ISO/CAB/XAR/RPM/CPIO/AR/LHA",
        _ => "非压缩包"
    };

    static bool IsRawSingle(ArchiveKind kind) => kind is ArchiveKind.GZip or ArchiveKind.Brotli or
        ArchiveKind.Xz or ArchiveKind.BZip2 or ArchiveKind.Zstd or ArchiveKind.LZip or
        ArchiveKind.Lzma or ArchiveKind.Lzw;

    // ---------------- 压缩包条目 ----------------

    public static List<ArchiveEntryInfo> ListEntries(string path, ArchiveKind kind)
    {
        switch (kind)
        {
            case ArchiveKind.Zip:
                try { return ListZip(path); }
                catch (Exception e1)
                {
                    try { return ListSharpArchive(path, "ZIP"); }
                    catch { return ListViaTarOrThrow(path, e1); }
                }

            case ArchiveKind.Tar:
                try { return ListTar(path, false); }
                catch (Exception e1)
                {
                    try { return ListSharpReader(path, ArchiveKind.Tar); }
                    catch { return ListViaTarOrThrow(path, e1); }
                }

            case ArchiveKind.TarGz:
                try { return ListTar(path, true); }
                catch (Exception e1)
                {
                    try { return ListSharpReader(path, ArchiveKind.TarGz); }
                    catch { return ListViaTarOrThrow(path, e1); }
                }

            case ArchiveKind.GZip:
                try { return ListGZip(path); }
                catch (Exception e1)
                {
                    try { return ListSharpReader(path, ArchiveKind.GZip); }
                    catch { return ListViaTarOrThrow(path, e1); }
                }

            case ArchiveKind.Brotli:
                return ListSingleStream(path, kind);

            case ArchiveKind.Asar:
                return ListAsar(path);

            case ArchiveKind.Pak:
                return ListPak(path);

            case ArchiveKind.SevenZip:
                try { return ListSharpArchive(path, "7z"); }
                catch (Exception e1) { return ListViaTarOrThrow(path, e1); }

            case ArchiveKind.Rar:
            case ArchiveKind.Arc:
            case ArchiveKind.Arj:
            case ArchiveKind.Ace:
            case ArchiveKind.TarXz:
            case ArchiveKind.TarBz2:
            case ArchiveKind.TarZst:
            case ArchiveKind.TarLz:
                try { return ListSharpReader(path, kind); }
                catch (Exception e1) { return ListViaTarOrThrow(path, e1); }

            case ArchiveKind.Xz:
            case ArchiveKind.BZip2:
            case ArchiveKind.Zstd:
            case ArchiveKind.LZip:
            case ArchiveKind.Lzma:
            case ArchiveKind.Lzw:
                try { return ListSharpReader(path, kind); }   // 可能是 .tar.xz 之类的改名文件
                catch { return ListSingleStream(path, kind); }

            case ArchiveKind.LibArchive:
                return ListViaTar(path);

            default:
                return new List<ArchiveEntryInfo>();
        }
    }

    static List<ArchiveEntryInfo> ListViaTarOrThrow(string path, Exception primary)
    {
        try { return ListViaTar(path); }
        catch (Exception ex)
        {
            throw new Exception("解析失败: " + primary.Message + "\r\nlibarchive: " + ex.Message);
        }
    }

    static byte[] ReadViaTarOrThrow(string path, string entryName, int maxBytes, ArchiveKind kind, Exception primary)
    {
        try { return ReadViaTar(path, entryName, maxBytes); }
        catch (Exception secondary) { throw BuildOperationError(kind, primary, secondary); }
    }

    static int ExtractViaTarOrThrow(string path, string destDir, ArchiveKind kind, Exception primary)
    {
        try { return ExtractViaTar(path, destDir); }
        catch (Exception secondary) { throw BuildOperationError(kind, primary, secondary); }
    }

    static Exception BuildOperationError(ArchiveKind kind, Exception primary, Exception secondary)
    {
        if (kind == ArchiveKind.Ace &&
            (primary is NotSupportedException || (primary.Message ?? "").Contains("CompressionMethod")))
            return new Exception("ACE 该压缩方法暂不支持（可查看条目列表，解压请使用官方 ACE 工具）");
        return new Exception("操作失败: " + primary.Message + "\r\nlibarchive: " + secondary.Message);
    }

    public static byte[] ReadEntry(string path, ArchiveKind kind, string entryName, int maxBytes = 8 * 1024 * 1024)
    {
        switch (kind)
        {
            case ArchiveKind.Zip:
                try { return ReadZip(path, entryName, maxBytes); }
                catch
                {
                    try { return ReadSharpArchive(path, entryName, maxBytes); }
                    catch { return ReadViaTar(path, entryName, maxBytes); }
                }

            case ArchiveKind.Tar:
            case ArchiveKind.TarGz:
                try { return ReadTar(path, kind == ArchiveKind.TarGz, entryName, maxBytes); }
                catch
                {
                    try { return ReadSharpReader(path, entryName, maxBytes); }
                    catch { return ReadViaTar(path, entryName, maxBytes); }
                }

            case ArchiveKind.GZip:
                return ReadSingleStream(path, kind, maxBytes);

            case ArchiveKind.Brotli:
                return ReadSingleStream(path, kind, maxBytes);

            case ArchiveKind.Asar:
                return ReadAsar(path, entryName, maxBytes);

            case ArchiveKind.Pak:
                return ReadPak(path, entryName, maxBytes);

            case ArchiveKind.SevenZip:
                try { return ReadSharpArchive(path, entryName, maxBytes); }
                catch { return ReadViaTar(path, entryName, maxBytes); }

            case ArchiveKind.Rar:
            case ArchiveKind.Arc:
            case ArchiveKind.Arj:
            case ArchiveKind.Ace:
            case ArchiveKind.TarXz:
            case ArchiveKind.TarBz2:
            case ArchiveKind.TarZst:
            case ArchiveKind.TarLz:
                try { return ReadSharpReader(path, entryName, maxBytes); }
                catch (Exception e1) { return ReadViaTarOrThrow(path, entryName, maxBytes, kind, e1); }

            case ArchiveKind.Xz:
            case ArchiveKind.BZip2:
            case ArchiveKind.Zstd:
            case ArchiveKind.LZip:
            case ArchiveKind.Lzma:
            case ArchiveKind.Lzw:
                try { return ReadSharpReader(path, entryName, maxBytes); }
                catch
                {
                    if (NamesEqual(entryName, SingleName(path))) return ReadSingleStream(path, kind, maxBytes);
                    throw;
                }

            case ArchiveKind.LibArchive:
                return ReadViaTar(path, entryName, maxBytes);

            default:
                throw new Exception("不是压缩包");
        }
    }

    public static void ExtractEntry(string path, ArchiveKind kind, string entryName, string outFile)
    {
        string dir = Path.GetDirectoryName(outFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // 单条目上限 1 GiB：ReadEntry 返回 byte[]，无限制的大条目会直接把内存吃满
        const int MaxSingleEntryBytes = 1024 * 1024 * 1024;
        byte[] data = ReadEntry(path, kind, entryName, MaxSingleEntryBytes);
        FileUtil.WriteAllBytesAtomic(outFile, data);
    }

    public static int ExtractAll(string path, ArchiveKind kind, string destDir)
        => ExtractAll(path, kind, destDir, new ExtractOptions());

    // 带取消、进度与资源上限的批量解压。options 同时收集被跳过的坏条目。
    public static int ExtractAll(string path, ArchiveKind kind, string destDir, ExtractOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        Directory.CreateDirectory(destDir);
        options.ThrowIfAborted();
        switch (kind)
        {
            case ArchiveKind.Zip:
                try { return ExtractZip(path, destDir, options); }
                catch (Exception e1) when (!ExtractFailure.IsFatal(e1))
                {
                    try { return ExtractSharpArchive(path, destDir, options); }
                    catch (Exception e2) when (!ExtractFailure.IsFatal(e2)) { return ExtractViaTar(path, destDir); }
                }

            case ArchiveKind.Tar:
            case ArchiveKind.TarGz:
                try { return ExtractTar(path, kind == ArchiveKind.TarGz, destDir); }
                catch (Exception e1) when (!ExtractFailure.IsFatal(e1))
                {
                    try { return ExtractSharpReader(path, destDir, options); }
                    catch (Exception e2) when (!ExtractFailure.IsFatal(e2)) { return ExtractViaTar(path, destDir); }
                }

            case ArchiveKind.GZip:
                return ExtractSingleStream(path, kind, destDir);

            case ArchiveKind.Brotli:
                return ExtractSingleStream(path, kind, destDir);

            case ArchiveKind.Asar:
                return ExtractAsar(path, destDir);

            case ArchiveKind.Pak:
                return ExtractPak(path, destDir);

            case ArchiveKind.SevenZip:
                try { return ExtractSharpArchive(path, destDir, options); }
                catch (Exception e1) when (!ExtractFailure.IsFatal(e1)) { return ExtractViaTar(path, destDir); }

            case ArchiveKind.Rar:
            case ArchiveKind.Arc:
            case ArchiveKind.Arj:
            case ArchiveKind.Ace:
            case ArchiveKind.TarXz:
            case ArchiveKind.TarBz2:
            case ArchiveKind.TarZst:
            case ArchiveKind.TarLz:
                try { return ExtractSharpReader(path, destDir, options); }
                catch (Exception e1) when (!ExtractFailure.IsFatal(e1)) { return ExtractViaTarOrThrow(path, destDir, kind, e1); }

            case ArchiveKind.Xz:
            case ArchiveKind.BZip2:
            case ArchiveKind.Zstd:
            case ArchiveKind.LZip:
            case ArchiveKind.Lzma:
            case ArchiveKind.Lzw:
                try { return ExtractSharpReader(path, destDir, options); }
                catch (Exception e1) when (!ExtractFailure.IsFatal(e1)) { return ExtractSingleStream(path, kind, destDir); }

            case ArchiveKind.LibArchive:
                return ExtractViaTar(path, destDir);

            default:
                throw new Exception("不是压缩包");
        }
    }

    // ---------------- ZIP / TAR / GZIP（.NET 内置） ----------------

    static List<ArchiveEntryInfo> ListZip(string path)
    {
        var list = new List<ArchiveEntryInfo>();
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
        {
            bool isDir = e.FullName.EndsWith("/", StringComparison.Ordinal) || e.Name.Length == 0;
            long size = -1, comp = -1;
            try { size = e.Length; } catch { }
            try { comp = e.CompressedLength; } catch { }
            DateTime modified = DateTime.MinValue;
            try { modified = e.LastWriteTime.DateTime; } catch { }
            list.Add(new ArchiveEntryInfo
            {
                Name = e.FullName,
                Size = isDir ? 0 : size,
                CompressedSize = isDir ? 0 : comp,
                Modified = modified,
                IsDirectory = isDir,
                Method = isDir ? "" : (comp >= 0 && size >= 0 && comp == size ? "Store" : "Deflate")
            });
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static byte[] ReadZip(string path, string entryName, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var e = zip.GetEntry(entryName);
        if (e == null) throw new Exception("找不到条目: " + entryName);
        using var s = e.Open();
        return ReadLimited(s, maxBytes);
    }

    static int ExtractZip(string path, string destDir, ExtractOptions options)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
        {
            options.ThrowIfAborted();
            string name = e.FullName;
            if (name.EndsWith("/", StringComparison.Ordinal) || e.Name.Length == 0)
            {
                try { Directory.CreateDirectory(SafeCombine(destDir, name)); }
                catch (Exception ex) when (ex is IOException || ex is ArgumentException) { options.Skip(name, ex.Message); }
                continue;
            }
            string target;
            try { target = SafeCombine(destDir, name); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException) { options.Skip(name, ex.Message); continue; }

            long declared = 0;
            try { declared = e.Length; } catch { }
            options.GuardEntry(name, declared);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
                using var s = e.Open();
                CopyLimited(s, target, options);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException)
            {
                options.Skip(name, ex.Message);
            }
        }
        return options.Entries;
    }

    static List<ArchiveEntryInfo> ListTar(string path, bool gzip)
    {
        var list = new List<ArchiveEntryInfo>();
        using var fs = File.OpenRead(path);
        Stream stream = fs;
        if (gzip) stream = new GZipStream(fs, CompressionMode.Decompress);
        try
        {
            using var reader = new TarReader(stream, leaveOpen: false);
            TarEntry entry;
            while ((entry = reader.GetNextEntry()) != null)
            {
                bool isDir = entry.EntryType == TarEntryType.Directory;
                long size = -1;
                try { size = entry.DataStream?.Length ?? 0; } catch { }
                list.Add(new ArchiveEntryInfo
                {
                    Name = entry.Name,
                    Size = isDir ? 0 : size,
                    CompressedSize = -1,
                    Modified = ToLocal(entry.ModificationTime),
                    IsDirectory = isDir,
                    Method = gzip ? "GZip+Tar" : "Tar"
                });
            }
        }
        finally
        {
            if (gzip) stream.Dispose();
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static byte[] ReadTar(string path, bool gzip, string entryName, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        Stream stream = fs;
        if (gzip) stream = new GZipStream(fs, CompressionMode.Decompress);
        try
        {
            using var reader = new TarReader(stream, leaveOpen: false);
            TarEntry entry;
            while ((entry = reader.GetNextEntry()) != null)
            {
                if (!NamesEqual(entry.Name, entryName)) continue;
                if (entry.DataStream == null) return Array.Empty<byte>();
                return ReadLimited(entry.DataStream, maxBytes);
            }
        }
        finally
        {
            if (gzip) stream.Dispose();
        }
        throw new Exception("找不到条目: " + entryName);
    }

    static int ExtractTar(string path, bool gzip, string destDir)
    {
        int count = 0;
        using var fs = File.OpenRead(path);
        Stream stream = fs;
        if (gzip) stream = new GZipStream(fs, CompressionMode.Decompress);
        try
        {
            using var reader = new TarReader(stream, leaveOpen: false);
            TarEntry entry;
            while ((entry = reader.GetNextEntry()) != null)
            {
                string target = SafeCombine(destDir, entry.Name);
                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                if (entry.DataStream == null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
                using (var dst = File.Create(target)) entry.DataStream.CopyTo(dst);
                count++;
            }
        }
        finally
        {
            if (gzip) stream.Dispose();
        }
        return count;
    }

    static List<ArchiveEntryInfo> ListGZip(string path)
    {
        var fi = new FileInfo(path);
        return new List<ArchiveEntryInfo>
        {
            new()
            {
                Name = SingleName(path),
                Size = -1,
                CompressedSize = fi.Length,
                Modified = fi.LastWriteTime,
                Method = "GZip"
            }
        };
    }

    // ---------------- SharpCompress：随机访问（7z 等） ----------------

    static List<ArchiveEntryInfo> ListSharpArchive(string path, string label)
    {
        var list = new List<ArchiveEntryInfo>();
        using var archive = ArchiveFactory.OpenArchive(path);
        foreach (var e in archive.Entries)
        {
            long comp = e.CompressedSize;
            list.Add(new ArchiveEntryInfo
            {
                Name = e.Key ?? "",
                Size = e.IsDirectory ? 0 : e.Size,
                CompressedSize = e.IsDirectory ? 0 : (comp > 0 && comp < e.Size ? comp : -1),
                Modified = e.LastModifiedTime ?? DateTime.MinValue,
                IsDirectory = e.IsDirectory,
                Method = e.IsEncrypted ? label + " (加密)" : label
            });
        }
        if (list.Count == 0) throw new Exception("归档内没有条目");
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static byte[] ReadSharpArchive(string path, string entryName, int maxBytes)
    {
        using var archive = ArchiveFactory.OpenArchive(path);
        var e = archive.Entries.FirstOrDefault(x => NamesEqual(x.Key, entryName));
        if (e == null) throw new Exception("找不到条目: " + entryName);
        using var s = e.OpenEntryStream();
        return ReadLimited(s, maxBytes);
    }

    static int ExtractSharpArchive(string path, string destDir, ExtractOptions options)
    {
        using var archive = ArchiveFactory.OpenArchive(path);
        foreach (var e in archive.Entries)
        {
            options.ThrowIfAborted();
            string name = e.Key;
            string target;
            try { target = SafeCombine(destDir, name); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException) { options.Skip(name, ex.Message); continue; }
            if (e.IsDirectory) { Directory.CreateDirectory(target); continue; }
            options.GuardEntry(name, 0);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
                using var s = e.OpenEntryStream();
                CopyLimited(s, target, options);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException || ex is SharpCompress.Common.ArchiveException)
            {
                options.Skip(name, ex.Message);
            }
        }
        return options.Entries;
    }

    // ---------------- SharpCompress：流式（RAR / ARC / ARJ / ACE / 压缩 TAR） ----------------

    static List<ArchiveEntryInfo> ListSharpReader(string path, ArchiveKind kind)
    {
        var list = new List<ArchiveEntryInfo>();
        string label = ReaderLabel(kind);
        using var fs = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(fs, new ReaderOptions { LeaveStreamOpen = true });
        while (reader.MoveToNextEntry())
        {
            var e = reader.Entry;
            string name = ResolveReaderName(path, e.Key, list.Count);

            // ARC 等格式的部分属性会抛 NotImplementedException，逐项容错
            bool isDir = false;
            try { isDir = e.IsDirectory; } catch { }
            long size = 0, comp = -1;
            if (!isDir)
            {
                try { size = e.Size; } catch { size = -1; }
                try { comp = e.CompressedSize; } catch { comp = -1; }
            }
            DateTime modified = DateTime.MinValue;
            try { modified = e.LastModifiedTime ?? DateTime.MinValue; } catch { }
            bool encrypted = false;
            try { encrypted = e.IsEncrypted; } catch { }

            list.Add(new ArchiveEntryInfo
            {
                Name = name,
                Size = size,
                CompressedSize = isDir ? 0 : (comp > 0 && comp < size ? comp : -1),
                Modified = modified,
                IsDirectory = isDir,
                Method = encrypted ? label + " (加密)" : label
            });
        }
        if (list.Count == 0) throw new Exception("归档内没有条目");
        return list;
    }

    static byte[] ReadSharpReader(string path, string entryName, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(fs, new ReaderOptions { LeaveStreamOpen = true });
        while (reader.MoveToNextEntry())
        {
            var e = reader.Entry;
            string name = ResolveReaderName(path, e.Key, 0);
            if (!NamesEqual(name, entryName)) continue;
            using var s = reader.OpenEntryStream();
            return ReadLimited(s, maxBytes);
        }
        throw new Exception("找不到条目: " + entryName);
    }

    static int ExtractSharpReader(string path, string destDir, ExtractOptions options)
    {
        using var fs = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(fs, new ReaderOptions { LeaveStreamOpen = true });
        while (reader.MoveToNextEntry())
        {
            options.ThrowIfAborted();
            var e = reader.Entry;
            string name = ResolveReaderName(path, e.Key, options.Entries);
            string target;
            try { target = SafeCombine(destDir, name); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException) { options.Skip(name, ex.Message); continue; }
            if (e.IsDirectory) { Directory.CreateDirectory(target); continue; }
            long declared = 0;
            try { declared = e.Size; } catch { }
            options.GuardEntry(name, declared);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
                using var s = reader.OpenEntryStream();
                CopyLimited(s, target, options);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException || ex is SharpCompress.Common.ArchiveException)
            {
                options.Skip(name, ex.Message);
            }
        }
        return options.Entries;
    }

    static string ReaderLabel(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Rar => "RAR",
        ArchiveKind.Arc => "ARC",
        ArchiveKind.Arj => "ARJ",
        ArchiveKind.Ace => "ACE",
        ArchiveKind.TarXz => "XZ+Tar",
        ArchiveKind.TarBz2 => "BZip2+Tar",
        ArchiveKind.TarZst => "Zstd+Tar",
        ArchiveKind.TarLz => "LZip+Tar",
        ArchiveKind.Xz => "XZ",
        ArchiveKind.BZip2 => "BZip2",
        ArchiveKind.Zstd => "Zstd",
        ArchiveKind.LZip => "LZip",
        ArchiveKind.Lzma => "LZMA",
        ArchiveKind.Lzw => "LZW",
        ArchiveKind.GZip => "GZip",
        ArchiveKind.Brotli => "Brotli",
        ArchiveKind.Tar => "Tar",
        ArchiveKind.TarGz => "GZip+Tar",
        _ => "SharpCompress"
    };

    // 流式读取时，单文件压缩流的 Key 可能为空，用去掉压缩后缀的文件名代替
    static string ResolveReaderName(string path, string key, int entryIndex)
    {
        if (!string.IsNullOrEmpty(key)) return key;
        string name = SingleName(path);
        return entryIndex == 0 ? name : name + "." + entryIndex;
    }

    // ---------------- 单文件压缩流 ----------------

    static string SingleName(string path)
    {
        string name = Path.GetFileName(path);
        string lower = name.ToLowerInvariant();
        string[] suffixes = { ".gz", ".gzip", ".br", ".xz", ".bz2", ".zst", ".zstd", ".lz", ".lzma", ".z" };
        foreach (var s in suffixes)
        {
            if (lower.EndsWith(s, StringComparison.Ordinal))
            {
                string trimmed = name[..^s.Length];
                return trimmed.Length > 0 ? trimmed : "payload";
            }
        }
        return name.Length > 0 ? name : "payload";
    }

    static List<ArchiveEntryInfo> ListSingleStream(string path, ArchiveKind kind)
    {
        var fi = new FileInfo(path);
        return new List<ArchiveEntryInfo>
        {
            new()
            {
                Name = SingleName(path),
                Size = -1,
                CompressedSize = fi.Length,
                Modified = fi.LastWriteTime,
                Method = ReaderLabel(kind)
            }
        };
    }

    static Stream OpenSingleStream(FileStream fs, ArchiveKind kind)
    {
        switch (kind)
        {
            case ArchiveKind.GZip:
                return new GZipStream(fs, CompressionMode.Decompress);
            case ArchiveKind.Brotli:
                return new BrotliStream(fs, CompressionMode.Decompress);
            case ArchiveKind.Xz:
                return new XZStream(fs);
            case ArchiveKind.BZip2:
                return BZip2Stream.Create(fs, SCCompression.Decompress, true, false, true);
            case ArchiveKind.Zstd:
                return new DecompressionStream(fs, 0, true, false);
            case ArchiveKind.LZip:
                return LZipStream.Create(fs, SCCompression.Decompress, false);
            case ArchiveKind.Lzw:
                return new LzwStream(fs);
            case ArchiveKind.Lzma:
            {
                var props = new byte[5];
                fs.ReadExactly(props, 0, 5);
                var sizeBytes = new byte[8];
                fs.ReadExactly(sizeBytes, 0, 8);
                long outSize = BitConverter.ToInt64(sizeBytes, 0);
                return LzmaStream.Create(props, fs, -1, outSize, true);
            }
            default:
                throw new Exception("不是单文件压缩流");
        }
    }

    static byte[] ReadSingleStream(string path, ArchiveKind kind, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        using var s = OpenSingleStream(fs, kind);
        return ReadLimited(s, maxBytes);
    }

    static int ExtractSingleStream(string path, ArchiveKind kind, string destDir)
    {
        string target = SafeCombine(destDir, SingleName(path));
        using var fs = File.OpenRead(path);
        using var s = OpenSingleStream(fs, kind);
        using var dst = File.Create(target);
        s.CopyTo(dst);
        return 1;
    }

    // ---------------- ASAR（Electron） ----------------

    static (string Json, long DataStart) ReadAsarHeader(string path)
    {
        using var fs = File.OpenRead(path);
        var head = new byte[12];
        if (fs.Read(head, 0, 12) != 12) throw new Exception("ASAR 头部不完整");
        int headerPickleSize = BitConverter.ToInt32(head, 0);
        int headerSize = BitConverter.ToInt32(head, 4);
        int jsonLength = BitConverter.ToInt32(head, 8);
        if (headerPickleSize != 4 || headerSize <= 0 || jsonLength <= 0 || jsonLength > headerSize || headerSize > 64 * 1024 * 1024)
            throw new Exception("ASAR 头部格式异常");
        var jsonBytes = new byte[jsonLength];
        fs.ReadExactly(jsonBytes, 0, jsonLength);
        return (Encoding.UTF8.GetString(jsonBytes), 8L + headerSize);
    }

    static List<ArchiveEntryInfo> ListAsar(string path)
    {
        var (json, dataStart) = ReadAsarHeader(path);
        var list = new List<ArchiveEntryInfo>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        if (!doc.RootElement.TryGetProperty("files", out var files)) return list;

        void Walk(JsonElement node, string prefix)
        {
            foreach (var prop in node.EnumerateObject())
            {
                string name = prefix.Length == 0 ? prop.Name : prefix + "/" + prop.Name;
                var value = prop.Value;
                if (value.TryGetProperty("files", out var sub))
                {
                    list.Add(new ArchiveEntryInfo { Name = name, Size = 0, CompressedSize = 0, IsDirectory = true });
                    Walk(sub, name);
                    continue;
                }

                bool unpacked = value.TryGetProperty("unpacked", out var u) && u.ValueKind == JsonValueKind.True;
                long rel = -1;
                if (value.TryGetProperty("offset", out var off))
                {
                    if (off.ValueKind == JsonValueKind.String) long.TryParse(off.GetString(), out rel);
                    else if (off.ValueKind == JsonValueKind.Number) rel = off.GetInt64();
                }
                long size = value.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : -1;
                list.Add(new ArchiveEntryInfo
                {
                    Name = name,
                    Size = size,
                    CompressedSize = size,
                    IsDirectory = false,
                    Method = unpacked ? "Store (unpacked)" : "Store",
                    Offset = rel >= 0 ? dataStart + rel : -1,
                    Unpacked = unpacked
                });
            }
        }

        Walk(files, "");
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static byte[] ReadAsar(string path, string entryName, int maxBytes)
    {
        var list = ListAsar(path);
        var e = list.FirstOrDefault(x => NamesEqual(x.Name, entryName));
        if (e == null) throw new Exception("找不到条目: " + entryName);
        if (e.Unpacked) throw new Exception("该文件为 ASAR unpacked 条目，数据不在归档内");
        if (e.Offset < 0) throw new Exception("条目偏移无效");
        using var fs = File.OpenRead(path);
        fs.Seek(e.Offset, SeekOrigin.Begin);
        return ReadLimited(fs, maxBytes, e.Size >= 0 ? e.Size : -1);
    }

    static int ExtractAsar(string path, string destDir)
    {
        int count = 0;
        using var fs = File.OpenRead(path);
        foreach (var e in ListAsar(path))
        {
            string target = SafeCombine(destDir, e.Name);
            if (e.IsDirectory) { Directory.CreateDirectory(target); continue; }
            if (e.Unpacked || e.Offset < 0 || e.Size < 0) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
            fs.Seek(e.Offset, SeekOrigin.Begin);
            using var dst = File.Create(target);
            CopyBytesLimited(fs, dst, e.Size);
            count++;
        }
        return count;
    }

    // ---------------- Quake PAK ----------------

    static List<ArchiveEntryInfo> ListPak(string path)
    {
        var list = new List<ArchiveEntryInfo>();
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
        if (fs.Length < 12 || Encoding.ASCII.GetString(br.ReadBytes(4)) != "PACK")
            throw new Exception("不是 Quake PAK 归档");
        int dirOffset = br.ReadInt32();
        int dirLength = br.ReadInt32();
        if (dirOffset <= 0 || dirLength < 0 || (long)dirOffset + dirLength > fs.Length)
            throw new Exception("PAK 目录越界");

        fs.Seek(dirOffset, SeekOrigin.Begin);
        int count = dirLength / 64;
        for (int i = 0; i < count; i++)
        {
            var nameBytes = br.ReadBytes(56);
            if (nameBytes.Length < 56) break;
            int end = Array.IndexOf(nameBytes, (byte)0);
            string name = Encoding.UTF8.GetString(nameBytes, 0, end >= 0 ? end : nameBytes.Length)
                .Replace('\\', '/');
            int offset = br.ReadInt32();
            int size = br.ReadInt32();
            if (name.Length == 0) continue;
            list.Add(new ArchiveEntryInfo
            {
                Name = name,
                Size = size,
                CompressedSize = size,
                IsDirectory = false,
                Method = "Store",
                Offset = offset
            });
        }
        return list;
    }

    static byte[] ReadPak(string path, string entryName, int maxBytes)
    {
        var e = ListPak(path).FirstOrDefault(x => NamesEqual(x.Name, entryName));
        if (e == null) throw new Exception("找不到条目: " + entryName);
        using var fs = File.OpenRead(path);
        if (e.Offset < 0 || e.Offset + e.Size > fs.Length) throw new Exception("PAK 条目越界");
        fs.Seek(e.Offset, SeekOrigin.Begin);
        return ReadLimited(fs, maxBytes, e.Size);
    }

    static int ExtractPak(string path, string destDir)
    {
        int count = 0;
        using var fs = File.OpenRead(path);
        foreach (var e in ListPak(path))
        {
            string target = SafeCombine(destDir, e.Name);
            if (e.Offset < 0 || e.Offset + e.Size > fs.Length) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destDir);
            fs.Seek(e.Offset, SeekOrigin.Begin);
            using var dst = File.Create(target);
            CopyBytesLimited(fs, dst, e.Size);
            count++;
        }
        return count;
    }

    // ---------------- libarchive（系统 bsdtar）：ISO / CAB / XAR / RPM / CPIO / AR / LHA ----------------

    static List<ArchiveEntryInfo> ListViaTar(string path)
    {
        var psi = BuildTarStartInfo();
        psi.ArgumentList.Add("--numeric-owner");
        psi.ArgumentList.Add("-tvf");
        psi.ArgumentList.Add(path);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;

        using var p = StartProcess(psi);
        string output = p.StandardOutput.ReadToEnd();
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(120000);
        if (p.ExitCode != 0)
            throw new Exception("系统 tar (libarchive) 无法读取该压缩包: " + err.Trim());

        var list = new List<ArchiveEntryInfo>();
        foreach (var raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var parsed = ParseTarVerboseLine(line);
            if (parsed == null) continue;
            list.Add(parsed);
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static ArchiveEntryInfo ParseTarVerboseLine(string line)
    {
        // 格式: perms links uid gid size mon day time name
        var starts = new List<int>();
        int i = 0;
        while (i < line.Length && starts.Count < 9)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            starts.Add(i);
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
        }
        if (starts.Count < 9) return null;
        string Token(int k)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] : line.Length;
            return line.Substring(starts[k], end - starts[k]).TrimEnd();
        }
        string name = line.Substring(starts[8]).TrimEnd();
        if (name.Length == 0) return null;

        char mode = line[starts[0]];
        if (mode == 'l' || mode == 'h') return null;   // 跳过符号链接/硬链接

        long.TryParse(Token(4), out long size);
        return new ArchiveEntryInfo
        {
            Name = name,
            Size = mode == 'd' ? 0 : size,
            CompressedSize = -1,
            Modified = ParseLsDate(Token(5), Token(6), Token(7)),
            IsDirectory = mode == 'd',
            Method = "libarchive"
        };
    }

    static DateTime ParseLsDate(string month, string day, string timeOrYear)
    {
        int m = MonthNumber(month);
        if (!int.TryParse(day, out int d) || m < 1 || m > 12 || d < 1 || d > 31) return DateTime.MinValue;

        int year = DateTime.Now.Year, hh = 0, mm = 0;
        if (timeOrYear.Contains(':'))
        {
            var parts = timeOrYear.Split(':');
            int.TryParse(parts[0], out hh);
            if (parts.Length > 1) int.TryParse(parts[1], out mm);
        }
        else if (!int.TryParse(timeOrYear, out year)) return DateTime.MinValue;

        try { return new DateTime(year, m, d, hh, mm, 0); }
        catch { return DateTime.MinValue; }
    }

    static int MonthNumber(string token)
    {
        string t = new string(token.Where(char.IsDigit).ToArray());
        if (int.TryParse(t, out int n)) return n;
        string key = token.Length >= 3 ? token[..3].ToLowerInvariant() : token.ToLowerInvariant();
        return key switch
        {
            "jan" => 1, "feb" => 2, "mar" => 3, "apr" => 4, "may" => 5, "jun" => 6,
            "jul" => 7, "aug" => 8, "sep" => 9, "oct" => 10, "nov" => 11, "dec" => 12,
            _ => 0
        };
    }

    static byte[] ReadViaTar(string path, string entryName, int maxBytes)
    {
        var psi = BuildTarStartInfo();
        psi.ArgumentList.Add("-xOf");
        psi.ArgumentList.Add(path);
        psi.ArgumentList.Add(entryName);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        using var p = StartProcess(psi);
        var ms = new MemoryStream();
        var buf = new byte[81920];
        try
        {
            var src = p.StandardOutput.BaseStream;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length < maxBytes)
                {
                    int take = (int)Math.Min(n, maxBytes - ms.Length);
                    ms.Write(buf, 0, take);
                }
            }
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(120000);
            if (p.ExitCode != 0)
                throw new Exception(err.Trim().Length > 0 ? err.Trim() : "系统 tar 读取条目失败");
        }
        catch (Exception ex)
        {
            try { p.Kill(true); } catch { }
            throw new Exception("读取条目失败: " + ex.Message);
        }
        return ms.ToArray();
    }

    static int ExtractViaTar(string path, string destDir)
    {
        var psi = BuildTarStartInfo();
        psi.ArgumentList.Add("-xf");
        psi.ArgumentList.Add(path);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(destDir);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardErrorEncoding = Encoding.UTF8;
        using var p = StartProcess(psi);
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(300000);
        if (p.ExitCode != 0)
            throw new Exception("解压失败: " + err.Trim());
        return -1;
    }

    static ProcessStartInfo BuildTarStartInfo() => new("tar.exe")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true
    };

    static Process StartProcess(ProcessStartInfo psi)
    {
        Process p;
        try { p = Process.Start(psi); }
        catch (Exception ex)
        {
            throw new Exception("未找到系统 tar.exe（libarchive），无法读取该格式: " + ex.Message);
        }
        if (p == null) throw new Exception("无法启动系统 tar.exe");
        try { p.StandardInput.Close(); } catch { }
        return p;
    }

    // ---------------- 工具 ----------------

    static byte[] ReadLimited(Stream s, int maxBytes, long knownSize = -1)
    {
        var ms = new MemoryStream();
        var buf = new byte[81920];
        long limit = maxBytes;
        if (knownSize >= 0) limit = Math.Min(limit, knownSize);
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length < limit)
            {
                int take = (int)Math.Min(n, limit - ms.Length);
                ms.Write(buf, 0, take);
            }
            if (ms.Length >= limit) break;
        }
        return ms.ToArray();
    }

    static void CopyBytesLimited(Stream src, Stream dst, long count)
    {
        var buf = new byte[81920];
        long left = count;
        while (left > 0)
        {
            int want = (int)Math.Min(buf.Length, left);
            int n = src.Read(buf, 0, want);
            if (n <= 0) break;
            dst.Write(buf, 0, n);
            left -= n;
        }
    }

    static DateTime ToLocal(DateTimeOffset time)
    {
        try { return time.LocalDateTime; } catch { return DateTime.MinValue; }
    }

    static string NormalizeName(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        return s;
    }

    static bool NamesEqual(string a, string b) =>
        string.Equals(NormalizeName(a), NormalizeName(b), StringComparison.Ordinal);

    // 防 Zip-Slip：解包目标必须位于指定目录内
    // 防 Zip-Slip：解包目标必须位于指定目录内；对 Windows 保留名与超长路径做消毒
    static string SafeCombine(string root, string entryName)
    {
        string rel = SanitizeEntryName(entryName);
        string full = Path.GetFullPath(Path.Combine(root, rel));
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), rootFull.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new IOException("压缩包内存在越界路径: " + entryName);
        if (OperatingSystem.IsWindows() && full.Length >= 240 && !full.StartsWith(@"\\?\", StringComparison.Ordinal))
            full = @"\\?\" + full;
        return full;
    }

    // 清洗条目名：去掉盘符/前导分隔符、非法字符、Windows 设备保留名项
    static string SanitizeEntryName(string entryName)
    {
        string name = (entryName ?? "").Replace('\\', '/').TrimStart('/');
        if (name.Length > 1 && name[1] == ':') name = name[2..].TrimStart('/');
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            if (p == "." || p == "..") { parts[i] = "_"; continue; }
            foreach (char c in invalid) p = p.Replace(c, '_');
            string stem = p.Split('.')[0].ToUpperInvariant();
            if (ReservedNames.Contains(stem)) p = "_" + p;
            parts[i] = p;
        }
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
        "LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"
    };

    // 带上限的流式落盘：超限即抛 ExtractionLimitException，取消即抛 OperationCanceledException
    static void CopyLimited(Stream source, string target, ExtractOptions options)
    {
        byte[] buffer = new byte[81920];
        using var dst = File.Create(target);
        int n;
        while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            options.ThrowIfAborted();
            options.AddBytes(target, n);
            dst.Write(buffer, 0, n);
        }
        options.Entries++;
    }
}

/// <summary>解压策略：并发上限、取消与进度回调；坏条目记录在 Skipped 中而不中断整包。</summary>
public sealed class ExtractOptions
{
    /// <summary>解压总字节上限，默认 8 GiB，超过视为压缩炸弹。</summary>
    public long MaxTotalBytes = 8L * 1024 * 1024 * 1024;
    /// <summary>单个条目字节上限，默认 4 GiB。</summary>
    public long MaxEntryBytes = 4L * 1024 * 1024 * 1024;
    /// <summary>条目总数上限，默认 20 万。</summary>
    public int MaxEntries = 200_000;
    public CancellationToken Token = CancellationToken.None;
    /// <summary>进度回调：已解压字节数 + 当前条目名。</summary>
    public Action<long, string> Progress;

    internal long Bytes;
    internal int Entries;
    long _lastReport;

    /// <summary>被跳过（越界路径、损坏条目等）的条目清单，格式「条目名 -> 原因」。</summary>
    public List<string> Skipped { get; } = new();

    internal void ThrowIfAborted()
    {
        Token.ThrowIfCancellationRequested();
    }

    internal void GuardEntry(string name, long declaredBytes)
    {
        ThrowIfAborted();
        if (Entries >= MaxEntries)
            throw new ExtractionLimitException("条目数超过上限 " + MaxEntries + "（疑似压缩炸弹），已中止解压");
        if (declaredBytes > 0 && declaredBytes > MaxEntryBytes)
            throw new ExtractionLimitException("条目 " + name + " 声明大小 " + declaredBytes + " 字节，超过单条目上限 " + MaxEntryBytes + "，已中止解压");
    }

    internal void AddBytes(string name, int n)
    {
        Bytes += n;
        if (Bytes > MaxTotalBytes)
            throw new ExtractionLimitException("解压总量超过上限 " + MaxTotalBytes + " 字节（疑似压缩炸弹），已中止解压");
        if (Progress != null && Bytes - _lastReport >= 4L * 1024 * 1024)
        {
            _lastReport = Bytes;
            Progress(Bytes, name);
        }
    }

    internal void Skip(string name, string reason)
    {
        if (Skipped.Count < 200) Skipped.Add(name + " -> " + reason);
    }
}

/// <summary>解压触发资源上限时抛出，用于和普通损坏错误区分（不降级到备用解压器）。</summary>
public sealed class ExtractionLimitException : Exception
{
    public ExtractionLimitException(string message) : base(message) { }
}

internal static class ExtractFailure
{
    public static bool IsFatal(Exception e) => e is OperationCanceledException || e is ExtractionLimitException;
}
