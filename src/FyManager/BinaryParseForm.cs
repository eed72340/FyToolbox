using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 二进制逐行解析：按行显示偏移 / 十六进制 / ASCII，并把每行解码为整数与浮点数。
// 大文件不整读内存：始终只读取当前窗口（最多 3000 行）的字节。
public class BinaryParseForm : Form
{
    const int MaxRows = 3000;

    private readonly TextBox _pathBox;
    private readonly TextBox _offsetBox;
    private readonly TextBox _searchBox;
    private readonly RichTextBox _out;
    private readonly Label _status;
    private readonly ComboBox _rowBytes;
    private readonly ComboBox _mode;

    private FileStream _fs;
    private string _path = "";
    private long _offset;
    private long _length;

    public BinaryParseForm(string path = null)
    {
        Text = "二进制逐行解析";
        Width = 1120;
        Height = 720;
        MinimumSize = new Size(820, 500);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);
        KeyPreview = true;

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

        // ---- 第一行：文件 / 行宽 / 模式 / 导出 ----
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _pathBox = UiKit.MakeInput();
        var openBtn = UiKit.MakeButton("打开…", (_, _) => PickFile());
        _rowBytes = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _rowBytes.Items.AddRange(new object[] { "8 字节/行", "16 字节/行", "32 字节/行" });
        _rowBytes.SelectedIndex = 1;
        _rowBytes.SelectedIndexChanged += (_, _) => Render();

        _mode = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _mode.Items.AddRange(new object[] { "基础 (hex+ascii)", "整数解析", "浮点解析", "全部解析" });
        _mode.SelectedIndex = 0;
        _mode.SelectedIndexChanged += (_, _) => Render();

        row1.Controls.Add(UiKit.MakeLabel("文件:", true), 0, 0);
        row1.Controls.Add(_pathBox, 1, 0);
        row1.Controls.Add(openBtn, 2, 0);
        row1.Controls.Add(UiKit.MakeLabel("行宽:", true), 3, 0);
        row1.Controls.Add(_rowBytes, 4, 0);
        row1.Controls.Add(UiKit.MakeLabel("解析:", true), 5, 0);
        row1.Controls.Add(_mode, 6, 0);
        row1.SetColumnSpan(_mode, 2);

