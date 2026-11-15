using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FyManager;

// 自定义图标管理：为文件 / 文件夹 / 指定扩展名设置图标字符与标记色（永久免费）
public class IconStudioForm : Form
{
    readonly ListView _list;
    readonly Label _status;
    readonly Label _quota;
    readonly string _currentDir;

    public IconStudioForm(string currentDir = null)
    {
        _currentDir = currentDir;
        Text = "自定义图标 - FY 工具箱";
        Width = 780;
        Height = 520;
        MinimumSize = new Size(640, 400);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int i = 0; i < 5; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _quota = UiKit.MakeLabel("", true);
        bar.Controls.Add(_quota, 0, 0);
        bar.Controls.Add(UiKit.MakeButton("添加", (_, _) => OnAdd()), 1, 0);
        bar.Controls.Add(UiKit.MakeButton("编辑", (_, _) => OnEdit()), 2, 0);
        bar.Controls.Add(UiKit.MakeButton("删除", (_, _) => OnDelete()), 3, 0);
        bar.Controls.Add(UiKit.MakeButton("刷新", (_, _) => RefreshList()), 4, 0);
        bar.Controls.Add(UiKit.MakeButton("关闭", (_, _) => Close()), 5, 0);

        _list = UiKit.MakeList(
            ("生效图标", 90, HorizontalAlignment.Left),
            ("目标（路径或 *.扩展名）", 520, HorizontalAlignment.Left),
            ("颜色", 100, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.DoubleClick += (_, _) => OnEdit();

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
        root.Controls.Add(_list, 0, 1);
        root.Controls.Add(_status, 0, 2);
        Controls.Add(root);

        IconService.Changed += RefreshList;
        FormClosed += (_, _) => IconService.Changed -= RefreshList;
        RefreshList();
    }

    void RefreshList()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var o in IconService.Items)
            {
                var item = new ListViewItem(string.IsNullOrEmpty(o.Glyph) ? "（无）" : o.Glyph);
                item.SubItems.Add(o.Target ?? "");
                item.SubItems.Add(ColorName(o.ColorHex));
                var color = IconService.ParseColor(o.ColorHex);
                if (color != null) item.ForeColor = color.Value;
                item.Tag = o;
                _list.Items.Add(item);
            }
            if (IconService.Items.Count == 0)
            {
                var item = new ListViewItem("（还没有自定义图标）");
                item.SubItems.Add("点击「添加」为文件、文件夹或扩展名指定图标");
                item.SubItems.Add("—");
                item.ForeColor = UiKit.TextDim;
                _list.Items.Add(item);
            }
        }
        finally { _list.EndUpdate(); }

