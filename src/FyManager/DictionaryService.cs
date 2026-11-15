using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace FyManager;

// 自定义字典：一组关键词，用于 DEX 工具的批量搜索；永久免费，数量不限。
public sealed class SearchDictionary
{
    public string Name { get; set; } = "";
    public List<string> Words { get; set; } = new();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public static class DictionaryService
{
    static List<SearchDictionary> _items;

    public static event Action Changed;

    public static string StorePath => Path.Combine(AppPaths.DataDir, "dictionaries.json");

    public static IReadOnlyList<SearchDictionary> Items => _items ??= Load();

    // 永久免费：字典数量不设上限
    public static int Limit => int.MaxValue;

    public static int Count => Items.Count;

    public static SearchDictionary Find(string name) =>
        name == null ? null : Items.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    // 新建字典：数量不设上限，只校验重名与空名
    public static bool Add(SearchDictionary dict, out string message)
    {
        message = "";
        if (dict == null || string.IsNullOrWhiteSpace(dict.Name)) { message = "字典名不能为空。"; return false; }
        if (Find(dict.Name) != null) { message = "已存在同名字典：" + dict.Name; return false; }
        Items.ToList();               // 确保已加载
        _items.Add(dict);
        Save();
        message = "已新建字典「" + dict.Name + "」，共 " + dict.Words.Count + " 个关键词。";
        return true;
    }

    public static bool Update(SearchDictionary dict, out string message)
    {
        message = "";
        if (dict == null) { message = "字典不存在。"; return false; }
        dict.UpdatedUtc = DateTime.UtcNow;
        Save();
        message = "已保存字典「" + dict.Name + "」。";
        return true;
    }

    public static bool Remove(SearchDictionary dict, out string message)
    {
        message = "";
        if (dict == null) { message = "字典不存在。"; return false; }
        _items.Remove(dict);
        Save();
        message = "已删除字典「" + dict.Name + "」。";
        return true;
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(Items, JsonOpts), new UTF8Encoding(false));
        }
        catch { /* 写失败不阻断使用，内存态仍有效 */ }
        Changed?.Invoke();
    }

    public static void Reload()
    {
        _items = null;
        Changed?.Invoke();
    }

    // 关键词规整：去空行、去首尾空白、去重、保持原有顺序
    public static List<string> NormalizeWords(IEnumerable<string> raw)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (string w in raw ?? Array.Empty<string>())
        {
            string s = (w ?? "").Trim();
            if (s.Length == 0 || !seen.Add(s)) continue;
            list.Add(s);
        }
        return list;
    }

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static List<SearchDictionary> Load()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                var list = JsonSerializer.Deserialize<List<SearchDictionary>>(File.ReadAllText(StorePath));
                if (list != null)
                {
                    foreach (var d in list)
                    {
                        d.Name ??= "";
                        d.Words = NormalizeWords(d.Words);
                    }
                    return list;
                }
            }
        }
        catch { }
        return new List<SearchDictionary>();
    }
}
