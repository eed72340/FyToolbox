using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FyManager;

static class CliProgram
{
    const string Version = "1.1.0";

    static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try
        {
            if (args.Length == 0) { Help(); return 0; }
            return Dispatch(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("错误: " + ex.Message);
            return 1;
        }
    }

    static int Dispatch(string[] a)
    {
        string cmd = a[0].ToLowerInvariant();
        switch (cmd)
        {
            case "help": case "-h": case "--help": Help(); return 0;
            case "version": case "--version": Console.WriteLine("fytoolbox " + Version); return 0;
            case "info": return Info(a);
            case "hash": return Hash(a);
            case "strings": return Strings(a);
            case "hexdump": return HexDump(a);
            case "search": return Search(a);
            case "delete": return Delete(a);
            case "archive": return Archive(a);
            case "apk": return Apk(a);
            case "decompile": return Decompile(a);
            case "tools": return Tools(a);
            default:
                Console.Error.WriteLine("未知命令: " + cmd);
                Help();
                return 2;
        }
    }

    static void Help()
    {
        Console.WriteLine("FY 工具箱 CLI " + Version + "  （Windows / macOS / Linux）");
        Console.WriteLine();
        Console.WriteLine("用法: fytoolbox <命令> [参数]");
        Console.WriteLine();
        Console.WriteLine("  文件");
        Console.WriteLine("    info <文件>                       大小/类型/时间 + SHA256/MD5/SHA1");
        Console.WriteLine("    hash <文件> [md5|sha1|sha256|sha512]");
        Console.WriteLine("    strings <文件> [最小长度]          提取可打印字符串");
        Console.WriteLine("    hexdump <文件> [偏移] [长度]       十六进制查看（偏移支持 0x）");
        Console.WriteLine("    search <目录> <关键词> [--regex]   按文件名递归搜索");
        Console.WriteLine("    delete <路径...> [--permanent]     默认移入回收站/废纸篓/Trash");
        Console.WriteLine();
        Console.WriteLine("  压缩包");
        Console.WriteLine("    archive list <文件>");
        Console.WriteLine("    archive extract <文件> <目标目录> [条目]");
        Console.WriteLine("    archive create <输出.zip|.tar|.tar.gz> <文件或目录...>");
        Console.WriteLine();
        Console.WriteLine("  APK");
        Console.WriteLine("    apk list <apk>");
        Console.WriteLine("    apk extract <apk> <条目> <输出文件>");
        Console.WriteLine("    apk strings <apk> [条目=classes.dex]");
        Console.WriteLine("    apk verify <apk>                   v1 + v2/v3 + apksigner（若可用）");
        Console.WriteLine("    apk sign <apk> <输出.apk>          需要 java + tools/uber-apk-signer.jar");
        Console.WriteLine("    apk decode <apk> <输出目录> [--no-smali]");
        Console.WriteLine("    apk build <工程目录> <输出.apk>");
        Console.WriteLine("    apk arsc list <apk> [关键词]");
        Console.WriteLine("    apk arsc set <apk> <key> <新值> <输出.apk>");
        Console.WriteLine();
        Console.WriteLine("  其他");
        Console.WriteLine("    decompile <文件>                    .NET/PE/ELF/DEX/class 分析");
        Console.WriteLine("    tools status|download|path         APK 外部工具状态/下载 apktool");
        Console.WriteLine();
        Console.WriteLine("工具目录: " + ApkToolService.ToolDir);
    }

    // ---------------- 文件 ----------------

