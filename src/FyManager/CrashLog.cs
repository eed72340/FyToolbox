using System.Text;

namespace FyManager;

// 全局异常兜底：任何未处理异常都落盘到 %LOCALAPPDATA%\FYManager\logs，再提示用户日志位置，
// 避免 WinForms 闪退后没有任何现场。
public static class CrashLog
{
    static int _reported;

    public static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FYManager", "logs");

    public static void Install()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Report(e.Exception, "UI 线程");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject as Exception, "后台线程");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write(e.Exception, "未观察的 Task");
            e.SetObserved();
        };
    }

    public static string Report(Exception ex, string source)
    {
        string path = Write(ex, source);
        if (Interlocked.Exchange(ref _reported, 1) == 1) return path;
        try
        {
            MessageBox.Show(
                "程序遇到未处理的错误：" + (ex == null ? "(未知)" : ex.Message) +
                "\r\n\r\n详细信息已写入：\r\n" + path,
                "FY 工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
        return path;
    }

    public static string Write(Exception ex, string source)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            var sb = new StringBuilder();
            sb.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("来源: " + source);
            sb.AppendLine("版本: " + AppInfo.Version);
            sb.AppendLine("系统: " + Environment.OSVersion + " / " + Environment.Version);
            sb.AppendLine();
            sb.AppendLine(ex?.ToString() ?? "(无异常对象)");
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            return path;
        }
        catch
        {
            return "(日志写入失败)";
        }
    }
}
