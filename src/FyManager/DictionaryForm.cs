using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 自定义字典管理：新增 / 编辑 / 删除 / 导入导出关键词表；永久免费，数量不限
public class DictionaryForm : Form
{
    readonly ListView _list;
    readonly Label _status;
    readonly Label _quota;

    public DictionaryForm()
    {
        Text = "自定义字典 - FY 工具箱";
        Width = 780;
        Height = 540;
        MinimumSize = new Size(640, 420);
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
            ColumnCount = 7,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int i = 0; i < 6; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _quota = UiKit.MakeLabel("", true);
        bar.Controls.Add(_quota, 0, 0);
        bar.Controls.Add(UiKit.MakeButton("新建", (_, _) => OnNew()), 1, 0);
        bar.Controls.Add(UiKit.MakeButton("编辑", (_, _) => OnEdit()), 2, 0);
        bar.Controls.Add(UiKit.MakeButton("删除", (_, _) => OnDelete()), 3, 0);
        bar.Controls.Add(UiKit.MakeButton("导入", (_, _) => OnImport()), 4, 0);
        bar.Controls.Add(UiKit.MakeButton("导出", (_, _) => OnExport()), 5, 0);
        bar.Controls.Add(UiKit.MakeButton("关闭", (_, _) => Close()), 6, 0);

        _list = UiKit.MakeList(
            ("字典名", 190, HorizontalAlignment.Left),
            ("关键词数", 76, HorizontalAlignment.Right),
            ("创建时间", 130, HorizontalAlignment.Left),
            ("关键词预览", 520, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.DoubleClick += (_, _) => OnEdit();

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "字典用于 DEX 工具的「字典批量搜索」：一次匹配多个关键词。",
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

        DictionaryService.Changed += RefreshList;
        FormClosed += (_, _) => DictionaryService.Changed -= RefreshList;
        RefreshList();
    }

    void RefreshList()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var d in DictionaryService.Items)
            {
                var item = new ListViewItem(d.Name);
                item.SubItems.Add(d.Words.Count.ToString());
                item.SubItems.Add(d.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                item.SubItems.Add(string.Join(" / ", d.Words.Take(12)) + (d.Words.Count > 12 ? " …" : ""));
                item.Tag = d;
                _list.Items.Add(item);
            }
            if (DictionaryService.Items.Count == 0)
            {
                var item = new ListViewItem("（还没有字典，点击「新建」添加）");
                for (int i = 1; i < 4; i++) item.SubItems.Add("—");
                item.ForeColor = UiKit.TextDim;
                _list.Items.Add(item);
            }
        }
        finally { _list.EndUpdate(); }

        _quota.Text = "字典数量：" + DictionaryService.Count + "（永久免费，不限数量）";
        _status.Text = "字典用于 DEX 工具的「字典批量搜索」：一次匹配多个关键词，数量不限。";
    }

    SearchDictionary Selected()
    {
        if (_list.SelectedItems.Count == 0) return null;
        return _list.SelectedItems[0].Tag as SearchDictionary;
    }

    void OnNew()
    {
        var dict = EditDialog(new SearchDictionary { Name = "新字典 " + (DictionaryService.Count + 1) }, true);
        if (dict == null) return;
        string msg;
        bool ok = DictionaryService.Add(dict, out msg);
        RefreshList();
        UiKit.Info(this, msg, ok ? "已保存" : "未保存");
    }

    void OnEdit()
    {
        var dict = Selected();
        if (dict == null) { UiKit.Warn(this, "请先选中一个字典。"); return; }
        var edited = EditDialog(new SearchDictionary { Name = dict.Name, Words = dict.Words.ToList() }, false);
        if (edited == null) return;
        dict.Name = edited.Name;
        dict.Words = edited.Words;
        string msg;
        DictionaryService.Update(dict, out msg);
        UiKit.Info(this, msg, "已保存");
        RefreshList();
    }

