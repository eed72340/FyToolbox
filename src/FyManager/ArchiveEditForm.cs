using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 增量压缩包编辑（ZIP / APK / JAR 等 ZIP 家族）：
// 条目级增、删、改、重命名；保存时按原顺序重写，其余条目内容保持不变。
public class ArchiveEditForm : Form
{
    private sealed class Entry
    {
        public string Name;
        public byte[] Data;
        public bool IsDir;
        public DateTime Time;
    }

    private const long TotalCap = 512L * 1024 * 1024;
    private const long PerEntryCap = 256L * 1024 * 1024;

    private readonly TextBox _pathBox;
    private readonly ListView _list;
    private readonly RichTextBox _preview;
    private readonly Label _status;

    private string _path;
    private bool _dirty;
    private List<Entry> _entries = new();

    public ArchiveEditForm(string path = null)
    {
        Text = "增量压缩包编辑";
        Width = 1040;
        Height = 720;
        MinimumSize = new Size(760, 520);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _pathBox = UiKit.MakeInput();
        _pathBox.ReadOnly = true;
        var openBtn = UiKit.MakeButton("打开…", (_, _) => PickArchive());
        var reloadBtn = UiKit.MakeButton("重新加载", (_, _) => LoadArchive());
        row1.Controls.Add(UiKit.MakeLabel("压缩包:", true), 0, 0);
        row1.Controls.Add(_pathBox, 1, 0);
        row1.Controls.Add(openBtn, 2, 0);
        row1.Controls.Add(reloadBtn, 3, 0);

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        row2.Controls.Add(UiKit.FlatButton("添加文件…", (_, _) => AddFiles(), 96));
        row2.Controls.Add(UiKit.FlatButton("替换条目…", (_, _) => ReplaceEntry(), 96));
        row2.Controls.Add(UiKit.FlatButton("重命名", (_, _) => RenameEntry(), 80));
        row2.Controls.Add(UiKit.FlatButton("删除条目", (_, _) => DeleteEntry(), 84));
        row2.Controls.Add(UiKit.FlatButton("提取条目…", (_, _) => ExtractEntry(), 92));
        row2.Controls.Add(UiKit.FlatButton("保存", (_, _) => Save(false), 64));
        row2.Controls.Add(UiKit.FlatButton("另存为…", (_, _) => Save(true), 84));
        row2.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        var body = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BorderStyle = BorderStyle.None,
            SplitterWidth = 5,
            BackColor = UiKit.Line,
            Margin = Padding.Empty
        };
        body.Panel1.BackColor = UiKit.Bg;
        body.Panel2.BackColor = UiKit.BgDark;

        _list = UiKit.MakeList(("条目", 520, HorizontalAlignment.Left),
                               ("大小", 100, HorizontalAlignment.Right),
                               ("类型", 80, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.SelectedIndexChanged += (_, _) => PreviewSelected();
        _list.DoubleClick += (_, _) => PreviewSelected();
        body.Panel1.Controls.Add(_list);

        _preview = UiKit.MakeOutput();
        body.Panel2.Controls.Add(_preview);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "选择 ZIP/APK/JAR 后即可编辑条目；保存前原文件会自动备份为 .bak。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(body, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        Shown += (_, _) =>
        {
            try { body.SplitterDistance = Math.Max(200, body.Height - 220); } catch { }
            if (!string.IsNullOrEmpty(path)) LoadArchive(path);
        };
        FormClosing += (_, e) =>
        {
            if (!_dirty) return;
            if (!UiKit.Confirm(this, "有未保存的修改，确定关闭？", "关闭确认")) e.Cancel = true;
        };
    }

    void PickArchive()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "打开 ZIP 家族压缩包",
            Filter = "压缩包 (*.zip;*.apk;*.jar;*.aar;*.xapk;*.docx;*.xlsx;*.pptx)|*.zip;*.apk;*.jar;*.aar;*.xapk;*.docx;*.xlsx;*.pptx|所有文件 (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) == DialogResult.OK) LoadArchive(ofd.FileName);
    }

