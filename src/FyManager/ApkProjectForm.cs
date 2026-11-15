using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// APK 工程编辑器：apktool 解码出来的目录树 + 文本编辑 + 全工程搜索替换 + 回编译 + 签名。
// 对应手机版「AXML / ARSC / DEX 编辑器」的桌面等价物：解码后 manifest、values、smali 都是文本。
public class ApkProjectForm : Form
{
    private readonly string _proj;
    private readonly string _apk;

    private TreeView _tree;
    private RichTextBox _editor;
    private RichTextBox _log;
    private Label _status;
    private Button _buildBtn;
    private Button _buildSignBtn;
    private Button _searchBtn;

    private string _currentFile;
    private Encoding _encoding = new UTF8Encoding(false);
    private bool _bom;
    private bool _dirty;
    private bool _loading;
    private CancellationTokenSource _cts;

    public ApkProjectForm(string projectDir, string sourceApk = null)
    {
        _proj = projectDir;
        _apk = sourceApk;
        Text = "APK 工程 - " + Path.GetFileName(projectDir);
        Width = 1180;
        Height = 760;
        MinimumSize = new Size(820, 560);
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
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));

        root.Controls.Add(BuildToolbar(), 0, 0);
        root.Controls.Add(BuildBody(), 0, 1);
        root.Controls.Add(BuildLog(), 0, 2);
        root.Controls.Add(BuildStatus(), 0, 3);
        Controls.Add(root);

        LoadTree();
        Log("工程目录: " + _proj);
        Log("可编辑 AndroidManifest.xml、res/values/*.xml、smali/*.smali；改完点「回编译 + 签名」输出可安装 APK。");
        if (!ApkToolService.Ready) Log("工具状态: " + ApkToolService.Status);
    }

    // ---------------- 界面 ----------------

    Control BuildToolbar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };

        bar.Controls.Add(UiKit.FlatButton("保存", (_, _) => SaveFile(), 66));
        bar.Controls.Add(UiKit.FlatButton("查找", (_, _) => FindText(), 66));
        bar.Controls.Add(UiKit.FlatButton("替换", (_, _) => ReplaceText(), 66));
        _searchBtn = UiKit.FlatButton("全工程搜索", (_, _) => GlobalSearch(), 104);
        bar.Controls.Add(_searchBtn);
        bar.Controls.Add(UiKit.FlatButton("刷新工程", (_, _) => LoadTree(), 90));
        bar.Controls.Add(UiKit.FlatButton("打开工程目录", (_, _) => OpenProjectDir(), 110));
        _buildBtn = UiKit.FlatButton("回编译", (_, _) => Rebuild(false), 80);
        _buildSignBtn = UiKit.FlatButton("回编译 + 签名", (_, _) => Rebuild(true), 128);
        bar.Controls.Add(_buildBtn);
        bar.Controls.Add(_buildSignBtn);
        bar.Controls.Add(UiKit.FlatButton("代码回编译 + 签名", (_, _) => BuildCodeOnly(), 148));
        bar.Controls.Add(UiKit.FlatButton("取消任务", (_, _) => CancelTask(), 88));
        return bar;
    }

    Control BuildBody()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            SplitterWidth = 4,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.Line,
            Margin = Padding.Empty
        };
        split.Panel1.BackColor = UiKit.Bg;
        split.Panel2.BackColor = UiKit.Bg;

        _tree = new TreeView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.Bg,
            ForeColor = UiKit.Text,
            Font = UiKit.UiFont,
            HideSelection = false,
            FullRowSelect = true,
            ItemHeight = 22,
            ShowLines = false,
            ShowRootLines = false,
            PathSeparator = "\\"
        };
        _tree.BeforeExpand += (_, e) => PopulateNode(e.Node);
        _tree.NodeMouseDoubleClick += (_, e) => ActivateNode(e.Node);
        _tree.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _tree.SelectedNode != null) { ActivateNode(_tree.SelectedNode); e.Handled = true; }
        };
        split.Panel1.Controls.Add(_tree);

        _editor = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiKit.BgDark,
            ForeColor = Color.FromArgb(224, 224, 228),
            Font = UiKit.MonoFont,
            WordWrap = false,
            DetectUrls = false,
            AcceptsTab = true,
            ScrollBars = RichTextBoxScrollBars.Both,
            Margin = Padding.Empty
        };
        _editor.TextChanged += (_, _) =>
        {
            if (_loading) return;
            if (!_dirty) { _dirty = true; UpdateStatus(); }
        };
        _editor.SelectionChanged += (_, _) => UpdateCursor();
        _editor.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { SaveFile(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Control && e.KeyCode == Keys.F) { FindText(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Control && e.KeyCode == Keys.H) { ReplaceText(); e.Handled = true; e.SuppressKeyPress = true; }
        };
        split.Panel2.Controls.Add(_editor);

        split.SizeChanged += (_, _) =>
        {
            try
            {
                if (split.Width > 300)
                    split.SplitterDistance = Math.Min(300, Math.Max(160, split.Width / 4));
            }
            catch { }
        };
        return split;
    }

    Control BuildLog()
    {
        var box = new GroupBox
        {
            Text = "日志",
            Dock = DockStyle.Fill,
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            Margin = new Padding(0),
            Padding = new Padding(6, 2, 6, 4)
        };
        _log = UiKit.MakeOutput();
        box.Controls.Add(_log);
        return box;
    }

    Control BuildStatus()
    {
        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "就绪",
            BackColor = UiKit.BgDark,
            ForeColor = UiKit.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };
        return _status;
    }

    // ---------------- 工程树 ----------------

    void LoadTree()
    {
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        if (!Directory.Exists(_proj))
        {
            _tree.EndUpdate();
            UiKit.Warn(this, "工程目录不存在: " + _proj);
            return;
        }
        var root = new TreeNode(Path.GetFileName(_proj)) { Tag = _proj };
        root.Nodes.Add(new TreeNode("…"));
        _tree.Nodes.Add(root);
        PopulateNode(root);
        root.Expand();
        _tree.SelectedNode = root;
        _tree.EndUpdate();
        UpdateStatus();
    }

    static bool IsDirPlaceholder(TreeNode n) => n.Nodes.Count == 1 && n.Nodes[0].Text == "…";

    void PopulateNode(TreeNode node)
    {
        if (node == null || !(node.Tag is string path) || !Directory.Exists(path)) return;
        if (!IsDirPlaceholder(node)) return;
        node.Nodes.Clear();
        try
        {
            foreach (string d in Directory.EnumerateDirectories(path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var n = new TreeNode(Path.GetFileName(d)) { Tag = d, ForeColor = UiKit.Dir };
                n.Nodes.Add(new TreeNode("…"));
                node.Nodes.Add(n);
            }
            foreach (string f in Directory.EnumerateFiles(path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                node.Nodes.Add(new TreeNode(Path.GetFileName(f)) { Tag = f });
            }
        }
        catch (Exception ex) { Log("枚举目录失败: " + ex.Message); }
    }

    void ActivateNode(TreeNode node)
    {
        if (node?.Tag is not string path) return;
        if (Directory.Exists(path)) { node.Toggle(); return; }
        if (File.Exists(path)) OpenFile(path);
    }

    // ---------------- 文件读写 ----------------

    void OpenFile(string path)
    {
        if (!ConfirmDiscard()) return;
        if (UiKit.LooksBinary(path))
        {
            using var dlg = new FileEditorForm(path);
            dlg.ShowDialog(this);
            Log("二进制文件已用内置编辑器打开: " + Path.GetFileName(path));
            return;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length > 16L * 1024 * 1024)
            {
                if (!UiKit.Confirm(this, "文件超过 16 MB，打开可能卡顿。继续？")) return;
            }
            string text = ReadTextSmart(path, out var enc, out bool bom);
            if (text == null)
            {
                UiKit.Warn(this, "该文件不是 UTF-8 文本，已转用十六进制编辑器。");
                using var dlg = new FileEditorForm(path);
                dlg.ShowDialog(this);
                return;
            }
            _loading = true;
            _currentFile = path;
            _encoding = enc;
            _bom = bom;
            _editor.Text = text;
            _editor.SelectionStart = 0;
            _dirty = false;
            _loading = false;
            Text = "APK 工程 - " + Path.GetFileName(path);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            _loading = false;
            UiKit.Warn(this, "打开失败: " + ex.Message);
        }
    }

    // 只接受 UTF-8 / UTF-16（apktool 输出均为 UTF-8）；无法解码时返回 null 交给 hex 编辑器
    static string ReadTextSmart(string path, out Encoding enc, out bool bom)
    {
        byte[] b = File.ReadAllBytes(path);
        enc = new UTF8Encoding(false);
        bom = false;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
        {
            enc = new UTF8Encoding(false);
            bom = true;
            return new UTF8Encoding(false).GetString(b, 3, b.Length - 3);
        }
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
        {
            enc = new UnicodeEncoding(false, false);
            bom = true;
            return enc.GetString(b, 2, b.Length - 2);
        }
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
        {
            enc = new UnicodeEncoding(true, false);
            bom = true;
            return enc.GetString(b, 2, b.Length - 2);
        }
        try
        {
            var strict = new UTF8Encoding(false, true);
            string s = strict.GetString(b);
            enc = new UTF8Encoding(false);
            return s;
        }
        catch { return null; }
    }

    void SaveFile()
    {
        if (string.IsNullOrEmpty(_currentFile))
        {
            UiKit.Warn(this, "请先在左侧选择一个文件");
            return;
        }
        try
        {
            Encoding write = _encoding;
            if (_bom && write is UTF8Encoding)
            {
                write = new UTF8Encoding(true);
            }
            File.WriteAllText(_currentFile, _editor.Text, write);
            _dirty = false;
            UpdateStatus();
            Log("已保存: " + Path.GetFileName(_currentFile));
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "保存失败: " + ex.Message);
        }
    }

    bool ConfirmDiscard()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, "当前文件已修改，是否保存？", "未保存的修改",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) SaveFile();
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        _cts?.Cancel();
        base.OnFormClosing(e);
    }

    void UpdateStatus()
    {
        if (_status == null) return;
        string file = string.IsNullOrEmpty(_currentFile) ? "未选择文件" : Path.GetFileName(_currentFile);
        string enc = _encoding == null ? "" : (_bom ? "UTF-8 BOM" : "UTF-8");
        if (_encoding is UnicodeEncoding) enc = "UTF-16";
        _status.Text = file + "    " + enc + (_dirty ? "    ● 未保存" : "") + "    —    工程: " + _proj;
    }

    void UpdateCursor()
    {
        if (_status == null || string.IsNullOrEmpty(_currentFile)) return;
        int line = _editor.GetLineFromCharIndex(_editor.SelectionStart) + 1;
        int col = _editor.SelectionStart - _editor.GetFirstCharIndexFromLine(line - 1) + 1;
        _status.Text = Path.GetFileName(_currentFile) + "    行 " + line + " 列 " + col +
                       (_dirty ? "    ● 未保存" : "") + "    —    工程: " + _proj;
    }

    // ---------------- 查找 / 替换 ----------------

    void FindText()
    {
        string sel = _editor.SelectedText;
        string q = UiKit.Ask(this, "查找", "要查找的文本：", sel.Length is > 0 and < 120 ? sel : "");
        if (string.IsNullOrEmpty(q)) return;
        int start = _editor.SelectionStart + _editor.SelectionLength;
        int idx = _editor.Text.IndexOf(q, start, StringComparison.Ordinal);
        if (idx < 0) idx = _editor.Text.IndexOf(q, StringComparison.Ordinal);
        if (idx < 0) { UiKit.Info(this, "未找到: " + q); return; }
        _editor.SelectionStart = idx;
        _editor.SelectionLength = q.Length;
        _editor.ScrollToCaret();
        _editor.Focus();
    }

    void ReplaceText()
    {
        string q = UiKit.Ask(this, "替换", "查找内容：", _editor.SelectedText);
        if (string.IsNullOrEmpty(q)) return;
        string replacement = UiKit.Ask(this, "替换", "替换为（留空表示删除）：", "");
        if (replacement == null) return;
        int count = 0;
        int pos = 0;
        _loading = true;
        try
        {
            while (true)
            {
                int idx = _editor.Text.IndexOf(q, pos, StringComparison.Ordinal);
                if (idx < 0) break;
                _editor.Select(idx, q.Length);
                _editor.SelectedText = replacement;
                pos = idx + replacement.Length;
                count++;
                if (count > 100000) break;
            }
        }
        finally { _loading = false; }
        if (count > 0) { _dirty = true; UpdateStatus(); }
        UiKit.Info(this, "已替换 " + count + " 处。保存后生效。");
    }

    void GlobalSearch()
    {
        if (!Directory.Exists(_proj)) { UiKit.Warn(this, "工程目录不存在"); return; }
        using var dlg = new ProjectSearchForm(_proj, (path, line) =>
        {
            if (!File.Exists(path)) return;
            OpenFile(path);
            if (line > 0 && line <= _editor.Lines.Length)
            {
                _editor.SelectionStart = _editor.GetFirstCharIndexFromLine(line - 1);
                _editor.SelectionLength = _editor.Lines[line - 1].Length;
                _editor.ScrollToCaret();
                _editor.Focus();
            }
        });
        dlg.ShowDialog(this);
        Log("全工程搜索完成: " + dlg.LastSummary);
    }

    // ---------------- 回编译 / 签名 ----------------

    void Rebuild(bool sign)
    {
        if (!ConfirmDiscard()) return;
        if (!ApkToolService.Ready) { UiKit.Warn(this, "工具未就绪: " + ApkToolService.Status); return; }

        string baseName = Path.GetFileNameWithoutExtension(_apk ?? _proj);
        string baseDir = _apk != null && File.Exists(_apk)
            ? (Path.GetDirectoryName(_apk) ?? _proj)
            : (Directory.GetParent(_proj)?.FullName ?? _proj);

        using var sfd = new SaveFileDialog
        {
            Title = sign ? "回编译并签名，输出 APK" : "回编译，输出 APK",
            FileName = baseName + (sign ? "-signed.apk" : "-repack.apk"),
            InitialDirectory = baseDir,
            Filter = "APK (*.apk)|*.apk"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        string output = sfd.FileName;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        SetBusy(true, sign ? "正在回编译并签名…" : "正在回编译…");

        string temp = Path.Combine(Path.GetTempPath(), "fymanager-build-" + Guid.NewGuid().ToString("N") + ".apk");
        Task.Run(() =>
        {
            int rc;
            try
            {
                rc = ApkToolService.Build(_proj, temp, s => Log(s), _cts.Token);
                if (rc != 0) { Log("回编译失败，退出码 " + rc); return; }

                if (!sign)
                {
                    File.Copy(temp, output, true);
                    Log("回编译产物: " + output);
                    return;
                }

                // 改包前先备份原 APK，避免覆盖后无法回退
                if (_apk != null && File.Exists(_apk) &&
                    string.Equals(Path.GetFullPath(_apk), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                {
                    string bak = _apk + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(_apk, bak, true);
                    Log("已备份原 APK: " + bak);
                }

                var result = JarSigner.SignApk(temp, output);
                Log("签名完成: " + output);
                Log("密钥: " + result.KeyPath + "    指纹: " + result.Thumbprint);
                Log(JarSigner.VerifyApk(output).Replace("\r\n", " | "));
                Log("输出可安装 APK: " + output);
            }
            catch (Exception ex)
            {
                Log("失败: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                UiPost(() =>
                {
                    SetBusy(false, "就绪");
                    if (File.Exists(output)) UiKit.Info(this, "完成:\r\n" + output, "回编译完成");
                });
            }
        });
    }

    // 代码回编译：资源不动，只把 smali 汇编回 classes*.dex，再用原包资源重打包并签名。
    // 用于资源名被混淆、aapt2 无法回编译的 APK。
    void BuildCodeOnly()
    {
        if (!ConfirmDiscard()) return;
        if (!SmaliBuild.Ready)
        {
            UiKit.Warn(this, "缺少 smali2dex.jar 或 Java。\r\n" +
                             (string.IsNullOrEmpty(SmaliBuild.HelperJar) ? "未找到 smali2dex.jar。" : "") +
                             (string.IsNullOrEmpty(ApkToolService.Java) ? "未找到 java.exe。" : ""));
            return;
        }
        if (!SmaliBuild.HasSmali(_proj))
        {
            UiKit.Warn(this, "工程里没有 smali 目录。请在「解码为工程」时勾选“含 smali”。");
            return;
        }

        string src = _apk;
        if (string.IsNullOrEmpty(src) || !File.Exists(src))
        {
            using var ofd = new OpenFileDialog
            {
                Title = "选择原 APK（提供资源与其它条目）",
                Filter = "APK (*.apk)|*.apk"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            src = ofd.FileName;
        }

        string name = Path.GetFileNameWithoutExtension(src);
        string dir = Path.GetDirectoryName(src) ?? _proj;
        using var sfd = new SaveFileDialog
        {
            Title = "代码回编译并签名，输出 APK",
            FileName = name + "-codesigned.apk",
            InitialDirectory = dir,
            Filter = "APK (*.apk)|*.apk"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        string output = sfd.FileName;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        SetBusy(true, "正在做代码回编译…");

        string temp = Path.Combine(Path.GetTempPath(), "fymanager-code-" + Guid.NewGuid().ToString("N") + ".apk");
        Task.Run(() =>
        {
            try
            {
                Log("代码回编译：保留原资源，仅替换 classes*.dex");
                int rc = SmaliBuild.Build(_proj, src, temp, Log, _cts.Token);
                if (rc != 0) { Log("代码回编译失败，退出码 " + rc); return; }

                if (File.Exists(output))
                {
                    string bak = output + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(output, bak, true);
                    Log("已备份旧输出: " + bak);
                }

                var result = JarSigner.SignApk(temp, output);
                Log("签名完成: " + output);
                Log("密钥: " + result.KeyPath + "    指纹: " + result.Thumbprint);
                Log(JarSigner.VerifyApk(output).Replace("\r\n", " | "));
                Log("输出可安装 APK: " + output);
            }
            catch (Exception ex)
            {
                Log("失败: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                UiPost(() =>
                {
                    SetBusy(false, "就绪");
                    if (File.Exists(output)) UiKit.Info(this, "完成:\r\n" + output, "代码回编译完成");
                });
            }
        });
    }

    void CancelTask()
    {
        try { _cts?.Cancel(); Log("已请求取消当前任务"); } catch { }
    }

    void SetBusy(bool busy, string text)
    {
        _buildBtn.Enabled = !busy;
        _buildSignBtn.Enabled = !busy;
        _searchBtn.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        _status.Text = text + "    —    " + _proj;
    }

    void OpenProjectDir()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _proj + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { UiKit.Warn(this, ex.Message); }
    }

    void Log(string text)
    {
        if (_log == null || _log.IsDisposed) return;
        if (InvokeRequired) { UiPost(() => Log(text)); return; }
        try
        {
            if (_log.IsDisposed || !_log.IsHandleCreated) return;
            if (_log.TextLength > 400000) _log.Clear();
            _log.AppendText(text + "\r\n");
            _log.ScrollToCaret();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    // 后台任务回调到 UI：窗口已关闭时直接丢弃，避免 ObjectDisposedException 弹「未处理异常」。
    void UiPost(Action action)
    {
        if (IsDisposed || Disposing) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || Disposing) return;
                action();
            }));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }
}

// 全工程文本搜索 / 替换：扫描工程内文本文件，列出文件名、行号、命中行。
public class ProjectSearchForm : Form
{
    private readonly string _dir;
    private readonly Action<string, int> _onOpen;
    private readonly TextBox _keyword;
    private readonly TextBox _replacement;
    private readonly CheckBox _case;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly Button _replaceAll;

    private List<(string Path, int Line, string Preview)> _results = new();

    public string LastSummary { get; private set; } = "";

    public ProjectSearchForm(string dir, Action<string, int> onOpen)
    {
        _dir = dir;
        _onOpen = onOpen;
        Text = "全工程搜索 / 替换";
        Width = 900;
        Height = 560;
        MinimumSize = new Size(640, 420);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));

        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, BackColor = UiKit.Bar, Margin = Padding.Empty,
            Padding = new Padding(8, 3, 8, 1)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
        _keyword = UiKit.MakeInput();
        var findBtn = UiKit.MakeButton("搜索", (_, _) => RunSearch());
        var closeBtn = UiKit.MakeButton("关闭", (_, _) => Close());
        row1.Controls.Add(UiKit.MakeLabel("查找:", true), 0, 0);
        row1.Controls.Add(_keyword, 1, 0);
        row1.Controls.Add(findBtn, 2, 0);
        row1.Controls.Add(closeBtn, 3, 0);

        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, BackColor = UiKit.Bar, Margin = Padding.Empty,
            Padding = new Padding(8, 1, 8, 3)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        _replacement = UiKit.MakeInput();
        _case = new CheckBox
        {
            Text = "区分大小写",
            ForeColor = UiKit.TextDim,
            Dock = DockStyle.Fill,
            Margin = new Padding(4, 2, 4, 2)
        };
        _replaceAll = UiKit.MakeButton("替换全部", (_, _) => ReplaceAll());
        row2.Controls.Add(UiKit.MakeLabel("替换为:", true), 0, 0);
        row2.Controls.Add(_replacement, 1, 0);
        row2.Controls.Add(_case, 2, 0);
        row2.Controls.Add(_replaceAll, 3, 0);

        _list = UiKit.MakeList(("文件", 220, HorizontalAlignment.Left),
                               ("行", 60, HorizontalAlignment.Right),
                               ("内容", 560, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.DoubleClick += (_, _) =>
        {
            if (_list.SelectedItems.Count == 0) return;
            int i = _list.SelectedItems[0].Index;
            if (i >= 0 && i < _results.Count) _onOpen(_results[i].Path, _results[i].Line);
        };

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "输入关键字后点搜索（扫描 .xml/.smali/.txt/.json/.properties 等文本文件）",
            BackColor = UiKit.BgDark,
            ForeColor = UiKit.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(_list, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        _keyword.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { RunSearch(); e.SuppressKeyPress = true; } };
    }

    static readonly string[] TextExt =
    {
        ".xml", ".smali", ".txt", ".json", ".properties", ".yml", ".yaml", ".cfg", ".ini",
        ".java", ".kt", ".js", ".css", ".html", ".md", ".pro", ".gradle", ".mf"
    };

    static bool IsTextFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == "") return true;
        return TextExt.Contains(ext);
    }

    void RunSearch()
    {
        string q = _keyword.Text;
        if (string.IsNullOrWhiteSpace(q)) { UiKit.Warn(this, "请输入查找内容"); return; }
        bool caseSensitive = _case.Checked;
        _status.Text = "正在搜索…";
        _list.Items.Clear();
        _results.Clear();

        var found = new List<(string, int, string)>();
        int scanned = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            {
                if (!IsTextFile(file)) continue;
                var info = new FileInfo(file);
                if (info.Length > 4L * 1024 * 1024) continue;
                string text;
                try
                {
                    string t = ReadUtf8(file);
                    if (t == null) continue;
                    text = t;
                }
                catch { continue; }
                scanned++;
                string[] lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.IndexOf(q, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string preview = line.Trim();
                    if (preview.Length > 200) preview = preview[..200];
                    found.Add((file, i + 1, preview));
                    if (found.Count >= 5000) break;
                }
                if (found.Count >= 5000) break;
            }
        }
        catch (Exception ex) { _status.Text = "搜索失败: " + ex.Message; return; }

        _results = found;
        _list.BeginUpdate();
        foreach (var (path, line, preview) in found)
        {
            var item = new ListViewItem(Path.GetRelativePath(_dir, path));
            item.SubItems.Add(line.ToString());
            item.SubItems.Add(preview);
            item.Tag = path;
            _list.Items.Add(item);
        }
        _list.EndUpdate();

        LastSummary = "扫描 " + scanned + " 个文本文件，命中 " + found.Count + " 行";
        _status.Text = LastSummary + (found.Count >= 5000 ? "（已截断到 5000 条）" : "");
    }

    void ReplaceAll()
    {
        string q = _keyword.Text;
        if (string.IsNullOrWhiteSpace(q)) { UiKit.Warn(this, "请输入查找内容"); return; }
        if (_results.Count == 0) { UiKit.Warn(this, "请先搜索，确认命中范围"); return; }
        if (!UiKit.Confirm(this, "将在 " + _results.Select(r => r.Path).Distinct().Count() +
                                 " 个文件中替换全部命中，且不可撤销（原文件可由备份恢复）。继续？"))
            return;

        bool caseSensitive = _case.Checked;
        string rep = _replacement.Text ?? "";
        int files = 0, hits = 0;
        foreach (string path in _results.Select(r => r.Path).Distinct())
        {
            try
            {
                string text = ReadUtf8(path);
                if (text == null) continue;
                string updated;
                if (caseSensitive)
                {
                    hits += CountOccurrences(text, q, StringComparison.Ordinal);
                    updated = text.Replace(q, rep, StringComparison.Ordinal);
                }
                else
                {
                    hits += CountOccurrences(text, q, StringComparison.OrdinalIgnoreCase);
                    updated = ReplaceIgnoreCase(text, q, rep);
                }
                if (updated != text)
                {
                    string bak = path + ".bak";
                    if (!File.Exists(bak)) File.Copy(path, bak, true);
                    File.WriteAllText(path, updated, new UTF8Encoding(false));
                    files++;
                }
            }
            catch { }
        }
        UiKit.Info(this, "已替换 " + hits + " 处，涉及 " + files + " 个文件（原文件备份为 *.bak）。");
        RunSearch();
    }

    static int CountOccurrences(string text, string q, StringComparison cmp)
    {
        int n = 0, pos = 0;
        while (true)
        {
            int idx = text.IndexOf(q, pos, cmp);
            if (idx < 0) break;
            n++;
            pos = idx + Math.Max(1, q.Length);
        }
        return n;
    }

    static string ReplaceIgnoreCase(string text, string q, string rep)
    {
        var sb = new StringBuilder(text.Length);
        int pos = 0;
        while (true)
        {
            int idx = text.IndexOf(q, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) { sb.Append(text, pos, text.Length - pos); break; }
            sb.Append(text, pos, idx - pos).Append(rep);
            pos = idx + q.Length;
        }
        return sb.ToString();
    }

    static string ReadUtf8(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        try
        {
            var strict = new UTF8Encoding(false, true);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
                return strict.GetString(b, 3, b.Length - 3);
            return strict.GetString(b);
        }
        catch { return null; }
    }
}
