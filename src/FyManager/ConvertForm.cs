using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 格式转换：拖入文件 → 选目标格式 → 转换。
// 二进制文件在预览区直接显示二进制（hex）内容；exe→apk 走容器封装，执行前必须先确认合规提示。
public class ConvertForm : Form
{
    private readonly TextBox _pathBox;
    private readonly ComboBox _target;
    private readonly RichTextBox _preview;
    private readonly Label _info;
    private readonly Label _status;

    private string _src;

    public ConvertForm(string path = null)
    {
        Text = "格式转换";
        Width = 980;
        Height = 680;
        MinimumSize = new Size(760, 480);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        // ---- 源文件 ----
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _pathBox = UiKit.MakeInput();
        _pathBox.ReadOnly = true;
        var pickBtn = UiKit.MakeButton("选择文件…", (_, _) => PickFile());
        row1.Controls.Add(UiKit.MakeLabel("文件:", true), 0, 0);
        row1.Controls.Add(_pathBox, 1, 0);
        row1.Controls.Add(pickBtn, 2, 0);

        _info = new Label
        {
            Dock = DockStyle.Fill,
            Text = "把文件拖进窗口，或点击「选择文件…」。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.Bg,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        // ---- 目标格式 / 执行 ----
        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _target = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 8, 3)
        };
        AddTarget("ZIP 压缩包", "zip", ".zip");
        AddTarget("TAR 归档", "tar", ".tar");
        AddTarget("TAR.GZ", "targz", ".tar.gz");
        AddTarget("GZIP 单文件", "gz", ".gz");
        AddTarget("Brotli 单文件", "br", ".br");
        AddTarget("PNG 图片", "png", ".png");
        AddTarget("JPEG 图片", "jpg", ".jpg");
        AddTarget("BMP 图片", "bmp", ".bmp");
        AddTarget("GIF 图片", "gif", ".gif");
        AddTarget("UTF-8 文本", "utf8", ".txt");
        AddTarget("UTF-16LE 文本", "utf16le", ".txt");
        AddTarget("UTF-16BE 文本", "utf16be", ".txt");
        AddTarget("ASCII 文本", "ascii", ".txt");
        AddTarget("APK 容器（exe→apk）", "apk", ".apk");
        AddTarget("EXE 自解压（apk→exe）", "exe", ".exe");
        _target.SelectedIndex = 0;

        var runBtn = UiKit.MakeButton("开始转换", (_, _) => Convert());
        var closeBtn = UiKit.MakeButton("关闭", (_, _) => Close());

        row2.Controls.Add(UiKit.MakeLabel("目标格式:", true), 0, 0);
        row2.Controls.Add(_target, 1, 0);
        row2.SetColumnSpan(_target, 2);
        row2.Controls.Add(runBtn, 3, 0);
        row2.Controls.Add(closeBtn, 4, 0);
        row2.SetColumnSpan(closeBtn, 2);

