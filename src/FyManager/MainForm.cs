using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FyManager;

public class MainForm : Form
{
    // ---------------- 配色 ----------------
    static readonly Color ColBg = Color.FromArgb(38, 38, 42);
    static readonly Color ColBgDark = Color.FromArgb(30, 30, 34);
    static readonly Color ColBar = Color.FromArgb(45, 45, 48);
    static readonly Color ColRowAlt = Color.FromArgb(33, 33, 37);
    static readonly Color ColSel = Color.FromArgb(0, 120, 110);
    static readonly Color ColText = Color.White;
    static readonly Color ColTextDim = Color.FromArgb(178, 178, 190);
    static readonly Color ColDir = Color.FromArgb(112, 186, 255);
    static readonly Color ColLine = Color.FromArgb(62, 62, 68);

    const int ToolbarHeight = 38;
    const int StatusHeight = 26;
    const int BottomHeight = 250;
    const int HexToolbarHeight = 30;

    private readonly string _startDir;
    private readonly string _startFile;
    private SplitContainer _split;
    private TreeView _treeView;
    private ListView _listView;
    private RichTextBox _hexBox;
    private RichTextBox _infoBox;
    private StatusStrip _statusBar;
    private ToolStripStatusLabel _statusLabel;
    private ToolStrip _toolStrip;
    private ToolStrip _toolStrip2;
    private HexFile _currentHex;
    private TextBox _hexAddr;
    private TextBox _hexFilter;
    private Panel _hexToolbar;
    private TableLayoutPanel _bottomLayout;

    private string _currentDir = "";
    private bool _layingOut;
    private bool _suppressTreeSelect;
    private int _sortColumn = -1;
    private bool _sortAsc = true;
    private readonly Dictionary<TreeNode, Rectangle> _nodeBoxRects = new();

    public MainForm(string startDir, string startFile = null)
    {
        _startDir = startDir;
        _startFile = startFile;
        InitUI();
        LoadTree();
    }

    // ---------------- 界面 ----------------

