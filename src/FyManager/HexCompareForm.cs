using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// Hex 对比器：逐字节比较两个文件，定位差异块、跳转预览、导出对比报告。全部功能免费。
public class HexCompareForm : Form
{
    const int WindowBytes = 4096;       // 预览窗口大小
    const int MaxBlocks = 20000;        // 差异块上限，避免超大文件卡死
    const long MaxFileBytes = 128L * 1024 * 1024;

    readonly TextBox _pathA;
    readonly TextBox _pathB;
    readonly ListView _diffList;
    readonly RichTextBox _viewA;
    readonly RichTextBox _viewB;
    readonly Label _status;

    byte[] _a;
    byte[] _b;
    readonly List<ByteDiff> _blocks = new();
    long _center;
    bool _syncing;

    sealed class ByteDiff
    {
        public long Offset;
        public int Length;
        public string BytesA = "";
        public string BytesB = "";
        public string Kind = "";
    }

    public HexCompareForm(string leftPath = null, string rightPath = null)
    {
        Text = "Hex 对比器 - FY 工具箱";
        Width = 1100;
        Height = 740;
        MinimumSize = new Size(860, 560);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        _pathA = UiKit.MakeInput(leftPath ?? "");
        _pathB = UiKit.MakeInput(rightPath ?? "");
        _pathA.ReadOnly = true;
        _pathB.ReadOnly = true;

        root.Controls.Add(PathRow("文件 A:", _pathA, () => Pick(true), 0), 0, 0);
        root.Controls.Add(PathRow("文件 B:", _pathB, () => Pick(false), 1), 0, 1);

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int i = 0; i < 7; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        bar.Controls.Add(UiKit.MakeLabel("差异列表：单击差异块可跳转预览", true), 0, 0);
        bar.Controls.Add(UiKit.MakeButton("开始对比", (_, _) => Compare()), 1, 0);
        bar.Controls.Add(UiKit.MakeButton("上一处", (_, _) => Jump(-1)), 2, 0);
        bar.Controls.Add(UiKit.MakeButton("下一处", (_, _) => Jump(1)), 3, 0);
        bar.Controls.Add(UiKit.MakeButton("复制摘要", (_, _) => CopySummary()), 4, 0);
        bar.Controls.Add(UiKit.MakeButton("保存报告", (_, _) => SaveReport()), 5, 0);
        bar.Controls.Add(UiKit.MakeButton("关闭", (_, _) => Close()), 6, 0);
        root.Controls.Add(bar, 0, 2);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 4,
            SplitterDistance = 210,
            BackColor = UiKit.Line,
            Margin = Padding.Empty
        };
        _diffList = UiKit.MakeList(
            ("偏移", 104, HorizontalAlignment.Left),
            ("长度", 56, HorizontalAlignment.Right),
            ("文件 A", 300, HorizontalAlignment.Left),
            ("文件 B", 300, HorizontalAlignment.Left),
            ("说明", 120, HorizontalAlignment.Left));
        _diffList.MultiSelect = false;
        _diffList.SelectedIndexChanged += (_, _) =>
        {
            if (_diffList.SelectedItems.Count == 0) return;
            if (_diffList.SelectedItems[0].Tag is ByteDiff d)
            {
                _center = d.Offset;
                RenderWindow();
            }
        };
        split.Panel1.Controls.Add(_diffList);