        // ---- 预览 ----
        _preview = UiKit.MakeOutput();
        _preview.Font = new Font("Consolas", 9.5f);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "源文件预览：文本显示原文，二进制显示 hex。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(_info, 0, 1);
        root.Controls.Add(row2, 0, 2);
        root.Controls.Add(_preview, 0, 3);
        root.Controls.Add(_status, 0, 4);
        Controls.Add(root);

        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) LoadSource(paths[0]);
        };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; } };

        if (!string.IsNullOrEmpty(path) && File.Exists(path)) LoadSource(path);
    }

    void AddTarget(string name, string key, string ext)
    {
        _target.Items.Add(new TargetItem(name, key) { Ext = ext });
    }

    private sealed class TargetItem
    {
        public readonly string Name;
        public readonly string Key;
        public string Ext = "";
        public TargetItem(string name, string key) { Name = name; Key = key; }
        public override string ToString() => Name;
    }

    void PickFile()
    {
        using var ofd = new OpenFileDialog { Title = "选择要转换的文件", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) == DialogResult.OK) LoadSource(ofd.FileName);
    }

    void LoadSource(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { UiKit.Warn(this, "文件不存在: " + path); return; }
            _src = path;
            _pathBox.Text = path;

            bool binary = UiKit.LooksBinary(path);
            var head = new byte[(int)Math.Min(8192, fi.Length)];
            using (var fs = File.OpenRead(path))
                _ = fs.Read(head, 0, head.Length);

            if (binary)
            {
                _preview.Text = UiKit.HexDump(head, 0, 2048);
                _status.Text = "二进制文件：上方为前 2 KB 的二进制（hex）内容。";
            }
            else
            {
                _preview.Text = DecodeText(head);
                _status.Text = "文本文件：上方为前 8 KB 原文。";
            }
            _info.Text = string.Format("{0}    —    {1}    —    {2}", fi.Name, UiKit.SizeText(fi.Length), binary ? "二进制" : "文本");

            SelectDefaultTarget(Path.GetExtension(path));
        }
        catch (Exception ex)
        {
            UiKit.Warn(this, "读取失败: " + ex.Message);
        }
    }

    static string DecodeText(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        return Encoding.UTF8.GetString(data);
    }

    void SelectDefaultTarget(string ext)
    {
        ext = (ext ?? "").ToLowerInvariant();
        string key = ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".ico" or ".tif" or ".tiff" or ".webp" => "png",
            ".exe" or ".dll" => "apk",
            ".apk" => "exe",
            ".txt" or ".log" or ".cs" or ".java" or ".xml" or ".json" or ".ini" => "utf8",
            _ => "zip"
        };
        for (int i = 0; i < _target.Items.Count; i++)
        {
            if (_target.Items[i] is TargetItem t && t.Key == key)
            {
                _target.SelectedIndex = i;
                return;
            }
        }
    }

    void Convert()
    {
        if (string.IsNullOrEmpty(_src) || !File.Exists(_src))
        {
            UiKit.Warn(this, "请先选择或拖入一个文件");
            return;
        }
        if (!(_target.SelectedItem is TargetItem t)) return;

        if (t.Key == "apk")
        {
            if (!ComplianceForExeToApk()) return;
        }
        if (t.Key == "exe" && !_src.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
        {
            UiKit.Warn(this, "EXE 自解压只支持 .apk 源文件");
            return;
        }

        string extPart = t.Ext.TrimStart('.');
        string outPath = AskOutput(_src, extPart, t);
        if (string.IsNullOrEmpty(outPath)) return;

        Cursor = Cursors.WaitCursor;
        try
        {
            string summary = DoConvert(t, outPath);
            _status.Text = summary;
            UiKit.Info(this, summary, "转换完成");
        }
        catch (Exception ex)
        {
            _status.Text = "转换失败: " + ex.Message;
            UiKit.Warn(this, "转换失败: " + ex.Message);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    string AskOutput(string src, string ext, TargetItem t)
    {
        string dir = Path.GetDirectoryName(src) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(src);
        string suggested = baseName + "." + ext;
        using var sfd = new SaveFileDialog
        {
            Title = "保存为",
            InitialDirectory = dir,
            FileName = suggested,
            OverwritePrompt = true,
            Filter = t.Key switch
            {
                "png" => "PNG 图片 (*.png)|*.png",
                "jpg" => "JPEG 图片 (*.jpg)|*.jpg",
                "bmp" => "BMP 图片 (*.bmp)|*.bmp",
                "gif" => "GIF 图片 (*.gif)|*.gif",
                "zip" => "ZIP 压缩包 (*.zip)|*.zip",
                "tar" => "TAR 归档 (*.tar)|*.tar",
                "targz" => "TAR.GZ (*.tar.gz)|*.tar.gz",
                "gz" => "GZIP (*.gz)|*.gz",
                "br" => "Brotli (*.br)|*.br",
                "apk" => "APK 容器 (*.apk)|*.apk",
                "exe" => "自解压 EXE (*.exe)|*.exe",
                _ => "文本文件 (*.txt)|*.txt"
            }
        };
        return sfd.ShowDialog(this) == DialogResult.OK ? sfd.FileName : null;
    }

    string DoConvert(TargetItem t, string outPath)
    {
        switch (t.Key)
        {
            case "png":
            case "jpg":
            case "bmp":
            case "gif":
                ConvertImage(t.Key, _src, outPath);
                return "图片已转换: " + outPath;

            case "utf8":
            case "utf16le":
            case "utf16be":
            case "ascii":
                ConvertText(t.Key, _src, outPath);
                return "文本编码已转换: " + outPath;

            case "apk":
                WrapAsApk(_src, outPath);
                return "已生成容器 APK: " + outPath +
                       "\r\n\r\n说明: 这是把原文件放进 assets/ 的 ZIP 容器（.apk 后缀），" +
                       "不包含有效的 AndroidManifest，Android 无法直接安装或运行。";

            case "exe":
                ApkToExe.Convert(_src, outPath);
                return "已生成自解压 EXE: " + outPath +
                       "\r\n\r\n说明: 运行该 EXE 会把 APK 释放到 EXE 所在目录（若目录只读则释放到 Downloads）；" +
                       "检测到 adb 时会提示安装到已连接设备。";

            case "gz":
                CompressStream(_src, outPath, "gz");
                return "已生成 GZIP: " + outPath;

            case "br":
                CompressStream(_src, outPath, "br");
                return "已生成 Brotli: " + outPath;

            case "zip":
            case "tar":
            case "targz":
                ConvertContainer(t.Key, _src, outPath);
                return "已生成 " + t.Name + ": " + outPath;
        }
        throw new Exception("不支持的目标格式: " + t.Key);
    }

    // 压缩包 → 压缩包：先解包到临时目录，再按目标格式打包（ZIP/TAR/TAR.GZ）
    static void ConvertContainer(string key, string src, string outPath)
    {
        string temp = Path.Combine(Path.GetTempPath(), "fymanager-conv-" + Guid.NewGuid().ToString("N"));
        // 先写 staging 再原子换入，失败不会留下半个归档文件
        string staging = outPath + ".building-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        Directory.CreateDirectory(temp);
        try
        {
            bool isArchive = ArchiveUtil.TryDetect(src, out var kind) && kind != ArchiveKind.None;
            if (isArchive)
            {
                var options = new ExtractOptions();
                ArchiveUtil.ExtractAll(src, kind, temp, options);
            }
            else
            {
                File.Copy(src, Path.Combine(temp, Path.GetFileName(src)), true);
            }

            if (key == "zip")
            {
                ZipFile.CreateFromDirectory(temp, staging, CompressionLevel.Optimal, false);
            }
            else if (key == "tar")
            {
                System.Formats.Tar.TarFile.CreateFromDirectory(temp, staging, false);
            }
            else
            {
                string tarPath = staging + ".tar";
                try
                {
                    System.Formats.Tar.TarFile.CreateFromDirectory(temp, tarPath, false);
                    using var inFs = File.OpenRead(tarPath);
                    using var outFs = File.Create(staging);
                    using var gz = new GZipStream(outFs, CompressionLevel.Optimal);
                    inFs.CopyTo(gz);
                }
                finally { try { File.Delete(tarPath); } catch { } }
            }

            FileUtil.CommitFile(staging, outPath);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
            try { if (File.Exists(staging)) File.Delete(staging); } catch { }
        }
    }

    static void CompressStream(string src, string outPath, string kind)
    {
        using var inFs = File.OpenRead(src);
        using var outFs = File.Create(outPath);
        if (kind == "gz")
        {
            using var gz = new GZipStream(outFs, CompressionLevel.Optimal);
            inFs.CopyTo(gz);
        }
        else
        {
            using var br = new BrotliStream(outFs, CompressionLevel.Optimal);
            inFs.CopyTo(br);
        }
    }

    static void ConvertImage(string key, string src, string outPath)
    {
        using var fs = File.OpenRead(src);
        using var img = Image.FromStream(fs, false, true);
        if (key == "jpg")
        {
            // JPEG 不支持透明通道，先铺白底，避免透明区域变黑
            using var bmp = new Bitmap(img.Width, img.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.DrawImage(img, 0, 0, img.Width, img.Height);
            }
            bmp.Save(outPath, ImageFormat.Jpeg);
            return;
        }
        img.Save(outPath, key switch
        {
            "png" => ImageFormat.Png,
            "bmp" => ImageFormat.Bmp,
            "gif" => ImageFormat.Gif,
            _ => ImageFormat.Png
        });
    }

    static void ConvertText(string key, string src, string outPath)
    {
        byte[] data = File.ReadAllBytes(src);
        string text = DecodeText(data);
        Encoding enc = key switch
        {
            "utf8" => new UTF8Encoding(false),
            "utf16le" => new UnicodeEncoding(false, false),
            "utf16be" => new UnicodeEncoding(true, false),
            "ascii" => Encoding.ASCII,
            _ => new UTF8Encoding(false)
        };
        File.WriteAllText(outPath, text, enc);
    }

    // exe→apk：只做容器封装，不生成可执行 Android 应用；执行前必须确认合规提示
    bool ComplianceForExeToApk()
    {
        const string text =
            "【执行前确认 · exe→apk】\r\n\r\n" +
            "1. Windows 可执行文件（exe/dll）不能直接转换为可运行的 Android 应用，本功能只做“容器封装”：\r\n" +
            "   把原文件放入 APK（ZIP 容器）的 assets/ 目录，便于归档、传输与后续分析。\r\n" +
            "2. 产物没有有效的 AndroidManifest，Android 系统无法安装，也不会执行其中的 Windows 代码。\r\n" +
            "3. 请仅处理你拥有所有权或已获授权的文件；不得用于传播恶意代码、规避软件许可或侵害他人权益。\r\n" +
            "4. 全部处理在本机完成，不上传文件内容、无网络回连。\r\n\r\n" +
            "是否继续？";
        return UiKit.Confirm(this, text, "合规提示");
    }

    static void WrapAsApk(string src, string outPath)
    {
        if (File.Exists(outPath)) File.Delete(outPath);
        using var fs = File.Create(outPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var payload = zip.CreateEntry("assets/" + Path.GetFileName(src), CompressionLevel.Optimal);
        using (var dst = payload.Open())
        using (var srcFs = File.OpenRead(src))
            srcFs.CopyTo(dst);

        var readme = zip.CreateEntry("META-INF/MTPACK-README.txt", CompressionLevel.Optimal);
        using (var w = new StreamWriter(readme.Open(), new UTF8Encoding(false)))
        {
            w.Write("由 FY 工具箱 格式转换生成（容器封装）\r\n");
            w.Write("源文件: " + Path.GetFileName(src) + "\r\n");
            w.Write("说明: 本包不含有效 AndroidManifest，不可安装，不执行其中的 Windows 代码。\r\n");
        }
    }
}