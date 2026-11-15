using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace FyManager;

// 设备：通过 adb 连接 Android 设备（列表 / 设备信息 / 安装 APK / 截图 / shell）。
// 未安装 adb 时给出指引，可手动指定 adb.exe 路径并记住。
public class DeviceForm : Form
{
    private sealed class Settings
    {
        public string AdbPath { get; set; } = "";
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FYManager", "settings.json");

    private readonly TextBox _adbBox;
    private readonly ListView _devices;
    private readonly RichTextBox _output;
    private readonly TextBox _shell;
    private readonly Label _status;

    public DeviceForm()
    {
        Text = "设备 - ADB 设备管理";
        Width = 960;
        Height = 640;
        MinimumSize = new Size(700, 480);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _adbBox = UiKit.MakeInput();
        row1.Controls.Add(UiKit.MakeLabel("adb 路径:", true), 0, 0);
        row1.Controls.Add(_adbBox, 1, 0);
        row1.Controls.Add(UiKit.MakeButton("选择 adb…", (_, _) => PickAdb()), 2, 0);
        row1.Controls.Add(UiKit.MakeButton("刷新设备", (_, _) => RefreshDevices()), 3, 0);
        row1.Controls.Add(UiKit.MakeButton("保存", (_, _) => SaveAdb()), 4, 0);

        _devices = UiKit.MakeList(("序列号", 220, HorizontalAlignment.Left),
                                  ("状态", 90, HorizontalAlignment.Left),
                                  ("型号", 260, HorizontalAlignment.Left));
        _devices.MultiSelect = false;
        _devices.DoubleClick += (_, _) => DeviceInfo();

        var row3 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        _shell = new TextBox
        {
            Width = 300,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Font,
            Margin = new Padding(4, 0, 4, 0)
        };
        _shell.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; RunShell(); }
        };
        row3.Controls.Add(UiKit.FlatButton("设备信息", (_, _) => DeviceInfo(), 84));
        row3.Controls.Add(UiKit.FlatButton("安装 APK…", (_, _) => InstallApk(), 90));
        row3.Controls.Add(UiKit.FlatButton("截图…", (_, _) => Screenshot(), 70));
        row3.Controls.Add(UiKit.FlatButton("重启设备", (_, _) => Reboot(), 84));
        row3.Controls.Add(UiKit.FlatButton("清空输出", (_, _) => _output.Clear(), 84));
        row3.Controls.Add(_shell);
        row3.Controls.Add(UiKit.FlatButton("执行 shell", (_, _) => RunShell(), 90));

        _output = UiKit.MakeOutput();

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

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(_devices, 0, 1);
        root.Controls.Add(row3, 0, 2);
        root.Controls.Add(_output, 0, 3);
        root.Controls.Add(_status, 0, 4);
        Controls.Add(root);

