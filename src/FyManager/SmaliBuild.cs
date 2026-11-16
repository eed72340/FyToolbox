using System.IO;
using System.IO.Compression;
using System.Text;

namespace FyManager;

// 代码改包：只把 smali 汇编回 classes*.dex，用原 APK 的资源重新打包并签名。
// 适用场景：APK 资源无法被 aapt2 回编译（资源名被混淆），但只需要修改代码/逻辑。
public static class SmaliBuild
{
    public static string HelperJar
    {
        get
        {
            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "tools", "smali2dex.jar"),
                Path.Combine(AppContext.BaseDirectory, "smali2dex.jar"),
                Path.Combine(ApkToolService.ToolDir, "smali2dex.jar")
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return "";
        }
    }

    public static bool Ready => !string.IsNullOrEmpty(HelperJar) && !string.IsNullOrEmpty(ApkToolService.Java);

    public static bool HasSmali(string projectDir) =>
        Directory.Exists(Path.Combine(projectDir, "smali"));

    // smali 目录 → APK 内 dex 名
    public static List<(string DexName, string SmaliDir)> MapDex(string projectDir)
    {
        var list = new List<(string, string)>();
        string first = Path.Combine(projectDir, "smali");
        if (Directory.Exists(first)) list.Add(("classes.dex", first));

        var numbered = new List<(int Index, string Dir)>();
        foreach (string d in Directory.EnumerateDirectories(projectDir, "smali_classes*"))
        {
            string name = Path.GetFileName(d);
            string tail = name.Substring("smali_classes".Length);
            if (int.TryParse(tail, out int n) && n >= 2) numbered.Add((n, d));
        }
        numbered.Sort((a, b) => a.Index.CompareTo(b.Index));
        foreach (var (index, dir) in numbered) list.Add(("classes" + index + ".dex", dir));
        return list;
    }

    static int ReadApiLevel(string projectDir)
    {
        try
        {
            string yml = Path.Combine(projectDir, "apktool.yml");
            if (File.Exists(yml))
            {
                foreach (string line in File.ReadLines(yml))
                {
                    string t = line.Trim();
                    if (t.StartsWith("minSdkVersion:"))
                    {
                        string v = t.Substring("minSdkVersion:".Length).Trim();
                        if (int.TryParse(v, out int n) && n >= 1 && n <= 40) return n;
                    }
                }
            }
        }
        catch { }
        return 21;
    }

    // 返回 0 表示成功；outApk 为未签名的重组包
    public static int Build(string projectDir, string sourceApk, string outApk, Action<string> log, CancellationToken ct)
    {
        if (!File.Exists(sourceApk)) throw new Exception("原 APK 不存在: " + sourceApk);
        if (!Ready) throw new Exception("缺少 smali2dex.jar 或 Java，无法做代码回编译");

        var map = MapDex(projectDir);
        if (map.Count == 0) throw new Exception("工程内没有 smali 目录，请先「解码为工程」并勾选含 smali");

        int api = ReadApiLevel(projectDir);
        string tempDir = Path.Combine(Path.GetTempPath(), "fymanager-dex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dexData = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var (dexName, smaliDir) in map)
            {
                if (ct.IsCancellationRequested) { log("已取消。"); return -1; }
                string tmp = Path.Combine(tempDir, dexName);
                log("汇编 " + smaliDir + " → " + dexName + "（API " + api + "）");
                string cp = ApkToolService.Jar + Path.PathSeparator + HelperJar;
                int rc = ApkToolService.RunJavaClassPath(cp,
                    "Smali2Dex \"" + smaliDir + "\" \"" + tmp + "\" " + api, projectDir, log, ct);
                if (rc != 0 || !File.Exists(tmp))
                {
                    log("smali 汇编失败（" + dexName + "），退出码 " + rc);
                    return rc == 0 ? -1 : rc;
                }
                dexData[dexName] = File.ReadAllBytes(tmp);
            }

            log("读取原 APK 条目: " + Path.GetFileName(sourceApk));
            var entries = new List<ApkEntry>();
            using (var fs = File.OpenRead(sourceApk))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    bool dir = e.FullName.EndsWith("/");
                    byte[] data = Array.Empty<byte>();
                    if (!dir)
                    {
                        using var s = e.Open();
                        data = ReadAll(s);
                    }
                    if (dexData.TryGetValue(e.FullName, out byte[] replaced)) data = replaced;
                    bool wasStored = !dir && e.CompressedLength == e.Length;
                    entries.Add(new ApkEntry { Name = e.FullName, Time = e.LastWriteTime, IsDir = dir, Store = wasStored, Data = data });
                }
            }

            // 原包中不存在的 dex（极少见）补进去
            foreach (var (name, data) in dexData)
            {
                if (!entries.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                    entries.Add(new ApkEntry { Name = name, Time = DateTimeOffset.Now, Data = data });
            }

            byte[] apk = ApkZipWriter.Build(entries);
            File.WriteAllBytes(outApk, apk);
            log("代码回编译完成: " + outApk + "（" + apk.Length + " 字节，替换 " + dexData.Count + " 个 dex）");
            return 0;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