        _quota.Text = "已配置 " + IconService.Items.Count + " 条（永久免费）";
        _status.Text = "图标字符会显示在主窗口文件列表的名称前；扩展名通配写成 *.apk，数量不限。" +
                       (_currentDir != null ? "    当前目录：" + _currentDir : "");
    }

    static string ColorName(string hex)
    {
        var c = IconService.ParseColor(hex);
        if (c == null) return "默认";
        if (c.Value.R > 200 && c.Value.G > 150 && c.Value.B < 130) return "金色";
        if (c.Value.B > 180 && c.Value.R < 130) return "蓝色";
        if (c.Value.G > 160 && c.Value.R < 130) return "绿色";
        if (c.Value.R > 180 && c.Value.G < 130) return "红色";
        if (c.Value.R > 150 && c.Value.B > 180) return "紫色";
        return hex;
    }

    IconOverride Selected()
    {
        if (_list.SelectedItems.Count == 0) return null;
        return _list.SelectedItems[0].Tag as IconOverride;
    }

    void OnAdd()
    {
        var seed = new IconOverride { Target = _currentDir != null ? _currentDir + "\\" : "", Glyph = "★" };
        var item = EditDialog(seed, true);
        if (item == null) return;
        IconService.Upsert(item);
        RefreshList();
        _status.Text = "已添加图标：" + item.Glyph + "  →  " + item.Target;
    }

    void OnEdit()
    {
        var sel = Selected();
        if (sel == null) { UiKit.Warn(this, "请先选中一条配置。"); return; }
        var edited = EditDialog(new IconOverride { Target = sel.Target, Glyph = sel.Glyph, ColorHex = sel.ColorHex }, false);
        if (edited == null) return;
        sel.Target = edited.Target;
        sel.Glyph = edited.Glyph;
        sel.ColorHex = edited.ColorHex;
        IconService.Save();
        RefreshList();
    }

    void OnDelete()
    {
        var sel = Selected();
        if (sel == null) { UiKit.Warn(this, "请先选中一条配置。"); return; }
        if (!UiKit.Confirm(this, "删除该图标配置？\r\n" + sel.Target, "删除图标")) return;
        IconService.Remove(sel);
        RefreshList();
    }

    IconOverride EditDialog(IconOverride seed, bool isNew)
    {
        using var dlg = new Form
        {
            Text = isNew ? "添加自定义图标" : "编辑自定义图标",
            Width = 560,
            Height = 320,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        };
        UiKit.Theme(dlg);

        var p = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 5,
            Padding = new Padding(14, 12, 14, 10),
            BackColor = UiKit.Bg
        };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66f));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        p.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));

        var target = UiKit.MakeInput(seed.Target ?? "");
        target.Margin = new Padding(0, 3, 6, 3);
        var glyph = UiKit.MakeInput(seed.Glyph ?? "★");
        glyph.Margin = new Padding(0, 3, 6, 3);
        glyph.MaxLength = 2;

        var color = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        color.Items.AddRange(new object[] { "金色 #FFC45C", "蓝色 #70BAFF", "绿色 #57D9A3", "红色 #FF7B7B", "紫色 #B58CFF", "默认 #FFFFFF" });
        string[] hexes = { "#FFC45C", "#70BAFF", "#57D9A3", "#FF7B7B", "#B58CFF", "#FFFFFF" };
        int idx = Array.FindIndex(hexes, h => string.Equals(h, (seed.ColorHex ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        color.SelectedIndex = idx >= 0 ? idx : 0;

        p.Controls.Add(UiKit.MakeLabel("目标：", true), 0, 0);
        p.Controls.Add(target, 1, 0);
        var browseFile = UiKit.MakeButton("选择文件", (_, _) =>
        {
            using var ofd = new OpenFileDialog { Title = "选择要设置图标的文件" };
            if (ofd.ShowDialog(dlg) == DialogResult.OK) target.Text = ofd.FileName;
        });
        p.Controls.Add(browseFile, 2, 0);

        p.Controls.Add(UiKit.MakeLabel("图标字符：", true), 0, 1);
        p.Controls.Add(glyph, 1, 1);
        p.Controls.Add(UiKit.MakeButton("选择文件夹", (_, _) =>
        {
            using var fbd = new FolderBrowserDialog { Description = "选择要设置图标的文件夹" };
            if (fbd.ShowDialog(dlg) == DialogResult.OK) target.Text = fbd.SelectedPath;
        }), 2, 1);

        p.Controls.Add(UiKit.MakeLabel("标记颜色：", true), 0, 2);
        p.Controls.Add(color, 1, 2);

        var tip = UiKit.MakeLabel("目标可写绝对路径，也可写 *.apk / *.dex 这类扩展名通配；图标字符建议用单个符号。", true);
        p.SetColumnSpan(tip, 3);
        p.Controls.Add(tip, 0, 3);

        IconOverride result = null;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        bar.Controls.Add(UiKit.FlatButton("取消", (_, _) => dlg.Close(), 88));
        bar.Controls.Add(UiKit.FlatButton("保存", (_, _) =>
        {
            string t = target.Text.Trim();
            string g = glyph.Text.Trim();
            if (t.Length == 0) { UiKit.Warn(dlg, "请填写目标路径或 *.扩展名。"); return; }
            if (g.Length == 0) { UiKit.Warn(dlg, "请填写一个图标字符。"); return; }
            if (g.Length > 2) { UiKit.Warn(dlg, "图标字符请控制在 1~2 个字符。"); return; }
            result = new IconOverride { Target = t, Glyph = g, ColorHex = hexes[Math.Max(0, color.SelectedIndex)] };
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        }, 88));
        p.SetColumnSpan(bar, 3);
        p.Controls.Add(bar, 0, 4);

        dlg.Controls.Add(p);
        dlg.ShowDialog(this);
        return dlg.DialogResult == DialogResult.OK ? result : null;
    }
}
