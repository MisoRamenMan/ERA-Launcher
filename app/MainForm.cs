// ERA Launcher - Windows アプリ (ESERAMair のランチャーと、DSK イメージ <-> 実 FDD)
//  中身は AirDeskCore.cs (airdesk.ps1 と同じ動き)。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

public class MainForm : Form
{
    public const string AppName = "ERA Launcher";
    public const string AppVersion = "0.1";

    readonly string dataDir;
    readonly Dictionary<string, string> settings = new Dictionary<string, string>();

    TextBox hostBox;
    ToolStripLabel freeLabel;
    ToolStripStatusLabel status;
    TabControl tabs;
    ListView shelfList;
    NumericUpDown waitBox;
    Label shelfNote;
    TextBox logBox;
    ProgressBar progress;
    readonly List<Control> actionControls = new List<Control>();
    readonly List<ToolStripItem> actionItems = new List<ToolStripItem>();
    bool busy, clockBusy;
    Catalog shelf;                  // 最後に読んだランチャー (null = まだない / 読めていない)

    static readonly Color Accent = Color.FromArgb(0, 90, 170);

    public MainForm(string dataDir)
    {
        this.dataDir = dataDir;
        LoadSettings();
        Text = AppName + " " + AppVersion;
        Font = new Font("Yu Gothic UI", 9f);
        ClientSize = new Size(900, 720);
        MinimumSize = new Size(760, 640);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BuildUi();
        string host;
        hostBox.Text = settings.TryGetValue("host", out host) && host.Trim().Length > 0 ? host : "eseram.local";
        FormClosing += (s, e) => { pcStop = true; SaveSettings(); };
    }

