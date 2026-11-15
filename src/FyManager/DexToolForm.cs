using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 高级 DEX 工具：解析 dex 头、字符串/类型/原型/字段/方法/类，支持从 APK 内选择 classes*.dex。
public class DexToolForm : Form
{
    private const int DisplayCap = 20000;

    private readonly TextBox _pathBox;
    private readonly ComboBox _dexCombo;
    private readonly TextBox _search;
    private readonly ComboBox _searchMode;
    private readonly ComboBox _dictCombo;
    private readonly TabControl _tabs;
    private readonly Dictionary<TabPage, (ListView List, List<string> Data)> _tabData = new();
    private readonly RichTextBox _overview;
    private readonly Label _status;
    private readonly TabPage _codePage;
    private readonly ListView _codeList;
    private readonly List<string> _codeData = new();

    private DexToolDexData _dex;
    private string _apkPath;
    private List<string> _dexEntries = new();

    public DexToolForm(string path = null)
    {
        Text = "高级 DEX 工具";
        Width = 1060;
        Height = 720;
        MinimumSize = new Size(800, 520);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _pathBox = UiKit.MakeInput();
        _pathBox.ReadOnly = true;
        _dexCombo = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _dexCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_dexCombo.SelectedIndex >= 0 && _dexEntries.Count > 0)
                LoadDexEntry(_dexEntries[_dexCombo.SelectedIndex]);
        };

        row1.Controls.Add(UiKit.MakeLabel("文件:", true), 0, 0);
        row1.Controls.Add(_pathBox, 1, 0);
        row1.Controls.Add(UiKit.MakeButton("打开…", (_, _) => PickFile()), 2, 0);
        row1.Controls.Add(UiKit.MakeLabel("dex:", true), 3, 0);
        row1.Controls.Add(_dexCombo, 4, 0);
        row1.Controls.Add(UiKit.MakeButton("导出", (_, _) => Export()), 5, 0);

        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 3, 8, 5)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _search = UiKit.MakeInput();
        _search.TextChanged += (_, _) => { ApplyFilter(); if (CodeMode) RunCodeSearch(); };
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { _search.Clear(); e.Handled = true; }
        };

        // 搜索类型：名称过滤（类/方法/字段/字符串/类型）/ 代码搜索（指令级，永久免费）
        _searchMode = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _searchMode.Items.AddRange(new object[] { "名称过滤", "代码搜索" });
        _searchMode.SelectedIndex = 0;
        _searchMode.SelectedIndexChanged += (_, _) => OnSearchModeChanged();

        // 字典：把一组关键词一次性代入搜索
        _dictCombo = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _dictCombo.SelectedIndexChanged += (_, _) => { ApplyFilter(); if (CodeMode) RunCodeSearch(); };
        DictionaryService.Changed += ReloadDictionaries;

        row2.Controls.Add(UiKit.MakeLabel("搜索:", true), 0, 0);
        row2.Controls.Add(_search, 1, 0);
        row2.Controls.Add(_searchMode, 2, 0);
        row2.Controls.Add(_dictCombo, 3, 0);
        row2.Controls.Add(UiKit.MakeButton("清空", (_, _) => _search.Clear()), 4, 0);
        row2.Controls.Add(UiKit.MakeButton("关闭", (_, _) => Close()), 5, 0);

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = UiKit.UiFont,
            Padding = new Point(10, 4),
            Margin = Padding.Empty
        };
        _overview = UiKit.MakeOutput();
        var overviewPage = new TabPage("概览") { BackColor = UiKit.Bg, Padding = Padding.Empty };
        overviewPage.Controls.Add(_overview);
        _tabs.TabPages.Add(overviewPage);

        AddTab("类");
        AddTab("方法");
        AddTab("字段");
        AddTab("字符串");
        AddTab("类型");

        _codePage = new TabPage("代码搜索") { BackColor = UiKit.Bg, Padding = Padding.Empty };
        _codeList = UiKit.MakeList(("命中（跨类 / 方法 / 字段 / 字符串）", 980, HorizontalAlignment.Left));
        _codePage.Controls.Add(_codeList);
        _tabs.TabPages.Add(_codePage);

        _tabs.SelectedIndexChanged += (_, _) => ApplyFilter();
        FormClosed += (_, _) => DictionaryService.Changed -= ReloadDictionaries;

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "支持 .dex 与 .apk（可切换 classes.dex / classes2.dex …）。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(_tabs, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            _pathBox.Text = path;
            LoadPath(path);
        }
        ReloadDictionaries();
    }

    bool CodeMode => _searchMode != null && _searchMode.SelectedIndex == 1;

    void OnSearchModeChanged()
    {
        if (CodeMode)
        {
            _tabs.SelectedTab = _codePage;
            RunCodeSearch();
        }
        else
        {
            ApplyFilter();
        }
    }

    void ReloadDictionaries()
    {
        if (_dictCombo == null) return;
        string keep = _dictCombo.SelectedItem as string;
        _dictCombo.Items.Clear();
        _dictCombo.Items.Add("（不使用字典）");
        foreach (var d in DictionaryService.Items) _dictCombo.Items.Add(d.Name);
        int idx = keep != null ? _dictCombo.Items.IndexOf(keep) : -1;
        _dictCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    // 当前搜索词集合：输入框 + 选中的字典
    List<string> CurrentTerms()
    {
        var terms = new List<string>();
        string q = (_search.Text ?? "").Trim();
        if (q.Length > 0) terms.Add(q);
        var dictName = _dictCombo?.SelectedIndex > 0 ? _dictCombo.SelectedItem as string : null;
        var dict = dictName != null ? DictionaryService.Find(dictName) : null;
        if (dict != null) terms.AddRange(dict.Words);
        return terms
            .Select(t => (t ?? "").Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    static bool MatchesAny(string line, List<string> terms)
    {
        foreach (string t in terms)
            if (line.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    // 代码搜索：名称层（类/方法/字段/字符串/类型）+ 指令层（code_item 里引用的常量/类型/字段/方法）
    void RunCodeSearch()
    {
        _codeData.Clear();
        _codeList.BeginUpdate();
        try
        {
            _codeList.Items.Clear();
            if (_dex == null)
            {
                _status.Text = "请先打开 dex 或 apk。";
                return;
            }
            var terms = CurrentTerms();
            if (terms.Count == 0)
            {
                _status.Text = "代码搜索：请输入关键词，或选择一个字典。";
                return;
            }

            var groups = new (string Label, List<string> Data)[]
            {
                ("类", _dex.Classes), ("方法", _dex.Methods), ("字段", _dex.Fields),
                ("字符串", _dex.Strings), ("类型", _dex.Types)
            };
            int total = 0;
            foreach (var g in groups)
            {
                foreach (string line in g.Data)
                {
                    if (total >= DisplayCap) break;
                    if (!MatchesAny(line, terms)) continue;
                    _codeData.Add("[" + g.Label + "] " + line);
                    total++;
                }
                if (total >= DisplayCap) break;
            }

            // 指令级索引：第一次搜索时建立（解析 class_data + code_item，按 opcode 长度遍历）
            if (!_dex.CodeIndexed)
            {
                _status.Text = "正在建立指令级索引（" + _dex.CodeMethods.Count + " 个方法）…";
                Application.DoEvents();
                DexParser.BuildCodeIndex(_dex);
            }

            // 把关键词映射到引用表下标，再反查引用了这些下标的方法
            var hitString = new HashSet<int>();
            var hitType = new HashSet<int>();
            var hitField = new HashSet<int>();
            var hitMethod = new HashSet<int>();
            foreach (string term in terms)
            {
                for (int i = 0; i < _dex.Strings.Count; i++)
                    if (_dex.Strings[i].IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) hitString.Add(i);
                for (int i = 0; i < _dex.Types.Count; i++)
                    if (_dex.Types[i].IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) hitType.Add(i);
                for (int i = 0; i < _dex.Fields.Count; i++)
                    if (_dex.Fields[i].IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) hitField.Add(i);
                for (int i = 0; i < _dex.Methods.Count; i++)
                    if (_dex.Methods[i].IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) hitMethod.Add(i);
            }

            int codeHits = 0;
            foreach (var cm in _dex.CodeMethods)
            {
                if (total >= DisplayCap) break;
                string what = null;
                foreach (int r in cm.Refs)
                {
                    int kind = r >> 28;
                    int idx = r & 0x0FFFFFFF;
                    if (kind == 1 && hitString.Contains(idx)) { what = "字符串"; break; }
                    if (kind == 2 && hitType.Contains(idx)) { what = "类型"; break; }
                    if (kind == 3 && hitField.Contains(idx)) { what = "字段"; break; }
                    if (kind == 4 && hitMethod.Contains(idx)) { what = "方法"; break; }
                }
                if (what == null && MatchesAny(cm.MethodName, terms)) what = "方法名";
                if (what == null) continue;
                _codeData.Add("[代码] " + cm.MethodName + "   ← " + what + "命中");
                codeHits++;
                total++;
            }

            foreach (string line in _codeData)
                _codeList.Items.Add(new ListViewItem(line));
            _status.Text = string.Format("代码搜索「{0}」    —    名称命中 {1} 条 / 指令命中 {2} 条（索引方法 {3} 个）{4}",
                string.Join(" | ", terms.Take(4)) + (terms.Count > 4 ? " 等 " + terms.Count + " 个词" : ""),
                total - codeHits, codeHits, _dex.CodeMethods.Count,
                total >= DisplayCap ? "（已达列表上限 " + DisplayCap + "）" : "");
        }
        finally { _codeList.EndUpdate(); }
    }

    void AddTab(string title)
    {
        var page = new TabPage(title) { BackColor = UiKit.Bg, Padding = Padding.Empty };
        var list = UiKit.MakeList(("内容", 900, HorizontalAlignment.Left));
        list.MultiSelect = true;
        page.Controls.Add(list);
        _tabs.TabPages.Add(page);
        _tabData[page] = (list, new List<string>());
    }

    void PickFile()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择 dex 或 apk",
            Filter = "DEX/APK (*.dex;*.apk)|*.dex;*.apk|所有文件 (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        _pathBox.Text = ofd.FileName;
        LoadPath(ofd.FileName);
    }

    void LoadPath(string path)
    {
        try
        {
            _apkPath = null;
            _dexEntries.Clear();
            _dexCombo.Items.Clear();
            _dex = null;

            if (path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                _apkPath = path;
                using var fs = File.OpenRead(path);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'))
                        _dexEntries.Add(e.FullName);
                }
                _dexEntries.Sort(StringComparer.OrdinalIgnoreCase);
                if (_dexEntries.Count == 0) throw new Exception("APK 内没有找到 .dex");
                foreach (string name in _dexEntries) _dexCombo.Items.Add(name);
                _dexCombo.SelectedIndex = 0;   // 触发 LoadDexEntry
            }
            else
            {
                byte[] data = File.ReadAllBytes(path);
                _dex = DexParser.Parse(data);
                Render();
                _status.Text = path + "    —    " + UiKit.SizeText(data.LongLength);
            }
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "解析失败: " + ex.Message);
            _status.Text = "解析失败: " + ex.Message;
        }
    }

    void LoadDexEntry(string entry)
    {
        if (_apkPath == null || string.IsNullOrEmpty(entry)) return;
        try
        {
            using var fs = File.OpenRead(_apkPath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var e = zip.GetEntry(entry);
            if (e == null) throw new Exception("条目不存在: " + entry);
            if (e.Length > 96L * 1024 * 1024) throw new Exception("dex 超过 96 MB，暂不支持");
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            _dex = DexParser.Parse(ms.ToArray());
            Render();
            _status.Text = _apkPath + "!" + entry + "    —    " + UiKit.SizeText(e.Length);
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "解析失败: " + ex.Message);
        }
    }

    void Render()
    {
        if (_dex == null) return;
        _overview.Text = _dex.Header;
        _tabData[_tabs.TabPages[1]].Data.Clear(); _tabData[_tabs.TabPages[1]].Data.AddRange(_dex.Classes);
        _tabData[_tabs.TabPages[2]].Data.Clear(); _tabData[_tabs.TabPages[2]].Data.AddRange(_dex.Methods);
        _tabData[_tabs.TabPages[3]].Data.Clear(); _tabData[_tabs.TabPages[3]].Data.AddRange(_dex.Fields);
        _tabData[_tabs.TabPages[4]].Data.Clear(); _tabData[_tabs.TabPages[4]].Data.AddRange(_dex.Strings);
        _tabData[_tabs.TabPages[5]].Data.Clear(); _tabData[_tabs.TabPages[5]].Data.AddRange(_dex.Types);
        _codeData.Clear();
        _codeList.Items.Clear();
        ApplyFilter();
        if (CodeMode) RunCodeSearch();
    }

    void ApplyFilter()
    {
        if (_tabs.SelectedIndex <= 0) return;
        if (_tabs.SelectedTab == _codePage) return;      // 代码搜索页由 RunCodeSearch 负责
        if (!_tabData.TryGetValue(_tabs.SelectedTab, out var tab)) return;
        var terms = CurrentTerms();
        var src = tab.Data;
        tab.List.BeginUpdate();
        try
        {
            tab.List.Items.Clear();
            int shown = 0;
            foreach (string line in src)
            {
                if (terms.Count > 0 && !MatchesAny(line, terms)) continue;
                if (shown++ >= DisplayCap) break;
                tab.List.Items.Add(new ListViewItem(line));
            }
            _status.Text = string.Format("{0}    —    显示 {1} / {2} 条{3}{4}",
                _tabs.SelectedTab.Text, Math.Min(shown, DisplayCap), src.Count,
                src.Count > DisplayCap ? "（列表上限 " + DisplayCap + "，可用搜索缩小）" : "",
                terms.Count > 1 ? "（字典 " + terms.Count + " 词）" : "");
        }
        finally { tab.List.EndUpdate(); }
    }

    void Export()
    {
        if (_tabs.SelectedIndex <= 0) { UiKit.Warn(this, "请切换到类/方法/字段/字符串/类型/代码搜索页再导出"); return; }
        List<string> data;
        string fileName;
        if (_tabs.SelectedTab == _codePage)
        {
            data = _codeData;
            fileName = "代码搜索.txt";
        }
        else
        {
            if (!_tabData.TryGetValue(_tabs.SelectedTab, out var tab)) return;
            data = tab.Data;
            fileName = _tabs.SelectedTab.Text + ".txt";
        }
        if (data.Count == 0) { UiKit.Warn(this, "当前页没有可导出的内容。"); return; }
        using var sfd = new SaveFileDialog
        {
            Title = "导出",
            FileName = fileName,
            Filter = "文本文件 (*.txt)|*.txt|CSV (*.csv)|*.csv"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllLines(sfd.FileName, data, Encoding.UTF8);
            _status.Text = "已导出 " + data.Count + " 条 → " + sfd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "导出失败: " + ex.Message); }
    }
}

