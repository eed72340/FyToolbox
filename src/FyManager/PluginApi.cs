using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace FyManager;

// 插件契约：把 DLL 放进插件目录，实现该接口即可出现在「插件」窗口。
public interface IFyPlugin
{
    string Name { get; }
    string Version { get; }
    string Description { get; }

    // owner: 主窗口；selectedPath: 当前选中的文件或目录，可为空
    void Run(IWin32Window owner, string selectedPath);
}

public sealed class PluginLoadResult
{
    public string FilePath = "";
    public IFyPlugin Plugin;
    public string Error = "";
    public string TypeName = "";
}

public static class PluginHost
{
    public static string PluginDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FYManager", "plugins");

    public static List<PluginLoadResult> Load()
    {
        var results = new List<PluginLoadResult>();
        try { Directory.CreateDirectory(PluginDir); } catch { }

        foreach (string file in Directory.EnumerateFiles(PluginDir, "*.dll"))
        {
            try
            {
                var asm = Assembly.LoadFrom(file);
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null).ToArray();
                    if (types.Length == 0)
                    {
                        results.Add(new PluginLoadResult { FilePath = file, Error = "类型加载失败: " + ex.LoaderExceptions.FirstOrDefault()?.Message });
                        continue;
                    }
                }

                bool found = false;
                foreach (var type in types)
                {
                    if (type.IsAbstract || !typeof(IFyPlugin).IsAssignableFrom(type)) continue;
                    try
                    {
                        var plugin = (IFyPlugin)Activator.CreateInstance(type);
                        results.Add(new PluginLoadResult { FilePath = file, Plugin = plugin, TypeName = type.FullName });
                        found = true;
                    }
                    catch (Exception ex)
                    {
                        results.Add(new PluginLoadResult { FilePath = file, Error = "实例化失败: " + (ex.InnerException?.Message ?? ex.Message), TypeName = type.FullName });
                    }
                }
                if (!found && !results.Any(r => r.FilePath == file))
                    results.Add(new PluginLoadResult { FilePath = file, Error = "未找到 IFyPlugin 实现" });
            }
            catch (Exception ex)
            {
                results.Add(new PluginLoadResult { FilePath = file, Error = "加载失败: " + ex.Message });
            }
        }
        return results;
    }
}
