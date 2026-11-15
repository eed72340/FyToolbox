#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FyManager;

// 直接改 resources.arsc 里的字符串资源：不经过 aapt2，资源混淆包也能改。
public sealed class ArscEditorForm : Form
{
    readonly string _apk;
    ArscTable? _table;
    readonly ListView _list;
    readonly TextBox _filter;
    readonly Label _status;
    readonly Dictionary<ArscEntry, string> _edits = new();
    int _shown;

    public ArscEditorForm(string apkPath)
    {
        _apk = apkPath;
        Text = "资源字符串（ARSC 二进制）— " + Path.GetFileName(apkPath);
        Width = 1080;
        Height = 700;
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 7, 8, 5),
            WrapContents = false,
            AutoScroll = true
        };
        _filter = UiKit.MakeInput();
        _filter.Width = 260;
        _filter.PlaceholderText = "过滤：类型 / 键 / 值";
        _filter.TextChanged += (_, _) => Fill();
        top.Controls.Add(_filter);
        top.Controls.Add(UiKit.FlatButton("编辑选中值", (_, _) => EditSelected(), 104));
        top.Controls.Add(UiKit.FlatButton("保存并签名…", (_, _) => Save(), 112));
        top.Controls.Add(UiKit.FlatButton("重新载入", (_, _) => Reload(), 88));
        top.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        _list = UiKit.MakeList(("类型", 130, HorizontalAlignment.Left),
                               ("键", 260, HorizontalAlignment.Left),
                               ("值", 620, HorizontalAlignment.Left));
        _list.Dock = DockStyle.Fill;
        _list.DoubleClick += (_, _) => EditSelected();

        _status = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.Bar
        };

        Controls.Add(_list);
        Controls.Add(top);
        Controls.Add(_status);
        Shown += (_, _) => Reload();
    }

    // 无界面自检：验证表单构造、arsc 载入与列表填充是否正常（供命令行冒烟使用）
    public string SelfTest()
    {
        try
        {
            _table = ArscTable.Load(ArscRepack.ReadArsc(_apk));
            Fill();
            return $"OK 包名={_table.PackageName} 池={_table.OriginalCount} 条目={_table.Entries.Count} 列表={_list.Items.Count}";
        }
        catch (Exception ex)
        {
            return "ERR " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    void Reload()
    {
        try
        {
            Cursor = Cursors.WaitCursor;
            _edits.Clear();
            _table = ArscTable.Load(ArscRepack.ReadArsc(_apk));
            Fill();
            _status.Text = $"包名 {_table.PackageName} · 字符串池 {_table.OriginalCount} 条 · 可编辑字符串资源 {_table.Entries.Count} 条";
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "读取 resources.arsc 失败：" + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    void Fill()
    {
        if (_table == null) return;
        string q = _filter.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        _shown = 0;
        foreach (var e in _table.Entries)
        {
            if (q.Length > 0)
            {
                bool hit = e.TypeName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || e.KeyName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || e.Value.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (!hit) continue;
            }
            if (_shown >= 60000) break;
            _edits.TryGetValue(e, out string? changed);
            var item = new ListViewItem(e.TypeName);
            item.SubItems.Add(e.KeyName);
            item.SubItems.Add(changed ?? e.Value);
            item.Tag = e;
            if (changed != null) item.ForeColor = Color.FromArgb(120, 200, 255);
            _list.Items.Add(item);
            _shown++;
        }
        _list.EndUpdate();
    }

    void EditSelected()
    {
        if (_list.SelectedItems.Count == 0) { UiKit.Warn(this, "先选中一条字符串资源"); return; }
        if (_list.SelectedItems[0].Tag is not ArscEntry e) return;
        string cur = _edits.TryGetValue(e, out string? v) ? v : e.Value;
        string? input = UiKit.Ask(this, "修改字符串资源", e.TypeName + "/" + e.KeyName + "（当前值：" + cur + "）", cur);
        if (input == null) return;
        if (input == e.Value) _edits.Remove(e);
        else _edits[e] = input;
        Fill();
    }

    void Save()
    {
        if (_table == null) return;
        if (_edits.Count == 0) { UiKit.Warn(this, "还没有修改任何字符串"); return; }

        string dir = Path.GetDirectoryName(_apk) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(_apk);
        string outApk = Path.Combine(dir, baseName + "-rsc-signed.apk");

        try
        {
            Cursor = Cursors.WaitCursor;
            byte[] arsc = _table.Apply(_edits.Select(kv => (kv.Key, kv.Value)).ToList());
            string temp = Path.Combine(Path.GetTempPath(), "fymanager-arsc-" + Guid.NewGuid().ToString("N") + ".apk");
            ArscRepack.Repack(_apk, arsc, temp);

            if (File.Exists(outApk))
            {
                string bak = outApk + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(outApk, bak);
            }
            var r = JarSigner.SignApk(temp, outApk);
            try { File.Delete(temp); } catch { }
            _status.Text = "已保存：" + outApk + " · 指纹 " + r.Thumbprint.Substring(0, 16) + "…";
            UiKit.Info(this, "已改 " + _edits.Count + " 条字符串并签名：\n" + outApk
                + "\n\n注意：用的是 apksigner 调试密钥，装到手机上需先卸载原版。");
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "保存失败：" + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }
}
