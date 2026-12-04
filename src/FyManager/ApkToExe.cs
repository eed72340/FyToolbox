using System.Diagnostics;
using System.IO;
using System.Text;

namespace FyManager;

// .apk → 自解压 .exe：用系统自带 .NET Framework 编译器（csc.exe）现场编译一个极小的存根，
// 再把 APK 负载追加到存根末尾。运行 EXE 时释放 APK 到 EXE 所在目录；检测到 adb 时提示安装。
// 不依赖 IExpress，避免其在不同环境下的调用失败。
public static class ApkToExe
{
    // 尾部 16 字节：[nameLen int32][dataLen int32][magic 8]
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("FYMANGR1");

    public static string Convert(string apkPath, string outExePath)
    {
        if (!File.Exists(apkPath)) throw new Exception("APK 不存在: " + apkPath);
        if (!apkPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new Exception("EXE 自解压仅支持 .apk 源文件");

        string work = Path.Combine(Path.GetTempPath(), "FYManager_sfx_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string stub = CompileStub(work);
            byte[] stubBytes = File.ReadAllBytes(stub);
            byte[] payload = File.ReadAllBytes(apkPath);
            byte[] name = Encoding.UTF8.GetBytes(Path.GetFileName(apkPath));

            string temp = Path.Combine(work, "sfx.exe");
            using (var fs = File.Create(temp))
            {
                fs.Write(stubBytes, 0, stubBytes.Length);
                fs.Write(payload, 0, payload.Length);
                fs.Write(name, 0, name.Length);
                WriteInt32(fs, name.Length);
                WriteInt32(fs, payload.Length);
                fs.Write(Magic, 0, Magic.Length);
            }

            File.Copy(temp, outExePath, true);
            return outExePath;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    static string CompileStub(string work)
    {
        string csc = FindCsc();
        string src = Path.Combine(work, "ApkSfx.cs");
        File.WriteAllText(src, StubSource, new UTF8Encoding(true));

        string stub = Path.Combine(work, "stub.exe");
        var psi = new ProcessStartInfo(csc)
        {
            ArgumentList = { "/nologo", "/target:exe", "/out:" + stub, src },
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi) ?? throw new Exception("无法启动 csc.exe");
        string err = p.StandardError.ReadToEnd();
        _ = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (!File.Exists(stub))
            throw new Exception("生成自解压存根失败: " + err.Trim());
        return stub;
    }

    static string FindCsc()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] candidates =
        {
            Path.Combine(win, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
            Path.Combine(win, @"Microsoft.NET\Framework\v4.0.30319\csc.exe")
        };
        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        throw new Exception("系统缺少 .NET Framework 编译器（csc.exe），无法生成自解压 EXE");
    }

    static void WriteInt32(Stream s, int value)
    {
        byte[] b = BitConverter.GetBytes(value);
        s.Write(b, 0, b.Length);
    }

    // 存根源码：C# 5 语法，兼容 .NET Framework 4.x
    const string StubSource = """
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

class ApkSfx
{
    static readonly byte[] Magic = new byte[] { 0x4D, 0x54, 0x50, 0x4C, 0x55, 0x53, 0x53, 0x46 };

    static void Main()
    {
        try { Run(); }
        catch (Exception ex)
        {
            Console.WriteLine("解包失败: " + ex.Message);
            Pause();
        }
    }

    static void Run()
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        string self = Process.GetCurrentProcess().MainModule.FileName;
        byte[] all = File.ReadAllBytes(self);
        if (all.Length < 36) { Console.WriteLine("不是有效的 FYManager 自解压文件"); Pause(); return; }

        int footer = all.Length - 16;
        for (int i = 0; i < Magic.Length; i++)
        {
            if (all[footer + 8 + i] != Magic[i]) { Console.WriteLine("自解压数据头损坏"); Pause(); return; }
        }

        int nameLen = BitConverter.ToInt32(all, footer);
        int dataLen = BitConverter.ToInt32(all, footer + 4);
        int nameStart = footer - nameLen;
        int dataStart = nameStart - dataLen;
        if (nameLen <= 0 || dataLen <= 0 || dataStart < 0) { Console.WriteLine("自解压数据已损坏"); Pause(); return; }

        string name = Encoding.UTF8.GetString(all, nameStart, nameLen);
        string dest = Path.Combine(Path.GetDirectoryName(self), name);
        try
        {
            WriteAll(dest, all, dataStart, dataLen);
        }
        catch
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(dir);
            dest = Path.Combine(dir, name);
            WriteAll(dest, all, dataStart, dataLen);
        }

        Console.WriteLine("已释放 APK: " + dest);
        string adb = FindAdb();
        if (adb != null)
        {
            Console.Write("检测到 adb，是否安装到已连接设备？(Y/N) ");
            string ans = Console.ReadLine();
            if (ans != null && ans.Trim().ToLowerInvariant().StartsWith("y"))
            {
                ProcessStartInfo psi = new ProcessStartInfo(adb, "install -r \"" + dest + "\"");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                Process p = Process.Start(psi);
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                output = output.Trim();
                if (output.Length > 0) Console.WriteLine(output);
                Console.WriteLine(p.ExitCode == 0 ? "安装成功。" : "安装失败（请检查设备连接或签名冲突）。");
            }
        }
        else
        {
            Console.WriteLine("未检测到 adb：可手动把该 APK 传到手机安装。");
            Console.WriteLine("如需自动安装，请安装 Android SDK Platform-Tools 并加入 PATH。");
        }
        Pause();
    }

    static void WriteAll(string path, byte[] data, int offset, int count)
    {
        using (FileStream fs = File.Create(path)) fs.Write(data, offset, count);
    }

    static string FindAdb()
    {
        string path = Environment.GetEnvironmentVariable("PATH");
        if (path == null) return null;
        string[] dirs = path.Split(';');
        for (int i = 0; i < dirs.Length; i++)
        {
            try
            {
                string dir = dirs[i].Trim();
                if (dir.Length == 0) continue;
                string candidate = Path.Combine(dir, "adb.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    static void Pause()
    {
        Console.WriteLine();
        Console.Write("按回车关闭...");
        Console.ReadLine();
    }
}
""";
}
