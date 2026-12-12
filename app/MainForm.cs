// ERA Launcher - Windows アプリ (ESERAMair のランチャー)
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
    public const string AppVersion = "V1.0";

    readonly string dataDir;
    readonly Dictionary<string, string> settings = new Dictionary<string, string>();

    TextBox hostBox;
    ToolStripLabel freeLabel;
    ToolStripLabel ipLabel;          // つないでいる ESERAMair の IP アドレス (クリックでコピー)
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
        FormClosing += (s, e) => SaveSettings();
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
        ipLabel = new ToolStripLabel("") { ToolTipText = "ESERAMair の IP アドレス (クリックでコピー)" };
        ipLabel.Click += (s, e) =>
        {
            string ip = ipLabel.Tag as string;
            if (ip == null) return;
            try { Clipboard.SetText(ip); SetStatus("IP アドレス " + ip + " をコピーしました"); } catch { }
        };
        var helpBtn = new ToolStripButton("？") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "使い方" };
        helpBtn.Click += (s, e) => ShowHelp();
        tool.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("ESERAMair:"), hostHost, checkBtn, ipLabel, new ToolStripSeparator(), freeLabel, helpBtn });
        actionItems.Add(checkBtn);

        var statusStrip = new StatusStrip();
        status = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        statusStrip.Items.Add(status);

        tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
        tabs.TabPages.Add(BuildShelfTab());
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
        shelfList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); else if (e.KeyCode == Keys.F2) RenameSelected(); };
        actionControls.Add(shelfList);

        var side = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 214 + SystemInformation.VerticalScrollBarWidth, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 0, 0, 0), AutoScroll = true };
        var launch = MakeButton("▶ MSX で起動", (s, e) => LaunchSelected(), 190, 36);
        launch.Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold); launch.ForeColor = Accent; launch.Margin = new Padding(0, 0, 0, 6);
        side.Controls.Add(launch);
        var stop = MakeButton("■ アプリを終わらせる", (s, e) => StopApp(), 190, 30); stop.Margin = new Padding(0, 0, 0, 2);
        side.Controls.Add(stop);
        side.Controls.Add(MakeHeading("アプリ"));
        side.Controls.Add(MakeButton("アプリを追加…", (s, e) => AddAppsDialog()));
        side.Controls.Add(MakeButton("選んだアプリを更新", (s, e) => PushSelected()));
        side.Controls.Add(MakeButton("タイトルを変える…", (s, e) => RenameSelected()));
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
        side.Controls.Add(MakeHeading("MSX 側の準備"));
        side.Controls.Add(MakeButton("MSX をセットアップ…", (s, e) => Install()));
        side.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(190, 0), ForeColor = Color.DimGray, Margin = new Padding(2, 0, 0, 6),
            Text = "はじめてのときと、ERA Launcher を新しくしたときに" });

        shelfNote = new Label { Dock = DockStyle.Top, Height = 44, ForeColor = Color.FromArgb(90, 90, 100), Padding = new Padding(0, 0, 0, 6),
            Text = "アプリ定義 (apps\\*.ini) をここにドラッグ＆ドロップすると、ランチャーに登録してファイルを書き込みます。ダブルクリックでそのアプリを更新します (PC にある最新のファイルを書き直す)。\n" +
                   "「▶ MSX で起動」は、ほかのアプリが動いていれば終わらせてから起動します (PC から終わらせられないアプリは、MSX で ESC などを押して戻してください)。" };
        page.Controls.Add(shelfList);
        page.Controls.Add(side);
        page.Controls.Add(shelfNote);
        return page;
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
        var del = MakeButton("選んだファイルを消す…", async (s, e) => await DeleteEseram(eseramList, false), 180);
        foreach (var b in new[] { reload, del }) { b.Margin = new Padding(0, 0, 8, 6); row.Controls.Add(b); }
        top.Controls.Add(eseramSummary);
        top.Controls.Add(eseramBar);
        top.Controls.Add(row);

        eseramList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowGroups = true };
        eseramList.Columns.Add("名前", 130);
        eseramList.Columns.Add("大きさ", 80, HorizontalAlignment.Right);
        eseramList.Columns.Add("中身", 520);
        eseramList.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Delete) await DeleteEseram(eseramList, false); else if (e.KeyCode == Keys.F5) RefreshEseram(false); };
        var legend = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 4, 0, 0),
            Text = "ERA Launcher のファイル (灰色) は消せません。" };
        eseramPage.Controls.Add(eseramList);
        eseramPage.Controls.Add(legend);
        eseramPage.Controls.Add(top);
        return eseramPage;
    }

    static string Kb(long b) { return ((b + 1023) / 1024).ToString("N0") + " KB"; }

    async void RefreshEseram(bool quiet) { await RefreshEseramTask(quiet); }

    // ESERAMair の中身を読んで、ESERAMair タブの一覧を新しくする。読めたら true
    async Task<bool> RefreshEseramTask(bool quiet)
    {
        List<EseramFile> files = null; long total = 0, free = 0;
        if (!await RunOp("ESERAMair の中身を読む", c => files = EseramContents.Read(c, out total, out free), quiet)) return false;
        long used = total - free;
        eseramSummary.Text = string.Format("使用 {0} / 全体 {1} (空き {2})    ファイル {3} 個", Kb(used), Kb(total), Kb(free), files.Count);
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
        return true;
    }

    // list の選んだファイル (all ならすべて) を ESERAMair から消す。消したら true
    async Task<bool> DeleteEseram(ListView list, bool all)
    {
        var owner = list.FindForm();
        var files = (all ? list.Items.Cast<ListViewItem>() : list.SelectedItems.Cast<ListViewItem>()).Select(i => (EseramFile)i.Tag).ToList();
        var sys = files.Where(f => f.System).ToList();
        files = files.Where(f => !f.System).ToList();
        if (files.Count == 0)
        {
            MessageBox.Show(owner, sys.Count > 0 ? "ERA Launcher が使うファイルは消せません。" : "消すファイルを一覧で選んでください。", AppName);
            return false;
        }
        var msg = new StringBuilder();
        msg.AppendLine("ESERAMair から次のファイルを消します。元には戻せません。").AppendLine();
        foreach (var f in files.Take(15)) msg.AppendLine("  " + f.Name + "  (" + Kb(f.Size) + ")");
        if (files.Count > 15) msg.AppendLine("  ほか " + (files.Count - 15) + " 個");
        var appIds = files.Where(f => f.AppId != null).Select(f => f.AppId).Distinct().ToList();
        if (appIds.Count > 0) msg.AppendLine().AppendLine("※ アプリのファイルが入っています。消すと " + string.Join(", ", appIds) + " が起動できなくなります (ランチャータブの「選んだアプリを更新」で戻せます)。");
        if (sys.Count > 0) msg.AppendLine().AppendLine("(ERA Launcher のファイル " + sys.Count + " 個は消しません)");
        if (MessageBox.Show(owner, msg.ToString(), AppName, MessageBoxButtons.OKCancel, appIds.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return false;
        if (!await RunOp("ESERAMair のファイルを消す", c => EseramContents.Delete(c, files))) return false;
        Log("ESERAMair から " + files.Count + " 個のファイルを消しました: " + string.Join(", ", files.Select(f => f.Name)));
        RefreshEseram(true);
        return true;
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
        Catalog cat = null; bool ours = false; long free = 0; bool timeSet = false; string ip = null;
        var missing = new HashSet<string>();
        bool ok = await RunOp("接続確認", c =>
        {
            free = c.FreeSpace();
            ip = c.HostIp();
            var sh = new Shelf(c);
            cat = sh.Read();
            ours = sh.AutoexecIsOurs();
            if (cat != null) foreach (var a in cat.Apps) if (!sh.HasLauncher(a.Id)) missing.Add(a.Id);
            if (syncClock && cat != null && ours) try { timeSet = new LauncherLink(c).SetTime(); } catch { }
        }, quiet);
        if (!ok) { freeLabel.Text = ""; ipLabel.Text = ""; ipLabel.Tag = null; return; }
        freeLabel.Text = string.Format("空き {0}KB", free / 1024);
        ipLabel.Tag = ip;
        ipLabel.Text = ip == null ? "" : "IP " + ip;
        ShowShelf(cat, missing);
        if (timeSet) Log("MSX の時計を " + DateTime.Now.ToString("HH:mm") + " に合わせました");
        if (cat == null) SetStatus("ESERAMair につながりました。ランチャーがまだありません。「MSX をセットアップ…」から始めてください", true);
        else if (!ours) SetStatus("AUTOEXEC.BAS がランチャーではありません (ほかのアプリのセットアップで書き換えられたようです)。「MSX をセットアップ…」で戻せます", true);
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
                string ini = IniFor(a.Id) ?? "";
                if (missing != null && missing.Contains(a.Id)) ini = "起動ファイルがありません (「選んだアプリを更新」で書き込んでください)";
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

    // ---- タイトルを変える (半角の英数字・記号だけ。変えたら MSX のランチャーに読み直してもらう)
    async void RenameSelected()
    {
        var ids = SelectedIds();
        if (ids.Count != 1) { SetStatus("タイトルを変えるアプリを一覧で 1 つ選んでください"); return; }
        string id = ids[0];
        var app = shelf == null ? null : shelf.Find(id);
        if (app == null) return;
        string def = DefaultTitle(id);
        string name, desc;
        AppTitle.Split(app.Title, out name, out desc);
        string title = AskTitle(id, name, desc, def);
        if (title == null) return;
        bool reset = title == "";
        if (reset) title = def;
        if (title == app.Title && !reset) return;
        bool shown = false;
        if (await RunOp("タイトルを変える", c => { new Shelf(c).SetTitle(id, title); try { shown = new LauncherLink(c).Reload(); } catch { } }))
        {
            if (reset) settings.Remove("title." + id); else settings["title." + id] = title;
            Log(id + " のタイトルを「" + title + "」にしました" + (shown ? " (MSX のランチャーにも出しました)" : " (MSX では、次にランチャーを開いたときに出ます)"));
            RefreshShelf(true);
        }
    }

    // アプリ定義 (.ini) か内蔵のタイトル。わからなければ null
    string DefaultTitle(string id)
    {
        string ini = IniFor(id);
        if (ini == null) return null;
        try
        {
            foreach (var l in File.ReadAllLines(ini, Encoding.UTF8))
            {
                string t = l.Trim();
                if (t.StartsWith("title=", StringComparison.OrdinalIgnoreCase)) return t.Substring(6).Trim();
            }
        }
        catch { }
        return null;
    }

    // タイトルを聞く。新しいタイトル / "" (元に戻す) / null (やめる)
    string AskTitle(string id, string name, string desc, string def)
    {
        using (var f = new Form { Text = id + " のタイトル", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                                  StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12), ShowInTaskbar = false })
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 10),
                Text = "MSX のランチャーに出る名前と説明です。\nMSX で表示できる字 (英数字・記号・カナ・ひらがな・♠♥♣♦○●) が使えます。漢字は使えません。\n" +
                       "カタカナは半角カナになり、濁点 (ﾞ ﾟ) も 1 文字に数えます。" });
            Func<string, int, string, TextBox> field = (label, max, val) =>
            {
                var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
                row.Controls.Add(new Label { Text = label, Width = 50, Margin = new Padding(0, 6, 4, 0) });
                var tb = new TextBox { Width = 300, Font = new Font("MS Gothic", 11f),
                                       Text = new string(MsxChars.Normalize(val).Where(ch => MsxChars.Has(ch) && ch != ',').ToArray()) };
                var count = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(4, 6, 0, 0) };
                Action upd = () =>
                {
                    count.Text = tb.Text.Length + " / " + max + " 文字";
                    count.ForeColor = tb.Text.Length > max || tb.Text.Any(ch => !MsxChars.Has(ch) || ch == ',') ? Color.Firebrick : Color.DimGray;
                };
                tb.TextChanged += (s, e) =>
                {
                    string n = MsxChars.Normalize(tb.Text);   // 全角カタカナ → 半角カナ などを打ったそばから直す
                    if (n != tb.Text)
                    {
                        int pos = Math.Max(0, tb.SelectionStart + n.Length - tb.Text.Length);
                        tb.Text = n;
                        tb.SelectionStart = Math.Min(pos, n.Length);
                    }
                    upd();
                };
                upd();
                row.Controls.Add(tb);
                row.Controls.Add(count);
                flow.Controls.Add(row);
                return tb;
            };
            var nameBox = field("名前", AppTitle.NameMax, name);
            var descBox = field("説明", AppTitle.DescMax, desc);
            if (def != null)
                flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 4, 0, 0),
                    Text = "元のタイトル: " + def });
            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
            var ok = new Button { Text = "OK", Width = 90, Height = 28, FlatStyle = FlatStyle.System };
            var cancel = new Button { Text = "キャンセル", Width = 90, Height = 28, FlatStyle = FlatStyle.System, DialogResult = DialogResult.Cancel };
            var revert = new Button { Text = "元に戻す", Width = 90, Height = 28, FlatStyle = FlatStyle.System, DialogResult = DialogResult.Retry, Enabled = def != null };
            string result = null;
            ok.Click += (s, e) =>
            {
                try { result = AppTitle.Make(nameBox.Text, descBox.Text); f.DialogResult = DialogResult.OK; }
                catch (Exception ex) { MessageBox.Show(f, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(revert);
            flow.Controls.Add(buttons);
            f.Controls.Add(flow);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            var r = f.ShowDialog(this);
            if (r == DialogResult.Retry) return "";
            return r == DialogResult.OK ? result : null;
        }
    }

    // .ini のアプリをランチャーに登録して書き込む
    async void AddApps(string[] inis)
    {
        var apps = new List<AppDef>();
        try
        {
            if (inis != null) foreach (var f in inis) apps.Add(AppDef.FromIni(f));
            string t;
            foreach (var a in apps) if (settings.TryGetValue("title." + a.Id, out t)) a.Title = t;   // PC で付けたタイトルを残す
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

    void PushSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) { SetStatus("書き込むアプリを一覧で選んでください"); return; }
        var inis = new List<string>();
        foreach (var id in ids)
        {
            string ini = IniFor(id);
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
        if (inis.Count > 0) AddApps(inis.ToArray());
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
            "MSX (ESERAMair) にランチャーを入れます。もう入っていれば、この ERA Launcher の版に新しくします。\n\n" +
            "  AUTOEXEC.BAS … 電源 ON でランチャーを開く (自動起動するアプリがあればそれを開く)\n" +
            "  AIRDESK.BAS / AIRDESK.BIN … ランチャー\n" +
            "  AIRDESK.CAT … ランチャーに登録したアプリ (もうあればそのまま)\n\n" +
            "登録したアプリのファイルはそのままです。\n" +
            "今の AUTOEXEC.BAS がほかのアプリのものなら、AUTOEXEC.BAK として残します。\n" +
            "MSX はランチャーのメニュー画面か BASIC の Ok で止めておいてください。\n\nセットアップしますか？",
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
        string airdesk = ResourceText("AIRDESK.BAS"), autoexec = ResourceText("AUTOEXEC.BAS");
        byte[] airdeskBin = Resource("AIRDESK.BIN");
        string msg = null;
        if (await RunOp("MSX をセットアップ", c => msg = new Shelf(c).Install(airdesk, autoexec, force, airdeskBin)))
        {
            Log(msg);
            RefreshShelf();
            MessageBox.Show(this, msg + "\n\nMSX を再起動するとランチャーが開きます。\nアプリは「アプリを追加…」か、.ini のドラッグ＆ドロップで登録できます。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // ---------------------------------------------------------------- その他
    void ShowHelp()
    {
        MessageBox.Show(this,
            AppName + " " + AppVersion + "\n\n" +
            "【ランチャー】\n" +
            "1. 「MSX をセットアップ…」で ESERAMair にランチャーを入れます (はじめてのときと、ERA Launcher を新しくしたとき)\n" +
            "2. アプリ定義 (.ini) をドラッグ＆ドロップしてランチャーに登録します。ビルドし直したら、ダブルクリックか「選んだアプリを更新」で MSX に書き直します。「タイトルを変える…」(F2) で MSX に出る名前を変えられます\n" +
            "3. MSX の電源を入れるとランチャーが開きます。自動起動するアプリと待ち時間も選べます\n" +
            "4. MSX がランチャーのメニュー画面にいれば、「▶ MSX で起動」で PC からアプリを起動できます\n\n" +
            "【ESERAMair】\n" +
            "ESERAMair の使用量と、ランチャー・アプリのファイルを用途ごとに見られます。アプリのファイルを消せます。\n\n" +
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

    // --snapshot <出力.png>: ランチャーを読んでから画面を PNG に描いて終了する (動作確認用)。--tab 1 で ESERAMair
    public void Snapshot(string outPng, int tab)
    {
        Shown += async (s, e) =>
        {
            try
            {
                tabs.SelectedIndex = tab;
                for (int i = 0; i < 50 && (busy || shelf == null && status.Text.Length == 0); i++) await Task.Delay(100);
                if (tab > 0)   // タブを選んだときの読み込みは、起動時の接続確認と重なると飛ばされるので読み直す
                {
                    for (int i = 0; i < 150 && busy; i++) await Task.Delay(100);
                    RefreshEseram(true);
                    await Task.Delay(100);
                    for (int i = 0; i < 150 && busy; i++) await Task.Delay(100);
                }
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
        if (snap != null) f.Snapshot(snap, tab);
        Application.Run(f);
        return 0;
    }
}