    void OnDelete()
    {
        var dict = Selected();
        if (dict == null) { UiKit.Warn(this, "请先选中一个字典。"); return; }
        if (!UiKit.Confirm(this, "删除字典「" + dict.Name + "」？", "删除字典")) return;
        string msg;
        DictionaryService.Remove(dict, out msg);
        RefreshList();
        UiKit.Info(this, msg, "已删除");
    }

    void OnImport()
    {
        using var ofd = new OpenFileDialog { Title = "导入关键词表", Filter = "文本文件 (*.txt;*.csv)|*.txt;*.csv|所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var words = DictionaryService.NormalizeWords(File.ReadAllLines(ofd.FileName, Encoding.UTF8));
            var name = Path.GetFileNameWithoutExtension(ofd.FileName);
            var dict = EditDialog(new SearchDictionary { Name = name, Words = words }, true);
            if (dict == null) return;
            string msg;
            var ok = DictionaryService.Add(dict, out msg);
            RefreshList();
            UiKit.Info(this, ok ? msg : msg, ok ? "导入完成" : "导入失败");
        }
        catch (Exception ex) { UiKit.Warn(this, "导入失败: " + ex.Message); }
    }

    void OnExport()
    {
        var dict = Selected();
        if (dict == null) { UiKit.Warn(this, "请先选中一个字典。"); return; }
        using var sfd = new SaveFileDialog { Title = "导出字典", FileName = dict.Name + ".txt", Filter = "文本文件 (*.txt)|*.txt" };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllLines(sfd.FileName, dict.Words, new UTF8Encoding(false));
            UiKit.Info(this, "已导出 " + dict.Words.Count + " 个关键词 → " + sfd.FileName, "导出完成");
        }
        catch (Exception ex) { UiKit.Warn(this, "导出失败: " + ex.Message); }
    }

    // 字典编辑对话框：名称 + 每行一个关键词
    SearchDictionary EditDialog(SearchDictionary seed, bool isNew)
    {
        using var dlg = new Form
        {
            Text = isNew ? "新建字典" : "编辑字典",
            Width = 560,
            Height = 500,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        };
        UiKit.Theme(dlg);

        var p = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(14, 12, 14, 10),
            BackColor = UiKit.Bg
        };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62f));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        p.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));

        var nameBox = UiKit.MakeInput(seed.Name);
        nameBox.Margin = new Padding(0, 3, 0, 3);
        var wordsBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = UiKit.MonoFont,
            Text = string.Join("\r\n", seed.Words),
            Margin = new Padding(0, 3, 0, 3)
        };

        p.Controls.Add(UiKit.MakeLabel("名称：", true), 0, 0);
        p.Controls.Add(nameBox, 1, 0);
        p.Controls.Add(UiKit.MakeLabel("关键词：", true), 0, 1);
        p.Controls.Add(wordsBox, 1, 1);
        var tip = UiKit.MakeLabel("每行一个关键词；空行与重复项会自动忽略。", true);
        p.SetColumnSpan(tip, 2);
        p.Controls.Add(tip, 0, 2);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        SearchDictionary result = null;
        bar.Controls.Add(UiKit.FlatButton("取消", (_, _) => dlg.Close(), 88));
        bar.Controls.Add(UiKit.FlatButton("保存", (_, _) =>
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0) { UiKit.Warn(dlg, "字典名不能为空。"); return; }
            result = new SearchDictionary
            {
                Name = name,
                Words = DictionaryService.NormalizeWords(wordsBox.Lines),
                CreatedUtc = seed.CreatedUtc,
                UpdatedUtc = DateTime.UtcNow
            };
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        }, 88));
        p.SetColumnSpan(bar, 2);
        p.Controls.Add(bar, 0, 3);

        dlg.Controls.Add(p);
        dlg.ShowDialog(this);
        return dlg.DialogResult == DialogResult.OK ? result : null;
    }
}