    void LoadArchive(string path = null)
    {
        if (path != null) _path = path;
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;

        if (!ArchiveUtil.TryDetect(_path, out var kind) || kind != ArchiveKind.Zip)
        {
            UiKit.Warn(this, "当前只支持 ZIP 家族（zip/apk/jar/aar/xapk 及 OOXML）的条目级编辑。\r\n" +
                             "已识别格式: " + (kind == ArchiveKind.None ? "未知" : ArchiveUtil.KindName(kind)));
            return;
        }

        Cursor = Cursors.WaitCursor;
        try
        {
            var entries = new List<Entry>();
            long total = 0;
            using (var fs = File.OpenRead(_path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    bool isDir = e.FullName.EndsWith("/") || e.FullName.EndsWith("\\");
                    byte[] data = Array.Empty<byte>();
                    if (!isDir)
                    {
                        if (e.Length > PerEntryCap)
                            throw new Exception("条目过大，无法载入内存: " + e.FullName + " (" + UiKit.SizeText(e.Length) + ")");
                        using var s = e.Open();
                        using var ms = new MemoryStream((int)Math.Min(int.MaxValue, e.Length));
                        s.CopyTo(ms);
                        data = ms.ToArray();
                        total += data.LongLength;
                        if (total > TotalCap)
                            throw new Exception("压缩包解压后超过 512 MB，超出编辑器内存上限");
                    }
                    entries.Add(new Entry { Name = e.FullName, Data = data, IsDir = isDir, Time = e.LastWriteTime.DateTime });
                }
            }

            _entries = entries;
            _pathBox.Text = _path;
            Text = "增量压缩包编辑 - " + Path.GetFileName(_path);
            _dirty = false;
            RefreshList();
            _status.Text = "已载入 " + _entries.Count + " 个条目，解压后共 " + UiKit.SizeText(total) + "。";
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "载入失败: " + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    void RefreshList()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var e in _entries)
            {
                var item = new ListViewItem(e.Name);
                item.SubItems.Add(e.IsDir ? "<DIR>" : UiKit.SizeText(e.Data.LongLength));
                item.SubItems.Add(e.IsDir ? "目录" : (IsTextName(e.Name) ? "文本" : "二进制"));
                item.Tag = e;
                if (e.IsDir) item.ForeColor = UiKit.Dir;
                _list.Items.Add(item);
            }
        }
        finally { _list.EndUpdate(); }
        Text = "增量压缩包编辑 - " + Path.GetFileName(_path ?? "") + (_dirty ? " *" : "");
    }

    Entry SelectedEntry()
    {
        return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Entry : null;
    }

    void PreviewSelected()
    {
        var e = SelectedEntry();
        if (e == null) { _preview.Clear(); return; }
        if (e.IsDir) { _preview.Text = "[目录] " + e.Name; return; }
        _preview.Text = IsTextName(e.Name)
            ? "[文本] " + e.Name + "\r\n\r\n" + DecodeText(e.Data, 256 * 1024)
            : "[二进制] " + e.Name + "  (" + UiKit.SizeText(e.Data.LongLength) + ")\r\n\r\n" + UiKit.HexDump(e.Data, 0, 64 * 1024);
        _preview.Select(0, 0);
    }

    static bool IsTextName(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".txt" or ".xml" or ".json" or ".html" or ".js" or ".css" or ".java" or ".smali"
            or ".properties" or ".ini" or ".cfg" or ".md" or ".yml" or ".yaml" or ".kt" or ".gradle";
    }

    static string DecodeText(byte[] data, int maxBytes)
    {
        int len = Math.Min(data.Length, maxBytes);
        return Encoding.UTF8.GetString(data, 0, len) + (data.Length > len ? "\r\n… (截断)" : "");
    }

    void AddFiles()
    {
        if (_entries.Count == 0 && string.IsNullOrEmpty(_path)) { UiKit.Warn(this, "请先打开一个压缩包"); return; }
        using var ofd = new OpenFileDialog { Title = "添加文件到压缩包", Multiselect = true, Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        foreach (string file in ofd.FileNames)
        {
            string name = Path.GetFileName(file);
            var data = File.ReadAllBytes(file);
            var existing = _entries.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) existing.Data = data;
            else _entries.Add(new Entry { Name = name, Data = data, Time = File.GetLastWriteTime(file) });
        }
        _dirty = true;
        RefreshList();
        _status.Text = "已添加 " + ofd.FileNames.Length + " 个文件（同名条目会被覆盖）。";
    }

    void ReplaceEntry()
    {
        var e = SelectedEntry();
        if (e == null || e.IsDir) { UiKit.Warn(this, "请先选中一个文件条目"); return; }
        using var ofd = new OpenFileDialog { Title = "选择替换文件", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            e.Data = File.ReadAllBytes(ofd.FileName);
            e.Time = DateTime.Now;
            _dirty = true;
            RefreshList();
            _status.Text = "已替换条目: " + e.Name + " ← " + ofd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "替换失败: " + ex.Message); }
    }

    void RenameEntry()
    {
        var e = SelectedEntry();
        if (e == null) { UiKit.Warn(this, "请先选中一个条目"); return; }
        string name = UiKit.Ask(this, "重命名条目", "新条目名称:", e.Name);
        if (string.IsNullOrEmpty(name) || name == e.Name) return;
        if (_entries.Exists(x => !ReferenceEquals(x, e) && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            UiKit.Warn(this, "已存在同名条目: " + name);
            return;
        }
        e.Name = name;
        _dirty = true;
        RefreshList();
    }

    void DeleteEntry()
    {
        var e = SelectedEntry();
        if (e == null) { UiKit.Warn(this, "请先选中一个条目"); return; }
        if (!UiKit.Confirm(this, "删除条目 " + e.Name + " ?", "确认删除")) return;
        _entries.Remove(e);
        _dirty = true;
        RefreshList();
        _preview.Clear();
    }

    void ExtractEntry()
    {
        var e = SelectedEntry();
        if (e == null || e.IsDir) { UiKit.Warn(this, "请先选中一个文件条目"); return; }
        using var sfd = new SaveFileDialog { Title = "提取条目", FileName = Path.GetFileName(e.Name) };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllBytes(sfd.FileName, e.Data);
            _status.Text = "已提取: " + sfd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "提取失败: " + ex.Message); }
    }

    void Save(bool saveAs)
    {
        if (_entries.Count == 0) { UiKit.Warn(this, "没有可保存的条目"); return; }
        string target = _path;
        if (saveAs)
        {
            using var sfd = new SaveFileDialog
            {
                Title = "另存为",
                FileName = _path != null ? Path.GetFileName(_path) : "archive.zip",
                Filter = "ZIP 压缩包 (*.zip)|*.zip|APK (*.apk)|*.apk|所有文件 (*.*)|*.*"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            target = sfd.FileName;
        }
        if (string.IsNullOrEmpty(target)) return;

        Cursor = Cursors.WaitCursor;
        try
        {
            string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var fs = File.Create(temp))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var e in _entries)
                {
                    if (e.IsDir)
                    {
                        zip.CreateEntry(e.Name.EndsWith("/") ? e.Name : e.Name + "/", CompressionLevel.NoCompression);
                        continue;
                    }
                    var level = ShouldStore(e.Name) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    var entry = zip.CreateEntry(e.Name, level);
                    if (e.Time > DateTime.MinValue) entry.LastWriteTime = e.Time;
                    using var dst = entry.Open();
                    dst.Write(e.Data, 0, e.Data.Length);
                }
            }

            if (!saveAs || string.Equals(Path.GetFullPath(target), Path.GetFullPath(_path ?? ""), StringComparison.OrdinalIgnoreCase))
            {
                string backup = _path + ".bak";
                try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                if (File.Exists(_path)) File.Move(_path, backup);
                File.Move(temp, _path);
                _dirty = false;
                _status.Text = "已保存: " + _path + "    （原文件备份 " + Path.GetFileName(backup) + "）";
            }
            else
            {
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                _status.Text = "已另存为: " + target;
            }

            if (saveAs && !string.IsNullOrEmpty(_path)) { }
            RefreshList();
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "保存失败: " + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    // Android 11+ 要求 resources.arsc 不压缩；.so 保持存储便于 mmap
    static bool ShouldStore(string name)
    {
        return name.Equals("resources.arsc", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".so", StringComparison.OrdinalIgnoreCase);
    }
}
