using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FyManager;

// 自定义图标：给指定路径（或 *.扩展名 通配）设置一个图标字符 + 标记色，文件列表即时生效。
// 数据保存在 %LOCALAPPDATA%\FYManager\icons.json，永久免费。
public sealed class IconOverride
{
    public string Target { get; set; } = "";   // 绝对路径，或 *.apk 形式的扩展名通配
    public string Glyph { get; set; } = "◆";
    public string ColorHex { get; set; } = "#FFC45C";
}

public static class IconService
{
    static List<IconOverride> _items;

    public static event Action Changed;

    public static string StorePath => Path.Combine(AppPaths.DataDir, "icons.json");

    public static IReadOnlyList<IconOverride> Items => _items ??= Load();

    public static IconOverride Lookup(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string ext = Path.GetExtension(path);
        foreach (var o in Items)
        {
            string t = (o.Target ?? "").Trim();
            if (t.Length == 0) continue;
            if (t.StartsWith("*.") && string.Equals(ext, t.Substring(1), StringComparison.OrdinalIgnoreCase)) return o;
            if (string.Equals(t, path, StringComparison.OrdinalIgnoreCase)) return o;
        }
        // 精确路径优先：再扫一遍，避免通配覆盖
        foreach (var o in Items)
            if (string.Equals((o.Target ?? "").Trim(), path, StringComparison.OrdinalIgnoreCase)) return o;
        return null;
    }

    // 列表显示用：前缀图标字符
    public static string Decorate(string path, string name)
    {
        var o = Lookup(path);
        if (o == null || string.IsNullOrEmpty(o.Glyph)) return name;
        return o.Glyph + " " + name;
    }

    public static Color? LookupColor(string path)
    {
        var o = Lookup(path);
        return o == null ? null : ParseColor(o.ColorHex);
    }

    public static Color? ParseColor(string hex)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            return ColorTranslator.FromHtml(hex.Trim());
        }
        catch { return null; }
    }

    public static void Upsert(IconOverride item)
    {
        Items.ToList();
        var exist = _items.FirstOrDefault(o => string.Equals(o.Target, item.Target, StringComparison.OrdinalIgnoreCase));
        if (exist != null)
        {
            exist.Glyph = item.Glyph;
            exist.ColorHex = item.ColorHex;
        }
        else
        {
            _items.Add(item);
        }
        Save();
    }

    public static bool Remove(IconOverride item)
    {
        if (item == null) return false;
        _items.Remove(item);
        Save();
        return true;
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(Items, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
        Changed?.Invoke();
    }

    public static void Reload()
    {
        _items = null;
        Changed?.Invoke();
    }

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static List<IconOverride> Load()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                var list = JsonSerializer.Deserialize<List<IconOverride>>(File.ReadAllText(StorePath));
                if (list != null) return list;
            }
        }
        catch { }
        return new List<IconOverride>();
    }
}
