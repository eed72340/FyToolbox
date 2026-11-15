using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FyManager;

// 统一深色主题与常用控件工厂，新窗口复用，避免每个窗体重复抄一份配色/自绘代码。
public static class UiKit
{
    public static readonly Color Bg = Color.FromArgb(38, 38, 42);
    public static readonly Color BgDark = Color.FromArgb(30, 30, 34);
    public static readonly Color Bar = Color.FromArgb(45, 45, 48);
    public static readonly Color RowAlt = Color.FromArgb(33, 33, 37);
    public static readonly Color Sel = Color.FromArgb(0, 120, 110);
    public static readonly Color Text = Color.White;
    public static readonly Color TextDim = Color.FromArgb(178, 178, 190);
    public static readonly Color Dir = Color.FromArgb(112, 186, 255);
    public static readonly Color Line = Color.FromArgb(62, 62, 68);
    public static readonly Color InputBg = Color.FromArgb(56, 56, 62);
    public static readonly Color BtnBg = Color.FromArgb(60, 60, 66);

    public static readonly Font UiFont = new("Segoe UI", 9f);
    public static readonly Font MonoFont = new("Consolas", 9.5f);

    public static void Theme(Form form)
    {
        form.BackColor = Bg;
        form.ForeColor = Text;
        form.Font = UiFont;
    }

    public static Button MakeButton(string text, EventHandler onClick)
    {
        var btn = new Button
        {
            Text = text,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = BtnBg,
            ForeColor = Text,
            UseVisualStyleBackColor = false,
            Margin = new Padding(4, 0, 0, 0),
            TabStop = false
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = Sel;
        btn.Click += onClick;
        return btn;
    }

    public static Button FlatButton(string text, EventHandler onClick, int width = 96)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = 26,
            FlatStyle = FlatStyle.Flat,
            BackColor = BtnBg,
            ForeColor = Text,
            UseVisualStyleBackColor = false,
            Margin = new Padding(4, 0, 0, 0),
            TabStop = false
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = Sel;
        btn.Click += onClick;
        return btn;
    }

    public static TextBox MakeInput(string text = "")
    {
        return new TextBox
        {
            Text = text,
            Dock = DockStyle.Fill,
            BackColor = InputBg,
            ForeColor = Text,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 3, 6, 3)
        };
    }

    public static Label MakeLabel(string text, bool dim = false)
    {
        return new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            ForeColor = dim ? TextDim : Text,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
            AutoEllipsis = true
        };
    }

    public static RichTextBox MakeOutput()
    {
        return new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = BgDark,
            ForeColor = Color.FromArgb(196, 196, 200),
            Font = MonoFont,
            Margin = Padding.Empty
        };
    }

    public static ListView MakeList(params (string Text, int Width, HorizontalAlignment Align)[] columns)
    {
        var lv = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            OwnerDraw = true,
            MultiSelect = true,
            ShowItemToolTips = true,
            BorderStyle = BorderStyle.None,
            BackColor = Bg,
            ForeColor = Text,
            Font = UiFont,
            Margin = Padding.Empty,
            GridLines = false
        };
        foreach (var c in columns)
            lv.Columns.Add(c.Text, c.Width, c.Align);

        lv.DrawColumnHeader += (_, e) =>
        {
            using (var b = new SolidBrush(Bar)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var pen = new Pen(Line))
            {
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
            var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, rect, Color.FromArgb(228, 228, 236), flags);
        };
        lv.DrawItem += (_, e) =>
        {
            Color bg = e.Item.Selected ? Sel : (e.ItemIndex % 2 == 0 ? Bg : RowAlt);
            using var b = new SolidBrush(bg);
            e.Graphics.FillRectangle(b, e.Bounds);
        };
        lv.DrawSubItem += (_, e) =>
        {
            Color bg = e.Item.Selected ? Sel : (e.ItemIndex % 2 == 0 ? Bg : RowAlt);
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
            var rect = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 10), e.Bounds.Height);
            Color fg = e.Item.Selected ? Color.White : (e.Item.ForeColor.IsEmpty ? Text : e.Item.ForeColor);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, rect, fg, flags);
        };
        return lv;
    }

    public static string SizeText(long size)
    {
        if (size < 0) return "—";
        if (size < 1024) return size + " B";
        if (size < 1024 * 1024) return (size / 1024.0).ToString("F1") + " KB";
        if (size < 1024L * 1024 * 1024) return (size / 1024.0 / 1024.0).ToString("F2") + " MB";
        return (size / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
    }

    public static void Info(IWin32Window owner, string text, string title = "提示")
    {
        MessageBox.Show(owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static void Warn(IWin32Window owner, string text, string title = "提示")
    {
        MessageBox.Show(owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    public static bool Confirm(IWin32Window owner, string text, string title = "确认")
    {
        return MessageBox.Show(owner, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    public static string Ask(IWin32Window owner, string title, string prompt, string defaultValue = "")
    {
        using var dlg = new InputBoxDialog(title, prompt, defaultValue);
        return dlg.ShowDialog(owner) == DialogResult.OK ? (dlg.Result ?? "").Trim() : null;
    }

    // 十六进制 dump（带 ascii 侧栏），用于各窗口的二进制预览
    public static string HexDump(byte[] data, long offset, int maxBytes)
    {
        var sb = new System.Text.StringBuilder();
        long end = Math.Min(data.LongLength, offset + maxBytes);
        for (long off = offset; off < end; off += 16)
        {
            var hexPart = new System.Text.StringBuilder(64);
            var ascii = new System.Text.StringBuilder(16);
            for (int j = 0; j < 16; j++)
            {
                long pos = off + j;
                if (pos >= 0 && pos < data.LongLength)
                {
                    byte b = data[pos];
                    hexPart.Append(b.ToString("X2")).Append(' ');
                    ascii.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else
                {
                    hexPart.Append("   ");
                    ascii.Append(' ');
                }
                if (j == 7) hexPart.Append(' ');
            }
            sb.AppendLine(off.ToString("X8") + "  " + hexPart + " |" + ascii + "|");
        }
        return sb.ToString();
    }

    // 判断是否二进制：前 8KB 出现 NUL 即视为二进制
    public static bool LooksBinary(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            byte[] buf = new byte[8192];
            int n = fs.Read(buf, 0, buf.Length);
            for (int i = 0; i < n; i++)
                if (buf[i] == 0) return true;
            return false;
        }
        catch { return true; }
    }
}
