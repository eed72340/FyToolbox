using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FyManager;

// apktool 工程模式适配层：定位 java / apktool.jar，提供解码、回编译、下载工具。
// 有了它，AndroidManifest.xml、res/values、smali 都变成可编辑文本，改完能回编译并交给内置签名器。
public static class ApkToolService
{
    public const string Version = "2.11.1";
    public const string DownloadUrl = "https://github.com/iBotPeaches/Apktool/releases/download/v2.11.1/apktool_2.11.1.jar";

    static string _java;
    static string _jar;

    public static string ToolDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FYManager", "tools");

    public static string ManagedJar => Path.Combine(ToolDir, "apktool.jar");

    public static string Java => _java ??= FindJava();
    public static string Jar => _jar ??= FindJar();

    public static bool Ready => !string.IsNullOrEmpty(Java) && !string.IsNullOrEmpty(Jar);

    public static string Status
    {
        get
        {
            if (string.IsNullOrEmpty(Java) && string.IsNullOrEmpty(Jar)) return "缺少 Java 与 apktool";
            if (string.IsNullOrEmpty(Java)) return "缺少 Java 运行环境";
            if (string.IsNullOrEmpty(Jar)) return "缺少 apktool.jar（可点「下载工具」）";
            return "apktool " + Version + " 就绪";
        }
    }

    public static void Refresh()
    {
        _java = null;
        _jar = null;
    }

    // ---------------- 定位 ----------------