    static int Info(string[] a)
    {
        string path = Need(a, 1, "info <文件>");
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new FileNotFoundException("文件不存在: " + path);
        Console.WriteLine("文件   : " + fi.FullName);
        Console.WriteLine("大小   : " + fi.Length + " 字节 (" + FmtSize(fi.Length) + ")");
        Console.WriteLine("类型   : " + FileUtil.GetFileType(fi.Extension));
        Console.WriteLine("修改   : " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
        Console.WriteLine("SHA256 : " + FileUtil.Sha256Hex(path));
        Console.WriteLine("MD5    : " + HashFile(path, MD5.Create()));
        Console.WriteLine("SHA1   : " + HashFile(path, SHA1.Create()));
        return 0;
    }

    static int Hash(string[] a)
    {
        string path = Need(a, 1, "hash <文件> [md5|sha1|sha256|sha512]");
        string algo = (a.Length > 2 ? a[2] : "sha256").ToLowerInvariant();
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在: " + path);
        HashAlgorithm h = algo switch
        {
            "md5" => MD5.Create(),
            "sha1" => SHA1.Create(),
            "sha256" => SHA256.Create(),
            "sha512" => SHA512.Create(),
            _ => throw new ArgumentException("不支持的算法: " + algo)
        };
        Console.WriteLine(HashFile(path, h));
        return 0;
    }

    static int Strings(string[] a)
    {
        string path = Need(a, 1, "strings <文件> [最小长度]");
        int min = a.Length > 2 && int.TryParse(a[2], out int m) ? m : 5;
        Console.WriteLine(HexFile.DumpStrings(File.ReadAllBytes(path), min, 5000));
        return 0;
    }

    static int HexDump(string[] a)
    {
        string path = Need(a, 1, "hexdump <文件> [偏移] [长度]");
        byte[] data = File.ReadAllBytes(path);
        long offset = a.Length > 2 ? ParseNum(a[2]) : 0;
        long length = a.Length > 3 ? ParseNum(a[3]) : Math.Min(256, data.Length - offset);
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset), "偏移超出文件范围");
        long end = Math.Min(data.Length, offset + Math.Max(0, length));

        for (long off = offset; off < end; off += 16)
        {
            int n = (int)Math.Min(16, end - off);
            Console.Write(off.ToString("X8") + "  ");
            for (int i = 0; i < 16; i++)
            {
                if (i < n) Console.Write(data[off + i].ToString("X2") + " ");
                else Console.Write("   ");
                if (i == 7) Console.Write(" ");
            }
            Console.Write(" |");
            for (int i = 0; i < n; i++)
            {
                byte b = data[off + i];
                Console.Write(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }
            Console.WriteLine("|");
        }
        return 0;
    }