    // ---------------------------------------------------------------- 画面
    void BuildUi()
    {
        var tool = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 3, 6, 3) };
        hostBox = new TextBox { Width = 160 };
        // AutoSize のままだと文字が空のとき幅がほぼ 0 になり、入力できなくなる
        var hostHost = new ToolStripControlHost(hostBox) { AutoSize = false, Width = 160 };
        var checkBtn = new ToolStripButton("接続確認") { ToolTipText = "ESERAMair につないで、ランチャーを読み直す (F5)" };
        checkBtn.Click += (s, e) => RefreshShelf(false, true);
        // MSX は時計の電池がないこともあり、電源を入れ直すと時刻が消える。2 分ごとに PC の時刻 (Windows がネットで合わせたもの) を送り直す
        var clockTimer = new System.Windows.Forms.Timer { Interval = 120000 };
        clockTimer.Tick += async (s, e) =>
        {
            if (busy || clockBusy || shelf == null) return;
            clockBusy = true;
            string h = hostBox.Text;
            try { await Task.Run(() => { try { new LauncherLink(new EseramClient(h)).SetTime(); } catch { } }); }
            finally { clockBusy = false; }
        };
        clockTimer.Start();
        freeLabel = new ToolStripLabel("") { ForeColor = Color.DimGray };
        var helpBtn = new ToolStripButton("？") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "使い方" };
        helpBtn.Click += (s, e) => ShowHelp();
        tool.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("ESERAMair:"), hostHost, checkBtn, new ToolStripSeparator(), freeLabel, helpBtn });
        actionItems.Add(checkBtn);

        var statusStrip = new StatusStrip();
        status = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        statusStrip.Items.Add(status);

        tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
        tabs.TabPages.Add(BuildShelfTab());
        tabs.TabPages.Add(BuildFddTab());
        tabs.TabPages.Add(BuildPcTab());
        tabs.TabPages.Add(BuildEseramTab());
        tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == eseramPage) RefreshEseram(true); };

        // 下: 進み具合と記録
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 150, Padding = new Padding(8, 4, 8, 6) };
        progress = new ProgressBar { Dock = DockStyle.Top, Height = 16 };
        logBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.FromArgb(250, 250, 252), Font = new Font("BIZ UDGothic", 9f) };
        bottom.Controls.Add(logBox);
        bottom.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 });
        bottom.Controls.Add(progress);

        Controls.Add(tabs);
        Controls.Add(bottom);
        Controls.Add(tool);
        Controls.Add(statusStrip);
    }

    Button MakeButton(string text, EventHandler click, int width = 190, int height = 30)
    {
        var b = new Button { Text = text, Width = width, Height = height, Margin = new Padding(0, 0, 0, 6), FlatStyle = FlatStyle.System };
        b.Click += click;
        actionControls.Add(b);
        return b;
    }

    static Label MakeHeading(string text)
    {
        return new Label { Text = text, AutoSize = true, Font = new Font("Yu Gothic UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(70, 70, 80), Margin = new Padding(0, 10, 0, 4) };
    }

    TabPage BuildShelfTab()
    {
        var page = new TabPage("ランチャー") { Padding = new Padding(8), UseVisualStyleBackColor = true };
        shelfList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, AllowDrop = true };
        shelfList.Columns.Add("自動", 44, HorizontalAlignment.Center);
        shelfList.Columns.Add("ID", 90);
        shelfList.Columns.Add("タイトル (MSX のランチャーに出る名前)", 230);
        shelfList.Columns.Add("アプリ定義", 260);
        shelfList.DragEnter += (s, e) => { if (DroppedFiles(e.Data, ".ini").Length > 0) e.Effect = DragDropEffects.Copy; };
        shelfList.DragDrop += (s, e) => AddApps(DroppedFiles(e.Data, ".ini"));
        shelfList.DoubleClick += (s, e) => PushSelected();
        shelfList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        actionControls.Add(shelfList);

        var side = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 214, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 0, 0, 0), AutoScroll = true };
        var launch = MakeButton("▶ MSX で起動", (s, e) => LaunchSelected(), 190, 36);
        launch.Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold); launch.ForeColor = Accent; launch.Margin = new Padding(0, 0, 0, 6);
        side.Controls.Add(launch);
        var stop = MakeButton("■ アプリを終わらせる", (s, e) => StopApp(), 190, 30); stop.Margin = new Padding(0, 0, 0, 12);
        side.Controls.Add(stop);
        side.Controls.Add(MakeButton("アプリを追加…", (s, e) => AddAppsDialog()));
        side.Controls.Add(MakeButton("最新版を書き込む", (s, e) => PushSelected()));
        side.Controls.Add(MakeButton("ランチャーから外す", (s, e) => RemoveSelected()));
        side.Controls.Add(MakeHeading("電源 ON での自動起動"));
        side.Controls.Add(MakeButton("選んだアプリを自動起動", (s, e) => SetAuto(true)));
        side.Controls.Add(MakeButton("自動起動しない", (s, e) => SetAuto(false)));
        var waitRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        waitRow.Controls.Add(new Label { Text = "待ち時間", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        waitBox = new NumericUpDown { Minimum = 0, Maximum = 30, Value = 3, Width = 52 };
        waitRow.Controls.Add(waitBox);
        waitRow.Controls.Add(new Label { Text = "秒", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        side.Controls.Add(waitRow);
        actionControls.Add(waitBox);
        side.Controls.Add(MakeHeading("はじめに 1 回だけ"));
        side.Controls.Add(MakeButton("ランチャーを入れる…", (s, e) => Install()));

        shelfNote = new Label { Dock = DockStyle.Top, Height = 44, ForeColor = Color.FromArgb(90, 90, 100), Padding = new Padding(0, 0, 0, 6),
            Text = "アプリ定義 (apps\\*.ini) をここにドラッグ＆ドロップすると、ランチャーに登録してファイルを書き込みます。ダブルクリックで最新版を書き込みます。\n" +
                   "「▶ MSX で起動」は、ほかのアプリが動いていれば終わらせてから起動します (PC から終わらせられないアプリは、MSX で ESC などを押して戻してください)。" };
        page.Controls.Add(shelfList);
        page.Controls.Add(side);
        page.Controls.Add(shelfNote);
        return page;
    }

    TabPage BuildFddTab()
    {
        var page = new TabPage("FDD") { Padding = new Padding(12), UseVisualStyleBackColor = true, AllowDrop = true };
        page.DragEnter += (s, e) => { if (DroppedFiles(e.Data, ".dsk").Length == 1) e.Effect = DragDropEffects.Copy; };
        page.DragDrop += (s, e) => { var f = DroppedFiles(e.Data, ".dsk"); if (f.Length == 1) WriteDsk(f[0]); };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(0, 0, 0, 12), ForeColor = Color.FromArgb(60, 60, 70),
            Text = "MSX がランチャーのメニュー画面にいれば、PC から「FDD ﾘﾝｸ」を起動してから始めます。FDD は自動で見つけます (ドライブ文字は気にしなくて大丈夫です)。\n" +
                   "書き込みとフォーマットは、MSX の画面で確認 (RET) してから始まります。MSX で ESC を押すと中止できます。" });
        var big = new Font("Yu Gothic UI", 11f, FontStyle.Bold);
        Button w = MakeButton("DSK → FDD   書き込む…", (s, e) => WriteDskDialog(), 320, 52); w.Font = big; w.ForeColor = Accent;
        Button r = MakeButton("FDD → DSK   吸い出す…", (s, e) => ReadDsk(), 320, 52); r.Font = big; r.ForeColor = Accent;
        Button f2 = MakeButton("FDD をフォーマット…", (s, e) => FormatFdd(), 320, 52); f2.Font = big;
        flow.Controls.Add(w);
        flow.Controls.Add(new Label { Text = "DSK ファイルをこのタブにドラッグ＆ドロップしても書き込めます。FDD は DSK と同じ形式でフォーマットしておいてください。", AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = Color.DimGray, Margin = new Padding(2, 0, 0, 14) });
        flow.Controls.Add(r);
        flow.Controls.Add(new Label { Text = "720KB / 360KB の FDD を DSK イメージに保存します。", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(2, 0, 0, 14) });
        flow.Controls.Add(f2);
        flow.Controls.Add(new Label { Text = "MSX のディスク ROM が持っている形式 (2DD など) でフォーマットします。1 分ほどかかります。", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(2, 0, 0, 20) });
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        row.Controls.Add(MakeButton("FDD リンクを終わらせる", (s, e) => StopApp(), 156, 30));
        row.Controls.Add(new Label { Width = 8 });
        row.Controls.Add(MakeButton("FDD リンクを ESERAMair に入れる", (s, e) => AddApps(null, true), 156 + 40, 30));
        flow.Controls.Add(row);
        page.Controls.Add(flow);
        return page;
    }

    // ---------------------------------------------------------------- PC フォルダ (ファイラー)
    TextBox pcFolderBox;
    Button pcBrowseBtn, pcShareBtn;
    Label pcStateLabel;
    volatile bool pcStop = true;
    Task pcTask;

    TabPage BuildPcTab()
    {
        var page = new TabPage("PC フォルダ") { Padding = new Padding(12), UseVisualStyleBackColor = true };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(0, 0, 0, 12), ForeColor = Color.FromArgb(60, 60, 70),
            Text = "PC のフォルダを、MSX のランチャーの「PCﾌｫﾙﾀﾞ」から見られるようにします (共有している間、この画面を開いておいてください)。\n" +
                   "MSX で選んだ BAS / BIN はその時だけ ESERAMair に送って起動します。一度送ったファイルは ESERAMair に残し、空きが足りなくなったら古いものから消します。DSK は FDD に書き込みます。" });
        flow.Controls.Add(MakeHeading("共有するフォルダ"));
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        pcFolderBox = new TextBox { Width = 440, Margin = new Padding(0, 4, 6, 0) };
        string f;
        pcFolderBox.Text = settings.TryGetValue("pcFolder", out f) ? f : "";
        pcBrowseBtn = new Button { Text = "参照…", Width = 80, Height = 28, FlatStyle = FlatStyle.System };
        pcBrowseBtn.Click += (s, e) =>
        {
            using (var d = new FolderBrowserDialog { Description = "MSX から見るフォルダ", SelectedPath = pcFolderBox.Text })
                if (d.ShowDialog(this) == DialogResult.OK) pcFolderBox.Text = d.SelectedPath;
        };
        row.Controls.Add(pcFolderBox);
        row.Controls.Add(pcBrowseBtn);
        flow.Controls.Add(row);
        pcShareBtn = new Button { Text = "▶ 共有を始める", Width = 220, Height = 40, FlatStyle = FlatStyle.System, Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold), ForeColor = Accent, Margin = new Padding(0, 4, 0, 6) };
        pcShareBtn.Click += (s, e) => { if (pcStop) StartShare(true); else StopShare(); };
        var shareRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        shareRow.Controls.Add(pcShareBtn);
        var prep = MakeButton("MSX 側を準備 (ランチャーに入れる)", async (s, e) => await InstallPcFolder(), 260, 30);
        prep.Margin = new Padding(16, 9, 0, 6);
        shareRow.Controls.Add(prep);
        flow.Controls.Add(shareRow);
        pcStateLabel = new Label { AutoSize = true, ForeColor = Color.DimGray, Text = "共有していません", Margin = new Padding(2, 0, 0, 4) };
        flow.Controls.Add(pcStateLabel);
        flow.Controls.Add(MakeHeading("MSX からの見え方"));
        var navRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        var upBtn = new Button { Text = "↑ 上へ", Width = 70, Height = 26, FlatStyle = FlatStyle.System };
        upBtn.Click += (s, e) => PcViewUp();
        pcFollowBox = new CheckBox { Text = "MSX で開いているフォルダに合わせる", AutoSize = true, Checked = true, Margin = new Padding(10, 5, 0, 0) };
        pcFollowBox.CheckedChanged += (s, e) => { if (pcFollowBox.Checked && pcMsxDir != null) { pcViewDir = pcMsxDir; RefreshPcView(); } };
        pcPathLabel = new Label { AutoSize = true, ForeColor = Accent, Margin = new Padding(10, 6, 0, 0) };
        navRow.Controls.Add(upBtn);
        navRow.Controls.Add(pcFollowBox);
        navRow.Controls.Add(pcPathLabel);
        flow.Controls.Add(navRow);
        flow.Dock = DockStyle.Top;
        flow.AutoSize = true;
        flow.AutoScroll = false;

        pcList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        pcList.Columns.Add("画面", 50);
        pcList.Columns.Add("MSX での名前", 230);
        pcList.Columns.Add("種類", 60);
        pcList.Columns.Add("大きさ", 70, HorizontalAlignment.Right);
        pcList.Columns.Add("MSX でできること", 150);
        pcList.Columns.Add("PC での名前", 260);
        pcList.ItemActivate += (s, e) =>
        {
            if (pcList.SelectedItems.Count == 0) return;
            var en = (PcShare.Entry)pcList.SelectedItems[0].Tag;
            if (en.IsUp) PcViewUp();
            else if (en.IsDir) { SetPcViewDir(pcViewDir.Length == 0 ? en.Name : Path.Combine(pcViewDir, en.Name)); }
        };
        var legend = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 4, 0, 0),
            Text = "MSX の画面に今出ているページは太字。? や ~ が付いた名前は MSX で読めない文字・長すぎる名前です (PC で名前を変えると見やすくなります)。" };
        page.Controls.Add(pcList);
        page.Controls.Add(legend);
        page.Controls.Add(flow);
        pcFolderBox.TextChanged += (s, e) => { pcViewDir = ""; RefreshPcView(); };
        RefreshPcView();
        return page;
    }

    // ---- MSX からの見え方 (PcShare.Entries と同じ並び・同じ名前で表示する)
    ListView pcList;
    CheckBox pcFollowBox;
    Label pcPathLabel;
    string pcViewDir = "";      // 表示中のフォルダ (共有フォルダからの相対パス)
    string pcMsxDir;            // MSX が開いているフォルダ (共有中だけ)
    int pcMsxPage = -1;

    void SetPcViewDir(string rel)
    {
        pcViewDir = rel;
        if (pcFollowBox.Checked && rel != pcMsxDir) pcFollowBox.Checked = false;   // 自分で動いたら合わせるのをやめる
        RefreshPcView();
    }

    void PcViewUp()
    {
        if (pcViewDir.Length == 0) return;
        SetPcViewDir(Path.GetDirectoryName(pcViewDir) ?? "");
    }

    // 共有中に MSX が一覧を読んだとき (PcShare のスレッドから)
    void OnMsxListed(string rel, int page)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => OnMsxListed(rel, page))); return; }
        pcMsxDir = rel;
        pcMsxPage = page;
        if (pcFollowBox.Checked) pcViewDir = rel;
        RefreshPcView();
    }

    void RefreshPcView()
    {
        if (pcList == null) return;
        string root = pcFolderBox.Text.Trim();
        pcList.BeginUpdate();
        pcList.Items.Clear();
        try
        {
            if (root.Length == 0 || !Directory.Exists(root)) { pcPathLabel.Text = "(フォルダがありません)"; return; }
            if (!Directory.Exists(Path.Combine(root, pcViewDir))) pcViewDir = "";
            var list = PcShare.Entries(root, pcViewDir);
            int pages = Math.Max(1, (list.Count + PcShare.MsxPageSize - 1) / PcShare.MsxPageSize);
            bool msxHere = pcMsxDir != null && pcMsxDir == pcViewDir && !pcStop;
            pcPathLabel.Text = PcShare.MsxName("\\" + pcViewDir) + "    " + list.Count + " 件 / " + pages + " 画面" +
                               (msxHere ? "  (MSX は " + (pcMsxPage + 1) + " 画面目)" : "");
            var bold = new Font(pcList.Font, FontStyle.Bold);
            for (int i = 0; i < list.Count; i++)
            {
                var en = list[i];
                int pg = i / PcShare.MsxPageSize;
                string msx = en.IsUp ? ".." : PcShare.ListName(en.Name);
                string kind = en.IsUp ? "上へ" : en.IsDir ? "フォルダ" : KindName(en.Kind, en.Name);
                string size = en.IsDir || en.IsUp ? "" : (en.Size < 1024 ? en.Size + " B" : (en.Size + 1023) / 1024 + " KB");
                string act = PcShare.Actions(en, PcShare.DefaultMaxFile);
                var it = new ListViewItem(new[] { (pg + 1).ToString(), msx, kind, size, act, en.IsUp ? "" : en.Name }) { Tag = en };
                if (msx != (en.IsUp ? ".." : en.Name) || act.StartsWith("大きすぎ")) it.ForeColor = Color.FromArgb(180, 80, 0);
                if (msxHere && pg == pcMsxPage) it.Font = bold;
                pcList.Items.Add(it);
            }
        }
        catch (Exception ex) { pcPathLabel.Text = "読めません: " + ex.Message; }
        finally { pcList.EndUpdate(); }
    }

    static string KindName(char k, string name)
    {
        switch (k)
        {
            case 'B': return "BASIC";
            case 'N': return "BIN";
            case 'K': return "DSK";
            case 'R': return "ROM";
        }
        string ext = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        return ext.Length > 0 ? ext : "-";
    }

    // ---------------------------------------------------------------- ESERAMair の中身
    TabPage eseramPage;
    ListView eseramList;
    Label eseramSummary;
    ProgressBar eseramBar;

    TabPage BuildEseramTab()
    {
        eseramPage = new TabPage("ESERAMair") { Padding = new Padding(8), UseVisualStyleBackColor = true };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        eseramSummary = new Label { AutoSize = true, Text = "(まだ読んでいません)", Margin = new Padding(0, 2, 0, 4) };
        eseramBar = new ProgressBar { Width = 520, Height = 14, Margin = new Padding(0, 0, 0, 8) };
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        var reload = MakeButton("読み直す", (s, e) => RefreshEseram(false), 110);
        var del = MakeButton("選んだファイルを消す…", (s, e) => DeleteEseram(false), 180);
        var delCache = MakeButton("PC フォルダの保管をすべて消す…", (s, e) => DeleteEseram(true), 240);
        foreach (var b in new[] { reload, del, delCache }) { b.Margin = new Padding(0, 0, 8, 6); row.Controls.Add(b); }
        top.Controls.Add(eseramSummary);
        top.Controls.Add(eseramBar);
        top.Controls.Add(row);

        eseramList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowGroups = true };
        eseramList.Columns.Add("名前", 130);
        eseramList.Columns.Add("大きさ", 80, HorizontalAlignment.Right);
        eseramList.Columns.Add("中身", 520);
        eseramList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DeleteEseram(false); else if (e.KeyCode == Keys.F5) RefreshEseram(false); };
        var legend = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 4, 0, 0),
            Text = "ERA Launcher のファイル (灰色) は消せません。PC フォルダの保管は消しても、次に MSX で使うときに送り直されます。" };
        eseramPage.Controls.Add(eseramList);
        eseramPage.Controls.Add(legend);
        eseramPage.Controls.Add(top);
        return eseramPage;
    }

    static string Kb(long b) { return ((b + 1023) / 1024).ToString("N0") + " KB"; }

    async void RefreshEseram(bool quiet)
    {
        List<EseramFile> files = null; long total = 0, free = 0;
        if (!await RunOp("ESERAMair の中身を読む", c => files = EseramContents.Read(c, out total, out free), quiet)) return;
        long used = total - free;
        long cached = files.Where(f => f.Cached).Sum(f => f.Size);
        eseramSummary.Text = string.Format("使用 {0} / 全体 {1} (空き {2})    ファイル {3} 個、うち PC フォルダの保管 {4}",
            Kb(used), Kb(total), Kb(free), files.Count, Kb(cached));
        eseramBar.Maximum = 1000;
        eseramBar.Value = total > 0 ? (int)Math.Min(1000, used * 1000 / total) : 0;
        eseramList.BeginUpdate();
        eseramList.Items.Clear();
        eseramList.Groups.Clear();
        var groups = new Dictionary<string, ListViewGroup>();
        foreach (var f in files)
        {
            ListViewGroup g;
            if (!groups.TryGetValue(f.Use, out g))
            {
                long sum = files.Where(x => x.Use == f.Use).Sum(x => x.Size);
                g = new ListViewGroup(f.Use + "  (" + Kb(sum) + ")");
                groups[f.Use] = g;
                eseramList.Groups.Add(g);
            }
            var it = new ListViewItem(new[] { f.Name, Kb(f.Size), f.Detail }, g) { Tag = f };
            if (f.System) it.ForeColor = Color.Gray;
            eseramList.Items.Add(it);
        }
        eseramList.EndUpdate();
        SetStatus("ESERAMair: 空き " + Kb(free));
    }

    async void DeleteEseram(bool allCache)
    {
        var files = allCache
            ? eseramList.Items.Cast<ListViewItem>().Select(i => (EseramFile)i.Tag).Where(f => f.Cached).ToList()
            : eseramList.SelectedItems.Cast<ListViewItem>().Select(i => (EseramFile)i.Tag).ToList();
        var sys = files.Where(f => f.System).ToList();
        files = files.Where(f => !f.System).ToList();
        if (files.Count == 0)
        {
            MessageBox.Show(this, allCache ? "PC フォルダの保管はありません。" : sys.Count > 0 ? "ERA Launcher が使うファイルは消せません。" : "消すファイルを一覧で選んでください。", AppName);
            return;
        }
        var msg = new StringBuilder();
        msg.AppendLine("ESERAMair から次のファイルを消します。元には戻せません。").AppendLine();
        foreach (var f in files.Take(15)) msg.AppendLine("  " + f.Name + "  (" + Kb(f.Size) + ")");
        if (files.Count > 15) msg.AppendLine("  ほか " + (files.Count - 15) + " 個");
        var appIds = files.Where(f => f.AppId != null).Select(f => f.AppId).Distinct().ToList();
        if (appIds.Count > 0) msg.AppendLine().AppendLine("※ アプリのファイルが入っています。消すと " + string.Join(", ", appIds) + " が起動できなくなります (ランチャータブの「最新版を書き込む」で戻せます)。");
        if (sys.Count > 0) msg.AppendLine().AppendLine("(ERA Launcher のファイル " + sys.Count + " 個は消しません)");
        if (MessageBox.Show(this, msg.ToString(), AppName, MessageBoxButtons.OKCancel, appIds.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        if (await RunOp("ESERAMair のファイルを消す", c => EseramContents.Delete(c, files)))
        {
            Log("ESERAMair から " + files.Count + " 個のファイルを消しました: " + string.Join(", ", files.Select(f => f.Name)));
            RefreshEseram(true);
        }
    }

    void StartShare(bool showError)
    {
        string root = pcFolderBox.Text.Trim();
        if (!Directory.Exists(root))
        {
            if (showError) MessageBox.Show(this, "フォルダが見つかりません: " + root, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string host = hostBox.Text;
        settings["pcFolder"] = root;
        settings["pcShare"] = "1";
        pcStop = false;
        pcFolderBox.Enabled = pcBrowseBtn.Enabled = false;
        pcShareBtn.Text = "■ 共有を止める";
        pcStateLabel.Text = "共有中: " + root + " (" + host + ")";
        pcStateLabel.ForeColor = Accent;
        Log("PC フォルダの共有を始めました: " + root);
        pcTask = Task.Run(() =>
        {
            try
            {
                var share = new PcShare(new EseramClient(host), root)
                {
                    Log = Log,
                    Listed = OnMsxListed,
                    AirFdBin = Resource("AIRFD.BIN"),
                    SccRomBin = Resource("SCCROM.BIN"),
                    PrepareFdd = l => { l.PollMs = 1000; l.Log = Log; l.Progress = SetProgress; }
                };
                share.Run(() => pcStop);
            }
            catch (Exception ex) { Log("PC フォルダ: " + ex.Message); }
        });
    }

    void StopShare()
    {
        pcStop = true;
        settings["pcShare"] = "0";
        pcFolderBox.Enabled = pcBrowseBtn.Enabled = true;
        pcShareBtn.Text = "▶ 共有を始める";
        pcStateLabel.Text = "共有していません";
        pcStateLabel.ForeColor = Color.DimGray;
        pcMsxDir = null;
        RefreshPcView();
        Log("PC フォルダの共有を止めました");
    }

    async Task InstallPcFolder()
    {
        string bas = ResourceText("AIRPC.BAS"), deskBas = ResourceText("AIRDESK.BAS");
        byte[] deskBin = Resource("AIRDESK.BIN");
        if (await RunOp("MSX 側を準備", c => new Shelf(c).InstallPcFolder(bas, deskBin, deskBas)))
        {
            Log("ランチャーに「PCﾌｫﾙﾀﾞ」を入れました");
            RefreshShelf();
        }
    }

    static string[] DroppedFiles(IDataObject data, string ext)
    {
        var files = data.GetData(DataFormats.FileDrop) as string[];
        if (files == null) return new string[0];
        return files.Where(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    void SetStatus(string s, bool attention = false)
    {
        status.Text = s;
        status.BackColor = attention ? Color.FromArgb(255, 236, 160) : SystemColors.Control;
    }

    void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => Log(s))); return; }
        logBox.AppendText((logBox.TextLength > 0 ? "\r\n" : "") + s);
    }

    void SetProgress(int done, int total)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => SetProgress(done, total))); return; }
        progress.Maximum = Math.Max(1, total);
        progress.Value = Math.Min(progress.Maximum, done);
    }

    void SetBusy(bool b)
    {
        busy = b;
        foreach (var c in actionControls) c.Enabled = !b;
        foreach (var i in actionItems) i.Enabled = !b;
        hostBox.Enabled = !b;
        UseWaitCursor = false;
    }

    // ESERAMair を使う仕事を裏で動かす (同時に 1 つだけ)。成功したら true
    async Task<bool> RunOp(string what, Action<EseramClient> work, bool quiet = false)
    {
        if (busy) return false;
        string host = hostBox.Text;
        SetBusy(true);
        SetStatus(what + "…");
        try
        {
            await Task.Run(() => work(new EseramClient(host)));
            settings["host"] = host;
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("「" + what + "」ができませんでした");
            Log("エラー: " + ex.Message);
            if (!quiet) MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally { SetBusy(false); }
    }

    static byte[] Resource(string name)
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }
    static string ResourceText(string name) { return Encoding.UTF8.GetString(Resource(name)); }

    // ---------------------------------------------------------------- ランチャー
    // syncClock: ランチャーの右上の時計も PC の時刻に合わせる (起動時と「接続確認」だけ。メニュー画面でないと 3 秒待つため)
    async void RefreshShelf(bool quiet = false, bool syncClock = false)
    {
        Catalog cat = null; bool ours = false; long free = 0; bool timeSet = false;
        var missing = new HashSet<string>();
        bool ok = await RunOp("接続確認", c =>
        {
            free = c.FreeSpace();
            var sh = new Shelf(c);
            cat = sh.Read();
            ours = sh.AutoexecIsOurs();
            if (cat != null) foreach (var a in cat.Apps) if (!sh.HasLauncher(a.Id)) missing.Add(a.Id);
            if (syncClock && cat != null && ours) try { timeSet = new LauncherLink(c).SetTime(); } catch { }
        }, quiet);
        if (!ok) { freeLabel.Text = ""; return; }
        freeLabel.Text = string.Format("空き {0}KB", free / 1024);
        ShowShelf(cat, missing);
        if (timeSet) Log("MSX の時計を " + DateTime.Now.ToString("HH:mm") + " に合わせました");
        if (cat == null) SetStatus("ESERAMair につながりました。ランチャーがまだありません。「ランチャーを入れる…」から始めてください", true);
        else if (!ours) SetStatus("AUTOEXEC.BAS がランチャーではありません (ほかのアプリのセットアップで書き換えられたようです)。「ランチャーを入れる…」で戻せます", true);
        else SetStatus(string.Format("ESERAMair につながりました。ランチャーに {0} 個のアプリがあります", cat.Apps.Count));
    }

    void ShowShelf(Catalog cat, HashSet<string> missing)
    {
        shelf = cat;
        shelfList.BeginUpdate();
        shelfList.Items.Clear();
        if (cat != null)
        {
            waitBox.Value = Math.Max(0, Math.Min(30, cat.Wait));
            foreach (var a in cat.Apps)
            {
                string ini = (a.Id == "FDDLINK" || a.Id == AppDef.PcFolderId) && IniFor(a.Id) == null ? "(ERA Launcher に内蔵)" : IniFor(a.Id) ?? "";
                if (missing != null && missing.Contains(a.Id)) ini = "起動ファイルがありません (最新版を書き込んでください)";
                var it = new ListViewItem(new[] { a.Id == cat.Auto ? "★" : "", a.Id, a.Title, ini }) { Tag = a.Id };
                if (missing != null && missing.Contains(a.Id)) it.ForeColor = Color.Firebrick;
                shelfList.Items.Add(it);
            }
        }
        shelfList.EndUpdate();
    }

    // アプリ定義の場所: 前に登録したときの .ini か、ERA Launcher の apps フォルダにある同じ id の .ini
    string IniFor(string id)
    {
        string p;
        if (settings.TryGetValue("ini." + id, out p) && File.Exists(p)) return p;
        string apps = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "..\\apps"));
        if (!Directory.Exists(apps)) return null;
        foreach (var f in Directory.GetFiles(apps, "*.ini"))
            try
            {
                foreach (var l in File.ReadAllLines(f, Encoding.UTF8))
                    if (l.Trim().StartsWith("id=", StringComparison.OrdinalIgnoreCase) && string.Equals(l.Trim().Substring(3).Trim(), id, StringComparison.OrdinalIgnoreCase))
                        return f;
            }
            catch { }
        return null;
    }

    List<string> SelectedIds() { return shelfList.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList(); }

    void AddAppsDialog()
    {
        using (var d = new OpenFileDialog { Title = "アプリ定義 (.ini) を選ぶ", Filter = "アプリ定義 (*.ini)|*.ini|すべてのファイル|*.*", Multiselect = true })
        {
            string dir;
            if (settings.TryGetValue("iniDir", out dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
            else
            {
                string apps = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "..\\apps");
                if (Directory.Exists(apps)) d.InitialDirectory = Path.GetFullPath(apps);
            }
            if (d.ShowDialog(this) != DialogResult.OK) return;
            settings["iniDir"] = Path.GetDirectoryName(d.FileNames[0]);
            AddApps(d.FileNames);
        }
    }

    // .ini のアプリ (と、builtin なら内蔵の FDD リンク) をランチャーに登録して書き込む
    async void AddApps(string[] inis, bool fddLink = false)
    {
        var apps = new List<AppDef>();
        try
        {
            if (inis != null) foreach (var f in inis) apps.Add(AppDef.FromIni(f));
            if (fddLink) apps.Add(AppDef.FddLink(Resource("FDDLINK.BIN")));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (apps.Count == 0) return;
        Log("ランチャーに登録: " + string.Join(", ", apps.Select(a => a.Id)));
        if (await RunOp("書き込み", c => new Shelf(c).Add(apps, Log)))
        {
            foreach (var a in apps) if (a.Ini != null && File.Exists(a.Ini)) settings["ini." + a.Id] = a.Ini;
            Log("登録しました。MSX のランチャーを開き直すと一覧に出ます。");
            RefreshShelf();
        }
    }

    async void PushSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) { SetStatus("書き込むアプリを一覧で選んでください"); return; }
        var inis = new List<string>();
        bool fdd = false;
        bool pc = false;
        foreach (var id in ids)
        {
            string ini = IniFor(id);
            if (ini == null && id == "FDDLINK") { fdd = true; continue; }
            if (ini == null && id == AppDef.PcFolderId) { pc = true; continue; }   // ファイラーは ERA Launcher に内蔵 (.ini はない)
            if (ini == null)
            {
                using (var d = new OpenFileDialog { Title = id + " のアプリ定義 (.ini) を選ぶ", Filter = "アプリ定義 (*.ini)|*.ini" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    ini = d.FileName;
                }
            }
            inis.Add(ini);
        }
        if (pc) await InstallPcFolder();
        if (inis.Count > 0 || fdd) AddApps(inis.ToArray(), fdd);
    }

    async void LaunchSelected()
    {
        var ids = SelectedIds();
        if (ids.Count != 1) { SetStatus("MSX で起動するアプリを一覧で 1 つ選んでください"); return; }
        string id = ids[0], msg = null;
        Log(id + " を MSX で起動します");
        if (await RunOp("MSX で起動", c => msg = LauncherLink.Launch(c, id, Log)))
        {
            Log(msg); SetStatus(msg);
        }
    }

    async void StopApp()
    {
        string msg = null;
        Log("MSX で動いているアプリを終わらせます");
        if (await RunOp("アプリを終わらせる", c => msg = LauncherLink.Stop(c)))
        {
            Log(msg); SetStatus(msg);
        }
    }

    async void RemoveSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) { SetStatus("外すアプリを一覧で選んでください"); return; }
        if (MessageBox.Show(this, string.Join(", ", ids) + " をランチャーから外します (アプリのファイルは ESERAMair に残します)。よろしいですか？", AppName,
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        if (await RunOp("ランチャーから外す", c => { var sh = new Shelf(c); foreach (var id in ids) sh.Remove(id); }))
        {
            Log("ランチャーから外しました: " + string.Join(", ", ids));
            RefreshShelf();
        }
    }

    async void SetAuto(bool on)
    {
        string id = "";
        if (on)
        {
            var ids = SelectedIds();
            if (ids.Count != 1) { SetStatus("自動起動するアプリを一覧で 1 つ選んでください"); return; }
            id = ids[0];
        }
        int wait = (int)waitBox.Value;
        if (await RunOp("自動起動の設定", c => new Shelf(c).SetAuto(id, wait)))
        {
            Log(id.Length > 0 ? string.Format("電源 ON の {0} 秒後に {1} を自動起動します (その間に何かキーを押すとランチャー)。", wait, id) : "自動起動しません (電源 ON でランチャーが開きます)。");
            RefreshShelf();
        }
    }

    async void Install()
    {
        if (MessageBox.Show(this,
            "ESERAMair の AUTOEXEC.BAS をランチャーにします。\n\n" +
            "  AUTOEXEC.BAS … 電源 ON で自動起動の確認をして、アプリかランチャーを開く\n" +
            "  AIRDESK.BAS … ランチャーのメニュー\n" +
            "  AIRDESK.CAT … ランチャーの中身 (もうあればそのまま)\n" +
            "  FDD リンク … ESERAMair に入れます (PC から起動するので、ランチャーの一覧には出ません)\n" +
            "  PCﾌｫﾙﾀﾞ … PC のフォルダを MSX から見る (AIRPC.BAS)\n\n" +
            "今の AUTOEXEC.BAS がほかのアプリのものなら、AUTOEXEC.BAK として残します。\n" +
            "MSX はランチャーのメニュー画面か BASIC の Ok で止めておいてください。\n\n入れますか？",
            AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        string conflict = null;
        if (!await RunOp("確認", c => conflict = new Shelf(c).BackupConflict())) return;
        bool force = false;
        if (conflict != null)
        {
            if (MessageBox.Show(this, "今の AUTOEXEC.BAS (" + conflict + ") を AUTOEXEC.BAK として残したいのですが、AUTOEXEC.BAK がすでにあります。\n\n今の AUTOEXEC.BAS を残さずに置き換えますか？",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            force = true;
        }
        string airdesk = ResourceText("AIRDESK.BAS"), autoexec = ResourceText("AUTOEXEC.BAS"), airpc = ResourceText("AIRPC.BAS");
        byte[] airdeskBin = Resource("AIRDESK.BIN");
        var fdd = AppDef.FddLink(Resource("FDDLINK.BIN"));
        string msg = null;
        if (await RunOp("ランチャーを入れる", c =>
        {
            var sh = new Shelf(c);
            msg = sh.Install(airdesk, autoexec, force, airpc, airdeskBin);
            sh.Add(new List<AppDef> { fdd }, Log);
        }))
        {
            Log(msg);
            RefreshShelf();
            MessageBox.Show(this, msg + "\n\nMSX を再起動するとランチャーが開きます。\nアプリは「アプリを追加…」か、.ini のドラッグ＆ドロップで登録できます。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // ---------------------------------------------------------------- FDD
    FddLink NewLink(EseramClient c)
    {
        return new FddLink(c)
        {
            PollMs = 1000,
            Log = Log,
            Progress = SetProgress,
            Confirm = () => BeginInvoke((Action)(() =>
            {
                SetStatus("MSX の画面で確認してください (RET で実行 / ESC で中止)", true);
                Log("MSX の画面で確認してください (RET で実行 / ESC で中止)");
                Activate();
            })),
        };
    }

    void WriteDskDialog()
    {
        using (var d = new OpenFileDialog { Title = "FDD に書き込む DSK イメージ", Filter = "DSK イメージ (*.dsk)|*.dsk|すべてのファイル|*.*" })
        {
            string dir;
            if (settings.TryGetValue("dskDir", out dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            WriteDsk(d.FileName);
        }
    }

    async void WriteDsk(string path)
    {
        if (busy) return;
        byte[] dsk;
        try { dsk = File.ReadAllBytes(path); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        settings["dskDir"] = Path.GetDirectoryName(path);
        if (MessageBox.Show(this, string.Format("{0} ({1}KB) を MSX の FDD に書き込みます。\nFDD の中身は消えます。\n\nよろしいですか？", Path.GetFileName(path), dsk.Length / 1024),
            AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Log(string.Format("{0}: {1} セクタ ({2}KB) を FDD に書き込みます", Path.GetFileName(path), dsk.Length / 512, dsk.Length / 1024));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (await RunOp("FDD に書き込み", c => NewLink(c).Write(dsk)))
        {
            string s = string.Format("書き込みました ({0:0} 秒)", sw.Elapsed.TotalSeconds);
            Log(s); SetStatus(s);
        }
    }

    async void ReadDsk()
    {
        string path;
        using (var d = new SaveFileDialog { Title = "吸い出した DSK イメージの保存先", Filter = "DSK イメージ (*.dsk)|*.dsk", FileName = "backup.dsk" })
        {
            string dir;
            if (settings.TryGetValue("dskDir", out dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            path = d.FileName;
        }
        settings["dskDir"] = Path.GetDirectoryName(path);
        byte[] dsk = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (await RunOp("FDD から吸い出し", c => dsk = NewLink(c).Read()))
        {
            try { File.WriteAllBytes(path, dsk); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            string s = string.Format("{0} に保存しました ({1} バイト、{2:0} 秒)", path, dsk.Length, sw.Elapsed.TotalSeconds);
            Log(s); SetStatus("吸い出しました");
        }
    }

    async void FormatFdd()
    {
        List<string> choices = null;
        if (!await RunOp("フォーマットの種類を調べる", c => choices = NewLink(c).Choices())) return;
        int choice = AskChoice(choices);
        if (choice == 0) { SetStatus("フォーマットをやめました"); return; }
        Log("FDD を " + (choices.FirstOrDefault(s => s.StartsWith(choice + " ")) ?? choice + " 番") + " でフォーマットします");
        int[] info = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (await RunOp("フォーマット", c => info = NewLink(c).Format(choice)))
        {
            string s = info != null
                ? string.Format("フォーマットしました: {0} セクタ ({1}KB、メディア ID {2:X2}h、{3:0} 秒)", info[0], info[0] / 2, info[1], sw.Elapsed.TotalSeconds)
                : "フォーマットしました";
            Log(s); SetStatus(s);
        }
    }

    // フォーマットの種類を選ぶ小さな画面。0 = やめる
    int AskChoice(List<string> choices)
    {
        if (choices.Count == 0) choices = new List<string> { "1 - (ディスク ROM の標準の形式)" };
        int def = FddLink.PickDoubleSided(choices);
        using (var f = new Form { Text = "FDD のフォーマット", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, Font = Font, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12) })
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
            flow.Controls.Add(new Label { Text = "フォーマットの種類 (MSX のディスク ROM の選択肢):", AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
            var radios = new List<KeyValuePair<RadioButton, int>>();
            for (int i = 0; i < choices.Count; i++)
            {
                var m = System.Text.RegularExpressions.Regex.Match(choices[i], @"^(\d)");
                int n = m.Success ? int.Parse(m.Groups[1].Value) : i + 1;
                var rb = new RadioButton { Text = choices[i], AutoSize = true, Checked = n == def || (def == 0 && i == 0) };
                radios.Add(new KeyValuePair<RadioButton, int>(rb, n));
                flow.Controls.Add(rb);
            }
            flow.Controls.Add(new Label { Text = "FDD の中身はすべて消えます。MSX の画面で確認 (RET) してから始まります。", AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(0, 10, 0, 10) });
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            var ok = new Button { Text = "フォーマット", DialogResult = DialogResult.OK, Width = 110 };
            var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, Width = 90 };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
            flow.Controls.Add(buttons);
            f.Controls.Add(flow);
            f.AcceptButton = ok; f.CancelButton = cancel;
            if (f.ShowDialog(this) != DialogResult.OK) return 0;
            var sel = radios.FirstOrDefault(r => r.Key.Checked);
            return sel.Key == null ? 0 : sel.Value;
        }
    }

    // ---------------------------------------------------------------- その他
    void ShowHelp()
    {
        MessageBox.Show(this,
            AppName + " " + AppVersion + "\n\n" +
            "【ランチャー】\n" +
            "1. 「ランチャーを入れる…」で ESERAMair の AUTOEXEC.BAS をランチャーにします (最初の 1 回だけ)\n" +
            "2. アプリ定義 (.ini) をドラッグ＆ドロップしてランチャーに登録します。ビルドし直したらダブルクリックで最新版に\n" +
            "3. MSX の電源を入れるとランチャーが開きます。自動起動するアプリと待ち時間も選べます\n" +
            "4. MSX がランチャーのメニュー画面にいれば、「▶ MSX で起動」で PC からアプリを起動できます\n\n" +
            "【FDD】\n" +
            "DSK イメージの書き込み・吸い出しと、FDD のフォーマットができます。MSX がランチャーのメニュー画面にいれば、PC から「FDD ﾘﾝｸ」を起動します。\n\n" +
            "書き込むときは、MSX をランチャーのメニュー画面か BASIC の Ok で止めておいてください (ディスクを読んでいる最中に書き込むと ESERAMair が止まることがあります)。",
            AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F5) { RefreshShelf(false, true); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    string SettingsPath { get { return Path.Combine(dataDir, "settings.txt"); } }

    void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                foreach (var line in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) settings[line.Substring(0, i)] = line.Substring(i + 1);
                }
        }
        catch { }
    }

    void SaveSettings()
    {
        try
        {
            settings["host"] = hostBox.Text;
            Directory.CreateDirectory(dataDir);
            File.WriteAllLines(SettingsPath, settings.Select(kv => kv.Key + "=" + kv.Value), Encoding.UTF8);
        }
        catch { }
    }

    // --snapshot <出力.png>: ランチャーを読んでから画面を PNG に描いて終了する (動作確認用)。--tab 1 で FDD タブ
    public void Snapshot(string outPng, int tab)
    {
        Shown += async (s, e) =>
        {
            try
            {
                tabs.SelectedIndex = tab;
                for (int i = 0; i < 50 && (busy || shelf == null && status.Text.Length == 0); i++) await Task.Delay(100);
                await Task.Delay(300);
                using (var b = new Bitmap(Width, Height))
                {
                    DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
                    b.Save(outPng, ImageFormat.Png);
                }
            }
            catch (Exception ex) { File.WriteAllText(outPng + ".txt", ex.ToString()); }
            Close();
        };
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string data = Path.Combine(appData, "ERALauncher");
        string old = Path.Combine(appData, "AirDesk");      // rename: copy settings from the old AirDesk folder
        if (!Directory.Exists(data) && Directory.Exists(old))
            try { Directory.CreateDirectory(data); foreach (var p in Directory.GetFiles(old)) File.Copy(p, Path.Combine(data, Path.GetFileName(p))); } catch { }
        string snap = null, host = null; int tab = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length) data = args[++i];
            else if (args[i] == "--snapshot" && i + 1 < args.Length) snap = args[++i];
            else if (args[i] == "--host" && i + 1 < args.Length) host = args[++i];
            else if (args[i] == "--tab" && i + 1 < args.Length) int.TryParse(args[++i], out tab);
        }
        var f = new MainForm(data);
        if (host != null) f.hostBox.Text = host;
        f.Shown += (s, e) => f.RefreshShelf(true, true);
        string ps, pf;
        if (snap == null && f.settings.TryGetValue("pcShare", out ps) && ps == "1" && f.settings.TryGetValue("pcFolder", out pf) && Directory.Exists(pf))
            f.Shown += (s, e) => f.StartShare(false);
        if (snap != null) f.Snapshot(snap, tab);
        Application.Run(f);
        return 0;
    }
}
