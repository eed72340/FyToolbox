namespace FyManager;

// 版本信息统一取自程序集（由根目录 Directory.Build.props 的 <Version> 生成），不再各处硬编码。
public static class AppInfo
{
    public const string ProductName = "FY 工具箱";

    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version;
            return v == null ? "0.0.0" : v.ToString(3);
        }
    }
}
