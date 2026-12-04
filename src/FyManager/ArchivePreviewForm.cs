using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 压缩包预览：条目列表 + 内容预览 + 解包
public class ArchivePreviewForm : Form
{
    static readonly Color ColBg = Color.FromArgb(38, 38, 42);
    static readonly Color ColBgDark = Color.FromArgb(30, 30, 34);
    static readonly Color ColBar = Color.FromArgb(45, 45, 48);
    static readonly Color ColRowAlt = Color.FromArgb(33, 33, 37);
    static readonly Color ColSel = Color.FromArgb(0, 120, 110);
    static readonly Color ColText = Color.White;
    static readonly Color ColTextDim = Color.FromArgb(178, 178, 190);
    static readonly Color ColDir = Color.FromArgb(112, 186, 255);
    static readonly Color ColLine = Color.FromArgb(62, 62, 68);

    const int MaxPreviewBytes = 512 * 1024;

    private readonly string _path;
    private readonly ArchiveKind _kind;
    private readonly List<ArchiveEntryInfo> _all = new();
    private readonly List<ArchiveEntryInfo> _view = new();

    private TextBox _filter;
    private ListView _list;
    private RichTextBox _preview;
    private Label _status;

    public ArchivePreviewForm(string archivePath)
    {
        _path = archivePath;
        ArchiveUtil.TryDetect(archivePath, out _kind);

        Text = "压缩包预览 - " + Path.GetFileName(archivePath);
        Width = 1020;
        Height = 680;
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = ColBg;
        ForeColor = ColText;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;
        KeyPreview = true;

        BuildUI();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        };
        Shown += (_, _) => LoadEntries();
    }

    void BuildUI()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = ColBg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 220f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        // ---- 工具条 ----
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = ColBar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var lblFilter = new Label
        {
            Text = "过滤:",
            Dock = DockStyle.Fill,
            ForeColor = ColTextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        _filter = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(56, 56, 62),
            ForeColor = ColText,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 3, 8, 3)
        };
        _filter.TextChanged += (_, _) => ApplyFilter();

        bar.Controls.Add(lblFilter, 0, 0);
        bar.Controls.Add(_filter, 1, 0);
        bar.Controls.Add(MakeButton("查看内容", (_, _) => PreviewSelected()), 2, 0);
        bar.Controls.Add(MakeButton("解压选中", (_, _) => ExtractSelected()), 3, 0);
        bar.Controls.Add(MakeButton("解压全部", (_, _) => ExtractAll()), 4, 0);
        bar.Controls.Add(MakeButton("关闭", (_, _) => Close()), 5, 0);

        // ---- 条目列表 ----
        _list = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            MultiSelect = false,
            FullRowSelect = true,
            HideSelection = false,
            OwnerDraw = true,
            ShowItemToolTips = true,
            BorderStyle = BorderStyle.None,
            BackColor = ColBg,
            ForeColor = ColText,
            Font = new Font("Segoe UI", 9.5f),
            Margin = Padding.Empty,
            GridLines = false
        };
        _list.Columns.Add("名称", 420, HorizontalAlignment.Left);
        _list.Columns.Add("大小", 90, HorizontalAlignment.Right);
        _list.Columns.Add("压缩后", 90, HorizontalAlignment.Right);
        _list.Columns.Add("压缩率", 70, HorizontalAlignment.Right);
        _list.Columns.Add("修改时间", 135, HorizontalAlignment.Left);
        _list.Columns.Add("方法", 90, HorizontalAlignment.Left);
        _list.DrawColumnHeader += OnDrawColumnHeader;
        _list.DrawItem += OnDrawListItem;
        _list.DrawSubItem += OnDrawListSubItem;
        _list.DoubleClick += (_, _) => PreviewSelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { PreviewSelected(); e.Handled = true; }
        };
        _list.SelectedIndexChanged += (_, _) => ShowSelectedHint();
        _list.SizeChanged += (_, _) => FitColumns();

        // ---- 内容预览 ----
        _preview = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = ColBgDark,
            ForeColor = Color.FromArgb(196, 196, 200),
            Font = new Font("Consolas", 9.5f),
            DetectUrls = false,
            Margin = Padding.Empty
        };

        // ---- 状态栏 ----
        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "正在读取压缩包…",
            ForeColor = ColTextDim,
            BackColor = Color.FromArgb(30, 30, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(_list, 0, 1);
        root.Controls.Add(_preview, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);
    }

    static Button MakeButton(string text, EventHandler onClick)
    {
        var btn = new Button
        {
            Text = text,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(60, 60, 66),
            ForeColor = ColText,
            Margin = new Padding(4, 0, 0, 0),
            UseVisualStyleBackColor = false
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 120, 110);
        btn.Click += onClick;
        return btn;
    }

    void LoadEntries()
    {
        Cursor = Cursors.WaitCursor;
        try
        {
            _all.Clear();
            if (_kind == ArchiveKind.None)
                throw new Exception("无法识别的压缩包格式");

            _all.AddRange(ArchiveUtil.ListEntries(_path, _kind));
            ApplyFilter();
            _preview.Text = "双击条目或点击「查看内容」预览\r\n" +
                            "点击「解压选中 / 解压全部」释放文件\r\n\r\n" +
                            "格式: " + ArchiveUtil.KindName(_kind) + "\r\n" +
                            "路径: " + _path;
        }
        catch (Exception ex)
        {
            _list.Items.Clear();
            _status.Text = "读取失败: " + ex.Message;
            _preview.Text = "无法读取压缩包:\r\n" + _path + "\r\n\r\n" + ex;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    void ApplyFilter()
    {
        if (_list == null) return;
        string q = (_filter?.Text ?? "").Trim();
        _view.Clear();
        foreach (var e in _all)
        {
            if (q.Length == 0 || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                _view.Add(e);
        }

        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var e in _view)
            {
                var item = new ListViewItem(e.Name);
                item.SubItems.Add(e.IsDirectory ? "<DIR>" : SizeText(e.Size));
                item.SubItems.Add(e.IsDirectory ? "" : SizeText(e.CompressedSize));
                item.SubItems.Add(e.IsDirectory ? "" : RatioText(e));
                item.SubItems.Add(e.Modified == DateTime.MinValue ? "" : e.Modified.ToString("yyyy-MM-dd HH:mm"));
                item.SubItems.Add(e.Method);
                item.Tag = e;
                _list.Items.Add(item);
            }
        }
        finally { _list.EndUpdate(); }

        FitColumns();
        int dirs = _all.Count(x => x.IsDirectory);
        long total = _all.Where(x => !x.IsDirectory && x.HasSize).Sum(x => x.Size);
        long comp = _all.Where(x => !x.IsDirectory && x.HasCompressed).Sum(x => x.CompressedSize);
        string sizePart = total > 0
            ? "    —    解压后 " + SizeText(total) + (comp > 0 ? " / 压缩后 " + SizeText(comp) : "")
            : "";
        string filterPart = q.Length > 0 ? "    —    过滤后 " + _view.Count + " 条" : "";
        _status.Text = string.Format("{0} 个条目（{1} 个目录, {2} 个文件）{3}{4}",
            _all.Count, dirs, _all.Count - dirs, sizePart, filterPart);
    }

    static string SizeText(long size)
    {
        if (size < 0) return "—";
        if (size < 1024) return size + " B";
        if (size < 1024 * 1024) return (size / 1024.0).ToString("F1") + " KB";
        if (size < 1024L * 1024 * 1024) return (size / 1024.0 / 1024.0).ToString("F2") + " MB";
        return (size / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
    }

    static string RatioText(ArchiveEntryInfo e)
    {
        if (!e.HasSize || !e.HasCompressed || e.Size <= 0) return "";
        return (100.0 * e.CompressedSize / e.Size).ToString("F0") + "%";
    }

    // 名称列吃掉剩余宽度：避免最后一列右侧出现系统白色的表头空区/横向滚动
    void FitColumns()
    {
        if (_list == null || _list.Columns.Count < 6) return;
        int fixedWidth = 0;
        for (int i = 1; i < _list.Columns.Count; i++) fixedWidth += _list.Columns[i].Width;
        int avail = Math.Max(180, _list.ClientSize.Width - fixedWidth - 24);
        if (_list.Columns[0].Width != avail)
        {
            _list.Columns[0].Width = avail;
            _list.Invalidate(true);
        }
    }

    ArchiveEntryInfo SelectedEntry()
    {
        if (_list.SelectedItems.Count == 0) return null;
        return _list.SelectedItems[0].Tag as ArchiveEntryInfo;
    }

    void ShowSelectedHint()
    {
        var e = SelectedEntry();
        if (e != null && e.IsDirectory)
            _status.Text = "目录: " + e.Name;
    }

    void PreviewSelected()
    {
        var e = SelectedEntry();
        if (e == null) { _status.Text = "请先选中一个条目"; return; }
        if (e.IsDirectory) { _status.Text = "这是目录，不能预览: " + e.Name; return; }
        if (e.Unpacked)
        {
            _preview.Text = "[unpacked 条目]\r\n" + e.Name +
                            "\r\n\r\n该文件未打包进归档（位于同名 .unpacked 目录），无法从压缩包内读取。";
            _status.Text = "unpacked 条目，数据不在归档内: " + e.Name;
            return;
        }

        Cursor = Cursors.WaitCursor;
        try
        {
            byte[] data = ArchiveUtil.ReadEntry(_path, _kind, e.Name, MaxPreviewBytes);
            string header = string.Format("[{0}]\r\n大小: {1}{2}    方法: {3}\r\n{4}\r\n\r\n",
                e.Name, SizeText(e.Size),
                e.HasCompressed ? "    压缩后: " + SizeText(e.CompressedSize) : "",
                e.Method,
                new string('-', 70));

            if (LooksText(e.Name, data))
                _preview.Text = header + DecodeText(data);
            else
                _preview.Text = header + FormatHex(data, 0, 128 * 1024);

            _preview.Select(0, 0);
            _status.Text = "已预览: " + e.Name + "    (" + SizeText(data.Length) + ")";
        }
        catch (Exception ex)
        {
            _preview.Text = "预览失败: " + e.Name + "\r\n\r\n" + ex.Message;
            _status.Text = "预览失败: " + ex.Message;
        }
        finally { Cursor = Cursors.Default; }
    }

    static bool LooksText(string name, byte[] data)
    {
        if (data.Length == 0) return true;
        // UTF-16 BOM 也是文本（字节流里天然含 0x00）
        if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
            return true;
        // 二进制容器（AXML/DEX/图片等）通常在前 8KB 内出现 NUL 字节
        int n = Math.Min(data.Length, 8192);
        for (int i = 0; i < n; i++)
            if (data[i] == 0) return false;
        return true;
    }

    static string DecodeText(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        int skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(data, skip, data.Length - skip);
    }

    static string FormatHex(byte[] data, int offset, int maxBytes)
    {
        var sb = new StringBuilder();
        int end = Math.Min(data.Length, offset + maxBytes);
        for (int off = offset; off < end; off += 16)
        {
            var hex = new StringBuilder(64);
            var ascii = new StringBuilder(16);
            for (int j = 0; j < 16; j++)
            {
                int pos = off + j;
                if (pos < end)
                {
                    byte b = data[pos];
                    hex.Append(b.ToString("X2")).Append(' ');
                    ascii.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else
                {
                    hex.Append("   ");
                    ascii.Append(' ');
                }
                if (j == 7) hex.Append(' ');
            }
            sb.AppendLine(off.ToString("X8") + "  " + hex + " |" + ascii + "|");
        }
        if (end < data.Length) sb.AppendLine("… 仅显示前 " + SizeText(maxBytes) + "，完整内容请解压后查看");
        return sb.ToString();
    }

    void ExtractSelected()
    {
        var e = SelectedEntry();
        if (e == null) { _status.Text = "请先选中一个条目"; return; }
        if (e.IsDirectory) { _status.Text = "目录条目请使用「解压全部」"; return; }
        if (e.Unpacked) { _status.Text = "unpacked 条目数据不在归档内: " + e.Name; return; }

        using var fbd = new FolderBrowserDialog { Description = "选择解压到的目录", UseDescriptionForTitle = true };
        if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(fbd.SelectedPath)) return;

        string fileName = Path.GetFileName(e.Name.Replace('/', '\\'));
        if (string.IsNullOrEmpty(fileName)) fileName = "entry.bin";
        string outFile = Path.Combine(fbd.SelectedPath, fileName);

        string src = _path;
        ArchiveKind kind = _kind;
        string entry = e.Name;
        var outcome = ProgressDialog.Run(this, "正在解压条目", (report, token) =>
        {
            report("解压 " + entry);
            ArchiveUtil.ExtractEntry(src, kind, entry, outFile);
        });
        if (outcome.Error != null)
        {
            MessageBox.Show(this, outcome.Error.Message, "解压失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _status.Text = "解压失败: " + outcome.Error.Message;
            return;
        }
        _status.Text = "已解压: " + outFile;
    }

    void ExtractAll()
    {
        if (_all.Count == 0) { _status.Text = "压缩包内没有条目"; return; }

        using var fbd = new FolderBrowserDialog { Description = "选择解压到的目录", UseDescriptionForTitle = true };
        if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(fbd.SelectedPath)) return;

        string src = _path;
        ArchiveKind kind = _kind;
        string dest = fbd.SelectedPath;
        var options = new ExtractOptions();
        int count = 0;

        var outcome = ProgressDialog.Run(this, "正在解压", (report, token) =>
        {
            options.Token = token;
            options.Progress = (bytes, name) => report("已解压 " + SizeText(bytes) + " / " + name);
            count = ArchiveUtil.ExtractAll(src, kind, dest, options);
        });

        if (outcome.Canceled) { _status.Text = "解压已取消，已解压 " + count + " 个文件"; return; }
        if (outcome.Error != null)
        {
            MessageBox.Show(this, outcome.Error.Message, "解压失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _status.Text = "解压失败: " + outcome.Error.Message;
            return;
        }

        string msg = "已解压 " + count + " 个文件到:\r\n" + dest;
        if (options.Skipped.Count > 0)
            msg += "\r\n\r\n跳过 " + options.Skipped.Count + " 个条目：\r\n" + string.Join("\r\n", options.Skipped.GetRange(0, Math.Min(5, options.Skipped.Count)));
        MessageBox.Show(this, msg, "解压完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        _status.Text = "已解压 " + count + " 个文件" + (options.Skipped.Count > 0 ? "，跳过 " + options.Skipped.Count : "") + "  →  " + dest;
    }

    // ---- 自绘（与主窗口深色主题一致）----

    void OnDrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(ColBar)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var pen = new Pen(ColLine))
        {
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
        var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header.Text, Font, rect, Color.FromArgb(228, 228, 236), flags);
    }

    void OnDrawListItem(object sender, DrawListViewItemEventArgs e)
    {
        Color bg = e.Item.Selected ? ColSel : (e.ItemIndex % 2 == 0 ? ColBg : ColRowAlt);
        using var b = new SolidBrush(bg);
        e.Graphics.FillRectangle(b, new Rectangle(0, e.Bounds.Y, _list.ClientSize.Width, e.Bounds.Height));
    }

    void OnDrawListSubItem(object sender, DrawListViewSubItemEventArgs e)
    {
        ListViewItem item = e.Item;
        bool selected = item.Selected;
        Color bg = selected ? ColSel : (item.Index % 2 == 0 ? ColBg : ColRowAlt);
        using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);

        var entry = item.Tag as ArchiveEntryInfo;
        bool isDir = entry != null && entry.IsDirectory;
        Color fg = selected
            ? Color.White
            : e.ColumnIndex == 0
                ? (isDir ? ColDir : ColText)
                : (isDir && e.ColumnIndex == 1 ? ColDir : ColTextDim);

        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (e.ColumnIndex == 1 || e.ColumnIndex == 2 || e.ColumnIndex == 3) flags |= TextFormatFlags.Right;
        var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.SubItem?.Text ?? "", Font, rect, fg, flags);
    }
}