    static string FindJava()
    {
        bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        string exe = windows ? "java.exe" : "java";
        var candidates = new List<string>();
        string home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home)) candidates.Add(Path.Combine(home, "bin", exe));

        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                string p = Path.Combine(dir.Trim(), exe);
                if (File.Exists(p)) candidates.Add(p);
            }
            catch { }
        }

        string[] roots = windows
            ? new[]
            {
                @"C:\Program Files\Java", @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft", @"C:\Program Files\Amazon Corretto",
                @"C:\Program Files\Zulu", @"C:\Program Files\BellSoft"
            }
            : new[] { "/usr/lib/jvm", "/usr/local/opt", "/opt/homebrew/opt", "/opt/local" };

        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(root))
                {
                    string p = Path.Combine(dir, "bin", exe);
                    if (File.Exists(p)) { candidates.Add(p); continue; }
                    // macOS 的 JDK 位于 <jdk>/Contents/Home/bin
                    string mac = Path.Combine(dir, "Contents", "Home", "bin", exe);
                    if (File.Exists(mac)) candidates.Add(mac);
                }
            }
            catch { }
        }

        if (!windows && Directory.Exists("/Library/Java/JavaVirtualMachines"))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories("/Library/Java/JavaVirtualMachines"))
                {
                    string p = Path.Combine(dir, "Contents", "Home", "bin", "java");
                    if (File.Exists(p)) candidates.Add(p);
                }
            }
            catch { }
        }

        foreach (string p in candidates)
        {
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static string FindJar()
    {
        var dirs = new List<string>();
        try { dirs.Add(AppContext.BaseDirectory); } catch { }
        dirs.Add(ToolDir);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "tools"));

        foreach (string dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string p = Path.Combine(dir, "apktool.jar");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // 首次使用自动下载到 %LOCALAPPDATA%\FYManager\tools\apktool.jar
    static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

    // 可选的固定指纹文件：存在时下载必须匹配，防止拿到被篡改/错误页的 jar
    public static string JarHashFile => Path.Combine(ToolDir, "apktool.jar.sha256");

    public static async Task<bool> DownloadAsync(Action<string> log, CancellationToken ct)
    {
        string tmp = ManagedJar + ".tmp";
        try
        {
            if (string.IsNullOrEmpty(Java))
            {
                log("未找到 Java。请安装 JDK/JRE 8 以上版本后重试，或把 java.exe 所在目录加入 PATH。");
                return false;
            }
            Directory.CreateDirectory(ToolDir);
            log("开始下载 apktool " + Version + " …");
            using (var resp = await Http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(tmp);
                await resp.Content.CopyToAsync(fs, ct);
            }

            var info = new FileInfo(tmp);
            if (info.Length < 1024 * 1024)
                throw new Exception("下载内容只有 " + info.Length + " 字节，疑似错误页或网络中断");
            byte[] head = new byte[4];
            using (var fs = File.OpenRead(tmp))
            {
                int n = fs.Read(head, 0, 4);
                if (n < 4 || head[0] != 0x50 || head[1] != 0x4B)
                    throw new Exception("下载内容不是有效的 jar（缺少 ZIP 头 PK）");
            }

            string actual = FileUtil.Sha256Hex(tmp);
            string expected = File.Exists(JarHashFile) ? File.ReadAllText(JarHashFile).Trim() : "";
            if (!string.IsNullOrEmpty(expected) && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new Exception("apktool.jar 校验失败，期望 " + expected + " 实际 " + actual + "，已丢弃下载内容");

            FileUtil.CommitFile(tmp, ManagedJar);
            _jar = ManagedJar;
            if (string.IsNullOrEmpty(expected)) File.WriteAllText(JarHashFile, actual);
            log("下载完成: " + ManagedJar + " (" + new FileInfo(ManagedJar).Length / 1024 + " KB)");
            log("SHA-256: " + actual + (string.IsNullOrEmpty(expected) ? "（已记录，下次下载将校验）" : "（与记录一致）"));
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            log("下载失败: " + ex.Message + "（可手动把 apktool.jar 放到 " + ToolDir + "）");
            return false;
        }
    }

    // ---------------- 执行 ----------------

    public static int Decode(string apkPath, string outDir, bool decompileDex, Action<string> log, CancellationToken ct)
    {
        if (!File.Exists(apkPath)) throw new Exception("APK 不存在: " + apkPath);
        EnsureReady();
        log("Java: " + Java);
        log("apktool: " + Jar);
        log("工程目录: " + outDir);

        if (Directory.Exists(outDir) && !TryClearDirectory(outDir, log))
        {
            // 旧工程里有混淆名/超长路径导致递归删除失败时，不阻断解码：把旧目录整体改名让位，再解到新目录。
            string old = outDir + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try
            {
                Directory.Move(outDir, old);
                log("旧工程目录无法删除，已改名为 " + Path.GetFileName(old) + "，继续解码。");
            }
            catch (Exception ex)
            {
                throw new Exception("无法清理旧工程目录（" + outDir + "）："
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        Directory.CreateDirectory(outDir);
        var args = new List<string> { "d", "-f" };
        if (!decompileDex) args.Add("--no-src");
        args.Add("-o");
        args.Add(outDir);
        args.Add(apkPath);
        return RunJava(args, Path.GetDirectoryName(apkPath), log, ct);
    }

    // 递归删除旧工程；失败时返回 false（交给上层改名让位），并把具体失败项写进日志。
    static bool TryClearDirectory(string dir, Action<string> log)
    {
        try
        {
            Directory.Delete(dir, true);
            return true;
        }
        catch (Exception ex)
        {
            log("删除旧工程目录失败：" + ex.GetType().Name + ": " + ex.Message);
            // 再试一次：有时只是枚举瞬间被索引服务占用
            try
            {
                Thread.Sleep(300);
                Directory.Delete(dir, true);
                return true;
            }
            catch (Exception ex2)
            {
                log("重试删除仍失败：" + ex2.GetType().Name + ": " + ex2.Message);
                return false;
            }
        }
    }

    public static int Build(string projectDir, string outApk, Action<string> log, CancellationToken ct)
    {
        if (!Directory.Exists(projectDir)) throw new Exception("工程目录不存在: " + projectDir);
        EnsureReady();
        string dir = Path.GetDirectoryName(outApk);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var buildArgs = new List<string> { "b", projectDir, "-o", outApk };

        // 有些 APK 被资源压缩工具删掉了 attr 定义，aapt2 会报 “attribute X not found”。
        // 自动补桩后重试，最多 3 轮。
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var buffer = new List<string>();
            int rc = RunJava(buildArgs, projectDir,
                line => { buffer.Add(line); log(line); }, ct);
            if (rc == 0) return 0;
            if (ct.IsCancellationRequested) return rc;

            var missing = ParseMissingAttrs(buffer);
            if (missing.Count == 0) return rc;
            log("检测到缺失属性定义 " + missing.Count + " 个，补桩后重试…");
            StubAttrs(projectDir, missing, log);
        }

        return RunJava(buildArgs, projectDir, log, ct);
    }

    static readonly Regex MissingAttrRe =
        new Regex(@"error: attribute \S*?([A-Za-z_][A-Za-z0-9_]*) \(aka [^)]*\) not found", RegexOptions.Compiled);

    static List<string> ParseMissingAttrs(IEnumerable<string> lines)
    {
        var found = new List<string>();
        foreach (string line in lines)
        {
            var m = MissingAttrRe.Match(line);
            if (m.Success)
            {
                string name = m.Groups[1].Value;
                if (name != "name" && !found.Contains(name)) found.Add(name);
            }
        }
        return found;
    }

    static void StubAttrs(string projectDir, List<string> names, Action<string> log)
    {
        string valuesDir = Path.Combine(projectDir, "res", "values");
        Directory.CreateDirectory(valuesDir);
        string file = Path.Combine(valuesDir, "attrs.xml");
        string text = File.Exists(file)
            ? File.ReadAllText(file)
            : "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<resources>\n</resources>\n";

        var sb = new StringBuilder(text);
        foreach (string name in names)
        {
            if (Regex.IsMatch(text, "<attr name=\"" + Regex.Escape(name) + "\"")) continue;
            int idx = sb.ToString().LastIndexOf("</resources>", StringComparison.Ordinal);
            string stub = "    <attr name=\"" + name + "\" format=\"string|dimension|fraction|boolean|integer|reference|color|float\"/>\n";
            if (idx >= 0) sb.Insert(idx, stub);
            else sb.Append(stub);
            log("补桩属性: " + name);
        }
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }

    static void EnsureReady()
    {
        Refresh();
        if (!Ready) throw new Exception(Status + "。请先安装 Java，或点「下载工具」获取 apktool.jar。");
    }

    static int RunJava(IEnumerable<string> args, string workDir, Action<string> log, CancellationToken ct)
    {
        var full = new List<string> { "-jar", Jar };
        full.AddRange(args);
        return RunProcess(Java, full, workDir, log, ct);
    }

    // 运行 java -cp（用于内置的 smali 汇编器等辅助 jar）
    public static int RunJavaClassPath(string classPath, IEnumerable<string> args, string workDir, Action<string> log, CancellationToken ct)
    {
        var full = new List<string> { "-cp", classPath };
        full.AddRange(args);
        return RunProcess(Java, full, workDir, log, ct);
    }

    static int RunProcess(string exe, IEnumerable<string> args, string workDir, Action<string> log, CancellationToken ct)
    {
        var list = args as IList<string> ?? args.ToList();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)
                ? Environment.CurrentDirectory : workDir
        };
        // 用 ArgumentList 传参：路径里的空格/引号/& 不会被 shell 解释
        foreach (string a in list) psi.ArgumentList.Add(a);
        string display = JoinForLog(list);

        log("> " + Path.GetFileName(exe) + " " + display);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log(e.Data); };

        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            // 启动进程失败时必须把完整命令与异常类型写出来：Message 为空时用 ToString，避免只看到“解码失败：”
            string detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.ToString() : ex.Message;
            throw new Exception("无法启动进程（" + ex.GetType().Name + "）：" + detail
                + "\r\n命令: " + exe + " " + display
                + "\r\n工作目录: " + psi.WorkingDirectory);
        }

        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        while (!p.WaitForExit(300))
        {
            if (ct.IsCancellationRequested)
            {
                try { p.Kill(true); } catch { }
                log("已取消。");
                return -1;
            }
        }
        p.WaitForExit();
        log("退出码: " + p.ExitCode);
        return p.ExitCode;
    }

    // 仅用于日志回显：含空格或引号的参数加引号
    static string JoinForLog(IEnumerable<string> args)
        => string.Join(" ", args.Select(a => a.Length == 0 || a.Contains(' ') || a.Contains('"')
            ? "\"" + a.Replace("\"", "\\\"") + "\"" : a));
}