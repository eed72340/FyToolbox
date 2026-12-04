using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FyManager;

/// <summary>长任务执行结果：Error 非空表示失败，Canceled 表示用户取消。</summary>
public sealed class ProgressOutcome
{
    public bool Canceled;
    public Exception Error;
}

/// <summary>
/// 模态进度窗：工作体放到线程池执行，支持取消与文本进度回调，避免解压/转换时界面假死。
/// </summary>
public sealed class ProgressDialog : Form
{
    readonly Label _label;
    readonly ProgressBar _bar;
    readonly Button _cancel;
    readonly CancellationTokenSource _cts = new();
    readonly ProgressOutcome _outcome = new ProgressOutcome();

    ProgressDialog(string title)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 130);
        BackColor = Color.FromArgb(30, 30, 36);
        ForeColor = Color.FromArgb(228, 228, 236);
        Font = new Font("Microsoft YaHei UI", 9F);

        _label = new Label
        {
            Text = "准备中…",
            AutoEllipsis = true,
            Bounds = new Rectangle(16, 16, 428, 40),
            ForeColor = Color.FromArgb(228, 228, 236)
        };
        _bar = new ProgressBar
        {
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 30,
            Bounds = new Rectangle(16, 62, 428, 18)
        };
        _cancel = new Button
        {
            Text = "取消",
            Bounds = new Rectangle(364, 92, 80, 26),
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.FromArgb(228, 228, 236)
        };
        _cancel.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 92);
        _cancel.Click += (s, e) =>
        {
            _cancel.Enabled = false;
            _label.Text = "正在取消…";
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        };
        Controls.Add(_label);
        Controls.Add(_bar);
        Controls.Add(_cancel);
    }

    /// <summary>模态执行 work；report 可在后台线程安全调用。</summary>
    public static ProgressOutcome Run(IWin32Window owner, string title, Action<Action<string>, CancellationToken> work)
    {
        using var dlg = new ProgressDialog(title);
        dlg.Shown += async (s, e) =>
        {
            CancellationToken token = dlg._cts.Token;
            try
            {
                await Task.Run(() => work(msg => dlg.Post(msg), token), token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { dlg._outcome.Canceled = true; }
            catch (Exception ex) { dlg._outcome.Error = ex; }
            finally
            {
                if (!dlg.IsDisposed) { dlg.DialogResult = DialogResult.OK; dlg.Close(); }
            }
        };
        dlg.ShowDialog(owner);
        return dlg._outcome;
    }

    void Post(string msg)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() => { if (!IsDisposed) _label.Text = msg; }));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }
}