    static int Search(string[] a)
    {
        if (a.Length < 3) throw new ArgumentException("用法: search <目录> <关键词|正则> [--regex]");
        string root = a[1];
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("目录不存在: " + root);
        bool regex = a.Skip(3).Any(x => x.Equals("--regex", StringComparison.OrdinalIgnoreCase));
        Regex rx = regex ? new Regex(a[2], RegexOptions.IgnoreCase) : null;

        int count = 0;
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(root));
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch { continue; }
            foreach (string p in entries)
            {
                if (Directory.Exists(p)) { stack.Push(p); continue; }
                string name = Path.GetFileName(p);
                bool hit = rx != null
                    ? rx.IsMatch(name)
                    : name.IndexOf(a[2], StringComparison.OrdinalIgnoreCase) >= 0;
                if (hit) { Console.WriteLine(p); count++; }
            }
        }
        Console.WriteLine("共 " + count + " 个结果");
        return 0;
    }

    static int Delete(string[] a)
    {
        if (a.Length < 2) throw new ArgumentException("用法: delete <路径...> [--permanent]");
        bool permanent = a.Any(x => x.Equals("--permanent", StringComparison.OrdinalIgnoreCase));
        var targets = a.Skip(1).Where(x => !x.StartsWith("--")).ToList();
        if (targets.Count == 0) throw new ArgumentException("没有指定路径");
        int ok = 0;
        foreach (string p in targets)
        {
            if (!File.Exists(p) && !Directory.Exists(p))
            {
                Console.Error.WriteLine("跳过（不存在）: " + p);
                continue;
            }
            if (permanent)
            {
                if (Directory.Exists(p)) Directory.Delete(p, true);
                else File.Delete(p);
            }
            else
            {
                PlatformTrash.Trash(p);
            }
            Console.WriteLine((permanent ? "已永久删除: " : "已移入回收站/废纸篓: ") + p);
            ok++;
        }
        return ok == targets.Count ? 0 : 1;
    }

    // ---------------- 压缩包 ----------------

    static int Archive(string[] a)
    {
        if (a.Length < 3) throw new ArgumentException("用法: archive list|extract|create ...");
        string sub = a[1].ToLowerInvariant();
        if (sub == "list")
        {
            string file = a[2];
            if (!ArchiveUtil.TryDetect(file, out var kind)) throw new Exception("无法识别压缩格式: " + file);
            var list = ArchiveUtil.ListEntries(file, kind);
            Console.WriteLine(ArchiveUtil.KindName(kind) + "，共 " + list.Count + " 项");
            foreach (var e in list)
            {
                string size = e.Size >= 0 ? e.Size.ToString() : "?";
                Console.WriteLine((e.IsDirectory ? "d " : "- ") + size.PadLeft(12) + "  " + (e.Method ?? "") + "\t" + e.Name);
            }
            return 0;
        }
        if (sub == "extract")
        {
            if (a.Length < 4) throw new ArgumentException("用法: archive extract <文件> <目标目录> [条目]");
            string file = a[2], dest = a[3];
            if (!ArchiveUtil.TryDetect(file, out var kind)) throw new Exception("无法识别压缩格式: " + file);
            if (a.Length >= 5)
            {
                Directory.CreateDirectory(dest);
                string outFile = Path.Combine(dest, Path.GetFileName(a[4].TrimEnd('/')));
                ArchiveUtil.ExtractEntry(file, kind, a[4], outFile);
                Console.WriteLine("已解出: " + outFile);
            }
            else
            {
                int n = ArchiveUtil.ExtractAll(file, kind, dest);
                Console.WriteLine("已解出 " + n + " 项到 " + dest);
            }
            return 0;
        }
        if (sub == "create") return ArchiveCreate(a);
        throw new ArgumentException("未知 archive 子命令: " + sub);
    }

    static int ArchiveCreate(string[] a)
    {
        if (a.Length < 4) throw new ArgumentException("用法: archive create <输出.zip|.tar|.tar.gz> <文件或目录...>");
        string outPath = a[2];
        var inputs = a.Skip(3).ToArray();
        string lower = outPath.ToLowerInvariant();

        if (lower.EndsWith(".zip"))
        {
            using var fs = File.Create(outPath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            int n = 0;
            foreach (string input in inputs) n += AddZip(zip, input, BaseName(input));
            Console.WriteLine("已创建 " + outPath + "（" + n + " 项）");
            return 0;
        }
        if (lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz"))
        {
            using var fs = File.Create(outPath);
            using var gz = new GZipStream(fs, CompressionLevel.SmallestSize);
            using var tw = new TarWriter(gz, TarEntryFormat.Pax, true);
            int n = 0;
            foreach (string input in inputs) n += AddTar(tw, input, BaseName(input));
            Console.WriteLine("已创建 " + outPath + "（" + n + " 项）");
            return 0;
        }
        if (lower.EndsWith(".tar"))
        {
            using var fs = File.Create(outPath);
            using var tw = new TarWriter(fs, TarEntryFormat.Pax, true);
            int n = 0;
            foreach (string input in inputs) n += AddTar(tw, input, BaseName(input));
            Console.WriteLine("已创建 " + outPath + "（" + n + " 项）");
            return 0;
        }
        throw new Exception("只支持输出 .zip / .tar / .tar.gz / .tgz");
    }

    static int AddZip(ZipArchive zip, string path, string entryName)
    {
        if (Directory.Exists(path))
        {
            int n = 0;
            string full = Path.GetFullPath(path);
            foreach (string f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(full, f).Replace('\\', '/');
                ZipFileExtensions.CreateEntryFromFile(zip, f, entryName + "/" + rel, CompressionLevel.Optimal);
                n++;
            }
            return n;
        }
        if (File.Exists(path))
        {
            ZipFileExtensions.CreateEntryFromFile(zip, path, entryName, CompressionLevel.Optimal);
            return 1;
        }
        throw new FileNotFoundException("输入不存在: " + path);
    }

    static int AddTar(TarWriter tw, string path, string entryName)
    {
        if (Directory.Exists(path))
        {
            int n = 0;
            string full = Path.GetFullPath(path);
            foreach (string f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(full, f).Replace('\\', '/');
                tw.WriteEntry(f, entryName + "/" + rel);
                n++;
            }
            return n;
        }
        if (File.Exists(path))
        {
            tw.WriteEntry(path, entryName);
            return 1;
        }
        throw new FileNotFoundException("输入不存在: " + path);
    }

    // ---------------- APK ----------------

    static int Apk(string[] a)
    {
        if (a.Length < 3) throw new ArgumentException("用法: apk list|extract|strings|verify|sign|decode|build|arsc ...");
        string sub = a[1].ToLowerInvariant();
        switch (sub)
        {
            case "list": case "entries":
                {
                    var list = HexFile.ListApkEntries(a[2]);
                    Console.WriteLine("APK 条目: " + list.Count);
                    foreach (var e in list)
                        Console.WriteLine(e.Size.ToString().PadLeft(12) + "  " + e.Path);
                    return 0;
                }
            case "extract":
                {
                    if (a.Length < 5) throw new ArgumentException("用法: apk extract <apk> <条目> <输出文件>");
                    string outDir = Path.GetDirectoryName(Path.GetFullPath(a[4]));
                    if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                    HexFile.ExtractApkEntry(a[2], a[3], a[4]);
                    Console.WriteLine("已解出: " + a[4]);
                    return 0;
                }
            case "strings":
                {
                    string entry = a.Length > 3 ? a[3] : "classes.dex";
                    if (!ArchiveUtil.TryDetect(a[2], out var kind)) throw new Exception("无法识别容器: " + a[2]);
                    byte[] data = ArchiveUtil.ReadEntry(a[2], kind, entry, 256 * 1024 * 1024);
                    Console.WriteLine(HexFile.DumpStrings(data, 4, 4000));
                    return 0;
                }
            case "verify":
                {
                    Console.WriteLine(ApkSigningBlock.Verify(a[2]));
                    try { Console.WriteLine(JarSigner.VerifyApk(a[2])); }
                    catch (Exception ex) { Console.WriteLine("v1 校验: " + ex.Message); }
                    if (ApkSignerCli.Ready) Console.WriteLine(ApkSignerCli.Verify(a[2]));
                    else Console.WriteLine("apksigner: 未就绪（把 uber-apk-signer.jar 放入 tools 目录可启用）");
                    return 0;
                }
            case "sign":
                {
                    if (a.Length < 4) throw new ArgumentException("用法: apk sign <apk> <输出.apk>");
                    if (!ApkSignerCli.Ready)
                        throw new Exception("签名需要 java 与 tools/uber-apk-signer.jar。当前 java=" +
                            (ApkToolService.Java ?? "未找到") + "，jar=" +
                            (string.IsNullOrEmpty(ApkSignerCli.Jar) ? "未找到" : ApkSignerCli.Jar));
                    var r = JarSigner.SignApk(a[2], a[3]);
                    Console.WriteLine("已签名: " + r.OutputPath);
                    if (!string.IsNullOrEmpty(r.Thumbprint)) Console.WriteLine("SHA256: " + r.Thumbprint);
                    return 0;
                }
            case "decode":
                {
                    if (a.Length < 4) throw new ArgumentException("用法: apk decode <apk> <输出目录> [--no-smali]");
                    bool smali = !(a.Length > 4 && a[4].Equals("--no-smali", StringComparison.OrdinalIgnoreCase));
                    return ApkToolService.Decode(a[2], a[3], smali, Console.WriteLine, CancellationToken.None);
                }
            case "build":
                {
                    if (a.Length < 4) throw new ArgumentException("用法: apk build <工程目录> <输出.apk>");
                    return ApkToolService.Build(a[2], a[3], Console.WriteLine, CancellationToken.None);
                }
            case "arsc":
                return Arsc(a);
        }
        throw new ArgumentException("未知 apk 子命令: " + sub);
    }

    static int Arsc(string[] a)
    {
        if (a.Length < 4)
            throw new ArgumentException("用法: apk arsc list <apk> [关键词] | apk arsc set <apk> <key> <新值> <输出.apk>");
        string sub = a[2].ToLowerInvariant();
        string apk = a[3];

        if (sub == "list")
        {
            string filter = a.Length > 4 ? a[4] : null;
            var t = ArscTable.Load(ArscRepack.ReadArsc(apk));
            Console.WriteLine("包名: " + t.PackageName + "，条目: " + t.Entries.Count + "，UTF-8: " + t.Utf8);
            int shown = 0;
            foreach (var e in t.Entries)
            {
                if (filter != null && e.KeyName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                Console.WriteLine(e.TypeName + "/" + e.KeyName + " = " + e.Value);
                shown++;
            }
            Console.WriteLine("显示 " + shown + " 项");
            return 0;
        }
        if (sub == "set")
        {
            if (a.Length < 7) throw new ArgumentException("用法: apk arsc set <apk> <key> <新值> <输出.apk>");
            string key = a[4], value = a[5], outPath = a[6];
            var t = ArscTable.Load(ArscRepack.ReadArsc(apk));
            var matches = t.Entries.Where(e => string.Equals(e.KeyName, key, StringComparison.Ordinal)).ToList();
            if (matches.Count == 0)
                matches = t.Entries.Where(e => string.Equals(e.KeyName, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) throw new Exception("未找到 key: " + key);
            if (matches.Count > 1) throw new Exception("key 不唯一（" + matches.Count + " 项），请用完整 key");
            var entry = matches[0];
            var edits = new List<(ArscEntry Entry, string Value)> { (entry, value) };
            ArscRepack.Repack(apk, t.Apply(edits), outPath);
            Console.WriteLine("已写入 " + outPath + "（" + entry.TypeName + "/" + entry.KeyName + " = " + value + "）");
            return 0;
        }
        throw new ArgumentException("未知 arsc 子命令: " + sub);
    }

    // ---------------- 其他 ----------------

    static int Decompile(string[] a)
    {
        string path = Need(a, 1, "decompile <文件>");
        Console.WriteLine(Decompiler.Analyze(path));
        return 0;
    }

    static int Tools(string[] a)
    {
        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "status";
        if (sub == "status")
        {
            Console.WriteLine("平台      : " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.ProcessArchitecture + ")");
            Console.WriteLine("Java      : " + (ApkToolService.Java ?? "未找到"));
            Console.WriteLine("apktool   : " + (ApkToolService.Jar ?? "未找到"));
            Console.WriteLine("apksigner : " + (string.IsNullOrEmpty(ApkSignerCli.Jar) ? "未找到" : ApkSignerCli.Jar));
            Console.WriteLine("smali2dex : " + (string.IsNullOrEmpty(SmaliBuild.HelperJar) ? "未找到" : SmaliBuild.HelperJar));
            Console.WriteLine("工具目录  : " + ApkToolService.ToolDir);
            return 0;
        }
        if (sub == "download")
            return ApkToolService.DownloadAsync(Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult() ? 0 : 1;
        if (sub == "path")
        {
            Console.WriteLine(ApkToolService.ToolDir);
            return 0;
        }
        throw new ArgumentException("用法: tools status|download|path");
    }

    // ---------------- 工具函数 ----------------

    static string Need(string[] a, int i, string usage)
    {
        if (a.Length <= i) throw new ArgumentException("用法: fytoolbox " + usage);
        return a[i];
    }

    static string HashFile(string path, HashAlgorithm alg)
    {
        using (alg)
        using (var fs = File.OpenRead(path))
            return Convert.ToHexString(alg.ComputeHash(fs)).ToLowerInvariant();
    }

    static string FmtSize(long n) => n switch
    {
        >= 1024L * 1024 * 1024 => (n / 1024.0 / 1024 / 1024).ToString("F2") + " GB",
        >= 1024L * 1024 => (n / 1024.0 / 1024).ToString("F2") + " MB",
        >= 1024 => (n / 1024.0).ToString("F1") + " KB",
        _ => n + " B"
    };

    static long ParseNum(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return Convert.ToInt64(s.Substring(2), 16);
        return long.Parse(s);
    }

    static string BaseName(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(trimmed);
    }
}
