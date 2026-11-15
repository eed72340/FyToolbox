using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FyManager;

// 内置终端：在应用内执行 cmd 命令，支持 cd 切换、历史记录、清屏。
public class TerminalForm : Form
{
    private readonly RichTextBox _output;
    private readonly TextBox _input;
    private readonly Label _status;
    private readonly List<string> _history = new();
    private int _historyIndex = -1;
    private string _cwd;

    public TerminalForm(string startDir)
    {
        Text = "终端";
        Width = 900;
        Height = 600;
        MinimumSize = new Size(640, 420);
        StartPosition = FormStartPosition.CenterParent;
        UiKit.Theme(this);

        _cwd = Directory.Exists(startDir) ? startDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        bar.Controls.Add(UiKit.FlatButton("清屏", (_, _) => _output.Clear(), 64));
        bar.Controls.Add(UiKit.FlatButton("打开当前目录", (_, _) => OpenDir(), 104));
        bar.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        _output = UiKit.MakeOutput();
        _output.Font = new Font("Consolas", 10f);

        var inputRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 5)
        };
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        inputRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _input = UiKit.MakeInput();
        _input.Font = new Font("Consolas", 10f);
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; RunCommand(); }
            else if (e.KeyCode == Keys.Up) { MoveHistory(-1); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { MoveHistory(1); e.Handled = true; }
        };
        var runBtn = UiKit.MakeButton("执行", (_, _) => RunCommand());
        var closeBtn = UiKit.MakeButton("关闭", (_, _) => Close());
        inputRow.Controls.Add(_input, 0, 0);
        inputRow.Controls.Add(runBtn, 1, 0);
        inputRow.Controls.Add(closeBtn, 2, 0);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = _cwd,
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(_output, 0, 1);
        root.Controls.Add(inputRow, 0, 2);

        // 状态栏单独放在底部，与输入行错开：把 root 再包一层
        var outer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiKit.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        outer.Controls.Add(root, 0, 0);
        outer.Controls.Add(_status, 0, 1);
        Controls.Add(outer);

        Shown += (_, _) =>
        {
            _status.Text = _cwd + "    （cmd /c，UTF-8 输出；cd 可切换目录）";
            Append("FY 工具箱 终端。当前目录: " + _cwd);
            Append("输入命令后回车执行；↑/↓ 浏览历史；cd <目录> 切换；cls 清屏。");
            Append("");
            _input.Focus();
        };
    }

    void Append(string text)
    {
        _output.AppendText(text + "\r\n");
        _output.ScrollToCaret();
    }

    void OpenDir()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _cwd + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Append("打开目录失败: " + ex.Message); }
    }

    void MoveHistory(int delta)
    {
        if (_history.Count == 0) return;
        _historyIndex = Math.Max(0, Math.Min(_history.Count - 1, _historyIndex < 0 ? _history.Count - 1 : _historyIndex + delta));
        _input.Text = _history[_historyIndex];
        _input.SelectionStart = _input.TextLength;
    }

    async void RunCommand()
    {
        string cmd = (_input.Text ?? "").Trim();
        if (cmd.Length == 0) return;
        _input.Clear();
        _history.Add(cmd);
        _historyIndex = -1;
        Append(_cwd + "> " + cmd);

        if (cmd.Equals("cls", StringComparison.OrdinalIgnoreCase))
        {
            _output.Clear();
            return;
        }

        if (cmd.Equals("cd", StringComparison.OrdinalIgnoreCase) || cmd.StartsWith("cd ", StringComparison.OrdinalIgnoreCase))
        {
            string arg = cmd.Length > 2 ? cmd[3..].Trim().Trim('"') : "";
            try
            {
                string target = arg.Length == 0
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : (Path.IsPathRooted(arg) ? arg : Path.Combine(_cwd, arg));
                if (Directory.Exists(target))
                {
                    _cwd = Path.GetFullPath(target);
                    _status.Text = _cwd;
                    Append("→ " + _cwd);
                }
                else Append("目录不存在: " + target);
            }
            catch (Exception ex) { Append("切换目录失败: " + ex.Message); }
            return;
        }

        _input.Enabled = false;
        try
        {
            var result = await Task.Run(() => Execute(cmd));
            if (result.Output.Length > 0) Append(result.Output.TrimEnd());
            if (result.ExitCode != 0) Append("(退出码 " + result.ExitCode + ")");
            Append("");
        }
        catch (Exception ex)
        {
            Append("执行失败: " + ex.Message);
        }
        finally
        {
            _input.Enabled = true;
            _input.Focus();
        }
    }

    private (int ExitCode, string Output) Execute(string cmd)
    {
        // 把命令写入临时 .cmd 文件，避免引号/换行在 /c 参数里被截断
        string bat = Path.Combine(Path.GetTempPath(), "fymanager-term-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(bat, "@echo off\r\nchcp 65001>nul\r\n" + cmd + "\r\n", new UTF8Encoding(false));
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/d /c \"" + bat + "\"",
                WorkingDirectory = _cwd,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "无法启动 cmd.exe");
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(120_000))
            {
                try { p.Kill(true); } catch { }
                return (-1, "命令超时（120 秒）已终止");
            }
            p.WaitForExit();
            lock (sb) return (p.ExitCode, sb.ToString());
        }
        finally
        {
            try { File.Delete(bat); } catch { }
        }
    }
}
