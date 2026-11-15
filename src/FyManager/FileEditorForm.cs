using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 文件编辑器：文本编辑（编码可切换）+ HEX 写字节/替换，保存/另存为。
public class FileEditorForm : Form
{
    private readonly string _path;
    private readonly TabControl _tabs;
    private readonly RichTextBox _text;
    private readonly RichTextBox _hexView;
    private readonly ComboBox _encoding;
    private readonly TextBox _hexOffset;
    private readonly TextBox _hexOld;
    private readonly TextBox _hexNew;
    private readonly TextBox _writeOffset;
    private readonly TextBox _writeBytes;
    private readonly Label _status;

    private byte[] _hexData;
    private bool _textDirty;
    private bool _hexDirty;
    private bool _suppressTextChanged;

    public FileEditorForm(string path)
    {
        _path = path;
        Text = "编辑器 - " + Path.GetFileName(path);
        Width = 1000;
        Height = 700;
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        // ---- 工具条 ----
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _encoding = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _encoding.Items.AddRange(new object[] { "自动检测", "UTF-8", "UTF-8 BOM", "UTF-16LE", "UTF-16BE", "ASCII" });
        _encoding.SelectedIndex = 0;

        bar.Controls.Add(UiKit.MakeButton("保存", (_, _) => Save(false)), 0, 0);
        bar.Controls.Add(UiKit.MakeButton("另存为…", (_, _) => Save(true)), 1, 0);
        bar.Controls.Add(UiKit.MakeButton("重新加载", (_, _) => LoadFile()), 2, 0);
        bar.Controls.Add(UiKit.MakeLabel("编码:", true), 3, 0);
        bar.Controls.Add(_encoding, 4, 0);
        bar.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = UiKit.Bar, Margin = Padding.Empty }, 5, 0);
        bar.Controls.Add(UiKit.MakeButton("关闭", (_, _) => Close()), 6, 0);
        bar.SetColumnSpan(bar.GetControlFromPosition(6, 0), 2);

        // ---- 文本页 ----
        _text = new RichTextBox
        {
            Dock = DockStyle.Fill,
            WordWrap = false,
            AcceptsTab = true,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.BgDark,
            ForeColor = Color.FromArgb(210, 210, 216),
            Font = new Font("Consolas", 10f),
            DetectUrls = false,
            Margin = Padding.Empty
        };
        _text.TextChanged += (_, _) =>
        {
            if (_suppressTextChanged) return;
            _textDirty = true;
            UpdateStatus();
        };

        var textPage = new TabPage("文本") { BackColor = UiKit.Bg, Padding = Padding.Empty };
        textPage.Controls.Add(_text);

        // ---- HEX 页 ----
        var hexPage = new TabPage("HEX") { BackColor = UiKit.Bg, Padding = Padding.Empty };
        var hexLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        hexLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        hexLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        hexLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        hexLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));

        var hexBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(6, 3, 6, 3)
        };
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        hexBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        hexBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _hexOffset = UiKit.MakeInput("0");
        _hexOld = UiKit.MakeInput();
        _hexNew = UiKit.MakeInput();
        _hexOld.PlaceholderText = "旧 hex";
        _hexNew.PlaceholderText = "新 hex";
        hexBar.Controls.Add(UiKit.MakeLabel("偏移:", true), 0, 0);
        hexBar.Controls.Add(_hexOffset, 1, 0);
        hexBar.Controls.Add(UiKit.MakeButton("跳转", (_, _) => JumpHex()), 2, 0);
        hexBar.Controls.Add(UiKit.MakeLabel("替换:", true), 3, 0);
        hexBar.Controls.Add(_hexOld, 4, 0);
        hexBar.Controls.Add(UiKit.MakeButton("替换", (_, _) => ReplaceHex()), 5, 0);
        hexBar.Controls.Add(_hexNew, 6, 0);
        hexBar.Controls.Add(UiKit.MakeButton("保存", (_, _) => Save(false)), 7, 0);
        _hexOffset.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { JumpHex(); e.Handled = true; e.SuppressKeyPress = true; } };

        _hexView = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.BgDark,
            ForeColor = Color.FromArgb(196, 196, 200),
            Font = new Font("Consolas", 10f),
            Margin = Padding.Empty
        };

        var writeBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(6, 3, 6, 3)
        };
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
        writeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        writeBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _writeOffset = UiKit.MakeInput("0");
        _writeBytes = UiKit.MakeInput();
        _writeBytes.PlaceholderText = "HEX 字节，如 4D 5A 90 00";
        writeBar.Controls.Add(UiKit.MakeLabel("写入偏移:", true), 0, 0);
        writeBar.Controls.Add(_writeOffset, 1, 0);
        writeBar.Controls.Add(UiKit.MakeLabel("字节:", true), 2, 0);
        writeBar.Controls.Add(_writeBytes, 3, 0);
        writeBar.Controls.Add(UiKit.MakeButton("写入", (_, _) => WriteBytes()), 4, 0);
        writeBar.Controls.Add(UiKit.MakeButton("撤销修改", (_, _) => LoadFile()), 5, 0);

        hexLayout.Controls.Add(hexBar, 0, 0);
        hexLayout.Controls.Add(_hexView, 0, 1);
        hexLayout.Controls.Add(writeBar, 0, 2);
        hexPage.Controls.Add(hexLayout);

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = UiKit.UiFont,
            Padding = new Point(10, 4),
            Margin = Padding.Empty
        };
        _tabs.TabPages.Add(textPage);
        _tabs.TabPages.Add(hexPage);
        _tabs.SelectedIndexChanged += (_, _) => UpdateStatus();

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(_tabs, 0, 1);
        root.Controls.Add(_status, 0, 2);
        Controls.Add(root);

        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { Save(false); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        };
        FormClosing += (_, e) =>
        {
            if (!IsDirty) return;
            var r = MessageBox.Show(this, "文件有未保存的修改，是否保存？", "编辑器",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) e.Cancel = true;
            else if (r == DialogResult.Yes) { Save(false); if (IsDirty) e.Cancel = true; }
        };

        LoadFile();
    }

    bool IsDirty => _textDirty || _hexDirty;

    void LoadFile()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (!fi.Exists) throw new Exception("文件不存在");
            if (fi.Length > 128 * 1024 * 1024)
            {
                UiKit.Warn(this, "文件超过 128 MB，编辑器只加载前 128 MB。大文件请使用「二进制逐行解析」。");
            }

            byte[] data = File.ReadAllBytes(_path);
            _hexData = data;
            _hexDirty = false;

            var (text, encIndex) = Decode(data);
            _suppressTextChanged = true;
            try
            {
                _text.Text = text;
                _encoding.SelectedIndex = encIndex;
            }
            finally { _suppressTextChanged = false; }

            _textDirty = false;
            _hexOffset.Text = "0";
            _writeOffset.Text = "0";
            RenderHex(0);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "打开失败: " + ex.Message);
            Close();
        }
    }

    static (string Text, int EncIndex) Decode(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return (Encoding.UTF8.GetString(data, 3, data.Length - 3), 2);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return (Encoding.Unicode.GetString(data, 2, data.Length - 2), 3);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2), 4);
        return (Encoding.UTF8.GetString(data), 1);
    }

    void RenderHex(long offset)
    {
        if (_hexData == null) return;
        offset = Math.Max(0, Math.Min(offset, Math.Max(0, _hexData.Length - 16)));
        _hexView.Text = UiKit.HexDump(_hexData, offset, 256 * 1024);
        _hexView.Select(0, 0);
        if (_hexData.Length > offset + 256 * 1024)
            _hexView.AppendText("\r\n… 仅显示 256 KB 窗口，修改偏移可继续查看 …\r\n");
    }

    void JumpHex()
    {
        if (_hexData == null) return;
        if (!TryParseOffset(_hexOffset.Text, out long off)) { UiKit.Warn(this, "偏移格式错误"); return; }
        RenderHex(off);
        UpdateStatus();
    }

    static bool TryParseOffset(string text, out long offset)
    {
        offset = 0;
        string t = (text ?? "").Trim();
        if (t.Length == 0) return true;
        try
        {
            offset = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt64(t[2..], 16)
                : (long.TryParse(t, out long dec) ? dec : Convert.ToInt64(t, 16));
            return true;
        }
        catch { return false; }
    }

    void ReplaceHex()
    {
        if (_hexData == null) return;
        try
        {
            byte[] oldBytes = HexFile.HexToBytes(_hexOld.Text ?? "");
            byte[] newBytes = HexFile.HexToBytes(_hexNew.Text ?? "");
            if (oldBytes.Length == 0) { UiKit.Warn(this, "旧 hex 不能为空"); return; }
            int found = HexFile.FindPattern(_hexData, oldBytes, 0);
            if (found < 0) { UiKit.Warn(this, "未找到该 hex 串"); return; }

            var list = new List<byte>(_hexData.Length - oldBytes.Length + newBytes.Length);
            list.AddRange(_hexData.AsSpan(0, found).ToArray());
            list.AddRange(newBytes);
            list.AddRange(_hexData.AsSpan(found + oldBytes.Length).ToArray());
            _hexData = list.ToArray();
            _hexDirty = true;
            RenderHex(found);
            UpdateStatus();
        }
        catch (Exception ex) { UiKit.Warn(this, "替换失败: " + ex.Message); }
    }

    void WriteBytes()
    {
        if (_hexData == null) return;
        try
        {
            if (!TryParseOffset(_writeOffset.Text, out long off)) { UiKit.Warn(this, "偏移格式错误"); return; }
            byte[] bytes = HexFile.HexToBytes(_writeBytes.Text ?? "");
            if (bytes.Length == 0) { UiKit.Warn(this, "请输入要写入的 hex 字节"); return; }
            if (off < 0 || off + bytes.Length > _hexData.Length)
            {
                UiKit.Warn(this, "写入范围超出文件长度（当前 " + _hexData.Length + " 字节）");
                return;
            }
            Array.Copy(bytes, 0, _hexData, off, bytes.Length);
            _hexDirty = true;
            RenderHex(off);
            UpdateStatus();
        }
        catch (Exception ex) { UiKit.Warn(this, "写入失败: " + ex.Message); }
    }

    void Save(bool saveAs)
    {
        string target = _path;
        if (saveAs)
        {
            using var sfd = new SaveFileDialog { Title = "另存为", FileName = Path.GetFileName(_path), Filter = "所有文件 (*.*)|*.*" };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            target = sfd.FileName;
        }

        try
        {
            bool saveHex = _tabs.SelectedIndex == 1 || (_hexDirty && !_textDirty);
            if (saveHex)
            {
                File.WriteAllBytes(target, _hexData ?? Array.Empty<byte>());
                _hexDirty = false;
            }
            else
            {
                (Encoding enc, bool bom) = _encoding.SelectedIndex switch
                {
                    2 => (new UTF8Encoding(false), true),
                    3 => (new UnicodeEncoding(false, false), false),
                    4 => (new UnicodeEncoding(true, false), false),
                    5 => (Encoding.ASCII, false),
                    _ => (new UTF8Encoding(false), false)
                };
                byte[] body = enc.GetBytes(_text.Text);
                using var fs = File.Create(target);
                if (bom) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                fs.Write(body, 0, body.Length);
                _textDirty = false;
            }

            if (!saveAs)
            {
                // 重新加载以同步两种视图
                LoadFile();
            }
            else
            {
                UiKit.Info(this, "已另存为: " + target);
            }
            UpdateStatus();
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "保存失败: " + ex.Message);
        }
    }

    void UpdateStatus()
    {
        string mode = _tabs.SelectedIndex == 1 ? "HEX" : "文本";
        string dirty = IsDirty ? "  ● 未保存" : "";
        long len = _hexData?.LongLength ?? 0;
        _status.Text = string.Format("{0}    —    {1}    —    {2} 字节    —    {3}{4}",
            _path, mode, len, _encoding.SelectedItem, dirty);
    }
}