        // ---- 第二行：偏移跳转 / 搜索 ----
        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 3, 8, 5)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _offsetBox = UiKit.MakeInput("0");
        _searchBox = UiKit.MakeInput();
        var jumpBtn = UiKit.MakeButton("跳转", (_, _) => Jump());
        var findBtn = UiKit.MakeButton("查找", (_, _) => Search());
        var exportBtn = UiKit.MakeButton("导出", (_, _) => Export());

        _offsetBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Jump(); e.Handled = true; e.SuppressKeyPress = true; } };
        _searchBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Search(); e.Handled = true; e.SuppressKeyPress = true; } };

        row2.Controls.Add(UiKit.MakeLabel("偏移:", true), 0, 0);
        row2.Controls.Add(_offsetBox, 1, 0);
        row2.Controls.Add(jumpBtn, 2, 0);
        row2.Controls.Add(UiKit.MakeLabel("搜索:", true), 3, 0);
        row2.Controls.Add(_searchBox, 4, 0);
        row2.Controls.Add(findBtn, 5, 0);
        row2.Controls.Add(exportBtn, 6, 0);
        row2.SetColumnSpan(exportBtn, 2);

        _out = UiKit.MakeOutput();
        _out.Font = new Font("Consolas", 10f);
        _out.VScroll += (_, _) => { };

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "把文件拖进窗口，或点击「打开…」。支持超大文件（按需读取窗口，不整读内存）。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(_out, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) LoadFile(paths[0]);
        };
        FormClosed += (_, _) => CloseStream();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        };

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
            LoadFile(path);
    }

    void PickFile()
    {
        using var ofd = new OpenFileDialog { Title = "选择要逐行解析的文件", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) == DialogResult.OK) LoadFile(ofd.FileName);
    }

    void LoadFile(string path)
    {
        try
        {
            CloseStream();
            _path = path;
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.RandomAccess);
            _length = _fs.Length;
            _pathBox.Text = path;
            _offset = 0;
            _offsetBox.Text = "0";
            Render();
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "无法打开文件: " + ex.Message);
        }
    }

    void CloseStream()
    {
        try { _fs?.Dispose(); } catch { }
        _fs = null;
    }

    int RowBytes => _rowBytes.SelectedIndex switch { 0 => 8, 2 => 32, _ => 16 };
    int ParseMode => _mode.SelectedIndex;   // 0 基础 1 整数 2 浮点 3 全部

    void Render()
    {
        if (_fs == null) return;
        int rowBytes = RowBytes;
        int rows = (int)Math.Min(MaxRows, Math.Max(0, (_length - _offset + rowBytes - 1) / rowBytes));
        byte[] buf = new byte[Math.Max(1, rows * rowBytes)];
        int read;
        try
        {
            _fs.Position = _offset;
            read = _fs.Read(buf, 0, buf.Length);
        }
        catch (Exception ex)
        {
            _status.Text = "读取失败: " + ex.Message;
            return;
        }

        var sb = new StringBuilder(read * 6 + 256);
        int mode = ParseMode;
        for (int row = 0; row * rowBytes < read; row++)
        {
            long off = _offset + (long)row * rowBytes;
            int take = Math.Min(rowBytes, read - row * rowBytes);
            var hexPart = new StringBuilder(rowBytes * 3);
            var ascii = new StringBuilder(rowBytes);
            for (int j = 0; j < rowBytes; j++)
            {
                if (j < take)
                {
                    byte b = buf[row * rowBytes + j];
                    hexPart.Append(b.ToString("X2")).Append(' ');
                    ascii.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else
                {
                    hexPart.Append("   ");
                    ascii.Append(' ');
                }
                if (j % 8 == 7) hexPart.Append(' ');
            }

            sb.Append(off.ToString("X8")).Append("  ").Append(hexPart).Append(" |").Append(ascii).Append('|');

            if (mode >= 1)
            {
                int idx = row * rowBytes;
                sb.Append("  u8=").Append(buf[idx]);
                if (take >= 2) sb.Append("  u16=0x").Append(BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(idx, 2)).ToString("X4"));
                if (take >= 4) sb.Append("  u32=0x").Append(BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(idx, 4)).ToString("X8"));
                if (take >= 8) sb.Append("  u64=0x").Append(BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(idx, 8)).ToString("X16"));
                if (take >= 2) sb.Append("  i16=").Append(BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(idx, 2)));
                if (take >= 4) sb.Append("  i32=").Append(BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(idx, 4)));
            }
            if (mode >= 2)
            {
                int idx = row * rowBytes;
                if (take >= 4)
                {
                    float f = BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan(idx, 4));
                    sb.Append("  f32=").Append(float.IsNaN(f) ? "NaN" : f.ToString("G7"));
                }
                if (take >= 8)
                {
                    double d = BinaryPrimitives.ReadDoubleLittleEndian(buf.AsSpan(idx, 8));
                    sb.Append("  f64=").Append(double.IsNaN(d) ? "NaN" : d.ToString("G10"));
                }
            }
            sb.AppendLine();
        }

        _out.Text = sb.ToString();
        _out.Select(0, 0);
        bool truncated = (long)rows * rowBytes < _length - _offset;
        _status.Text = string.Format("{0}    —    {1}，偏移 0x{2:X}（{2}），窗口 {3} 行{4}",
            Path.GetFileName(_path), UiKit.SizeText(_length), _offset, rows,
            truncated ? "（可修改偏移继续查看）" : "（已到文件末尾）");
    }

    void Jump()
    {
        if (_fs == null) { UiKit.Warn(this, "请先打开文件"); return; }
        string txt = (_offsetBox.Text ?? "").Trim();
        long off;
        try
        {
            off = txt.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt64(txt[2..], 16)
                : (long.TryParse(txt, out long dec) ? dec : Convert.ToInt64(txt, 16));
        }
        catch
        {
            UiKit.Warn(this, "偏移格式错误: " + txt);
            return;
        }
        _offset = Math.Max(0, Math.Min(off, Math.Max(0, _length - 1)));
        _offsetBox.Text = _offset.ToString("X");
        Render();
    }

    void Search()
    {
        if (_fs == null) { UiKit.Warn(this, "请先打开文件"); return; }
        string q = (_searchBox.Text ?? "").Trim();
        if (q.Length == 0) return;

        bool hex = q.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || IsHexString(q);
        byte[] needle;
        try
        {
            needle = hex ? HexFile.HexToBytes(q) : Encoding.UTF8.GetBytes(q);
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "搜索串无效: " + ex.Message);
            return;
        }
        if (needle.Length == 0) return;

        long start = Math.Max(0, _offset + (needle.Length > 0 ? 1 : 0));
        long hit = FindInStream(needle, start);
        if (hit < 0 && start > 0) hit = FindInStream(needle, 0);
        if (hit < 0)
        {
            _status.Text = "未找到: " + q;
            return;
        }
        _offset = hit;
        _offsetBox.Text = hit.ToString("X");
        Render();
        _status.Text = "命中偏移 0x" + hit.ToString("X") + "（" + hit + "）  —  " + Path.GetFileName(_path);
    }

    static bool IsHexString(string s)
    {
        string t = s.Replace(" ", "").Replace("-", "");
        if (t.Length == 0 || t.Length % 2 != 0) return false;
        foreach (char c in t)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    long FindInStream(byte[] needle, long start)
    {
        // 分块扫描，块尾保留 needle.Length-1 字节重叠，避免漏掉跨块匹配
        const int ChunkSize = 4 * 1024 * 1024;
        int overlap = Math.Max(0, needle.Length - 1);
        byte[] chunk = new byte[ChunkSize + overlap];
        long pos = start;
        while (pos < _length)
        {
            _fs.Position = pos;
            int want = (int)Math.Min(chunk.Length, _length - pos);
            int got = _fs.Read(chunk, 0, want);
            if (got < needle.Length) break;

            int idx = IndexOf(chunk, got, needle);
            if (idx >= 0) return pos + idx;
            pos += Math.Max(1, got - overlap);
        }
        return -1;
    }

    static int IndexOf(byte[] haystack, int hayLen, byte[] needle)
    {
        byte first = needle[0];
        int limit = hayLen - needle.Length;
        for (int i = 0; i <= limit; i++)
        {
            if (haystack[i] != first) continue;
            bool ok = true;
            for (int j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }

    void Export()
    {
        if (_out.TextLength == 0) { UiKit.Warn(this, "没有可导出的内容"); return; }
        using var sfd = new SaveFileDialog
        {
            Title = "导出解析结果",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = Path.GetFileNameWithoutExtension(_path) + ".parse.txt"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(sfd.FileName, _out.Text, Encoding.UTF8);
            _status.Text = "已导出: " + sfd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "导出失败: " + ex.Message); }
    }
}