        var preview = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty
        };
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var headA = UiKit.MakeLabel("文件 A（偏移 —）", true);
        var headB = UiKit.MakeLabel("文件 B（偏移 —）", true);
        headA.BackColor = UiKit.Bar;
        headB.BackColor = UiKit.Bar;
        preview.Controls.Add(headA, 0, 0);
        preview.Controls.Add(headB, 1, 0);

        _viewA = MakeHexView();
        _viewB = MakeHexView();
        _viewA.VScroll += (_, _) => SyncScroll(_viewA, _viewB);
        _viewB.VScroll += (_, _) => SyncScroll(_viewB, _viewA);
        preview.Controls.Add(_viewA, 0, 1);
        preview.Controls.Add(_viewB, 1, 1);
        split.Panel2.Controls.Add(preview);
        root.Controls.Add(split, 0, 3);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "选择两个文件后点击「开始对比」。对比、跳转与保存报告全部免费。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };
        root.Controls.Add(_status, 0, 4);

        Controls.Add(root);

        if (!string.IsNullOrEmpty(leftPath) && File.Exists(leftPath)) LoadSide(true);
        if (!string.IsNullOrEmpty(rightPath) && File.Exists(rightPath)) LoadSide(false);
    }

    static RichTextBox MakeHexView()
    {
        var box = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.BgDark,
            ForeColor = Color.FromArgb(196, 196, 200),
            Font = UiKit.MonoFont,
            Margin = Padding.Empty
        };
        return box;
    }

    Panel PathRow(string title, TextBox box, Action onPick, int index)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row.Controls.Add(UiKit.MakeLabel(title, true), 0, 0);
        row.Controls.Add(box, 1, 0);
        row.Controls.Add(UiKit.MakeButton("打开…", (_, _) => onPick()), 2, 0);
        row.Controls.Add(UiKit.MakeButton("重新加载", (_, _) => LoadSide(index == 0)), 3, 0);
        return row;
    }

    void Pick(bool first)
    {
        using var ofd = new OpenFileDialog { Title = first ? "选择文件 A" : "选择文件 B", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        if (first) _pathA.Text = ofd.FileName; else _pathB.Text = ofd.FileName;
        LoadSide(first);
        if (_a != null && _b != null) Compare();
    }

    void LoadSide(bool first)
    {
        string path = first ? _pathA.Text : _pathB.Text;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                if (first) _a = null; else _b = null;
                return;
            }
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes)
            {
                UiKit.Warn(this, "文件超过 " + UiKit.SizeText(MaxFileBytes) + "，Hex 对比器暂不支持。" +
                                 "\r\n可先用「提取字符串」或分段切割后再对比。", "文件过大");
                return;
            }
            byte[] data = File.ReadAllBytes(path);
            if (first) _a = data; else _b = data;
            _status.Text = (first ? "A" : "B") + "：" + path + "  —  " + UiKit.SizeText(data.LongLength);
        }
        catch (Exception ex) { UiKit.Warn(this, "读取失败: " + ex.Message); }
    }

    void Compare()
    {
        _blocks.Clear();
        _diffList.Items.Clear();
        _viewA.Clear();
        _viewB.Clear();

        if (_a == null || _b == null)
        {
            UiKit.Warn(this, "请先选择两个文件。");
            return;
        }

        long min = Math.Min(_a.LongLength, _b.LongLength);
        long diffBytes = 0;
        long i = 0;
        bool truncated = false;
        while (i < min)
        {
            if (_a[i] == _b[i]) { i++; continue; }
            long start = i;
            while (i < min && _a[i] != _b[i]) i++;
            diffBytes += i - start;
            if (_blocks.Count >= MaxBlocks) { truncated = true; break; }
            _blocks.Add(MakeBlock(start, (int)(i - start), "字节不同"));
        }

        if (_a.LongLength != _b.LongLength)
        {
            long extraStart = min;
            long extraLen = Math.Abs(_a.LongLength - _b.LongLength);
            if (_blocks.Count < MaxBlocks)
                _blocks.Add(MakeBlock(extraStart, (int)Math.Min(extraLen, 4096),
                    _a.LongLength > _b.LongLength ? "A 多出 " + extraLen + " 字节" : "B 多出 " + extraLen + " 字节"));
            else truncated = true;
        }

        foreach (var d in _blocks)
        {
            var item = new ListViewItem(d.Offset.ToString("X8"));
            item.SubItems.Add(d.Length.ToString());
            item.SubItems.Add(d.BytesA);
            item.SubItems.Add(d.BytesB);
            item.SubItems.Add(d.Kind);
            item.Tag = d;
            _diffList.Items.Add(item);
        }

        _status.Text = string.Format(
            "A: {0} / B: {1}    —    差异块 {2} 处，差异字节 {3} 个{4}{5}",
            UiKit.SizeText(_a.LongLength), UiKit.SizeText(_b.LongLength), _blocks.Count, diffBytes,
            _a.LongLength == _b.LongLength ? "" : "，两文件长度不同",
            truncated ? "（差异块过多，仅列出前 " + MaxBlocks + " 处）" : "");

        if (_blocks.Count > 0)
        {
            _diffList.Items[0].Selected = true;
            _center = _blocks[0].Offset;
        }
        else
        {
            _center = 0;
        }
        RenderWindow();
    }

    ByteDiff MakeBlock(long offset, int length, string kind)
    {
        const int Show = 16;
        var sbA = new StringBuilder();
        var sbB = new StringBuilder();
        for (int k = 0; k < Math.Min(length, Show); k++)
        {
            long p = offset + k;
            sbA.Append(p < _a.LongLength ? _a[p].ToString("X2") + " " : "—— ");
            sbB.Append(p < _b.LongLength ? _b[p].ToString("X2") + " " : "—— ");
        }
        if (length > Show) { sbA.Append("…"); sbB.Append("…"); }
        return new ByteDiff { Offset = offset, Length = length, BytesA = sbA.ToString().TrimEnd(), BytesB = sbB.ToString().TrimEnd(), Kind = kind };
    }

    void Jump(int delta)
    {
        if (_blocks.Count == 0) return;
        int idx = _diffList.SelectedIndices.Count > 0 ? _diffList.SelectedIndices[0] : 0;
        idx = Math.Max(0, Math.Min(_blocks.Count - 1, idx + delta));
        _diffList.Items[idx].Selected = true;
        _diffList.EnsureVisible(idx);
        _center = _blocks[idx].Offset;
        RenderWindow();
    }

    void RenderWindow()
    {
        int lineBytes = 16;
        long start = Math.Max(0, ((_center - WindowBytes / 2) / lineBytes) * lineBytes);
        int maxLines = (WindowBytes / lineBytes) + 16;
        RenderSide(_viewA, _a, start, maxLines, true);
        RenderSide(_viewB, _b, start, maxLines, false);
    }

    void RenderSide(RichTextBox box, byte[] data, long start, int maxLines, bool isA)
    {
        box.SuspendLayout();
        box.Clear();
        if (data == null)
        {
            box.Text = "（未加载文件）";
            box.ResumeLayout();
            return;
        }
        var sb = new StringBuilder();
        var diffSpans = new List<(int Start, int Length)>();
        long end = Math.Min(data.LongLength, start + (long)maxLines * 16);
        for (long off = start; off < end; off += 16)
        {
            int lineStart = sb.Length;
            sb.Append(off.ToString("X8")).Append("  ");
            var ascii = new StringBuilder();
            bool lineHasDiff = false;
            for (int j = 0; j < 16; j++)
            {
                long pos = off + j;
                if (pos < data.LongLength)
                {
                    byte bval = data[pos];
                    sb.Append(bval.ToString("X2")).Append(' ');
                    ascii.Append(bval >= 0x20 && bval < 0x7F ? (char)bval : '.');
                    bool hasOther = isA ? (_b != null && pos < _b.LongLength) : (_a != null && pos < _a.LongLength);
                    byte other = isA
                        ? (hasOther ? _b[pos] : (byte)0xFF)
                        : (hasOther ? _a[pos] : (byte)0xFF);
                    if (!hasOther || other != bval) lineHasDiff = true;
                }
                else
                {
                    sb.Append("   ");
                    ascii.Append(' ');
                }
                if (j == 7) sb.Append(' ');
            }
            sb.Append(" |").Append(ascii).Append("|\r\n");
            if (lineHasDiff) diffSpans.Add((lineStart + 10, 16 * 3 + 2));
        }
        box.Text = sb.ToString();
        // 标出有差异的字节段
        foreach (var span in diffSpans)
        {
            if (span.Start < 0 || span.Start >= box.TextLength) continue;
            int len = Math.Min(span.Length, box.TextLength - span.Start);
            box.Select(span.Start, len);
            box.SelectionColor = Color.FromArgb(255, 145, 120);
        }
        box.Select(0, 0);
        box.SelectionColor = Color.FromArgb(196, 196, 200);
        box.ResumeLayout();
    }

    void SyncScroll(RichTextBox from, RichTextBox to)
    {
        if (_syncing || from.TextLength == 0 || to.TextLength == 0) return;
        _syncing = true;
        try
        {
            // 取源视图左上角对应的字符位置，把目标视图滚到同一行
            int pos = from.GetCharIndexFromPosition(new Point(1, 1));
            to.Select(Math.Min(pos, to.TextLength - 1), 0);
            to.ScrollToCaret();
        }
        catch { }
        finally { _syncing = false; }
    }

    void CopySummary()
    {
        if (_blocks.Count == 0) { UiKit.Warn(this, "暂无差异可复制，请先对比。"); return; }
        var text = BuildReport();
        try { Clipboard.SetText(text); _status.Text = "已复制差异摘要到剪贴板。"; }
        catch (Exception ex) { UiKit.Warn(this, "复制失败: " + ex.Message); }
    }

    string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FY 工具箱 · Hex 对比报告");
        sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("文件 A：" + _pathA.Text + (_a != null ? "  (" + _a.LongLength + " 字节)" : ""));
        sb.AppendLine("文件 B：" + _pathB.Text + (_b != null ? "  (" + _b.LongLength + " 字节)" : ""));
        sb.AppendLine("差异块：" + _blocks.Count + " 处");
        sb.AppendLine();
        sb.AppendLine("偏移        长度    文件A                             文件B                             说明");
        foreach (var d in _blocks)
            sb.AppendLine(d.Offset.ToString("X8") + "    " + d.Length.ToString().PadRight(7) +
                          (d.BytesA + new string(' ', 34)).Substring(0, 34) +
                          (d.BytesB + new string(' ', 34)).Substring(0, 34) + d.Kind);
        return sb.ToString();
    }

    void SaveReport()
    {
        if (_blocks.Count == 0 && _a != null && _b != null) Compare();
        if (_blocks.Count == 0) { UiKit.Warn(this, "没有差异，仍可保存一份「完全相同」报告。"); }
        using var sfd = new SaveFileDialog
        {
            Title = "保存对比报告",
            FileName = "hex-compare-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
            Filter = "文本报告 (*.txt)|*.txt|CSV (*.csv)|*.csv"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(sfd.FileName, BuildReport(), new UTF8Encoding(false));
            _status.Text = "已保存对比报告 → " + sfd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "保存失败: " + ex.Message); }
    }
}
