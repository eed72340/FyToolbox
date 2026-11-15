using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FyManager;

// 双窗口文件管理：左右两个独立导航器，支持相互复制/移动、编辑、删除、拖放。
public class DualPaneForm : Form
{
    private sealed class Pane
    {
        public string Dir = "";
        public TextBox Address;
        public ListView List;
        public Label Status;
    }

    private readonly Pane _left = new();
    private readonly Pane _right = new();
    private bool _busy;

    public DualPaneForm(string startDir)
    {
        Text = "双窗口文件管理";
        Width = 1180;
        Height = 720;
        MinimumSize = new Size(880, 520);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        string dir = Directory.Exists(startDir)
            ? Path.GetFullPath(startDir)
            : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // ---- 工具条 ----
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 6, 8, 6),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        bar.Controls.Add(UiKit.FlatButton("左→右复制", (_, _) => Transfer(_left, _right, false), 104));
        bar.Controls.Add(UiKit.FlatButton("左→右移动", (_, _) => Transfer(_left, _right, true), 104));
        bar.Controls.Add(UiKit.FlatButton("右→左复制", (_, _) => Transfer(_right, _left, false), 104));
        bar.Controls.Add(UiKit.FlatButton("右→左移动", (_, _) => Transfer(_right, _left, true), 104));
        bar.Controls.Add(UiKit.FlatButton("编辑", (_, _) => EditFile(), 64));
        bar.Controls.Add(UiKit.FlatButton("新建目录", (_, _) => NewFolder(), 84));
        bar.Controls.Add(UiKit.FlatButton("删除", (_, _) => DeleteSelected(), 60));
        bar.Controls.Add(UiKit.FlatButton("刷新", (_, _) => { Populate(_left); Populate(_right); }, 60));
        bar.Controls.Add(UiKit.FlatButton("交换", (_, _) => Swap(), 60));
        bar.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        // ---- 左右窗格 ----
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            SplitterWidth = 6,
            BackColor = UiKit.Line,
            Margin = Padding.Empty
        };
        split.Panel1.BackColor = UiKit.Bg;
        split.Panel2.BackColor = UiKit.Bg;

        split.Panel1.Controls.Add(BuildPane(_left, "左侧", dir));
        split.Panel2.Controls.Add(BuildPane(_right, "右侧", dir));

        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(split, 0, 1);
        Controls.Add(root);

        Shown += (_, _) =>
        {
            try
            {
                split.SplitterDistance = Math.Max(200, split.Width / 2);
            }
            catch { }
            Populate(_left);
            Populate(_right);
            _left.List.Focus();
        };
    }

    Control BuildPane(Pane pane, string title, string dir)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

        var addrRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(4, 2, 4, 2)
        };
        addrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34f));
        addrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        addrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52f));
        addrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52f));
        addrRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        pane.Address = UiKit.MakeInput(dir);
        pane.Address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            string target = (pane.Address.Text ?? "").Trim().Trim('"');
            if (Directory.Exists(target)) Nav(pane, target);
            else { pane.Status.Text = "目录不存在: " + target; pane.Address.Text = pane.Dir; }
        };

        var upBtn = UiKit.MakeButton("上级", (_, _) => Up(pane));
        var refreshBtn = UiKit.MakeButton("刷新", (_, _) => Populate(pane));

        addrRow.Controls.Add(UiKit.MakeLabel(title, true), 0, 0);
        addrRow.Controls.Add(pane.Address, 1, 0);
        addrRow.Controls.Add(upBtn, 2, 0);
        addrRow.Controls.Add(refreshBtn, 3, 0);

        pane.List = UiKit.MakeList(("名称", 260, HorizontalAlignment.Left),
                                   ("大小", 90, HorizontalAlignment.Right),
                                   ("修改时间", 140, HorizontalAlignment.Left));
        pane.List.DoubleClick += (_, _) => OpenSelected(pane);
        pane.List.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { OpenSelected(pane); e.Handled = true; }
            else if (e.KeyCode == Keys.Back) { Up(pane); e.Handled = true; }
            else if (e.KeyCode == Keys.F2) { Rename(pane); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; }
        };
        pane.List.SizeChanged += (_, _) => FitNameColumn(pane.List);
        pane.List.Enter += (_, _) => pane.List.Tag = "active";

        var ctx = new ContextMenuStrip { BackColor = Color.FromArgb(50, 50, 56), ForeColor = UiKit.Text };
        ctx.Items.Add(new ToolStripMenuItem("打开", null, (_, _) => OpenSelected(pane)));
        ctx.Items.Add(new ToolStripMenuItem("编辑", null, (_, _) => EditFile()));
        ctx.Items.Add(new ToolStripMenuItem("复制到另一侧", null, (_, _) => Transfer(pane, ReferenceEquals(pane, _left) ? _right : _left, false)));
        ctx.Items.Add(new ToolStripMenuItem("移动到另一侧", null, (_, _) => Transfer(pane, ReferenceEquals(pane, _left) ? _right : _left, true)));
        ctx.Items.Add(new ToolStripMenuItem("重命名", null, (_, _) => Rename(pane)));
        ctx.Items.Add(new ToolStripMenuItem("删除", null, (_, _) => DeleteSelected()));
        ctx.Items.Add(new ToolStripMenuItem("在资源管理器中显示", null, (_, _) =>
        {
            string p = SelectedPath(pane);
            if (p.Length == 0) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true }); } catch { }
        }));
        pane.List.ContextMenuStrip = ctx;

        pane.List.AllowDrop = true;
        pane.List.DragEnter += (_, e) =>
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        pane.List.DragDrop += (_, e) =>
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths)) return;
            DropInto(pane, paths);
        };

        pane.Status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0),
            Margin = Padding.Empty
        };

        layout.Controls.Add(addrRow, 0, 0);
        layout.Controls.Add(pane.List, 0, 1);
        layout.Controls.Add(pane.Status, 0, 2);
        return layout;
    }

    static void FitNameColumn(ListView lv)
    {
        if (lv.Columns.Count < 3) return;
        int avail = lv.ClientSize.Width - lv.Columns[1].Width - lv.Columns[2].Width - 8;
        int w = Math.Max(120, avail);
        if (lv.Columns[0].Width != w) lv.Columns[0].Width = w;
    }

    Pane ActivePane()
    {
        if (_right.List.Focused || _right.Address.Focused) return _right;
        return _left;
    }

    void Nav(Pane pane, string dir)
    {
        try
        {
            string full = Path.GetFullPath(dir);
            if (!Directory.Exists(full)) { pane.Status.Text = "目录不存在: " + dir; return; }
            pane.Dir = full;
            pane.Address.Text = full;
            Populate(pane);
        }
        catch (Exception ex) { pane.Status.Text = "打开失败: " + ex.Message; }
    }

    void Populate(Pane pane)
    {
        if (string.IsNullOrEmpty(pane.Dir)) return;
        var list = pane.List;
        list.BeginUpdate();
        int dirs = 0, files = 0;
        try
        {
            list.Items.Clear();
            var entries = new List<FileSystemInfo>();
            try
            {
                foreach (var e in new DirectoryInfo(pane.Dir).EnumerateFileSystemInfos())
                {
                    try { entries.Add(e); } catch { }
                }
            }
            catch (Exception ex) { pane.Status.Text = "读取失败: " + ex.Message; }

            entries.Sort((a, b) =>
            {
                bool ad = a is DirectoryInfo, bd = b is DirectoryInfo;
                if (ad != bd) return ad ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            foreach (var e in entries)
            {
                try
                {
                    bool isDir = e is DirectoryInfo;
                    var item = new ListViewItem(e.Name);
                    if (isDir)
                    {
                        item.SubItems.Add("<DIR>");
                        item.SubItems.Add(e.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                        item.ForeColor = UiKit.Dir;
                        dirs++;
                    }
                    else
                    {
                        var fi = (FileInfo)e;
                        item.SubItems.Add(UiKit.SizeText(fi.Length));
                        item.SubItems.Add(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                        files++;
                    }
                    if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        item.ForeColor = Color.FromArgb(142, 142, 152);
                    item.Tag = e.FullName;
                    list.Items.Add(item);
                }
                catch { }
            }
        }
        finally { list.EndUpdate(); }

        FitNameColumn(list);
        pane.Status.Text = string.Format("{0}    —    {1} 个目录, {2} 个文件", pane.Dir, dirs, files);
    }

    void Up(Pane pane)
    {
        try
        {
            var parent = Directory.GetParent(pane.Dir);
            if (parent == null) { pane.Status.Text = "已在磁盘根目录"; return; }
            Nav(pane, parent.FullName);
        }
        catch (Exception ex) { pane.Status.Text = "返回上级失败: " + ex.Message; }
    }

    void OpenSelected(Pane pane)
    {
        string path = SelectedPath(pane);
        if (path.Length == 0) return;
        if (Directory.Exists(path)) Nav(pane, path);
        else OpenEditor(path);
    }

    void OpenEditor(string path)
    {
        try
        {
            using var dlg = new FileEditorForm(path);
            dlg.ShowDialog(this);
            Populate(_left);
            Populate(_right);
        }
        catch (Exception ex) { UiKit.Warn(this, ex.Message); }
    }

    void EditFile()
    {
        Pane pane = ActivePane();
        string path = SelectedPath(pane);
        if (path.Length == 0 || Directory.Exists(path)) { UiKit.Warn(this, "请先选中一个文件"); return; }
        OpenEditor(path);
    }

    static string SelectedPath(Pane pane)
    {
        if (pane.List.SelectedItems.Count == 0) return "";
        return pane.List.SelectedItems[0].Tag as string ?? "";
    }

    void NewFolder()
    {
        Pane pane = ActivePane();
        if (string.IsNullOrEmpty(pane.Dir)) return;
        string name = UiKit.Ask(this, "新建目录", "输入目录名称:", "新建文件夹");
        if (string.IsNullOrEmpty(name)) return;
        try
        {
            Directory.CreateDirectory(Path.Combine(pane.Dir, name));
            Populate(pane);
        }
        catch (Exception ex) { UiKit.Warn(this, "新建失败: " + ex.Message); }
    }

    void Rename(Pane pane)
    {
        string path = SelectedPath(pane);
        if (path.Length == 0) return;
        string name = UiKit.Ask(this, "重命名", "新名称:", Path.GetFileName(path));
        if (string.IsNullOrEmpty(name)) return;
        try
        {
            string target = Path.Combine(Path.GetDirectoryName(path) ?? "", name);
            if (Directory.Exists(path)) Directory.Move(path, target);
            else File.Move(path, target, false);
            Populate(pane);
        }
        catch (Exception ex) { UiKit.Warn(this, "重命名失败: " + ex.Message); }
    }

    void DeleteSelected()
    {
        Pane pane = ActivePane();
        if (pane.List.SelectedItems.Count == 0) { UiKit.Warn(this, "请先选中要删除的项目"); return; }
        var paths = pane.List.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag)
            .Where(p => !string.IsNullOrEmpty(p) && p.Length > 3).ToList();
        if (paths.Count == 0 || !UiKit.Confirm(this, "确定把选中的 " + paths.Count + " 项移到回收站？", "确认删除")) return;
        try
        {
            foreach (string p in paths)
            {
                FileUtil.DeleteToRecycleBin(p);
            }
            Populate(pane);
        }
        catch (Exception ex) { UiKit.Warn(this, "删除失败: " + ex.Message); }
    }

    void Swap()
    {
        string a = _left.Dir, b = _right.Dir;
        Nav(_left, b);
        Nav(_right, a);
    }

    void DropInto(Pane pane, string[] paths)
    {
        if (_busy) return;
        try
        {
            foreach (string src in paths)
            {
                string name = Path.GetFileName(src.TrimEnd('\\'));
                if (name.Length == 0) continue;
                string dest = Path.Combine(pane.Dir, name);
                if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(dest) || File.Exists(dest))
                {
                    if (!UiKit.Confirm(this, "目标已存在: " + name + "\r\n是否覆盖？", "覆盖确认")) continue;
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    else File.Delete(dest);
                }
                if (Directory.Exists(src)) CopyTree(src, dest);
                else File.Copy(src, dest, true);
            }
            Populate(pane);
        }
        catch (Exception ex) { UiKit.Warn(this, "拖放复制失败: " + ex.Message); }
    }

    async void Transfer(Pane from, Pane to, bool move)
    {
        if (_busy) return;
        if (string.IsNullOrEmpty(to.Dir)) { UiKit.Warn(this, "目标窗格没有打开目录"); return; }
        var items = from.List.SelectedItems.Cast<ListViewItem>()
            .Select(i => (string)i.Tag).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (items.Count == 0) { UiKit.Warn(this, "请在" + (ReferenceEquals(from, _left) ? "左" : "右") + "侧选中要" + (move ? "移动" : "复制") + "的项目"); return; }

        foreach (string src in items)
        {
            if (string.Equals(Path.GetFullPath(src).TrimEnd('\\'), Path.GetFullPath(to.Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                UiKit.Warn(this, "不能把项目" + (move ? "移动" : "复制") + "到它自己所在的目录");
                return;
            }
            if (Directory.Exists(src) && IsUnder(Path.GetFullPath(to.Dir), Path.GetFullPath(src)))
            {
                UiKit.Warn(this, "不能把目录复制到它自己的子目录里");
                return;
            }
        }

        bool overwrite = true;
        var conflicts = items.Select(p => Path.Combine(to.Dir, Path.GetFileName(p)))
            .Where(p => Directory.Exists(p) || File.Exists(p)).ToList();
        if (conflicts.Count > 0)
        {
            if (!UiKit.Confirm(this, "目标目录已存在 " + conflicts.Count + " 个同名项，覆盖？", "覆盖确认")) overwrite = false;
        }

        _busy = true;
        Cursor = Cursors.WaitCursor;
        to.Status.Text = (move ? "正在移动…" : "正在复制…");
        try
        {
            string error = await Task.Run(() =>
            {
                try
                {
                    foreach (string src in items)
                    {
                        string dest = Path.Combine(to.Dir, Path.GetFileName(src));
                        if (Directory.Exists(dest))
                        {
                            if (!overwrite) continue;
                            Directory.Delete(dest, true);
                        }
                        else if (File.Exists(dest) && !overwrite) continue;

                        if (move) MoveTree(src, dest);
                        else if (Directory.Exists(src)) CopyTree(src, dest);
                        else File.Copy(src, dest, true);
                    }
                    return null;
                }
                catch (Exception ex) { return ex.Message; }
            });

            if (error != null) UiKit.Warn(this, (move ? "移动" : "复制") + "失败: " + error);
            Populate(from);
            Populate(to);
            to.Status.Text = (move ? "已移动 " : "已复制 ") + items.Count + " 项  —  " + to.Dir;
        }
        finally
        {
            _busy = false;
            Cursor = Cursors.Default;
        }
    }

    static bool IsUnder(string path, string root)
    {
        string r = root.TrimEnd('\\') + "\\";
        return path.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    static void CopyTree(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (string file in Directory.EnumerateFiles(src))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
        foreach (string dir in Directory.EnumerateDirectories(src))
            CopyTree(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    static void MoveTree(string src, string dest)
    {
        if (Directory.Exists(src))
        {
            try { Directory.Move(src, dest); }
            catch
            {
                CopyTree(src, dest);
                Directory.Delete(src, true);
            }
        }
        else
        {
            File.Move(src, dest, true);
        }
    }
}