    void InitUI()
    {
        Text = "FY 工具箱 - 文件管理器 (Windows 版)";
        Width = 1200;
        Height = 750;
        MinimumSize = new Size(840, 520);
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ColBg;
        ForeColor = ColText;
        DoubleBuffered = true;
        KeyPreview = true;

        _toolStrip = BuildToolStrip();
        _toolStrip2 = BuildToolStrip2();
        _statusBar = BuildStatusBar();
        _split = BuildSplit();

        // 三个顶层控件都在 OnLayout 中显式定位：工具栏(顶) / 状态栏(底) / 主体(中间)。
        // 不再依赖 Dock + z-order，容器永远不会盖住工具栏遮挡树的第一行。
        Controls.Add(_split);
        Controls.Add(_toolStrip);
        Controls.Add(_toolStrip2);
        Controls.Add(_statusBar);

        EnableFileDrop(this);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Back) { GoUp(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5) { OnRefresh(); e.Handled = true; }
        };
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_layingOut || _toolStrip == null || _statusBar == null || _split == null || _toolStrip2 == null) return;
        _layingOut = true;
        try
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int top = Math.Min(ToolbarHeight * 2, Math.Max(0, h));
            int bottom = Math.Min(StatusHeight, Math.Max(0, h - top));
            int body = Math.Max(0, h - top - bottom);

            _toolStrip.SetBounds(0, 0, w, Math.Min(ToolbarHeight, top));
            _toolStrip2.SetBounds(0, Math.Min(ToolbarHeight, top), w, Math.Min(ToolbarHeight, Math.Max(0, top - ToolbarHeight)));
            FitToolbarButtons(_toolStrip, w, 56);
            FitToolbarButtons(_toolStrip2, w, 64);
            _statusBar.SetBounds(0, top + body, w, bottom);
            _split.SetBounds(0, top, w, body);
            ClampSplitter();
        }
        finally { _layingOut = false; }
    }

    // 工具栏按钮按可用宽度自适应，窄窗口时不会被裁掉最后一个按钮
    void FitToolbarButtons(ToolStrip ts, int width, int minPer)
    {
        int buttons = 0, seps = 0;
        foreach (ToolStripItem it in ts.Items)
        {
            if (it is ToolStripSeparator) seps++;
            else buttons++;
        }
        if (buttons == 0) return;

        // 「合规」是特意缩小的按钮，不参与均分
        var fixedWidth = new List<ToolStripItem>();
        foreach (ToolStripItem it in ts.Items)
            if (it.Name == "SmallCompliance") fixedWidth.Add(it);

        int fixedTotal = fixedWidth.Sum(i => i.Width);
        int flexButtons = buttons - fixedWidth.Count;
        int avail = width - 30 - seps * 8 - fixedTotal;
        int per = flexButtons <= 0 ? 0 : Math.Max(minPer, Math.Min(88, avail / flexButtons));
        foreach (ToolStripItem it in ts.Items)
        {
            if (it is ToolStripSeparator) it.Width = 8;
            else if (!fixedWidth.Contains(it)) it.Width = per;
        }
    }

    // 名称列吃掉剩余宽度，避免窄窗口出现横向滚动条
    static void FitColumns(ListView lv)
    {
        if (lv.Columns.Count < 4) return;
        int avail = lv.ClientSize.Width - 8;
        if (avail < 200) return;
        int nameW = Math.Max(110, avail - (lv.Columns[1].Width + lv.Columns[2].Width + lv.Columns[3].Width));
        if (lv.Columns[0].Width != nameW)
        {
            lv.Columns[0].Width = nameW;
            lv.Invalidate(true);
        }
    }

    const int MinLeft = 150;
    const int MinRight = 300;

    void ClampSplitter()
    {
        if (_split.Width <= 0) return;
        try
        {
            int min = MinLeft;
            int max = _split.Width - _split.SplitterWidth - MinRight;
            if (max <= min) max = Math.Max(min, _split.Width - _split.SplitterWidth - 25);
            if (max <= min) return;
            if (_split.SplitterDistance < min) _split.SplitterDistance = min;
            else if (_split.SplitterDistance > max) _split.SplitterDistance = max;
        }
        catch { }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            _split.SplitterDistance = Math.Max(MinLeft, Math.Min(300, _split.Width / 3));
            ClampSplitter();
        }
        catch { }
        _treeView.TopNode = _treeView.Nodes.Count > 0 ? _treeView.Nodes[0] : null;
        _listView.Focus();

        // 通过命令行/“拖到 exe 图标”启动某个文件时，定位到所在目录并打开
        if (!string.IsNullOrEmpty(_startFile) && File.Exists(_startFile))
        {
            string file = _startFile;
            BeginInvoke(new Action(() => RevealFile(file, openArchive: true)));
        }
    }

    ToolStrip BuildToolStrip()
    {
        var ts = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Dock = DockStyle.None,
            AutoSize = false,
            Height = ToolbarHeight,
            BackColor = ColBar,
            ForeColor = ColText,
            Padding = new Padding(8, 0, 8, 0),
            Font = new Font("Segoe UI", 9f)
        };

        ToolStripButton AddTool(string text, EventHandler handler, string name = null, int width = 88, string tip = null)
        {
            var btn = new ToolStripButton(text)
            {
                Name = name ?? "",
                ToolTipText = tip ?? text,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                AutoSize = false,
                Width = width,
                ForeColor = ColText
            };
            btn.Click += handler;
            ts.Items.Add(btn);
            return btn;
        }

        AddTool("上级", (s, e) => GoUp());
        AddTool("打开目录", (s, e) => OpenFolderDialog());
        ts.Items.Add(new ToolStripSeparator());
        AddTool("刷新", (s, e) => OnRefresh());
        AddTool("新建目录", (s, e) => OnNewFolder());
        AddTool("重命名", (s, e) => OnRename());
        AddTool("删除", (s, e) => OnDelete());
        ts.Items.Add(new ToolStripSeparator());
        AddTool("十六进制", (s, e) => OnToggleHex());
        AddTool("APK 解析", (s, e) => OnAnalyzeApk());
        AddTool("压缩包预览", (s, e) => OnArchivePreview());
        AddTool("提取字符串", (s, e) => OnDumpStrings());
        AddTool("文件信息", (s, e) => OnFileInfo());
        AddTool("反编译", (s, e) => OnDecompile());
        AddTool("合规", (s, e) => OnCompliance(), "SmallCompliance", 46, "合规说明");
        return ts;
    }

    // 第二行工具栏：高级工具入口（二进制解析 / 格式转换 / 双窗口 / 压缩包编辑 / APK 工坊 / 设备 / 网络存储 / 终端 / 插件 / DEX）
    ToolStrip BuildToolStrip2()
    {
        var ts = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Dock = DockStyle.None,
            AutoSize = false,
            Height = ToolbarHeight,
            BackColor = ColBgDark,
            ForeColor = ColText,
            Padding = new Padding(8, 0, 8, 0),
            Font = new Font("Segoe UI", 9f)
        };

        void AddTool(string text, EventHandler handler, string tip)
        {
            var btn = new ToolStripButton(text)
            {
                ToolTipText = tip,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                AutoSize = false,
                Width = 90,
                ForeColor = ColText
            };
            btn.Click += handler;
            ts.Items.Add(btn);
        }

        AddTool("编辑", (s, e) => OnEditFile(), "用内置文本 / HEX 编辑器打开选中文件");
        AddTool("二进制解析", (s, e) => OnBinaryParse(), "逐行解析二进制文件（8/16/32 字节行宽、整数/浮点视图）");
        AddTool("格式转换", (s, e) => OnConvert(), "拖入文件并选择目标格式进行转换");
        ts.Items.Add(new ToolStripSeparator());
        AddTool("双窗口", (s, e) => OnDualPane(), "左右双窗口，支持复制/移动/编辑");
        AddTool("压缩包编辑", (s, e) => OnArchiveEdit(), "增量编辑 ZIP/APK 内容");
        AddTool("APK 工坊", (s, e) => OnApkStudio(), "APK 解包 - 修改 - 重打包 - 签名全流程");
        ts.Items.Add(new ToolStripSeparator());
        AddTool("设备", (s, e) => OnDevice(), "ADB 设备管理");
        AddTool("网络存储", (s, e) => OnNetworkStorage(), "WebDAV / FTP 浏览与传输");
        AddTool("终端", (s, e) => OnTerminal(), "内置命令行终端");
        AddTool("插件", (s, e) => OnPlugins(), "加载扩展插件");
        AddTool("DEX 工具", (s, e) => OnDexTool(), "高级 DEX 解析：类 / 方法 / 字段 / 字符串 / 代码搜索");

        // 扩展工具分组：全部功能永久免费，不再做任何会员校验
        var extraTools = new ToolStripDropDownButton("扩展工具")
        {
            ToolTipText = "Hex 对比器 / 自定义字典 / 自定义图标",
            DisplayStyle = ToolStripItemDisplayStyle.Text,
            AutoSize = false,
            Width = 90,
            ForeColor = ColText
        };
        void AddExtraItem(string text, EventHandler handler)
        {
            var item = new ToolStripMenuItem(text)
            {
                ForeColor = ColText,
                BackColor = ColBgDark
            };
            item.Click += handler;
            extraTools.DropDownItems.Add(item);
        }
        AddExtraItem("Hex 对比器", (s, e) => OnHexCompare());
        AddExtraItem("自定义字典", (s, e) => OnDictionaries());
        AddExtraItem("自定义图标", (s, e) => OnCustomIcons());
        ts.Items.Add(extraTools);

        return ts;
    }

    StatusStrip BuildStatusBar()
    {
        var bar = new StatusStrip
        {
            Dock = DockStyle.None,
            AutoSize = false,
            Height = StatusHeight,
            BackColor = ColBgDark,
            ForeColor = ColText,
            SizingGrip = false
        };
        _statusLabel = new ToolStripStatusLabel("就绪") { ForeColor = ColText, Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        bar.Items.Add(_statusLabel);
        return bar;
    }

    SplitContainer BuildSplit()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.None,
            BorderStyle = BorderStyle.None,
            SplitterWidth = 4,
            FixedPanel = FixedPanel.Panel1,
            TabStop = false,
            BackColor = ColLine
        };
        split.Panel1.BackColor = ColBg;
        split.Panel2.BackColor = ColBg;

        // 左：目录树
        _treeView = new BufferedTreeView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            HideSelection = false,
            ShowLines = false,
            ShowRootLines = false,
            ShowPlusMinus = true,
            FullRowSelect = true,
            ItemHeight = 22,
            Indent = 18,
            BackColor = ColBg,
            ForeColor = ColText,
            Font = new Font("Segoe UI", 9.5f),
            LineColor = ColLine,
            PathSeparator = "\\",
            DrawMode = TreeViewDrawMode.OwnerDrawAll   // 系统未获焦时会把选中行画成白底，白字看不见，改自绘
        };
        _treeView.DrawNode += OnDrawTreeNode;
        _treeView.NodeMouseClick += (_, e) =>
        {
            if (e.Node == null || e.Button != MouseButtons.Left) return;
            if (_nodeBoxRects.TryGetValue(e.Node, out var box) && box.Contains(e.X, e.Y))
            {
                EnsureNodeChildren(e.Node);
                e.Node.Toggle();
            }
        };
        _treeView.AfterSelect += (_, e) => { if (e.Node != null && !_suppressTreeSelect) OnNodeSelected(); };
        _treeView.BeforeExpand += (_, e) => { if (e.Node != null) EnsureNodeChildren(e.Node); };
        _treeView.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Node == null) return;
            EnsureNodeChildren(e.Node);
            if (e.Node.Tag is string p && p.Length > 0)
            {
                e.Node.Expand();
                _suppressTreeSelect = false;
                _treeView.SelectedNode = e.Node;
                OnNodeSelected();
            }
        };
        split.Panel1.Padding = new Padding(6, 4, 0, 0);
        split.Panel1.Controls.Add(_treeView);

        // 右：文件列表 + 底部信息/Hex
        _listView = BuildListView();

        BuildBottomPanel();

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = ColBg,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, BottomHeight));
        _listView.Dock = DockStyle.Fill;
        right.Controls.Add(_listView, 0, 0);
        right.Controls.Add(_bottomLayout, 0, 1);
        split.Panel2.Controls.Add(right);
        return split;
    }

    void BuildBottomPanel()
    {
        // Hex 工具条：地址跳转 / hex 搜索
        _hexToolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = ColBar,
            Margin = Padding.Empty,
            Padding = new Padding(6, 2, 6, 2)
        };
        ((TableLayoutPanel)_hexToolbar).ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        ((TableLayoutPanel)_hexToolbar).ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        ((TableLayoutPanel)_hexToolbar).ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        ((TableLayoutPanel)_hexToolbar).ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        ((TableLayoutPanel)_hexToolbar).RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var addrLabel = new Label { Text = "地址:", Dock = DockStyle.Fill, ForeColor = ColTextDim, TextAlign = ContentAlignment.MiddleLeft };
        _hexAddr = new TextBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(56, 56, 62), ForeColor = ColText, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 4, 6, 4) };
        var filterLabel = new Label { Text = "搜索:", Dock = DockStyle.Fill, ForeColor = ColTextDim, TextAlign = ContentAlignment.MiddleLeft };
        _hexFilter = new TextBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(56, 56, 62), ForeColor = ColText, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 4, 0, 4) };

        ((TableLayoutPanel)_hexToolbar).Controls.Add(addrLabel, 0, 0);
        ((TableLayoutPanel)_hexToolbar).Controls.Add(_hexAddr, 1, 0);
        ((TableLayoutPanel)_hexToolbar).Controls.Add(filterLabel, 2, 0);
        ((TableLayoutPanel)_hexToolbar).Controls.Add(_hexFilter, 3, 0);

        _hexAddr.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { JumpHex(); e.Handled = true; e.SuppressKeyPress = true; } };
        _hexFilter.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { SearchInHex(); e.Handled = true; e.SuppressKeyPress = true; } };

        _infoBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            BorderStyle = BorderStyle.None,
            BackColor = ColBgDark,
            ForeColor = Color.FromArgb(0, 170, 152),
            Font = new Font("Consolas", 9.5f),
            DetectUrls = false,
            Margin = Padding.Empty
        };

        _hexBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BorderStyle = BorderStyle.None,
            BackColor = ColBgDark,
            ForeColor = Color.FromArgb(196, 196, 200),
            Font = new Font("Consolas", 10f),
            Visible = false,
            Margin = Padding.Empty
        };

        _bottomLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = ColBgDark,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _bottomLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0f));
        _bottomLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _bottomLayout.Controls.Add(_hexToolbar, 0, 0);
        _bottomLayout.Controls.Add(_infoBox, 0, 1);
        _bottomLayout.Controls.Add(_hexBox, 0, 1);
    }

    ListView BuildListView()
    {
        var lv = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            MultiSelect = false,
            FullRowSelect = true,
            HideSelection = false,
            OwnerDraw = true,
            ShowItemToolTips = true,
            BorderStyle = BorderStyle.None,
            BackColor = ColBg,
            ForeColor = ColText,
            Font = new Font("Segoe UI", 9.5f),
            Margin = Padding.Empty,
            GridLines = false
        };
        lv.Columns.Add("名称", 330, HorizontalAlignment.Left);
        lv.Columns.Add("类型", 180, HorizontalAlignment.Left);
        lv.Columns.Add("大小", 100, HorizontalAlignment.Right);
        lv.Columns.Add("修改时间", 150, HorizontalAlignment.Left);

        lv.SizeChanged += (s, _) => FitColumns((ListView)s);
        lv.DrawColumnHeader += OnDrawColumnHeader;
        lv.DrawItem += OnDrawListItem;
        lv.DrawSubItem += OnDrawListSubItem;
        lv.DoubleClick += (_, _) => OnItemDoubleClick();
        lv.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { OnItemDoubleClick(); e.Handled = true; }
            else if (e.KeyCode == Keys.Back) { GoUp(); e.Handled = true; }
        };
        lv.ColumnClick += (_, e) =>
        {
            if (_sortColumn == e.Column) _sortAsc = !_sortAsc;
            else { _sortColumn = e.Column; _sortAsc = true; }
            lv.ListViewItemSorter = new ListItemComparer(_sortColumn, _sortAsc);
        };

        var ctx = new ContextMenuStrip { BackColor = Color.FromArgb(50, 50, 56), ForeColor = ColText };
        ctx.Items.Add(new ToolStripMenuItem("打开", null, (s, e) => OnItemDoubleClick()));
        ctx.Items.Add(new ToolStripMenuItem("编辑", null, (s, e) => OnEditFile()));
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add(new ToolStripMenuItem("二进制解析", null, (s, e) => OnBinaryParse()));
        ctx.Items.Add(new ToolStripMenuItem("格式转换", null, (s, e) => OnConvert()));
        ctx.Items.Add(new ToolStripMenuItem("压缩包预览", null, (s, e) => OnArchivePreview()));
        ctx.Items.Add(new ToolStripMenuItem("压缩包编辑", null, (s, e) => OnArchiveEdit()));
        ctx.Items.Add(new ToolStripMenuItem("APK 工坊", null, (s, e) => OnApkStudio()));
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add(new ToolStripMenuItem("在资源管理器中显示", null, (s, e) => OpenSelected()));
        ctx.Items.Add(new ToolStripMenuItem("复制路径", null, (s, e) =>
        {
            string p = SelectedPath();
            if (!string.IsNullOrEmpty(p)) { try { Clipboard.SetText(p); SetStatus("已复制路径: " + p); } catch { } }
        }));
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add(new ToolStripMenuItem("重命名", null, (s, e) => OnRename()));
        ctx.Items.Add(new ToolStripMenuItem("删除", null, (s, e) => OnDelete()));
        lv.ContextMenuStrip = ctx;
        return lv;
    }

    // ---- 自绘文件列表（OwnerDraw 必须自己画列头与每一行，否则整块空白）----

    void OnDrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(ColBar)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var pen = new Pen(ColLine))
        {
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
        var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header.Text, Font, rect, Color.FromArgb(228, 228, 236), flags);
    }

    void OnDrawListItem(object sender, DrawListViewItemEventArgs e)
    {
        Color bg = e.Item.Selected ? ColSel : (e.ItemIndex % 2 == 0 ? ColBg : ColRowAlt);
        using (var b = new SolidBrush(bg))
            e.Graphics.FillRectangle(b, new Rectangle(0, e.Bounds.Y, _listView.ClientSize.Width, e.Bounds.Height));
    }

    void OnDrawListSubItem(object sender, DrawListViewSubItemEventArgs e)
    {
        ListViewItem item = e.Item;
        bool selected = item.Selected;
        Color bg = selected ? ColSel : (item.Index % 2 == 0 ? ColBg : ColRowAlt);
        using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);

        string text = e.SubItem?.Text ?? "";
        bool isDir = item.SubItems.Count > 1 && item.SubItems[1].Text == "目录";
        Color fg = selected
            ? Color.White
            : e.ColumnIndex == 0
                ? (isDir ? ColDir : ColText)
                : (isDir && e.ColumnIndex == 1 ? ColDir : ColTextDim);

        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (e.ColumnIndex == 2) flags |= TextFormatFlags.Right;
        var rect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Font, rect, fg, flags);
    }

    // ---- 自绘目录树：深色主题 + 选中行统一用青绿底白字，不再出现白底白字 ----
    void OnDrawTreeNode(object sender, DrawTreeNodeEventArgs e)
    {
        if (e.Node == null) return;
        var g = e.Graphics;
        bool selected = ReferenceEquals(_treeView.SelectedNode, e.Node);
        var row = new Rectangle(0, e.Bounds.Y, _treeView.ClientSize.Width, e.Bounds.Height);
        using (var b = new SolidBrush(selected ? ColSel : ColBg)) g.FillRectangle(b, row);

        // 展开/折叠方框（替代系统加号，配色统一）
        if (e.Node.Nodes.Count > 0)
        {
            int by = e.Bounds.Y + (e.Bounds.Height - 9) / 2;
            var box = new Rectangle(e.Bounds.Left - 15, by, 9, 9);
            _nodeBoxRects[e.Node] = box;
            using (var pen = new Pen(Color.FromArgb(160, 160, 172)))
            {
                g.DrawRectangle(pen, box);
                g.DrawLine(pen, box.Left + 2, box.Top + 4, box.Right - 2, box.Top + 4);
                if (!e.Node.IsExpanded) g.DrawLine(pen, box.Left + 4, box.Top + 2, box.Left + 4, box.Bottom - 3);
            }
        }

        Color fg = selected ? Color.White : e.Node.ForeColor;
        if (selected) fg = Color.White;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var tr = new Rectangle(e.Bounds.Left + 2, e.Bounds.Y,
                               Math.Max(0, _treeView.ClientSize.Width - e.Bounds.Left - 6), e.Bounds.Height);
        TextRenderer.DrawText(g, e.Node.Text, e.Node.NodeFont ?? Font, tr, fg, flags);
    }

    private sealed class ListItemComparer : System.Collections.IComparer
    {
        private readonly int _col;
        private readonly bool _asc;
        public ListItemComparer(int col, bool asc) { _col = col; _asc = asc; }

        public int Compare(object x, object y)
        {
            var a = (ListViewItem)x;
            var b = (ListViewItem)y;
            if (a == null || b == null) return 0;
            bool aDir = a.SubItems.Count > 1 && a.SubItems[1].Text == "目录";
            bool bDir = b.SubItems.Count > 1 && b.SubItems[1].Text == "目录";
            if (aDir != bDir) return aDir ? -1 : 1;      // 目录始终在前
            int col = Math.Min(_col, Math.Min(a.SubItems.Count, b.SubItems.Count) - 1);
            if (col < 0) col = 0;
            int cmp;
            if (col == 2) cmp = ParseSize(a.SubItems[2].Text).CompareTo(ParseSize(b.SubItems[2].Text));
            else cmp = string.Compare(a.SubItems[col].Text, b.SubItems[col].Text, StringComparison.OrdinalIgnoreCase);
            return _asc ? cmp : -cmp;
        }

        static long ParseSize(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return long.TryParse(s.Replace(",", "").Trim(), out long v) ? v : 0;
        }
    }

    void SetStatus(string text)
    {
        if (_statusLabel != null) _statusLabel.Text = text;
    }

    void SetHexMode(bool hex)
    {
        if (_hexToolbar == null || _hexBox == null || _infoBox == null || _bottomLayout == null) return;
        _hexToolbar.Visible = hex;
        _hexBox.Visible = hex;
        _infoBox.Visible = !hex;
        try { _bottomLayout.RowStyles[0].Height = hex ? HexToolbarHeight : 0f; } catch { }
        if (hex) _hexBox.BringToFront(); else _infoBox.BringToFront();
    }

    // ---------------- 目录树 ----------------

    static TreeNode PendingNode() => new TreeNode("…") { Tag = null };

    static bool HasPending(TreeNode node)
    {
        foreach (TreeNode c in node.Nodes) if (c.Tag == null) return true;
        return false;
    }

    void LoadTree()
    {
        _treeView.BeginUpdate();
        try
        {
            _treeView.Nodes.Clear();
            var root = new TreeNode("此电脑") { Tag = "" };
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed &&
                        drive.DriveType != DriveType.Removable &&
                        drive.DriveType != DriveType.Network) continue;
                    string path = drive.RootDirectory.FullName;
                    string label = drive.Name.TrimEnd('\\');
                    try
                    {
                        if (drive.IsReady)
                        {
                            string vol = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "" : " " + drive.VolumeLabel;
                            label += vol + " (" + (drive.TotalSize / 1024 / 1024 / 1024) + " GB)";
                        }
                    }
                    catch { }
                    var node = new TreeNode(label) { Tag = path, ToolTipText = path };
                    node.Nodes.Add(PendingNode());   // 懒加载：不预先探测是否有子目录
                    root.Nodes.Add(node);
                }
                catch { }
            }
            _treeView.Nodes.Add(root);
            root.Expand();
        }
        finally { _treeView.EndUpdate(); }

        // 关键：强制从第 0 行开始，避免第一行（此电脑 / C 盘）被滚出可视区或裁切
        _treeView.TopNode = _treeView.Nodes.Count > 0 ? _treeView.Nodes[0] : null;

        // 启动时只填充右侧列表，不同步选中树节点：
        // 否则按 _startDir（如桌面深层路径）逐级展开会把 C:/ 顶出可视区，
        // 正是用户反馈的"第一行被遮住看不到"。树保持停在最顶端。
        string start = ResolveStartDir(_startDir);
        PopulateList(start);
        _treeView.TopNode = _treeView.Nodes.Count > 0 ? _treeView.Nodes[0] : null;
        _treeView.SelectedNode = null;   // 启动时右侧显示的是 _startDir，树不该假装选中"此电脑"
    }

    static string ResolveStartDir(string dir)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return Path.GetFullPath(dir);
        }
        catch { }
        try
        {
            foreach (var d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && d.IsReady) return d.RootDirectory.FullName;
        }
        catch { }
        return "C:\\";
    }

    void EnsureNodeChildren(TreeNode node)
    {
        if (node == null) return;
        if (!(node.Tag is string dir) || dir.Length == 0) return;
        if (node.Nodes.Count > 0 && !HasPending(node)) return;

        _treeView.BeginUpdate();
        try
        {
            node.Nodes.Clear();
            foreach (var sub in SafeDirs(dir))
            {
                var child = new TreeNode(sub.Name) { Tag = sub.FullName, ToolTipText = sub.FullName };
                try
                {
                    if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        child.ForeColor = Color.FromArgb(142, 142, 152);
                }
                catch { }
                child.Nodes.Add(PendingNode());   // 懒加载：展开时才枚举子目录，避免逐目录探测
                node.Nodes.Add(child);
            }
        }
        finally { _treeView.EndUpdate(); }
    }

    static List<DirectoryInfo> SafeDirs(string dir)
    {
        var list = new List<DirectoryInfo>();
        try
        {
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
            {
                try { list.Add(d); } catch { }
            }
        }
        catch { }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    void OnNodeSelected()
    {
        if (_suppressTreeSelect) return;
        if (!(_treeView.SelectedNode?.Tag is string dir) || dir.Length == 0) return;
        PopulateList(dir);
    }

    void SyncTree(string path)
    {
        var node = EnsurePathNode(path);
        if (node == null) return;
        _suppressTreeSelect = true;
        try
        {
            node.EnsureVisible();              // 自动展开所有祖先节点
            _treeView.SelectedNode = node;     // 触发 AfterSelect 前已被抑制，避免重复枚举
        }
        finally { _suppressTreeSelect = false; }
    }

    // 从"此电脑"开始沿路径逐级展开，必要时枚取子目录，返回最深能匹配到的节点。
    // 懒加载树下只有已展开的分支在内存里，直接递归查找会找不到深层目录。
    TreeNode EnsurePathNode(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try { full = Path.GetFullPath(path); } catch { return null; }
        string norm = full.TrimEnd('\\');
        if (_treeView.Nodes.Count == 0) return null;
        TreeNode root = _treeView.Nodes[0];
        if (norm.Length <= 2) return MatchChild(root, norm) ?? root;   // 盘符根目录 "D:"

        string rootPath = (Path.GetPathRoot(full) ?? "").TrimEnd('\\');
        TreeNode current = MatchChild(root, rootPath);
        if (current == null) return root;

        string rest = norm.Substring(rootPath.Length).TrimStart('\\');
        foreach (string part in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            EnsureNodeChildren(current);
            var next = MatchChild(current, null, part);
            if (next == null) break;
            current = next;
        }
        return current;
    }

    static TreeNode MatchChild(TreeNode parent, string fullPath, string name = null)
    {
        foreach (TreeNode c in parent.Nodes)
        {
            if (!(c.Tag is string t)) continue;
            if (name != null)
            {
                if (string.Equals(c.Text, name, StringComparison.OrdinalIgnoreCase)) return c;
            }
            else if (fullPath != null && string.Equals(t.TrimEnd('\\'), fullPath, StringComparison.OrdinalIgnoreCase)) return c;
        }
        return null;
    }

    // ---------------- 文件列表 ----------------

    void PopulateList(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        _currentDir = dir;

        _listView.BeginUpdate();
        int dirCount = 0, fileCount = 0;
        string error = null;
        try
        {
            _listView.Items.Clear();
            _currentHex = null;
            SetHexMode(false);
            _infoBox.Clear();

            var dirs = new List<DirectoryInfo>();
            var files = new List<FileInfo>();
            try
            {
                var di = new DirectoryInfo(dir);
                if (!di.Exists) error = "目录不存在: " + dir;
                else
                {
                    foreach (var d in di.EnumerateDirectories())
                    {
                        try { dirs.Add(d); } catch { }
                    }
                    foreach (var f in di.EnumerateFiles())
                    {
                        try { files.Add(f); } catch { }
                    }
                }
            }
            catch (Exception ex) { error = ex.Message; }

            dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            foreach (var d in dirs)
            {
                try
                {
                    var item = new ListViewItem(IconService.Decorate(d.FullName, d.Name));
                    item.SubItems.Add("目录");
                    item.SubItems.Add("<DIR>");
                    item.SubItems.Add(d.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                    item.Tag = d.FullName;
                    if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        item.ForeColor = Color.FromArgb(142, 142, 152);
                    else
                    {
                        var iconColor = IconService.LookupColor(d.FullName);
                        if (iconColor.HasValue) item.ForeColor = iconColor.Value;
                    }
                    _listView.Items.Add(item);
                    dirCount++;
                }
                catch { }
            }

            foreach (var f in files)
            {
                try
                {
                    var fi = f;   // 直接复用枚举得到的 FileInfo，避免二次构造
                    var item = new ListViewItem(IconService.Decorate(fi.FullName, fi.Name));
                    item.SubItems.Add(FileUtil.GetFileType(fi.Extension));
                    item.SubItems.Add(fi.Length.ToString("N0"));
                    item.SubItems.Add(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                    item.Tag = fi.FullName;
                    if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        item.ForeColor = Color.FromArgb(142, 142, 152);
                    else
                    {
                        var iconColor = IconService.LookupColor(fi.FullName);
                        if (iconColor.HasValue) item.ForeColor = iconColor.Value;
                    }
                    _listView.Items.Add(item);
                    fileCount++;
                }
                catch { }
            }

            if (_sortColumn >= 0)
                _listView.ListViewItemSorter = new ListItemComparer(_sortColumn, _sortAsc);

            if (error != null)
            {
                SetHexMode(false);
                _infoBox.Text = "无法打开目录\r\n" + error;
            }
        }
        finally
        {
            _listView.EndUpdate();
        }

        SetStatus(string.Format("{0}    —    {1} 个目录, {2} 个文件", dir, dirCount, fileCount));
    }

    string SelectedPath()
    {
        if (_listView.SelectedItems.Count == 0) return "";
        return _listView.SelectedItems[0].Tag as string ?? "";
    }

    void OnItemDoubleClick()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path)) return;

        if (Directory.Exists(path))
        {
            PopulateList(path);
            SyncTree(path);
        }
        else
        {
            OpenSelectedAsHex();
        }
    }

    void GoUp()
    {
        string dir = _currentDir;
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            var parent = Directory.GetParent(dir);
            if (parent == null)
            {
                SetStatus("已经在磁盘根目录: " + dir);
                return;
            }
            PopulateList(parent.FullName);
            SyncTree(parent.FullName);
        }
        catch (Exception ex) { SetStatus("返回上级失败: " + ex.Message); }
    }

    void OpenSelected()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            if (!Directory.Exists(path)) psi.Arguments = "/select,\"" + path + "\"";
            Process.Start(psi);
        }
        catch (Exception ex) { SetStatus("打开失败: " + ex.Message); }
    }

    // ---------------- 压缩包预览 / 拖拽打开 ----------------

    void OnArchivePreview()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path))
        {
            SetStatus("请先选中一个压缩包（APK / ZIP / TAR / GZ / 7Z / RAR 等）");
            return;
        }
        if (Directory.Exists(path))
        {
            SetStatus("目录不是压缩包: " + path);
            return;
        }
        OpenArchivePreview(path);
    }

    void OpenArchivePreview(string path)
    {
        if (!ArchiveUtil.TryDetect(path, out var kind))
        {
            SetHexMode(false);
            _infoBox.Text = "[压缩包预览]\r\n文件: " + path +
                            "\r\n\r\n未识别到压缩包头。\r\n支持: ZIP/APK/JAR/DOCX、TAR/TAR.GZ/TAR.XZ/TAR.BZ2/TAR.ZST/TAR.LZ、\r\n" +
                            "GZIP/Brotli/XZ/BZip2/Zstd/LZIP/LZMA/LZW、7Z/RAR/ARC/ARJ/ACE、ASAR/PAK、\r\n" +
                            "ISO/CAB/XAR/RPM/CPIO/AR/LHA 等。";
            SetStatus("不是可识别的压缩包: " + Path.GetFileName(path));
            return;
        }

        try
        {
            using var dlg = new ArchivePreviewForm(path);
            dlg.ShowDialog(this);
            SetStatus("压缩包预览已关闭: " + Path.GetFileName(path) + "    (" + ArchiveUtil.KindName(kind) + ")");
        }
        catch (Exception ex)
        {
            SetStatus("压缩包预览失败: " + ex.Message);
            MessageBox.Show(this, ex.Message, "压缩包预览失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // 定位任意文件：切到所在目录、选中它，压缩包进入预览，其它文件进入十六进制视图
    void RevealFile(string path, bool openArchive)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) &&
            !string.Equals(dir.TrimEnd('\\'), (_currentDir ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            PopulateList(dir);
            SyncTree(dir);
        }
        SelectFileInList(path);
        if (openArchive && ArchiveUtil.TryDetect(path, out _)) OpenArchivePreview(path);
        else OpenFileAsHex(path);
        SetStatus("已定位: " + path);
    }

    bool SelectFileInList(string path)
    {
        foreach (ListViewItem item in _listView.Items)
        {
            if (string.Equals(item.Tag as string, path, StringComparison.OrdinalIgnoreCase))
            {
                item.Selected = true;
                item.Focused = true;
                item.EnsureVisible();
                _listView.Focus();
                return true;
            }
        }
        return false;
    }

    void EnableFileDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += OnFileDragEnter;
        control.DragDrop += OnFileDragDrop;
        foreach (Control child in control.Controls) EnableFileDrop(child);
    }

    void OnFileDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effect = DragDropEffects.Copy;
            SetStatus("松开鼠标打开拖入的文件；压缩包（含 .apk）直接进入预览");
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }
    }

    void OnFileDragDrop(object sender, DragEventArgs e)
    {
        if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths) || paths.Length == 0) return;

        string path = paths[0];
        try
        {
            if (Directory.Exists(path))
            {
                PopulateList(path);
                SyncTree(path);
                SetStatus("已打开目录: " + path);
                return;
            }
            if (!File.Exists(path))
            {
                SetStatus("文件不存在: " + path);
                return;
            }
            RevealFile(path, openArchive: true);
        }
        catch (Exception ex)
        {
            SetStatus("打开拖入项失败: " + ex.Message);
        }
    }

    void OpenFolderDialog()
    {
        using var fbd = new FolderBrowserDialog { Description = "选择目录", UseDescriptionForTitle = true };
        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
        {
            PopulateList(fbd.SelectedPath);
            SyncTree(fbd.SelectedPath);
        }
    }

    void OnRefresh()
    {
        PopulateList(string.IsNullOrEmpty(_currentDir) ? _startDir : _currentDir);
        var node = _treeView.SelectedNode;
        if (node != null && node.Tag is string t && t.Length > 0)
        {
            // 丢弃已缓存的子节点，下次展开重新枚举
            _suppressTreeSelect = true;
            try
            {
                node.Nodes.Clear();
                node.Nodes.Add(PendingNode());   // 懒加载：不预先探测是否有子目录
            }
            finally { _suppressTreeSelect = false; }
            if (node.IsExpanded) { EnsureNodeChildren(node); node.Expand(); }
        }
        SetStatus("已刷新: " + _currentDir);
    }

    void OnNewFolder()
    {
        string dir = string.IsNullOrEmpty(_currentDir) ? _startDir : _currentDir;
        using var input = new InputBoxDialog("新建文件夹", "输入文件夹名称:", "新建文件夹");
        if (input.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(input.Result))
        {
            try
            {
                string target = Path.Combine(dir, input.Result.Trim());
                Directory.CreateDirectory(target);
                PopulateList(dir);
                SetStatus("已创建: " + target);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "新建目录失败"); }
        }
    }

    void OnRename()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path)) { SetStatus("请先选中一个文件或目录"); return; }
        using var input = new InputBoxDialog("重命名", "新名称:", Path.GetFileName(path));
        if (input.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(input.Result))
        {
            try
            {
                string newPath = Path.Combine(Path.GetDirectoryName(path) ?? "", input.Result.Trim());
                if (Directory.Exists(path)) Directory.Move(path, newPath);
                else File.Move(path, newPath);
                OnRefresh();
                SetStatus("已重命名: " + newPath);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "重命名失败"); }
        }
    }

    void OnDelete()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path) || path.Length <= 3) { SetStatus("请先选中一个文件或目录"); return; }
        if (MessageBox.Show(this, "确定把 " + Path.GetFileName(path) + " 移到回收站 ?", "确认删除",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            FileUtil.DeleteToRecycleBin(path);
            OnRefresh();
            SetStatus("已移到回收站: " + path);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "删除失败"); }
    }

    // ---------------- Hex 视图 ----------------

    void OnToggleHex() => OpenSelectedAsHex();

    void OpenSelectedAsHex()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path)) { SetStatus("请先选中一个文件"); return; }
        if (Directory.Exists(path)) { SetStatus("这是一个目录，双击可进入: " + path); return; }
        OpenFileAsHex(path);
    }

    void OpenFileAsHex(string path)
    {
        try
        {
            _currentHex = HexFile.Load(path);
            _hexBox.Text = FormatHex(_currentHex, 0, 4096);
            _hexAddr.Text = "0";
            _infoBox.Clear();
            SetHexMode(true);
            _hexBox.Select(0, 0);
            SetStatus("Hex: " + Path.GetFileName(path) + "    (" + (_currentHex.Length / 1024.0).ToString("F1") + " KB)");
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = "无法打开: " + ex.Message;
        }
    }

    void JumpHex()
    {
        if (_currentHex == null) { SetStatus("请先选中一个文件并进入十六进制模式"); return; }
        string txt = (_hexAddr.Text ?? "").Trim();
        if (txt.Length == 0) return;
        try
        {
            long off = txt.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt64(txt.Substring(2), 16)
                : (long.TryParse(txt, out long dec) ? dec : Convert.ToInt64(txt, 16));
            off = Math.Max(0, Math.Min(off, _currentHex.Length));
            _hexBox.Text = FormatHex(_currentHex, off, 4096);
            _hexBox.Select(0, 0);
            _hexBox.ScrollToCaret();
            SetStatus("跳转到偏移 0x" + off.ToString("X"));
        }
        catch { SetStatus("地址格式错误: " + txt); }
    }

    void SearchInHex()
    {
        if (_currentHex == null) { SetStatus("请先选中一个文件并进入十六进制模式"); return; }
        string q = (_hexFilter.Text ?? "").Trim();
        if (q.Length == 0) return;
        try
        {
            byte[] needle = HexFile.HexToBytes(q);
            int found = HexFile.FindPattern(_currentHex.ToArray(), needle, 0);
            if (found < 0)
            {
                SetHexMode(false);
                _infoBox.Text = "未找到 hex 串: " + q;
                SetStatus("搜索: 未找到 " + q);
                return;
            }
            _hexAddr.Text = found.ToString("X");
            _hexBox.Text = FormatHex(_currentHex, found, 1024);
            _hexBox.Select(0, 0);
            _hexBox.ScrollToCaret();
            SetHexMode(true);
            SetStatus("命中偏移 0x" + found.ToString("X") + "  (" + found + ")");
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = "搜索错误: " + ex.Message;
        }
    }

    static string FormatHex(HexFile hex, long offset, int maxBytes)
    {
        byte[] data = hex.ToArray();
        var sb = new System.Text.StringBuilder();
        long end = Math.Min(data.Length, offset + maxBytes);
        for (long off = offset; off < end; off += 16)
        {
            var hexPart = new System.Text.StringBuilder(64);
            var ascii = new System.Text.StringBuilder(16);
            for (int j = 0; j < 16; j++)
            {
                long pos = off + j;
                if (pos >= 0 && pos < data.Length)
                {
                    byte b = data[pos];
                    hexPart.Append(b.ToString("X2")).Append(' ');
                    ascii.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else
                {
                    hexPart.Append("   ");
                    ascii.Append(' ');
                }
                if (j == 7) hexPart.Append(' ');
            }
            sb.AppendLine(off.ToString("X8") + "  " + hexPart + " |" + ascii + "|");
        }
        return sb.ToString();
    }

    // ---------------- 文件分析 ----------------

    void OnAnalyzeApk()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            SetStatus("请先选中一个文件");
            return;
        }
        try
        {
            byte[] raw = File.ReadAllBytes(path);
            var entries = new List<(string Path, long Size)>();
            if (path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                entries = HexFile.ListApkEntries(path).Select(e => (e.Path, e.Size)).ToList();
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[APK/ZIP 分析] " + path);
            sb.AppendLine("文件大小: " + (raw.Length / 1024.0 / 1024.0).ToString("F2") + " MB");
            sb.AppendLine("SHA256: " + FileUtil.Sha256Hex(path));
            sb.AppendLine();

            if (entries.Count > 0)
            {
                sb.AppendLine("条目数: " + entries.Count);
                sb.AppendLine();
                sb.AppendLine("=== 关键文件 ===");
                foreach (var e in entries.Where(e =>
                    e.Path.EndsWith(".dex", StringComparison.OrdinalIgnoreCase) ||
                    e.Path == "AndroidManifest.xml" ||
                    e.Path == "resources.arsc" ||
                    e.Path.StartsWith("lib/") ||
                    e.Path.StartsWith("assets/")).Take(50))
                {
                    sb.AppendLine("  " + e.Path + "  (" + (e.Size / 1024.0).ToString("F1") + " KB)");
                }
                sb.AppendLine();
                sb.AppendLine("=== 类型统计 ===");
                var groups = entries.GroupBy(e =>
                {
                    string p = e.Path;
                    if (p.EndsWith(".dex", StringComparison.OrdinalIgnoreCase)) return "DEX 字节码";
                    if (p.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)) return "Native 库";
                    if (p.StartsWith("res/", StringComparison.OrdinalIgnoreCase)) return "资源文件";
                    if (p.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) return "签名/元数据";
                    if (p.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) return "资产文件";
                    if (p == "AndroidManifest.xml" || p == "resources.arsc") return "清单";
                    return "其他";
                });
                foreach (var g in groups.OrderByDescending(g => g.Sum(x => x.Size)))
                    sb.AppendLine("  " + g.Key + ": " + g.Count() + " 个, 共 " + (g.Sum(x => x.Size) / 1024.0 / 1024.0).ToString("F2") + " MB");
            }
            else
            {
                sb.AppendLine("=== 文件类型识别 ===");
                var info = new System.Text.StringBuilder();
                if (raw.Length > 4 && raw[0] == 0x7F && raw[1] == 0x45 && raw[2] == 0x4C && raw[3] == 0x46) info.AppendLine("ELF Native 库");
                if (raw.Length > 2 && raw[0] == 0x4D && raw[1] == 0x5A) info.AppendLine("Windows PE (exe/dll)");
                if (raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 && raw[2] == 0x2F && raw[3] == 0xFD) info.AppendLine("Zstandard 压缩包");
                if (raw.Length > 6 && raw[0] == 0xFD && raw[1] == 0x37 && raw[2] == 0x7A && raw[3] == 0x58) info.AppendLine("XZ 压缩包");
                if (raw.Length > 4 && raw[0] == 0x50 && raw[1] == 0x4B) info.AppendLine("ZIP 容器");
                sb.AppendLine(info.ToString());

                sb.AppendLine("=== 头部 Hex ===");
                for (int i = 0; i < Math.Min(256, raw.Length); i += 16)
                {
                    string hex = "";
                    string ascii = "";
                    for (int j = 0; j < 16 && i + j < raw.Length; j++)
                    {
                        byte b = raw[i + j];
                        hex += b.ToString("X2") + " ";
                        ascii += b >= 0x20 && b < 0x7F ? (char)b : '.';
                    }
                    sb.AppendLine(i.ToString("X4") + "  " + hex.PadRight(48) + "  " + ascii);
                }
            }

            SetHexMode(false);
            _infoBox.Text = sb.ToString();
            _infoBox.Select(0, 0);
            SetStatus("分析完成: " + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = "分析失败: " + ex.Message;
        }
    }

    // 反编译 / 反汇编：.NET IL、原生 PE、ELF、DEX、Java class
    void OnDecompile()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            SetStatus("请先选中一个文件");
            return;
        }
        string name = Path.GetFileName(path);
        try
        {
            SetStatus("正在反编译 " + name + " ...");
            string result = Decompiler.Analyze(path);
            SetHexMode(false);
            _infoBox.Text = result;
            _infoBox.Select(0, 0);
            SetStatus("反编译完成: " + name);
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = "反编译失败: " + ex.Message;
            SetStatus("反编译失败: " + name);
        }
    }

    // ---------------- 高级工具入口 ----------------

    string SelectedFileOrNull()
    {
        string p = SelectedPath();
        return !string.IsNullOrEmpty(p) && File.Exists(p) ? p : null;
    }

    string CurrentDirOrStart()
    {
        string dir = _currentDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = _startDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = "C:\\";
        return dir;
    }

    void ShowTool(Form form)
    {
        if (form == null) return;
        form.Show(this);
        SetStatus("已打开: " + form.Text);
    }

    void OnEditFile()
    {
        string path = SelectedFileOrNull();
        if (string.IsNullOrEmpty(path)) { SetStatus("请先选中一个文件"); return; }
        try { ShowTool(new FileEditorForm(path)); }
        catch (Exception ex) { SetStatus("编辑器打开失败: " + ex.Message); }
    }

    void OnBinaryParse()
    {
        try { ShowTool(new BinaryParseForm(SelectedFileOrNull())); }
        catch (Exception ex) { SetStatus("二进制解析打开失败: " + ex.Message); }
    }

    void OnConvert()
    {
        try { ShowTool(new ConvertForm(SelectedFileOrNull())); }
        catch (Exception ex) { SetStatus("格式转换打开失败: " + ex.Message); }
    }

    void OnDualPane()
    {
        try { ShowTool(new DualPaneForm(CurrentDirOrStart())); }
        catch (Exception ex) { SetStatus("双窗口打开失败: " + ex.Message); }
    }

    void OnArchiveEdit()
    {
        string path = SelectedFileOrNull();
        if (string.IsNullOrEmpty(path)) { SetStatus("请先选中一个 ZIP / APK 压缩包"); return; }
        try { ShowTool(new ArchiveEditForm(path)); }
        catch (Exception ex) { SetStatus("压缩包编辑打开失败: " + ex.Message); }
    }

    void OnApkStudio()
    {
        try { ShowTool(new ApkStudioForm(SelectedFileOrNull())); }
        catch (Exception ex) { SetStatus("APK 工坊打开失败: " + ex.Message); }
    }

    void OnDevice()
    {
        try { ShowTool(new DeviceForm()); }
        catch (Exception ex) { SetStatus("设备管理打开失败: " + ex.Message); }
    }

    void OnNetworkStorage()
    {
        try { ShowTool(new NetworkStorageForm()); }
        catch (Exception ex) { SetStatus("网络存储打开失败: " + ex.Message); }
    }

    void OnTerminal()
    {
        try { ShowTool(new TerminalForm(CurrentDirOrStart())); }
        catch (Exception ex) { SetStatus("终端打开失败: " + ex.Message); }
    }

    void OnPlugins()
    {
        try { ShowTool(new PluginForm(SelectedPath())); }
        catch (Exception ex) { SetStatus("插件面板打开失败: " + ex.Message); }
    }

    void OnDexTool()
    {
        try { ShowTool(new DexToolForm(SelectedFileOrNull())); }
        catch (Exception ex) { SetStatus("DEX 工具打开失败: " + ex.Message); }
    }

    void OnHexCompare()
    {
        try
        {
            string path = SelectedFileOrNull();
            ShowTool(new HexCompareForm(path, null));
            SetStatus("Hex 对比器已打开：选择两个文件后开始对比，保存报告免费");
        }
        catch (Exception ex) { SetStatus("Hex 对比器打开失败: " + ex.Message); }
    }

    void OnDictionaries()
    {
        try { ShowTool(new DictionaryForm()); }
        catch (Exception ex) { SetStatus("字典管理打开失败: " + ex.Message); }
    }

    void OnCustomIcons()
    {
        try { ShowTool(new IconStudioForm(CurrentDirOrStart())); }
        catch (Exception ex) { SetStatus("自定义图标打开失败: " + ex.Message); }
    }

    const string ComplianceText =
        "【合规说明 · 使用须知】\r\n" +
        "\r\n" +
        "1. 用途限定：本工具仅供自有文件的静态分析、取证、教学与安全研究使用。\r\n" +
        "2. 权限要求：请只处理你拥有所有权、或已获得明确授权的文件与程序。对第三方软件做逆向分析时，\r\n" +
        "   需同时遵守该软件的许可协议与所在地法律法规。\r\n" +
        "3. 不规避技术保护措施：本工具不提供绕过授权校验、破解注册、去除 DRM 的功能；\r\n" +
        "   反编译输出仅作为分析材料，不含任何激活/补丁能力。\r\n" +
        "4. 数据不外传：全部解析在你的本机内存与磁盘完成，不上传文件内容、无遥测、无网络回连。\r\n" +
        "5. 结果免责：反编译是静态近似还原，不保证与原源码一致；据此产生的判断与后果由使用者承担。\r\n" +
        "6. 分发限制：不得将本工具或其产物用于传播恶意代码、规避软件许可或侵害他人权益的用途。\r\n" +
        "7. 第三方组件：.NET 8 运行时（MIT）、System.Reflection.Metadata（MIT）、SharpCompress（MIT）。\r\n" +
        "8. 若你对当前文件没有处置权限，请立即停止使用相关功能。\r\n" +
        "\r\n" +
        "—— 继续使用本工具即表示你已阅读并同意上述条款。\r\n";

    void OnCompliance()
    {
        SetHexMode(false);
        _infoBox.Text = ComplianceText;
        _infoBox.Select(0, 0);
        SetStatus("合规说明");
    }

    void OnDumpStrings()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path) || Directory.Exists(path))
        {
            SetStatus("请先选中一个文件");
            return;
        }
        try
        {
            byte[] data = File.ReadAllBytes(path);
            string result = HexFile.DumpStrings(data, 5);
            SetHexMode(false);
            _infoBox.Text = result;
            _infoBox.Select(0, 0);
            SetStatus("已提取字符串: " + (result.Split('\n').Length - 1) + " 条");
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = "提取失败: " + ex.Message;
        }
    }

    void OnFileInfo()
    {
        string path = SelectedPath();
        if (string.IsNullOrEmpty(path)) { SetStatus("请先选中一个文件或目录"); return; }
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[文件信息] " + path);

            if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                sb.AppendLine("类型: 目录");
                sb.AppendLine("创建时间: " + di.CreationTime);
                sb.AppendLine("修改时间: " + di.LastWriteTime);
                sb.AppendLine("文件数: " + di.GetFiles().Length);
                sb.AppendLine("子目录数: " + di.GetDirectories().Length);
                try
                {
                    var drive = new DriveInfo(di.Root.FullName);
                    if (drive.IsReady)
                    {
                        sb.AppendLine("所在磁盘: " + drive.Name + "  可用 " +
                                      (drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0).ToString("F1") + " GB / " +
                                      (drive.TotalSize / 1024.0 / 1024.0 / 1024.0).ToString("F1") + " GB");
                    }
                }
                catch { }
            }
            else
            {
                var fi = new FileInfo(path);
                sb.AppendLine("类型: " + FileUtil.GetFileType(fi.Extension));
                sb.AppendLine("大小: " + fi.Length + " bytes (" + (fi.Length / 1024.0 / 1024.0).ToString("F2") + " MB)");
                sb.AppendLine("创建时间: " + fi.CreationTime);
                sb.AppendLine("修改时间: " + fi.LastWriteTime);
                sb.AppendLine("属性: " + fi.Attributes);
                sb.AppendLine("SHA256: " + FileUtil.Sha256Hex(path));
            }

            SetHexMode(false);
            _infoBox.Text = sb.ToString();
            _infoBox.Select(0, 0);
            SetStatus("文件信息已显示");
        }
        catch (Exception ex)
        {
            SetHexMode(false);
            _infoBox.Text = ex.Message;
        }
    }
}

