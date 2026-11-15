using System.IO;
using System.Security.Cryptography;

namespace FyManager;

// 文件信息模型
public class FileItem
{
    public string Name;
    public string FullPath;
    public bool IsDirectory;
    public long Size;
    public DateTime Modified;

    public string SizeText
    {
        get
        {
            if (IsDirectory) return "<DIR>";
            if (Size < 1024) return $"{Size} B";
            if (Size < 1024 * 1024) return $"{Size / 1024.0:F1} KB";
            if (Size < 1024L * 1024 * 1024) return $"{Size / 1024.0 / 1024.0:F2} MB";
            return $"{Size / 1024.0 / 1024.0 / 1024.0:F2} GB";
        }
    }
}

public static class FileUtil
{
    public static string ShortenPath(string path, int max = 60)
    {
        if (path.Length <= max) return path;
        return "..." + path[^max..];
    }

    public static string Sha256Hex(string path)
    {
        using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // 删除统一送回收站，避免误删不可恢复；回收站不可用时抛出异常，由调用方提示。
    public static void DeleteToRecycleBin(string path)
    {
        if (Directory.Exists(path))
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else if (File.Exists(path))
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    public static string GetFileType(string ext)
    {
        ext = ext.ToLowerInvariant();
        return ext switch
        {
            ".apk" => "APK 包 (ZIP 容器，含 DEX/资源/native 库)",
            ".dex" or ".odex" or ".vdex" => "DEX / 字节码",
            ".so" or ".dll" or ".ocx" or ".sys" => "Native 库 (ELF/PE)",
            ".zip" => "ZIP 压缩包",
            ".xz" => "XZ 压缩包",
            ".zst" or ".zstd" => "Zstandard 压缩包",
            ".gz" => "GZIP",
            ".7z" => "7z 压缩包",
            ".rar" => "RAR 压缩包",
            ".exe" or ".bin" => "可执行 / 二进制",
            ".xml" => "XML",
            ".json" => "JSON",
            ".txt" or ".log" => "文本",
            ".dat" => "数据文件",
            _ => ext is { Length: > 0 } ? ext : "未知"
        };
    }

    public static bool IsTextFile(string path)
    {
        if (path.Length < 1) return false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".xml" or ".json" or ".txt" or ".log" or ".cs" or ".java" or ".smali" or ".html" or ".js" or ".ts" or ".py" or ".ini" or ".cfg" or ".yml" or ".yaml" or ".properties")
            return true;
        // 启发式：读前 8KB 看是否含 NUL 字节
        try
        {
            using var fs = File.OpenRead(path);
            byte[] buf = new byte[8192];
            int n = fs.Read(buf, 0, buf.Length);
            for (int i = 0; i < n; i++)
                if (buf[i] == 0) return false;
            return true;
        }
        catch { return false; }
    }
}