        Shown += (_, _) =>
        {
            string adb = ResolveAdb();
            if (adb.Length > 0)
            {
                _adbBox.Text = adb;
                Log("使用 adb: " + adb);
                RefreshDevices();
            }
            else
            {
                Log("未找到 adb。安装 Android SDK Platform-Tools 后，把 adb.exe 路径填到上方，或将其加入 PATH。");
                Log("下载地址: https://developer.android.com/tools/releases/platform-tools");
                _status.Text = "未检测到 adb";
            }
        };
    }

    void Log(string text)
    {
        _output.AppendText(text + "\r\n");
        _output.ScrollToCaret();
    }

    static string LoadSavedAdb()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return "";
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
            return s?.AdbPath ?? "";
        }
        catch { return ""; }
    }

    void SaveAdb()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath) ?? ".");
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings { AdbPath = _adbBox.Text.Trim() },
                new JsonSerializerOptions { WriteIndented = true }));
            Log("已保存 adb 路径: " + _adbBox.Text.Trim());
            RefreshDevices();
        }
        catch (Exception ex) { UiKit.Warn(this, "保存失败: " + ex.Message); }
    }

    string ResolveAdb()
    {
        string saved = LoadSavedAdb();
        if (saved.Length > 0 && File.Exists(saved)) return saved;
        if (File.Exists(_adbBox.Text.Trim())) return _adbBox.Text.Trim();

        string fromPath = WhereAdb();
        if (fromPath.Length > 0) return fromPath;

        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Android", "platform-tools", "adb.exe"),
            Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe"),
            Path.Combine(AppContext.BaseDirectory, "adb.exe")
        };
        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        return "";
    }

    static string WhereAdb()
    {
        try
        {
            var psi = new ProcessStartInfo("where.exe", "adb") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p == null) return "";
            string line = p.StandardOutput.ReadLine();
            p.WaitForExit(3000);
            return !string.IsNullOrWhiteSpace(line) && File.Exists(line.Trim()) ? line.Trim() : "";
        }
        catch { return ""; }
    }

    void PickAdb()
    {
        using var ofd = new OpenFileDialog { Title = "选择 adb.exe", Filter = "adb.exe|adb.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        _adbBox.Text = ofd.FileName;
        SaveAdb();
    }

    string Adb => File.Exists(_adbBox.Text.Trim()) ? _adbBox.Text.Trim() : ResolveAdb();

    void RefreshDevices()
    {
        string adb = Adb;
        if (adb.Length == 0)
        {
            Log("未找到 adb，无法刷新设备。");
            return;
        }
        _adbBox.Text = adb;
        var (code, text) = RunAdb("devices -l", 15000);
        if (code != 0 && text.Length == 0) { Log("adb 执行失败（退出码 " + code + "）"); return; }

        _devices.BeginUpdate();
        try
        {
            _devices.Items.Clear();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                string serial = parts[0];
                string state = parts[1];
                string model = "";
                for (int i = 2; i < parts.Length; i++)
                    if (parts[i].StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                        model = parts[i]["model:".Length..].Replace('_', ' ');
                var item = new ListViewItem(serial);
                item.SubItems.Add(state);
                item.SubItems.Add(model);
                item.Tag = serial;
                item.ForeColor = state == "device" ? UiKit.Text : Color.FromArgb(230, 170, 90);
                _devices.Items.Add(item);
            }
        }
        finally { _devices.EndUpdate(); }

        _status.Text = _devices.Items.Count + " 台设备    —    adb: " + adb;
        Log("设备刷新完成: " + _devices.Items.Count + " 台");
        if (_devices.Items.Count == 0) Log("没有检测到设备。请确认 USB 调试已开启、数据线连接正常，并已执行 adb kill-server。");
    }

    string SelectedSerial()
    {
        return _devices.SelectedItems.Count > 0 ? _devices.SelectedItems[0].Tag as string : null;
    }

    string SerialOrWarn()
    {
        string serial = SelectedSerial();
        if (serial == null) UiKit.Warn(this, "请先在上方选择一台设备");
        return serial;
    }

    (int Code, string Text) RunAdb(string args, int timeoutMs = 30000)
    {
        string adb = Adb;
        if (adb.Length == 0) return (-1, "未找到 adb");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adb,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "无法启动 adb");
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "adb 超时（" + timeoutMs / 1000 + " 秒）");
            }
            p.WaitForExit();
            lock (sb) return (p.ExitCode, sb.ToString().Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    void DeviceInfo()
    {
        string serial = SerialOrWarn();
        if (serial == null) return;
        Cursor = Cursors.WaitCursor;
        try
        {
            var (code, text) = RunAdb("-s " + serial + " shell \"getprop ro.product.model; getprop ro.build.version.release; " +
                                      "getprop ro.build.version.sdk; getprop ro.product.cpu.abi; getprop ro.product.manufacturer\"", 20000);
            Log("---- 设备信息 [" + serial + "] ----");
            Log(text.Length > 0 ? text : "（无返回，退出码 " + code + "）");
        }
        finally { Cursor = Cursors.Default; }
    }

    void InstallApk()
    {
        string serial = SerialOrWarn();
        if (serial == null) return;
        using var ofd = new OpenFileDialog { Title = "选择要安装的 APK", Filter = "APK (*.apk)|*.apk|所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        Cursor = Cursors.WaitCursor;
        try
        {
            Log("正在安装: " + ofd.FileName);
            var (code, text) = RunAdb("-s " + serial + " install -r \"" + ofd.FileName + "\"", 180_000);
            Log(text.Length > 0 ? text : ("退出码 " + code));
            _status.Text = code == 0 && text.Contains("Success") ? "安装成功" : "安装可能失败（退出码 " + code + "）";
        }
        finally { Cursor = Cursors.Default; }
    }

    void Screenshot()
    {
        string serial = SerialOrWarn();
        if (serial == null) return;
        using var sfd = new SaveFileDialog { Title = "保存截图", Filter = "PNG 图片 (*.png)|*.png", FileName = "screenshot.png" };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        string adb = Adb;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adb,
                Arguments = "-s " + serial + " exec-out screencap -p",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) { UiKit.Warn(this, "无法启动 adb"); return; }
            using (var fs = File.Create(sfd.FileName))
                p.StandardOutput.BaseStream.CopyTo(fs);
            p.WaitForExit(30000);
            Log("截图已保存: " + sfd.FileName);
            _status.Text = "截图已保存: " + sfd.FileName;
        }
        catch (Exception ex) { UiKit.Warn(this, "截图失败: " + ex.Message); }
    }

    void Reboot()
    {
        string serial = SerialOrWarn();
        if (serial == null) return;
        if (!UiKit.Confirm(this, "确定重启设备 " + serial + " ?", "重启确认")) return;
        var (code, text) = RunAdb("-s " + serial + " reboot", 20000);
        Log("重启命令已发送（退出码 " + code + "）" + (text.Length > 0 ? "\r\n" + text : ""));
    }

    void RunShell()
    {
        string serial = SerialOrWarn();
        if (serial == null) return;
        string cmd = (_shell.Text ?? "").Trim();
        if (cmd.Length == 0) { UiKit.Warn(this, "请输入 shell 命令"); return; }
        Cursor = Cursors.WaitCursor;
        try
        {
            var (code, text) = RunAdb("-s " + serial + " shell " + cmd, 60000);
            Log("$ " + cmd);
            Log(text.Length > 0 ? text : "（无输出，退出码 " + code + "）");
        }
        finally { Cursor = Cursors.Default; }
    }
}
