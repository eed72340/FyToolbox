using System;
using System.IO;

namespace FyManager;

// 本地数据目录：永久免费版不再有会员账号/订单，只保存搜索字典与自定义图标配置。
public static class AppPaths
{
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FYManager");

    public static string EnsureDataDir()
    {
        Directory.CreateDirectory(DataDir);
        return DataDir;
    }
}