// 纯托管 DEX 解析器：只读取索引表与名称，不解码字节码。
public static class DexParser
{
    public static DexToolDexData Parse(byte[] data)
    {
        if (data.Length < 0x70) throw new Exception("文件太小，不是有效的 DEX");
        if (data[0] != 'd' || data[1] != 'e' || data[2] != 'x' || data[3] != '\n')
            throw new Exception("magic 不是 dex\\n，可能不是 DEX 文件");

        uint fileSize = U32(data, 32);
        uint headerSize = U32(data, 36);
        uint stringCount = U32(data, 56), stringOff = U32(data, 60);
        uint typeCount = U32(data, 64), typeOff = U32(data, 68);
        uint protoCount = U32(data, 72), protoOff = U32(data, 76);
        uint fieldCount = U32(data, 80), fieldOff = U32(data, 84);
        uint methodCount = U32(data, 88), methodOff = U32(data, 92);
        uint classCount = U32(data, 96), classOff = U32(data, 100);
        uint dataSize = U32(data, 104), dataOff = U32(data, 108);

        var result = new DexToolDexData
        {
            Header =                "DEX 头\r\n" +
                "  magic:            " + Encoding.ASCII.GetString(data, 0, 8).TrimEnd('\0') + "\r\n" +
                "  checksum:         0x" + U32(data, 8).ToString("X8") + "\r\n" +
                "  signature:        " + Convert.ToHexString(data, 12, 20) + "\r\n" +
                "  file_size:        " + fileSize + " (" + UiKit.SizeText(fileSize) + ")\r\n" +
                "  header_size:      " + headerSize + "\r\n" +
                "  endian_tag:       0x" + U32(data, 40).ToString("X8") + "\r\n" +
                "  map_off:          " + U32(data, 52) + "\r\n" +
                "  string_ids:       " + stringCount + " @ " + stringOff + "\r\n" +
                "  type_ids:         " + typeCount + " @ " + typeOff + "\r\n" +
                "  proto_ids:        " + protoCount + " @ " + protoOff + "\r\n" +
                "  field_ids:        " + fieldCount + " @ " + fieldOff + "\r\n" +
                "  method_ids:       " + methodCount + " @ " + methodOff + "\r\n" +
                "  class_defs:       " + classCount + " @ " + classOff + "\r\n" +
                "  data:             " + dataSize + " @ " + dataOff + "\r\n"
        };

        CheckRange(stringCount, stringOff, 4, data, "string_ids");
        CheckRange(typeCount, typeOff, 4, data, "type_ids");
        CheckRange(protoCount, protoOff, 12, data, "proto_ids");
        CheckRange(fieldCount, fieldOff, 8, data, "field_ids");
        CheckRange(methodCount, methodOff, 8, data, "method_ids");
        CheckRange(classCount, classOff, 32, data, "class_defs");

        // 字符串
        var strings = new List<string>((int)Math.Min(stringCount, 1_000_000));
        for (uint i = 0; i < stringCount; i++)
        {
            uint off = U32(data, (int)(stringOff + i * 4));
            if (off >= data.Length) { strings.Add("<越界>"); continue; }
            strings.Add(ReadMutf8(data, (int)off));
        }
        result.Strings.AddRange(strings);

        // 类型
        var types = new List<string>((int)Math.Min(typeCount, 1_000_000));
        for (uint i = 0; i < typeCount; i++)
        {
            uint idx = U32(data, (int)(typeOff + i * 4));
            types.Add(Str(strings, idx));
        }
        result.Types.AddRange(types);

        // 原型
        var protos = new List<string>((int)Math.Min(protoCount, 500_000));
        for (uint i = 0; i < protoCount; i++)
        {
            int p = (int)(protoOff + i * 12);
            uint shortyIdx = U32(data, p);
            uint returnIdx = U32(data, p + 4);
            uint paramsOff = U32(data, p + 8);
            var ps = new List<string>();
            if (paramsOff > 0 && paramsOff + 4 <= data.Length)
            {
                uint n = U32(data, (int)paramsOff);
                if (n < 100_000)
                {
                    for (uint k = 0; k < n; k++)
                    {
                        int pp = (int)(paramsOff + 4 + k * 2);
                        if (pp + 2 > data.Length) break;
                        types.TryGetIndex(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pp, 2)), out string t);
                        ps.Add(t);
                    }
                }
            }
            protos.Add("(" + string.Join("", ps) + ")" + types.TryGetIndex(returnIdx, out string r) + "  // shorty=" + Str(strings, shortyIdx));
        }
        result.Protos.AddRange(protos);

        // 字段
        var fields = new List<string>((int)Math.Min(fieldCount, 1_000_000));
        for (uint i = 0; i < fieldCount; i++)
        {
            int p = (int)(fieldOff + i * 8);
            ushort classIdx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2));
            ushort typeIdx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 2, 2));
            uint nameIdx = U32(data, p + 4);
            fields.Add(types.TryGetIndex(classIdx, out string cls) + "->" + Str(strings, nameIdx) + ": " + types.TryGetIndex(typeIdx, out string t));
        }
        result.Fields.AddRange(fields);

        // 方法
        var methods = new List<string>((int)Math.Min(methodCount, 1_000_000));
        for (uint i = 0; i < methodCount; i++)
        {
            int p = (int)(methodOff + i * 8);
            ushort classIdx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2));
            ushort protoIdx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 2, 2));
            uint nameIdx = U32(data, p + 4);
            string proto = protoIdx < protos.Count ? protos[protoIdx] : "?";
            int comment = proto.IndexOf("  //", StringComparison.Ordinal);
            if (comment >= 0) proto = proto[..comment];
            methods.Add(types.TryGetIndex(classIdx, out string cls) + "->" + Str(strings, nameIdx) + proto);
        }
        result.Methods.AddRange(methods);

        // 类定义
        var classes = new List<string>((int)Math.Min(classCount, 500_000));
        for (uint i = 0; i < classCount; i++)
        {
            int p = (int)(classOff + i * 32);
            uint classIdx = U32(data, p);
            uint access = U32(data, p + 4);
            uint superIdx = U32(data, p + 8);
            uint interfacesOff = U32(data, p + 12);
            uint sourceIdx = U32(data, p + 16);
            uint classDataOff = U32(data, p + 24);
            string cls = types.TryGetIndex(classIdx, out _);
            string super = superIdx == uint.MaxValue ? "—" : types.TryGetIndex(superIdx, out _);
            string source = sourceIdx == uint.MaxValue ? "" : Str(strings, sourceIdx);
            int ifaces = 0;
            if (interfacesOff > 0 && interfacesOff + 4 <= data.Length)
                ifaces = (int)Math.Min(U32(data, (int)interfacesOff), 10_000);
            classes.Add(string.Format("{0}  extends {1}  flags=0x{2:X4}  interfaces={3}{4}",
                cls, super, access, ifaces, source.Length > 0 ? "  source=" + source : ""));

            // 收集类里每个方法的 code_off，供「代码搜索」建立指令级索引
            if (classDataOff > 0 && classDataOff + 1 < data.Length)
                CollectMethodOffsets(result, data, (int)classDataOff, cls, methods);
        }
        result.Classes.AddRange(classes);
        result.Data = data;
        return result;
    }

    // ---------------- 指令级代码索引（代码搜索用） ----------------

    const int RefString = 1, RefType = 2, RefField = 3, RefMethod = 4;

    static void CollectMethodOffsets(DexToolDexData r, byte[] d, int classDataOff, string cls, List<string> methods)
    {
        int p = classDataOff;
        int staticFields = ReadUleb(d, ref p);
        int instanceFields = ReadUleb(d, ref p);
        int directMethods = ReadUleb(d, ref p);
        int virtualMethods = ReadUleb(d, ref p);
        int totalFields = Math.Min(staticFields + instanceFields, 200_000);
        for (int i = 0; i < totalFields; i++) { ReadUleb(d, ref p); ReadUleb(d, ref p); }

        int methodIdx = 0;
        int totalMethods = Math.Min(directMethods + virtualMethods, 200_000);
        for (int i = 0; i < totalMethods; i++)
        {
            methodIdx += ReadUleb(d, ref p);
            ReadUleb(d, ref p);                 // access_flags
            int codeOff = ReadUleb(d, ref p);
            if (codeOff <= 0 || codeOff >= d.Length) continue;
            string display = methodIdx < methods.Count ? methods[methodIdx] : "<method " + methodIdx + ">";
            r.CodeMethods.Add(new DexCodeMethod
            {
                ClassName = cls,
                MethodName = display,
                CodeOff = codeOff
            });
        }
    }

    // 逐方法解析 code_item，抽出指令里引用的字符串 / 类型 / 字段 / 方法索引
    public static void BuildCodeIndex(DexToolDexData data)
    {
        if (data == null || data.CodeIndexed || data.Data == null) return;
        foreach (var m in data.CodeMethods)
        {
            int[] raw = CollectRefs(data.Data, (int)m.CodeOff);
            if (raw.Length == 0) { m.Refs = Array.Empty<int>(); continue; }
            // 丢掉越界下标：个别厂商 dex 的指令长度/索引会有异常，避免污染搜索结果
            var keep = new List<int>(raw.Length);
            foreach (int r in raw)
            {
                int kind = r >> 28, idx = r & 0x0FFFFFFF;
                bool ok = kind switch
                {
                    RefString => idx < data.Strings.Count,
                    RefType => idx < data.Types.Count,
                    RefField => idx < data.Fields.Count,
                    RefMethod => idx < data.Methods.Count,
                    _ => false
                };
                if (ok) keep.Add(r);
            }
            m.Refs = keep.ToArray();
        }
        data.CodeIndexed = true;
    }

    static int[] CollectRefs(byte[] d, int codeOff)
    {
        if (codeOff <= 0 || codeOff + 16 > d.Length) return Array.Empty<int>();
        uint insnsSize = U32(d, codeOff + 12);
        if (insnsSize == 0 || insnsSize > 5_000_000) return Array.Empty<int>();
        long start = codeOff + 16;
        if (start + (long)insnsSize * 2 > d.LongLength) return Array.Empty<int>();

        var set = new HashSet<int>();
        int i = 0;
        while (i < (int)insnsSize)
        {
            int op = ReadU16(d, (int)start + i * 2);
            int units = InsnUnits(op);
            if (i + units > insnsSize) break;
            if (units >= 2)
            {
                int idx = ReadU16(d, (int)start + (i + 1) * 2);
                int kind = 0;
                if (op == 0x1a || op == 0x1b) kind = RefString;                                   // const-string
                else if (op == 0x1c || op == 0x1f || op == 0x20 || op == 0x22 || op == 0x23 ||
                         op == 0x24 || op == 0x25) kind = RefType;                                 // class/cast/instance/new
                else if (op >= 0x52 && op <= 0x6d) kind = RefField;                                // iget/iput/sget/sput
                else if ((op >= 0x6e && op <= 0x72) || (op >= 0x74 && op <= 0x78) ||
                         op == 0xfa || op == 0xfb) kind = RefMethod;                               // invoke-*
                if (kind != 0) set.Add((kind << 28) | idx);
            }
            i += Math.Max(1, units);
        }
        var arr = set.ToArray();
        Array.Sort(arr);
        return arr;
    }

    // Dalvik 指令长度（以 16 位 code unit 计）
    static int InsnUnits(int op)
    {
        if (op == 0x18) return 5;                                                    // const-wide 51l
        if (op == 0xfa || op == 0xfb) return 4;                                       // invoke-polymorphic 45cc/4rcc
        if (op == 0x03 || op == 0x06 || op == 0x09 || op == 0x14 || op == 0x17 || op == 0x1b ||
            op == 0x24 || op == 0x25 || op == 0x26 || op == 0x2a || op == 0x2b || op == 0x2c ||
            (op >= 0x6e && op <= 0x72) || (op >= 0x74 && op <= 0x78) || op == 0xfc || op == 0xfd) return 3;
        if (op == 0x02 || op == 0x05 || op == 0x08 || op == 0x13 || op == 0x15 || op == 0x16 || op == 0x19 ||
            op == 0x1a || op == 0x1c || op == 0x1f || op == 0x20 || op == 0x22 || op == 0x23 ||
            op == 0x29 || (op >= 0x2d && op <= 0x3d) || (op >= 0x44 && op <= 0x6d) ||
            (op >= 0x90 && op <= 0xcf) || (op >= 0xd0 && op <= 0xe2) || op == 0xfe || op == 0xff) return 2;
        return 1;
    }

    static int ReadUleb(byte[] d, ref int pos)
    {
        int value = 0, shift = 0;
        while (pos < d.Length && shift < 35)
        {
            byte b = d[pos++];
            value |= (int)((b & 0x7F) << shift);
            if ((b & 0x80) == 0) return value;
            shift += 7;
        }
        return value;
    }

    static int ReadU16(byte[] d, int off) =>
        off >= 0 && off + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(off, 2)) : 0;

    static void CheckRange(uint count, uint off, int itemSize, byte[] data, string name)
    {
        if (count > 5_000_000) throw new Exception(name + " 数量异常: " + count);
        long end = (long)off + (long)count * itemSize;
        if (count > 0 && (off == 0 || end > data.LongLength))
            throw new Exception(name + " 越界（off=" + off + ", count=" + count + "）");
    }

    static string Str(List<string> list, uint idx)
    {
        return idx < list.Count ? list[(int)idx] : "<" + idx + ">";
    }

    static string TryGetIndex(this List<string> list, uint idx, out string value)
    {
        if (idx < list.Count) { value = list[(int)idx]; return value; }
        value = "<" + idx + ">";
        return value;
    }

    static uint U32(byte[] data, int offset)
    {
        if (offset < 0 || offset + 4 > data.Length) return 0;
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    static string ReadMutf8(byte[] d, int off)
    {
        var sb = new StringBuilder(32);
        int p = off;
        while (p < d.Length && d[p] != 0 && sb.Length < 4096)
        {
            byte b = d[p++];
            if (b < 0x80) sb.Append((char)b);
            else if ((b & 0xE0) == 0xC0 && p < d.Length)
            {
                int b2 = d[p++];
                sb.Append((char)(((b & 0x1F) << 6) | (b2 & 0x3F)));
            }
            else if ((b & 0xF0) == 0xE0 && p + 1 < d.Length)
            {
                int b2 = d[p++], b3 = d[p++];
                sb.Append((char)(((b & 0x0F) << 12) | ((b2 & 0x3F) << 6) | (b3 & 0x3F)));
            }
            else break;
        }
        return sb.ToString();
    }
}

// 与 DexToolForm 内部结构解耦的公开数据容器
public sealed class DexToolDexData
{
    public string Header = "";
    public List<string> Strings = new();
    public List<string> Types = new();
    public List<string> Protos = new();
    public List<string> Fields = new();
    public List<string> Methods = new();
    public List<string> Classes = new();

    // 指令级代码索引（首次「代码搜索」时按需建立）
    public byte[] Data;
    public List<DexCodeMethod> CodeMethods = new();
    public bool CodeIndexed;
}

// 一个方法在代码里引用到的常量/类型/字段/方法（用紧凑整数保存，供代码搜索反查）
public sealed class DexCodeMethod
{
    public string ClassName = "";
    public string MethodName = "";
    public string Proto = "";
    public long CodeOff;
    public int[] Refs = Array.Empty<int>();   // 编码：kind<<28 | index
}
