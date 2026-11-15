using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace FyManager;

// 插件管理：扫描插件目录中的 DLL，列出实现 IFyPlugin 的插件，可运行 / 打开目录 / 重载。
public class PluginForm : Form
{
    private readonly ListView _list;
    private readonly RichTextBox _detail;
    private readonly Label _status;
    private readonly string _selectedPath;
    private List<PluginLoadResult> _results = new();

    public PluginForm(string selectedPath)
    {
        _selectedPath = selectedPath;
        Text = "插件";
        Width = 900;
        Height = 620;
        MinimumSize = new Size(700, 460);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        bar.Controls.Add(UiKit.FlatButton("重新扫描", (_, _) => Scan(), 84));
        bar.Controls.Add(UiKit.FlatButton("运行选中插件", (_, _) => RunSelected(), 108));
        bar.Controls.Add(UiKit.FlatButton("打开插件目录", (_, _) => OpenPluginDir(), 104));
        bar.Controls.Add(UiKit.FlatButton("刷新选中信息", (_, _) => ShowDetail(), 108));
        bar.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        _list = UiKit.MakeList(("插件", 240, HorizontalAlignment.Left),
                               ("版本", 90, HorizontalAlignment.Left),
                               ("类型", 260, HorizontalAlignment.Left),
                               ("状态", 180, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.SelectedIndexChanged += (_, _) => ShowDetail();
        _list.DoubleClick += (_, _) => RunSelected();

        _detail = UiKit.MakeOutput();
        _detail.Font = new Font("Consolas", 9.5f);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "插件目录: " + PluginHost.PluginDir,
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(_list, 0, 1);
        root.Controls.Add(_detail, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        Shown += (_, _) => Scan();
    }

    void Scan()
    {
        try
        {
            _results = PluginHost.Load();
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                foreach (var r in _results)
                {
                    var item = new ListViewItem(r.Plugin?.Name ?? Path.GetFileName(r.FilePath));
                    item.SubItems.Add(r.Plugin?.Version ?? "—");
                    item.SubItems.Add(string.IsNullOrEmpty(r.TypeName) ? Path.GetFileName(r.FilePath) : r.TypeName);
                    item.SubItems.Add(r.Plugin != null ? "已加载" : r.Error);
                    item.Tag = r;
                    item.ForeColor = r.Plugin != null ? UiKit.Text : Color.FromArgb(230, 130, 130);
                    _list.Items.Add(item);
                }
            }
            finally { _list.EndUpdate(); }

            int ok = _results.Count(r => r.Plugin != null);
            _status.Text = string.Format("插件目录: {0}    —    {1} 个插件可用 / {2} 个文件", PluginHost.PluginDir, ok, _results.Count);
            ShowDetail();
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "扫描失败: " + ex.Message);
        }
    }

    PluginLoadResult Selected()
    {
        return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as PluginLoadResult : null;
    }

    void ShowDetail()
    {
        var r = Selected();
        if (r == null)
        {
            _detail.Text = "插件开发说明\r\n" +
                           "1. 新建 Class Library（.NET 8）项目，引用本程序 fymanager.exe（或 fymanager.dll）。\r\n" +
                           "2. 实现 FyManager.IFyPlugin：\r\n\r\n" +
                           "   public class HelloPlugin : FyManager.IFyPlugin\r\n" +
                           "   {\r\n" +
                           "       public string Name => \"示例插件\";\r\n" +
                           "       public string Version => \"1.0\";\r\n" +
                           "       public string Description => \"演示插件\";\r\n" +
                           "       public void Run(IWin32Window owner, string selectedPath)\r\n" +
                           "       {\r\n" +
                           "           MessageBox.Show(owner, \"选中: \" + (selectedPath ?? \"无\"));\r\n" +
                           "       }\r\n" +
                           "   }\r\n\r\n" +
                           "3. 编译后把 DLL 放到插件目录，点击「重新扫描」。\r\n" +
                           "插件与主程序在同一进程内运行，请自行做好异常处理，不要阻塞 UI 线程。\r\n\r\n" +
                           "当前选中路径: " + (string.IsNullOrEmpty(_selectedPath) ? "（无）" : _selectedPath);
            return;
        }

        if (r.Plugin == null)
        {
            _detail.Text = "加载失败\r\n\r\n文件: " + r.FilePath + "\r\n类型: " + r.TypeName + "\r\n错误: " + r.Error;
            return;
        }

        _detail.Text = "名称: " + r.Plugin.Name + "\r\n" +
                       "版本: " + r.Plugin.Version + "\r\n" +
                       "类型: " + r.TypeName + "\r\n" +
                       "文件: " + r.FilePath + "\r\n\r\n" +
                       "描述:\r\n" + r.Plugin.Description + "\r\n\r\n" +
                       "运行时选中的路径: " + (string.IsNullOrEmpty(_selectedPath) ? "（无）" : _selectedPath);
    }

    void RunSelected()
    {
        var r = Selected();
        if (r?.Plugin == null) { UiKit.Warn(this, "请选择一个已加载的插件"); return; }
        try
        {
            r.Plugin.Run(this, _selectedPath);
            _status.Text = "已运行插件: " + r.Plugin.Name;
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "插件运行失败: " + (ex.InnerException?.Message ?? ex.Message));
        }
    }

    void OpenPluginDir()
    {
        try
        {
            Directory.CreateDirectory(PluginHost.PluginDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + PluginHost.PluginDir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { UiKit.Warn(this, ex.Message); }
    }
}
