using System.Diagnostics;
using System.IO;
using System.Text;

namespace FyManager;

// 用 uber-apk-signer（apksigner 的封装）做签名：v1+v2+v3 由 apksig 生成，
// 比手写 v2 摘要块可靠。需要 Java；找不到时回退到内置 JarSigner。
public static class ApkSignerCli
{
    public static string Jar
    {
        get
        {
            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "tools", "uber-apk-signer.jar"),
                Path.Combine(AppContext.BaseDirectory, "uber-apk-signer.jar"),
                Path.Combine(ApkToolService.ToolDir, "uber-apk-signer.jar")
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return "";
        }
    }

    public static bool Ready => !string.IsNullOrEmpty(Jar) && !string.IsNullOrEmpty(ApkToolService.Java);

    public sealed class Result
    {
        public string OutputPath;
        public string Thumbprint;
        public string Log;
    }

    public static Result Sign(string apkPath, string outPath, Action<string> log)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fymanager-sign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var psi = new ProcessStartInfo(ApkToolService.Java)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = tmp
            };
            psi.ArgumentList.Add("-jar");
            psi.ArgumentList.Add(Jar);
            psi.ArgumentList.Add("--apks");
            psi.ArgumentList.Add(apkPath);
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(tmp);
            log("> java -jar uber-apk-signer.jar --apks \"" + Path.GetFileName(apkPath) + "\" --out <tmp>");
            using var p = new Process { StartInfo = psi };
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) { sb.AppendLine(e.Data); log(e.Data); } };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) { sb.AppendLine(e.Data); log(e.Data); } };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();

            if (p.ExitCode != 0) throw new Exception("apksigner 退出码 " + p.ExitCode);

            string signed = Directory.EnumerateFiles(tmp, "*.apk", SearchOption.AllDirectories).FirstOrDefault();
            if (signed == null) throw new Exception("apksigner 没有产出 APK");

            string outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            string staged = outPath + ".signing";
            File.Copy(signed, staged, true);
            FileUtil.CommitFile(staged, outPath);

            string thumb = "";
            foreach (string line in sb.ToString().Split('\n'))
            {
                if (line.Contains("SHA256:"))
                {
                    thumb = line.Split("SHA256:")[1].Trim().Split(' ')[0];
                    break;
                }
            }
            return new Result { OutputPath = outPath, Thumbprint = thumb, Log = sb.ToString() };
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    // 只验证：返回 apksigner 的结论摘要
    public static string Verify(string apkPath)
    {
        var psi = new ProcessStartInfo(ApkToolService.Java)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(Jar);
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("--apks");
        psi.ArgumentList.Add(apkPath);
        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();

        string text = sb.ToString();
        var lines = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            string t = line.Trim();
            if (t.StartsWith("- zipalign") || t.StartsWith("- signature") || t.Contains("ERROR:") || t.Contains("Verified using"))
                lines.Add(t);
        }
        return lines.Count == 0 ? ("apksigner 退出码 " + p.ExitCode) : string.Join("\r\n", lines);
    }
}
