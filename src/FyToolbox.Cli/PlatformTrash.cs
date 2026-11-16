using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FyManager;

// 跨平台删除：Windows 回收站 / macOS ~/.Trash / Linux XDG Trash。
static class PlatformTrash
{
    public static void Trash(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException("不存在: " + path);
        string full = Path.GetFullPath(path);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            FileUtil.DeleteToRecycleBin(full);
            return;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            string dir = Path.Combine(home, ".Trash");
            Directory.CreateDirectory(dir);
            Move(full, Path.Combine(dir, Unique(dir, Path.GetFileName(full))));
            return;
        }

        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        string baseDir = string.IsNullOrWhiteSpace(dataHome)
            ? Path.Combine(home, ".local", "share")
            : dataHome;
        string files = Path.Combine(baseDir, "Trash", "files");
        string info = Path.Combine(baseDir, "Trash", "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);

        string name = Unique(files, Path.GetFileName(full));
        Move(full, Path.Combine(files, name));
        string body = "[Trash Info]\nPath=" + Uri.EscapeDataString(full) +
                      "\nDeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + "\n";
        File.WriteAllText(Path.Combine(info, name + ".trashinfo"), body);
    }

    static void Move(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }

    static string Unique(string dir, string name)
    {
        if (string.IsNullOrEmpty(name)) name = "deleted";
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        string candidate = name;
        for (int i = 2; File.Exists(Path.Combine(dir, candidate)) || Directory.Exists(Path.Combine(dir, candidate)); i++)
            candidate = stem + " " + i + ext;
        return candidate;
    }
}
