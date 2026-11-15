using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Linq;

namespace FyManager;

// 网络存储：WebDAV / FTP 浏览器（列目录、下载、上传）。
// 凭据只保存在窗口内，不落盘；只使用 Basic 认证（FTP 为 USER/PASS）。
public class NetworkStorageForm : Form
{
    private sealed class Entry
    {
        public string Name;
        public string Url;
        public bool IsDir;
        public long Size = -1;
        public string Modified = "";
    }

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true   // 允许自签名内网 NAS
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    private readonly ComboBox _type;
    private readonly TextBox _url;
    private readonly TextBox _user;
    private readonly TextBox _pass;
    private readonly TextBox _pathBox;
    private readonly ListView _list;
    private readonly Label _status;

    private string _current = "";
    private bool _busy;

    public NetworkStorageForm()
    {
        Text = "网络存储 - WebDAV / FTP";
        Width = 1000;
        Height = 660;
        MinimumSize = new Size(760, 500);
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

        // ---- 连接参数 ----
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            BackColor = UiKit.Bar,
            Margin = Padding.Empty,
            Padding = new Padding(8, 5, 8, 3)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _type = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 6, 3)
        };
        _type.Items.AddRange(new object[] { "WebDAV", "FTP" });
        _type.SelectedIndex = 0;

        _url = UiKit.MakeInput("http://192.168.1.10:5005/dav/");
        _user = UiKit.MakeInput();
        _pass = UiKit.MakeInput();
        _pass.UseSystemPasswordChar = true;

        row1.Controls.Add(UiKit.MakeLabel("类型:", true), 0, 0);
        row1.Controls.Add(_type, 1, 0);
        row1.Controls.Add(UiKit.MakeLabel("地址:", true), 2, 0);
        row1.Controls.Add(_url, 3, 0);
        row1.Controls.Add(UiKit.MakeLabel("账号:", true), 4, 0);
        row1.Controls.Add(_user, 5, 0);
        row1.Controls.Add(UiKit.MakeLabel("密码:", true), 6, 0);
        row1.Controls.Add(_pass, 7, 0);

        // ---- 导航与操作 ----
        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiKit.Bar,
            Padding = new Padding(8, 5, 8, 5),
            WrapContents = false,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        row2.Controls.Add(UiKit.FlatButton("连接", (_, _) => _ = ConnectAsync(), 64));
        row2.Controls.Add(UiKit.FlatButton("上级", (_, _) => _ = UpAsync(), 60));
        row2.Controls.Add(UiKit.FlatButton("刷新", (_, _) => _ = RefreshAsync(), 60));
        row2.Controls.Add(UiKit.FlatButton("下载选中…", (_, _) => _ = DownloadAsync(), 96));
        row2.Controls.Add(UiKit.FlatButton("上传文件…", (_, _) => _ = UploadAsync(), 96));
        row2.Controls.Add(UiKit.FlatButton("关闭", (_, _) => Close(), 60));

        _pathBox = new TextBox
        {
            Width = 380,
            BackColor = UiKit.InputBg,
            ForeColor = UiKit.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(12, 0, 4, 0)
        };
        _pathBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = NavigateAsync(_pathBox.Text.Trim());
        };
        row2.Controls.Add(_pathBox);

        _list = UiKit.MakeList(("名称", 480, HorizontalAlignment.Left),
                               ("大小", 110, HorizontalAlignment.Right),
                               ("修改时间", 160, HorizontalAlignment.Left));
        _list.MultiSelect = false;
        _list.DoubleClick += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { OpenSelected(); e.Handled = true; } };

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "填写地址后点击「连接」。WebDAV 走 PROPFIND；FTP 走 LIST。",
            ForeColor = UiKit.TextDim,
            BackColor = UiKit.BgDark,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Margin = Padding.Empty
        };

        root.Controls.Add(row1, 0, 0);
        root.Controls.Add(row2, 0, 1);
        root.Controls.Add(_list, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);
    }

    bool IsWebDav => _type.SelectedIndex == 0;

    string Normalize(string url)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0) return "";
        if (!url.Contains("://", StringComparison.Ordinal))
            url = (IsWebDav ? "http://" : "ftp://") + url;
        if (!url.EndsWith("/")) url += "/";
        return url;
    }

    void SetBusy(bool busy, string text)
    {
        _busy = busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        if (text != null) _status.Text = text;
    }

    async Task ConnectAsync()
    {
        if (_busy) return;
        string url = Normalize(_url.Text);
        if (url.Length == 0) { UiKit.Warn(this, "请输入地址"); return; }
        _url.Text = url;
        await NavigateAsync(url);
    }

    async Task RefreshAsync()
    {
        if (_current.Length > 0) await NavigateAsync(_current);
    }

    async Task UpAsync()
    {
        if (_current.Length == 0) return;
        var uri = new Uri(_current);
        string path = uri.AbsolutePath.TrimEnd('/');
        int slash = path.LastIndexOf('/');
        string parent = slash <= 0 ? "/" : path[..(slash + 1)];
        var b = new UriBuilder(uri) { Path = parent };
        await NavigateAsync(b.Uri.ToString());
    }

    async Task NavigateAsync(string url)
    {
        if (_busy) return;
        url = Normalize(url);
        if (url.Length == 0) return;
        SetBusy(true, "正在读取目录: " + url);
        try
        {
            var entries = IsWebDav ? await ListWebDavAsync(url) : await ListFtpAsync(url);
            _current = url;
            _pathBox.Text = url;
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                foreach (var e in entries)
                {
                    var item = new ListViewItem(e.Name);
                    item.SubItems.Add(e.IsDir ? "<DIR>" : (e.Size >= 0 ? UiKit.SizeText(e.Size) : "—"));
                    item.SubItems.Add(e.Modified);
                    item.ForeColor = e.IsDir ? UiKit.Dir : UiKit.Text;
                    item.Tag = e;
                    _list.Items.Add(item);
                }
            }
            finally { _list.EndUpdate(); }
            _status.Text = entries.Count + " 个条目    —    " + url;
        }
        catch (Exception ex)
        {
            _status.Text = "读取失败: " + ex.Message;
            UiKit.Warn(this, "读取失败:\r\n" + ex.Message);
        }
        finally { SetBusy(false, null); }
    }

    void OpenSelected()
    {
        if (_list.SelectedItems.Count == 0) return;
        var e = _list.SelectedItems[0].Tag as Entry;
        if (e == null) return;
        if (e.IsDir) _ = NavigateAsync(e.Url);
        else _ = DownloadAsync();
    }

    // ---------------- WebDAV ----------------

    const string PropfindBody =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<d:propfind xmlns:d=\"DAV:\"><d:prop>" +
        "<d:displayname/><d:resourcetype/><d:getcontentlength/><d:getlastmodified/>" +
        "</d:prop></d:propfind>";

    HttpRequestMessage NewRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        if (_user.Text.Length > 0)
        {
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(_user.Text + ":" + _pass.Text));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        return req;
    }

    async Task<List<Entry>> ListWebDavAsync(string url)
    {
        using var req = NewRequest(new HttpMethod("PROPFIND"), url);
        req.Headers.TryAddWithoutValidation("Depth", "1");
        req.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");

        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                throw new Exception("认证失败 (" + (int)resp.StatusCode + ")，请检查账号密码");
            throw new Exception("服务器返回 " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
        }

        string xml = await resp.Content.ReadAsStringAsync();
        var doc = XDocument.Parse(xml);
        XNamespace d = "DAV:";
        var result = new List<Entry>();
        foreach (var r in doc.Descendants(d + "response"))
        {
            string href = (string)r.Element(d + "href");
            if (string.IsNullOrEmpty(href)) continue;
            var prop = r.Descendants(d + "prop").FirstOrDefault();
            bool isDir = prop?.Element(d + "resourcetype")?.Element(d + "collection") != null;
            long size = long.TryParse((string)prop?.Element(d + "getcontentlength"), out long s) ? s : -1;
            string modified = (string)prop?.Element(d + "getlastmodified") ?? "";
            if (modified.Length > 25) modified = modified[..25];

            string abs = ToAbsolute(url, href);
            string normAbs = abs.TrimEnd('/');
            string normCur = url.TrimEnd('/');
            if (string.Equals(normAbs, normCur, StringComparison.OrdinalIgnoreCase)) continue;

            string name = Uri.UnescapeDataString(normAbs[(normAbs.LastIndexOf('/') + 1)..]);
            if (name.Length == 0) continue;
            result.Add(new Entry { Name = name, Url = isDir ? abs.TrimEnd('/') + "/" : abs, IsDir = isDir, Size = size, Modified = modified });
        }
        result.Sort((a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    static string ToAbsolute(string baseUrl, string href)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var abs)) return abs.ToString();
        var b = new Uri(baseUrl);
        return new Uri(b, href).ToString();
    }

    // ---------------- FTP ----------------

    async Task<List<Entry>> ListFtpAsync(string url)
    {
#pragma warning disable SYSLIB0014
        var req = (FtpWebRequest)WebRequest.Create(url);
        req.Method = WebRequestMethods.Ftp.ListDirectoryDetails;
        req.Credentials = new NetworkCredential(_user.Text, _pass.Text);
        req.UseBinary = true;
        req.UsePassive = true;
        req.Timeout = 25000;
        req.ReadWriteTimeout = 25000;

        string listing;
        using (var resp = (FtpWebResponse)await req.GetResponseAsync())
        using (var reader = new StreamReader(resp.GetResponseStream() ?? Stream.Null, Encoding.UTF8))
            listing = await reader.ReadToEndAsync();
#pragma warning restore SYSLIB0014

        var result = new List<Entry>();
        foreach (string raw in listing.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var e = ParseFtpLine(line, url);
            if (e != null) result.Add(e);
        }
        result.Sort((a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    static readonly Regex UnixLine = new(
        @"^([d\-l])[rwx\-sStT]{9}\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(\w{3}\s+\d+\s+[\d:]+)\s+(.+)$",
        RegexOptions.Compiled);

    static readonly Regex WinLine = new(
        @"^(\d{2}-\d{2}-\d{2,4})\s+(\d{1,2}:\d{2}\s*[AP]M)\s+(<DIR>|\d+)\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    Entry ParseFtpLine(string line, string baseUrl)
    {
        try
        {
            var m = UnixLine.Match(line);
            if (m.Success)
            {
                string name = m.Groups[4].Value.Trim();
                if (name == "." || name == "..") return null;
                bool isDir = m.Groups[1].Value == "d";
                long size = long.TryParse(m.Groups[2].Value, out long s) ? s : -1;
                return new Entry
                {
                    Name = name,
                    Url = baseUrl + Uri.EscapeDataString(name) + (isDir ? "/" : ""),
                    IsDir = isDir,
                    Size = isDir ? -1 : size,
                    Modified = m.Groups[3].Value
                };
            }
            var w = WinLine.Match(line);
            if (w.Success)
            {
                string name = w.Groups[4].Value.Trim();
                if (name == "." || name == "..") return null;
                bool isDir = w.Groups[3].Value.Equals("<DIR>", StringComparison.OrdinalIgnoreCase);
                long size = isDir ? -1 : (long.TryParse(w.Groups[3].Value, out long s2) ? s2 : -1);
                return new Entry
                {
                    Name = name,
                    Url = baseUrl + Uri.EscapeDataString(name) + (isDir ? "/" : ""),
                    IsDir = isDir,
                    Size = size,
                    Modified = w.Groups[1].Value + " " + w.Groups[2].Value
                };
            }
        }
        catch { }
        return null;
    }

    // ---------------- 下载 / 上传 ----------------

    async Task DownloadAsync()
    {
        if (_list.SelectedItems.Count == 0) { UiKit.Warn(this, "请先选择要下载的文件"); return; }
        var e = _list.SelectedItems[0].Tag as Entry;
        if (e == null || e.IsDir) { UiKit.Warn(this, "请选择一个文件（目录请双击进入）"); return; }

        using var sfd = new SaveFileDialog { Title = "保存到", FileName = e.Name };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        if (_busy) return;
        SetBusy(true, "正在下载: " + e.Name);
        try
        {
            if (IsWebDav)
            {
                using var req = NewRequest(HttpMethod.Get, e.Url);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(sfd.FileName);
                await src.CopyToAsync(dst);
            }
            else
            {
#pragma warning disable SYSLIB0014
                var req = (FtpWebRequest)WebRequest.Create(e.Url);
                req.Method = WebRequestMethods.Ftp.DownloadFile;
                req.Credentials = new NetworkCredential(_user.Text, _pass.Text);
                req.UseBinary = true;
                req.UsePassive = true;
                using var resp = (FtpWebResponse)await req.GetResponseAsync();
                using var src = resp.GetResponseStream();
                using var dst = File.Create(sfd.FileName);
                src?.CopyTo(dst);
#pragma warning restore SYSLIB0014
            }
            _status.Text = "已下载: " + sfd.FileName + "    " + UiKit.SizeText(new FileInfo(sfd.FileName).Length);
        }
        catch (Exception ex)
        {
            _status.Text = "下载失败: " + ex.Message;
            UiKit.Warn(this, "下载失败:\r\n" + ex.Message);
        }
        finally { SetBusy(false, null); }
    }

    async Task UploadAsync()
    {
        if (_current.Length == 0) { UiKit.Warn(this, "请先连接并进入一个目录"); return; }
        using var ofd = new OpenFileDialog { Title = "选择要上传的文件", Filter = "所有文件 (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        if (_busy) return;

        string name = Path.GetFileName(ofd.FileName);
        string target = _current + Uri.EscapeDataString(name);
        SetBusy(true, "正在上传: " + name);
        try
        {
            if (IsWebDav)
            {
                using var req = NewRequest(HttpMethod.Put, target);
                req.Content = new StreamContent(File.OpenRead(ofd.FileName));
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                    throw new Exception("服务器返回 " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
            }
            else
            {
#pragma warning disable SYSLIB0014
                var req = (FtpWebRequest)WebRequest.Create(target);
                req.Method = WebRequestMethods.Ftp.UploadFile;
                req.Credentials = new NetworkCredential(_user.Text, _pass.Text);
                req.UseBinary = true;
                req.UsePassive = true;
                using var dst = await req.GetRequestStreamAsync();
                using var src = File.OpenRead(ofd.FileName);
                await src.CopyToAsync(dst);
                using var resp = (FtpWebResponse)await req.GetResponseAsync();
#pragma warning restore SYSLIB0014
            }
            _status.Text = "已上传: " + name + " → " + _current;
            await NavigateAsync(_current);
        }
        catch (Exception ex)
        {
            _status.Text = "上传失败: " + ex.Message;
            UiKit.Warn(this, "上传失败:\r\n" + ex.Message);
        }
        finally { SetBusy(false, null); }
    }
}