// 双击/闪烁优化：ListView 与 TreeView 开启双缓冲
public class BufferedListView : ListView
{
    public BufferedListView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }
}

public class BufferedTreeView : TreeView
{
    public BufferedTreeView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }
}

// 简单输入框对话框
public class InputBoxDialog : Form
{
    public string Result;
    private readonly TextBox _txt;

    public InputBoxDialog(string title, string prompt, string defaultVal = "")
    {
        Text = title;
        ClientSize = new Size(420, 130);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(38, 38, 42);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9f);

        var label = new Label
        {
            Text = prompt,
            Dock = DockStyle.Top,
            Height = 34,
            Padding = new Padding(12, 0, 12, 0),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.FromArgb(45, 45, 48),
            ForeColor = Color.White
        };
        _txt = new TextBox
        {
            Dock = DockStyle.Top,
            Text = defaultVal,
            BackColor = Color.FromArgb(50, 50, 56),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(12)
        };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 0), BackColor = Color.FromArgb(38, 38, 42) };
        var btnPanel = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = Color.FromArgb(38, 38, 42), Padding = new Padding(0, 8, 12, 8) };

        var ok = new Button
        {
            Text = "确定",
            Width = 84,
            Dock = DockStyle.Right,
            BackColor = Color.FromArgb(0, 120, 110),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        var cancel = new Button
        {
            Text = "取消",
            Width = 84,
            Dock = DockStyle.Right,
            BackColor = Color.FromArgb(60, 60, 64),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        ok.FlatAppearance.BorderSize = 0;
        cancel.FlatAppearance.BorderSize = 0;
        var gap = new Panel { Width = 8, Dock = DockStyle.Right, BackColor = Color.FromArgb(38, 38, 42) };

        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        ok.Click += (_, _) => { Result = _txt.Text; DialogResult = DialogResult.OK; Close(); };
        _txt.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { Result = _txt.Text; DialogResult = DialogResult.OK; Close(); }
            else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };

        body.Controls.Add(_txt);
        btnPanel.Controls.Add(ok);
        btnPanel.Controls.Add(gap);
        btnPanel.Controls.Add(cancel);
        Controls.Add(body);
        Controls.Add(btnPanel);
        Controls.Add(label);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _txt.Focus();
        _txt.SelectAll();
    }
}
