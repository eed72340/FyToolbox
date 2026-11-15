using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Windows.Forms;

namespace FyManager;

// APK 工坊：解包 → 修改（内置编辑器/替换文件）→ 重打包 → 签名（内置 v1 + v2/v3 签名器）→ 校验。
public class ApkStudioForm : Form
{
    private readonly TextBox _apkBox;
    private readonly TextBox _workBox;
    private readonly ListView _list;
    private readonly RichTextBox _log;
    private readonly Label _status;

    private string _apk;
    private string _repacked;
    private CheckBox _withSmali;
    private Button tsDecode;

    public ApkStudioForm(string apkPath = null)
    {
        Text = "APK 工坊 - 解包 / 修改 / 重打包 / 签名";
        Width = 1060;
        Height = 740;
        MinimumSize = new Size(780, 540);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 58f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));

        // ---- APK 路径 ----
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 4, 8, 2)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _apkBox = UiKit.MakeInput();
        var pickBtn = UiKit.MakeButton("选择 APK…", (_, _) => PickApk());
        var reloadBtn = UiKit.MakeButton("读取条目", (_, _) => LoadEntries());
        row1.Controls.Add(UiKit.MakeLabel("APK:", true), 0, 0);
        row1.Controls.Add(_apkBox, 1, 0);
        row1.Controls.Add(pickBtn, 2, 0);
        row1.Controls.Add(reloadBtn, 3, 0);

        // ---- 工作目录 ----
        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 2, 8, 4)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _workBox = UiKit.MakeInput();
        var workBtn = UiKit.MakeButton("选择目录…", (_, _) => PickWorkDir());
        var unpackBtn = UiKit.MakeButton("解包到此目录", (_, _) => Unpack());
        row2.Controls.Add(UiKit.MakeLabel("工作目录:", true), 0, 0);
        row2.Controls.Add(_workBox, 1, 0);
        row2.Controls.Add(workBtn, 2, 0);
        row2.Controls.Add(unpackBtn, 3, 0);

        // ---- 操作 ----
        var row3 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        row3.Controls.Add(UiKit.FlatButton("打开工作目录", (_, _) => OpenWorkDir(), 104));
        row3.Controls.Add(UiKit.FlatButton("编辑选中条目", (_, _) => EditSelected(), 104));
        row3.Controls.Add(UiKit.FlatButton("替换选中条目…", (_, _) => ReplaceSelected(), 108));
        tsDecode = UiKit.FlatButton("解码为工程", (_, _) => DecodeProject(), 100);
        row3.Controls.Add(tsDecode);
        row3.Controls.Add(UiKit.FlatButton("工程编辑", (_, _) => OpenProject(), 84));
        row3.Controls.Add(UiKit.FlatButton("资源(ARSC)…", (_, _) => OpenArsc(), 108));
        _withSmali = new CheckBox
        {
            Text = "含 smali",
            Checked = true,
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.Bar,
            AutoSize = true,
            Margin = new Padding(8, 5, 0, 0),
            TabStop = false
        };
        row3.Controls.Add(_withSmali);
        row3.Controls.Add(UiKit.FlatButton("重打包为 APK…", (_, _) => Repack(), 112));
        row3.Controls.Add(UiKit.FlatButton("签名 APK…", (_, _) => Sign(false), 90));
        row3.Controls.Add(UiKit.FlatButton("一键打包+签名", (_, _) => Sign(true), 112));
        row3.Controls.Add(UiKit.FlatButton("校验签名", (_, _) => Verify(), 100));
        row3.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        // ---- 条目列表 ----
        _list = UiKit.MakeList(("条目", 560, HorizontalAlignment.Left),
                               ("大小", 110, HorizontalAlignment.Right),
                               ("压缩后", 110, HorizontalAlignment.Right));
        _list.MultiSelect = false;
        _list.DoubleClick += (_, _) => EditSelected();

        // ---- 日志 ----
        _log = UiKit.MakeOutput();

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "内置签名器: " + JarSigner.DefaultKeyPath,
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(row3, 0, 2);
        root.Controls.Add(_list, 0, 3);
        root.Controls.Add(_log, 0, 4);
        Controls.Add(root);

        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) LoadApk(paths[0]);
        };

        if (!string.IsNullOrEmpty(apkPath) && File.Exists(apkPath))
        {
            _apkBox.Text = apkPath;
            LoadApk(apkPath);
        }
        else
        {
            Log("选择或拖入 APK。流程：解包 → 修改 → 重打包 → 签名 → 校验。");
            Log("内置签名器生成 v1 + v2 + v3 签名，可直接用于 Android 11+ 安装（v1 兼容旧系统）。");
        }
    }

    void Log(string text)
    {
        // 解码在后台线程执行：日志切回 UI 线程；窗口关闭后控件已释放，任何访问都必须静默丢弃。
        var box = _log;
        try
        {
            if (box == null || box.IsDisposed) return;
            if (box.InvokeRequired)
            {
                try { box.BeginInvoke(new Action(() => Log(text))); } catch { }
                return;
            }
            if (!box.IsHandleCreated || box.IsDisposed) return;
            box.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + "\r\n");
            box.ScrollToCaret();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    void PickApk()
    {
        using var ofd = new OpenFileDialog { Title = "选择 APK", Filter = "APK (*.apk)|*.apk|ZIP/JAR (*.zip;*.jar)|*.zip;*.jar|所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        _apkBox.Text = ofd.FileName;
        LoadApk(ofd.FileName);
    }

    void LoadApk(string path)
    {
        _apk = path;
        _repacked = null;
        if (string.IsNullOrWhiteSpace(_workBox.Text))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            _workBox.Text = Path.Combine(Path.GetTempPath(), "fymanager-apk", name);
        }
        Text = "APK 工坊 - " + Path.GetFileName(path);
        LoadEntries();
        Log("已载入 APK: " + path);
    }

    void LoadEntries()
    {
        string path = _apkBox.Text;
        if (!File.Exists(path)) { UiKit.Warn(this, "APK 不存在"); return; }
        _apk = path;
        try
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            using var fs = File.OpenRead(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            int n = 0;
            foreach (var e in zip.Entries)
            {
                var item = new ListViewItem(e.FullName);
                item.SubItems.Add(e.Length >= 0 ? UiKit.SizeText(e.Length) : "—");
                item.SubItems.Add(e.CompressedLength >= 0 ? UiKit.SizeText(e.CompressedLength) : "—");
                item.ForeColor = e.FullName.EndsWith("/") ? UiKit.Dir : UiKit.Text;
                item.Tag = e.FullName;
                _list.Items.Add(item);
                n++;
            }
            _list.EndUpdate();
            _status.Text = n + " 个条目    —    工作目录: " + _workBox.Text + "    —    内置签名器: " + JarSigner.DefaultKeyPath;
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "读取 APK 失败: " + ex.Message);
        }
    }

    void PickWorkDir()
    {
        using var fbd = new FolderBrowserDialog { Description = "选择解包工作目录" };
        if (fbd.ShowDialog(this) != DialogResult.OK) return;
        _workBox.Text = fbd.SelectedPath;
    }

    void Unpack()
    {
        if (!File.Exists(_apkBox.Text)) { UiKit.Warn(this, "请先选择 APK"); return; }
        string work = _workBox.Text;
        if (string.IsNullOrWhiteSpace(work)) { UiKit.Warn(this, "请先选择工作目录"); return; }
        Cursor = Cursors.WaitCursor;
        try
        {
            Directory.CreateDirectory(work);
            int n = ArchiveUtil.ExtractAll(_apkBox.Text, ArchiveKind.Zip, work);
            Log("解包完成: " + n + " 个条目 → " + work);
            _status.Text = "已解包 " + n + " 个条目    —    " + work;
        }
        catch (Exception ex)
        {
            Log("解包失败: " + ex.Message);
            UiKit.Warn(this, "解包失败: " + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    void OpenWorkDir()
    {
        string work = _workBox.Text;
        if (!Directory.Exists(work)) { UiKit.Warn(this, "工作目录不存在，请先解包"); return; }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + work + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { UiKit.Warn(this, ex.Message); }
    }

    string SelectedName()
    {
        return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;
    }

    string SelectedDiskPath()
    {
        string name = SelectedName();
        if (string.IsNullOrEmpty(name)) return null;
        string work = _workBox.Text;
        if (string.IsNullOrWhiteSpace(work)) return null;
        string rel = name.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(work, rel);
    }

    void EditSelected()
    {
        string name = SelectedName();
        if (string.IsNullOrEmpty(name)) { UiKit.Warn(this, "请先在列表中选择一个条目"); return; }
        if (name.EndsWith("/")) { UiKit.Warn(this, "这是目录条目"); return; }

        string path = SelectedDiskPath();
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? _workBox.Text);
                ArchiveUtil.ExtractEntry(_apk, ArchiveKind.Zip, name, path);
                Log("已从 APK 提取: " + name);
            }
            using var dlg = new FileEditorForm(path);
            dlg.ShowDialog(this);
            Log("已编辑: " + name);
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "编辑失败: " + ex.Message + "\r\n请先解包到工作目录。");
        }
    }

    void ReplaceSelected()
    {
        string name = SelectedName();
        if (string.IsNullOrEmpty(name) || name.EndsWith("/")) { UiKit.Warn(this, "请选择一个文件条目"); return; }
        using var ofd = new OpenFileDialog { Title = "选择替换文件", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string dst = SelectedDiskPath();
            Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? _workBox.Text);
            File.Copy(ofd.FileName, dst, true);
            Log("已替换: " + name + " ← " + ofd.FileName);
            _status.Text = "已替换条目: " + name;
        }
        catch (Exception ex) { UiKit.Warn(this, "替换失败: " + ex.Message); }
    }

    string ProjectDirFor(string apk)
    {
        string baseDir = Path.GetDirectoryName(apk);
        if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
        return Path.Combine(baseDir, Path.GetFileNameWithoutExtension(apk) + ".mtproj");
    }

    // 用 apktool 解码成可编辑工程：AndroidManifest.xml / res/values / smali 全部变文本
    async void DecodeProject()
    {
        string apk = _apkBox.Text;
        if (!File.Exists(apk)) { UiKit.Warn(this, "请先选择 APK"); return; }

        if (string.IsNullOrEmpty(ApkToolService.Java))
        {
            UiKit.Warn(this, "未找到 Java。\r\n请安装 JDK/JRE 8 以上版本，或把 java.exe 所在目录加入 PATH 后重启本工具。");
            return;
        }
        if (string.IsNullOrEmpty(ApkToolService.Jar))
        {
            if (!UiKit.Confirm(this, "缺少 apktool.jar，是否现在下载（约 24 MB）？")) return;
            Log("下载 apktool " + ApkToolService.Version + " …");
            bool ok = await ApkToolService.DownloadAsync(Log, CancellationToken.None);
            if (!ok) return;
            if (IsDisposed) return;
        }

        string dir = ProjectDirFor(apk);
        if (Directory.Exists(dir) && !UiKit.Confirm(this, "工程目录已存在，将删除后重建：\r\n" + dir)) return;

        bool withSmali = _withSmali.Checked;
        tsDecode.Enabled = false;
        Cursor = Cursors.WaitCursor;
        Log("开始解码工程（含 smali: " + (withSmali ? "是" : "否") + "）…");
        string error = null;
        int rc = await Task.Run(() =>
        {
            try { return ApkToolService.Decode(apk, dir, withSmali, Log, CancellationToken.None); }
            catch (Exception ex)
            {
                error = string.IsNullOrWhiteSpace(ex.Message) ? ex.ToString() : ex.Message;
                Log("解码失败: " + ex.GetType().Name + ": " + error);
                return -1;
            }
        });

        // 解码期间窗口可能已被关闭：此时控件已释放，不能再碰任何 UI。
        if (IsDisposed || Disposing) return;
        tsDecode.Enabled = true;
        Cursor = Cursors.Default;

        if (rc == 0)
        {
            _workBox.Text = dir;
            _status.Text = "工程已生成: " + dir;
            Log("工程已生成，可点「工程编辑」修改 AndroidManifest.xml / res/values / smali。");
            if (UiKit.Confirm(this, "工程已生成，现在打开工程编辑器？")) OpenProject();
        }
        else
        {
            Log("解码失败，退出码 " + rc);
            UiKit.Warn(this, "解码失败：" + (error ?? "退出码 " + rc) + "\r\n\r\n详见下方日志。");
        }
    }

    void OpenProject()
    {
        string apk = _apkBox.Text;
        string dir = ProjectDirFor(apk);
        if (!Directory.Exists(dir))
        {
            if (UiKit.Confirm(this, "还没有工程目录：\r\n" + dir + "\r\n现在解码？")) DecodeProject();
            return;
        }
        Log("打开工程: " + dir);
        new ApkProjectForm(dir, File.Exists(apk) ? apk : null).Show(this);
    }

    void OpenArsc()
    {
        string apk = _apkBox.Text;
        if (!File.Exists(apk)) { UiKit.Warn(this, "请先选择 APK"); return; }
        new ArscEditorForm(apk).ShowDialog(this);
    }

    void Repack()
    {
        string work = _workBox.Text;
        if (!Directory.Exists(work)) { UiKit.Warn(this, "工作目录不存在，请先解包"); return; }
        if (IsApktoolProject(work))
        {
            UiKit.Warn(this, "当前工作目录是 apktool 工程（含 apktool.yml），不能直接 zip 成 APK。\r\n" +
                             "请点「工程编辑」→「回编译」或「回编译 + 签名」输出可安装 APK。");
            return;
        }

        string suggested = Path.Combine(
            Path.GetDirectoryName(_apk ?? work) ?? work,
            Path.GetFileNameWithoutExtension(_apk ?? "repacked") + "-repack.apk");
        using var sfd = new SaveFileDialog
        {
            Title = "重打包为 APK",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested),
            Filter = "APK (*.apk)|*.apk|ZIP (*.zip)|*.zip"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        Cursor = Cursors.WaitCursor;
        try
        {
            int n = ZipDirectory(work, sfd.FileName);
            _repacked = sfd.FileName;
            Log("重打包完成: " + n + " 个文件 → " + sfd.FileName);
            _status.Text = "重打包完成: " + sfd.FileName;
        }
        catch (Exception ex)
        {
            Log("重打包失败: " + ex.Message);
            UiKit.Warn(this, "重打包失败: " + ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    // apktool 解码出来的工程目录带 apktool.yml，必须用 apktool b 回编译，不能直接 zip。
    static bool IsApktoolProject(string dir) =>
        File.Exists(Path.Combine(dir, "apktool.yml"));

    static int ZipDirectory(string dir, string outPath)
    {
        if (File.Exists(outPath)) File.Delete(outPath);
        int count = 0;
        using var fs = File.Create(outPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (IsOldSignature(rel)) continue;
            var level = (rel.Equals("resources.arsc", StringComparison.OrdinalIgnoreCase) ||
                         rel.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                ? CompressionLevel.NoCompression
                : CompressionLevel.Optimal;
            var entry = zip.CreateEntry(rel, level);
            try { entry.LastWriteTime = File.GetLastWriteTime(file); } catch { }
            using var d = entry.Open();
            using var s = File.OpenRead(file);
            s.CopyTo(d);
            count++;
        }
        return count;
    }

    static bool IsOldSignature(string rel)
    {
        if (!rel.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) return false;
        if (rel.IndexOf('/', "META-INF/".Length) >= 0) return false;
        string upper = rel.ToUpperInvariant();
        return upper.EndsWith(".SF") || upper.EndsWith(".RSA") || upper.EndsWith(".DSA") ||
               upper.EndsWith(".EC") || upper.EndsWith("MANIFEST.MF");
    }

    void Sign(bool oneClick)
    {
        string input;
        string output;
        if (oneClick)
        {
            string work = _workBox.Text;
            if (!Directory.Exists(work)) { UiKit.Warn(this, "工作目录不存在，请先解包"); return; }
            if (IsApktoolProject(work))
            {
                UiKit.Warn(this, "当前工作目录是 apktool 工程（含 apktool.yml），一键打包会编出错误包。\r\n" +
                                 "请点「工程编辑」→「代码回编译 + 签名」或「回编译 + 签名」。");
                return;
            }
            string dir = Path.GetDirectoryName(_apk ?? work) ?? work;
            string baseName = Path.GetFileNameWithoutExtension(_apk ?? "repacked") + "-signed.apk";
            using var sfd = new SaveFileDialog
            {
                Title = "一键打包并签名（输出 APK）",
                FileName = baseName,
                InitialDirectory = dir,
                Filter = "APK (*.apk)|*.apk"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            output = sfd.FileName;
            Cursor = Cursors.WaitCursor;
            try
            {
                string temp = Path.Combine(Path.GetTempPath(), "fymanager-repack-" + Guid.NewGuid().ToString("N") + ".apk");
                int n = ZipDirectory(work, temp);
                _repacked = temp;
                Log("一键: 重打包 " + n + " 个文件");
                input = temp;
                SignAndVerify(input, output);
            }
            catch (Exception ex)
            {
                Log("一键打包失败: " + ex.Message);
                UiKit.Warn(this, "一键打包失败: " + ex.Message);
            }
            finally { Cursor = Cursors.Default; }
            return;
        }

        input = _repacked;
        if (string.IsNullOrEmpty(input) || !File.Exists(input)) input = _apkBox.Text;
        if (!File.Exists(input)) { UiKit.Warn(this, "请先选择 APK 或先重打包"); return; }

        using (var sfd = new SaveFileDialog
        {
            Title = "签名并保存为",
            FileName = Path.GetFileNameWithoutExtension(input) + "-signed.apk",
            InitialDirectory = Path.GetDirectoryName(input),
            Filter = "APK (*.apk)|*.apk"
        })
        {
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            output = sfd.FileName;
        }

        Cursor = Cursors.WaitCursor;
        try { SignAndVerify(input, output); }
        finally { Cursor = Cursors.Default; }
    }

    void SignAndVerify(string input, string output)
    {
        var result = JarSigner.SignApk(input, output);
        Log("签名完成: " + output);
        Log("  条目: " + result.EntryCount + "    密钥: " + result.KeyPath);
        Log("  证书指纹: " + result.Thumbprint);
        try
        {
            string verify = JarSigner.VerifyApk(output);
            Log("  " + verify.Replace("\r\n", "\r\n  "));
            _status.Text = "已签名: " + output;
            UiKit.Info(this, "签名完成:\r\n" + output + "\r\n\r\n" + verify +
                             "\r\n\r\n内置签名为 v1 + v2 + v3，可直接用于 Android 11+ 安装（v1 兼容旧系统）。", "签名完成");
        }
        catch (Exception ex)
        {
            Log("  校验失败: " + ex.Message);
            UiKit.Warn(this, "已生成签名 APK，但校验失败: " + ex.Message);
        }
    }

    void Verify()
    {
        string target = _apkBox.Text;
        if (!File.Exists(target)) { UiKit.Warn(this, "请先选择 APK"); return; }
        try
        {
            string result = JarSigner.VerifyApk(target);
            Log(result);
            UiKit.Info(this, result, "签名校验（v1 + v2/v3）");
        }
        catch (Exception ex)
        {
            Log("校验失败: " + ex.Message);
            UiKit.Warn(this, "校验失败: " + ex.Message);
        }
    }
}
