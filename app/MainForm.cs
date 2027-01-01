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

public partial class MainForm : Form
{
    public const string AppName = "ERA Launcher";
    public const string AppVersion = "V1.4";

    readonly string dataDir;
    readonly Dictionary<string, string> settings = new Dictionary<string, string>();

    TextBox hostBox;
    ToolStripLabel freeLabel;
    ToolStripLabel ipLabel;          // つないでいる ESERAMair の IP アドレス (クリックでコピー)
    ToolStripStatusLabel status;
    TabControl tabs;
    ListView shelfList;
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
        FormClosing += (s, e) =>
        {
            if (backupRunning && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; SetStatus("バックアップの作業中です。終わるまで待ってください", true); return; }
            if (newOrder != null && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; closeAfterOrder = true; SaveOrder(); return; }   // 変えた並び順を書いてから閉じる
            SaveSettings();
            if (sd != null) { try { sd.Quit(); } catch { } }
        };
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
        tabs.TabPages.Add(BuildSdTab());
        tabs.TabPages.Add(BuildEseramTab());
        tabs.SelectedIndexChanged += async (s, e) =>
        {
            if (tabs.SelectedTab == eseramPage) RefreshEseram(true);
            // SD カードタブ: MSX で SD リンクが動いていればつなぐ (起動はしない)。
            //  ほかのタブに移ったら切る (つないでいる間、MSX の SD リンクは PC からの依頼 (AIRDESK.REQ) を見ないため)
            if (tabs.SelectedTab == sdPage) { if (sd == null) await SdRunTask("SD リンクを探す", null, false, true); }
            else if (sd != null && !busy) { sd.Dispose(); sd = null; SdShow(null); }
        };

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
        shelfList.Columns.Add("ID", 90);
        shelfList.Columns.Add("タイトル (MSX のランチャーに出る名前)", 230);
        shelfList.Columns.Add("場所", 170);
        shelfList.Columns.Add("アプリ定義", 260);
        shelfList.DragEnter += (s, e) => { if (DroppedFiles(e.Data, ".ini").Length > 0) e.Effect = DragDropEffects.Copy; };
        shelfList.DragDrop += (s, e) => { if (!draggingRows) AddApps(DroppedFiles(e.Data, ".ini")); };
        shelfList.DoubleClick += (s, e) => PushSelected();
        shelfList.KeyDown += (s, e) =>
        {
            if (e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { StepSelected(e.KeyCode == Keys.Up); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Delete) RemoveSelected();
            else if (e.KeyCode == Keys.F2) RenameSelected();
        };
        SetupOrder();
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
        var order = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var upBtn = MakeButton("▲ 上へ", (s, e) => StepSelected(true), 92); upBtn.Margin = new Padding(0, 0, 6, 6);
        order.Controls.Add(upBtn);
        order.Controls.Add(MakeButton("▼ 下へ", (s, e) => StepSelected(false), 92));
        side.Controls.Add(order);
        side.Controls.Add(MakeHeading("SD カード (SD Mapper)"));
        side.Controls.Add(MakeButton("SD カードへ移す…", (s, e) => SdMoveSelected()));
        side.Controls.Add(MakeButton("ESERAMair へ戻す…", (s, e) => SdBackSelected()));
        side.Controls.Add(MakeButton("SD 作業フォルダ…", (s, e) => SdWorkSelected()));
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
        AddBackupButtons(row, top);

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
        Catalog cat = null; bool ours = false, broken = false; long free = 0; bool timeSet = false; string ip = null;
        var missing = new HashSet<string>();
        bool ok = await RunOp("接続確認", c =>
        {
            free = c.FreeSpace();
            ip = c.HostIp();
            var sh = new Shelf(c);
            cat = sh.Read();
            ours = sh.AutoexecIsOurs(out broken);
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
        else if (broken) { SetStatus("ESERAMair の AUTOEXEC.BAS が壊れていて読めません (MSX でランチャーが開きません)。「MSX をセットアップ…」で直せます", true); Log("AUTOEXEC.BAS が壊れていて読めません。「MSX をセットアップ…」で直せます"); }
        else if (!ours) SetStatus("AUTOEXEC.BAS がランチャーではありません (ほかのアプリのセットアップで書き換えられたようです)。「MSX をセットアップ…」で戻せます", true);
        else SetStatus(string.Format("ESERAMair につながりました。ランチャーに {0} 個のアプリがあります", cat.Apps.Count));
    }

    void ShowShelf(Catalog cat, HashSet<string> missing)
    {
        if (cat != null && newOrder != null) cat.Apps = ShelfOrder.Sort(cat.Apps, newOrder);   // まだ書いていない並び順を画面で戻さない
        shelf = cat;
        shelfList.BeginUpdate();
        shelfList.Items.Clear();
        if (cat != null)
        {
            foreach (var a in cat.Apps)
            {
                string ini = IniFor(a.Id) ?? "";
                if (missing != null && missing.Contains(a.Id)) ini = "起動ファイルがありません (「選んだアプリを更新」で書き込んでください)";
                var it = new ListViewItem(new[] { a.Id, a.Title, LocText(a), ini }) { Tag = a.Id };
                if (a.Kind == 'S') it.ForeColor = Color.SeaGreen;
                else if (a.Kind == 'D') it.ForeColor = Color.DarkGoldenrod;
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

    // ---- 並べ替え (ドラッグ、▲▼、Alt + ↑↓)。落ち着いてから 1 秒後に AIRDESK.CAT を書く
    List<string> newOrder, oldOrder;    // まだ書いていない並び順と、変える前の並び順 (なければ null)
    string orderHost;
    bool draggingRows, closeAfterOrder;
    System.Windows.Forms.Timer orderTimer;
    Panel dropLine;

    void SetupOrder()
    {
        orderTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        orderTimer.Tick += (s, e) => SaveOrder();
        dropLine = new Panel { Height = 3, BackColor = Accent, Visible = false };
        shelfList.Controls.Add(dropLine);
        shelfList.ItemDrag += (s, e) =>
        {
            if (busy || e.Button != MouseButtons.Left || shelfList.SelectedItems.Count == 0) return;
            draggingRows = true;
            orderTimer.Stop();
            try { shelfList.DoDragDrop("ERA Launcher", DragDropEffects.Move); }
            finally
            {
                draggingRows = false;
                dropLine.Visible = false;
                if (newOrder != null) orderTimer.Start();
            }
        };
        shelfList.DragOver += (s, e) =>
        {
            if (!draggingRows) return;
            e.Effect = DragDropEffects.Move;
            int y = shelfList.PointToClient(new Point(e.X, e.Y)).Y;
            ScrollForDrag(y);
            int at = DropIndex(y), n = shelfList.Items.Count;
            var r = shelfList.GetItemRect(at < n ? at : n - 1);
            dropLine.SetBounds(0, (at < n ? r.Top : r.Bottom) - 1, shelfList.ClientSize.Width, 3);
            dropLine.Visible = true;
        };
        shelfList.DragLeave += (s, e) => dropLine.Visible = false;
        shelfList.DragDrop += (s, e) =>
        {
            if (!draggingRows) return;
            dropLine.Visible = false;
            ApplyOrder(ShelfOrder.MoveTo(ListIds(), SelectedIds(), DropIndex(shelfList.PointToClient(new Point(e.X, e.Y)).Y)));
        };
    }

    List<string> ListIds() { return shelfList.Items.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList(); }

    // 放す場所の高さ y -> その行の前に入れる番号 (0 - 行の数)
    int DropIndex(int y)
    {
        for (int i = 0; i < shelfList.Items.Count; i++) { var r = shelfList.GetItemRect(i); if (y < r.Top + r.Height / 2) return i; }
        return shelfList.Items.Count;
    }

    // 上か下の端に近づいたら 1 行ずつ動かす
    void ScrollForDrag(int y)
    {
        if (shelfList.TopItem == null) return;
        int h = shelfList.TopItem.Bounds.Height, top = shelfList.TopItem.Index;
        int shown = Math.Max(1, (shelfList.ClientSize.Height - shelfList.TopItem.Bounds.Top) / h);
        int to = y < shelfList.TopItem.Bounds.Top + h / 2 ? top - 1 : y > shelfList.ClientSize.Height - h / 2 ? top + shown : -1;
        if (to < 0 || to >= shelfList.Items.Count) return;
        dropLine.Visible = false;
        shelfList.EnsureVisible(to);
    }

    void StepSelected(bool up)
    {
        if (busy) return;
        var sel = SelectedIds();
        if (sel.Count == 0) { SetStatus("動かすアプリを一覧で選んでください"); return; }
        ApplyOrder(ShelfOrder.Step(ListIds(), sel, up));
        var items = shelfList.SelectedItems;
        if (items.Count > 0) items[up ? 0 : items.Count - 1].EnsureVisible();
    }

    void ApplyOrder(List<string> ids)
    {
        var now = ListIds();
        if (shelf == null || ids.SequenceEqual(now)) return;
        if (newOrder == null) { oldOrder = now; orderHost = hostBox.Text; }
        newOrder = ids;
        ShowOrder(ids);
        SetStatus("並び順を変えました。まもなく ESERAMair に保存します…");
        orderTimer.Stop();
        orderTimer.Start();
    }

    // 一覧の行を ids の順に並べ直す (選んだ行はそのまま)
    void ShowOrder(List<string> ids)
    {
        if (shelf != null) shelf.Apps = ShelfOrder.Sort(shelf.Apps, ids);
        var items = shelfList.Items.Cast<ListViewItem>().OrderBy(i => { int p = ids.IndexOf((string)i.Tag); return p < 0 ? int.MaxValue : p; }).ToArray();
        var sel = SelectedIds();
        string focus = shelfList.FocusedItem == null ? null : (string)shelfList.FocusedItem.Tag;
        shelfList.BeginUpdate();
        shelfList.Items.Clear();
        shelfList.Items.AddRange(items);
        foreach (var i in items) { i.Selected = sel.Contains((string)i.Tag); if ((string)i.Tag == focus) i.Focused = true; }
        shelfList.EndUpdate();
    }

    async void SaveOrder()
    {
        orderTimer.Stop();
        if (newOrder == null) return;
        if (busy || draggingRows) { orderTimer.Start(); return; }       // ほかの作業が終わってから書く
        var ids = newOrder; var back = oldOrder;
        if (hostBox.Text != orderHost) { newOrder = oldOrder = null; ShowOrder(back); closeAfterOrder = false; SetStatus("接続先が変わったので、並び順は保存しませんでした", true); return; }
        var active = ActiveControl;
        bool shown = false;
        List<string> now = null;
        bool ok = await RunOp("並び順を保存", c => { var sh = new Shelf(c); if (sh.SetOrder(ids)) try { shown = new LauncherLink(c).Reload(); } catch { } now = sh.ReadInstalled().Apps.Select(a => a.Id).ToList(); });
        newOrder = oldOrder = null;
        if (active != null && active.CanFocus) active.Focus();          // 作業中に押せなくした一覧・ボタンへ戻す
        if (!ok) { ShowOrder(back); closeAfterOrder = false; return; }
        string msg = "並び順を保存しました" + (shown ? " (MSX のランチャーにも出しました)" : " (MSX では、次にランチャーを開いたときに変わります)");
        SetStatus(msg);
        Log(msg);
        if (closeAfterOrder) { Close(); return; }
        if (!now.SequenceEqual(ListIds())) RefreshShelf(true);          // その間に MSX で外したアプリなどを画面にも出す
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
    async void AddApps(string[] inis) { await AddAppsTask(inis, true); }

    // keepLoc = SD カードに移したアプリは SD カードに書き直し、作業フォルダを使うアプリはそのまま使う (false = ESERAMair に戻す)
    async Task<bool> AddAppsTask(string[] inis, bool keepLoc)
    {
        var apps = new List<AppDef>();
        try
        {
            if (inis != null) foreach (var f in inis) apps.Add(AppDef.FromIni(f));
            string t;
            foreach (var a in apps) if (settings.TryGetValue("title." + a.Id, out t)) a.Title = t;   // PC で付けたタイトルを残す
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
        if (keepLoc && shelf != null)
        {
            foreach (var a in apps.ToList())
            {
                var e = shelf.Find(a.Id);
                if (e == null) continue;
                if (e.Kind == 'W') { a.Loc = e.Loc; a.Boot = SdApps.Wrap(e.Where, a.Boot, true); }
                else if (e.Kind == 'S')
                {
                    apps.Remove(a);
                    Log(a.Id + " は SD カードに移してあるので、SD カードのファイルを書き直します");
                    if (!await SdMoveRun(a, e.Title, SdApps.RelOf(e.Where), sd == null || !sd.Connected)) return false;
                }
            }
        }
        if (apps.Count == 0) return true;
        Log("ランチャーに登録: " + string.Join(", ", apps.Select(a => a.Id)));
        if (await RunOp("書き込み", c => new Shelf(c).Add(apps, Log)))
        {
            foreach (var a in apps) if (a.Ini != null && File.Exists(a.Ini)) settings["ini." + a.Id] = a.Ini;
            Log("登録しました。MSX のランチャーを開き直すと一覧に出ます。");
            RefreshShelf();
            return true;
        }
        return false;
    }

    // ---- SD カードに置くアプリ (SdApps)
    char KindOf(string id) { var e = shelf == null ? null : shelf.Find(id); return e == null ? ' ' : e.Kind; }

    static string LocText(ShelfApp a)
    {
        switch (a.Kind)
        {
            case 'S': return "SD カード " + a.Where;
            case 'D': return "SD カードの DSK " + a.Where;
            case 'W': return "ESERAMair (作業 " + a.Where + ")";
            default: return "ESERAMair";
        }
    }

    // 一覧で選んだ 1 つのアプリの定義 (.ini) を読む (なければ選んでもらう)。タイトルは今のランチャーのもの
    AppDef SelectedDef(string what, out ShelfApp entry)
    {
        entry = null;
        var ids = SelectedIds();
        if (ids.Count != 1 || shelf == null) { SetStatus(what + "アプリを一覧で 1 つ選んでください"); return null; }
        entry = shelf.Find(ids[0]);
        if (entry == null) return null;
        string ini = IniFor(entry.Id);
        if (ini == null)
        {
            if (entry.Kind == 'S' || entry.Kind == 'D')
            {
                MessageBox.Show(this, entry.Id + " は SD カードのファイルをそのまま登録したものです (アプリ定義 .ini がありません)。\nSD カードのタブで扱ってください。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            using (var d = new OpenFileDialog { Title = entry.Id + " のアプリ定義 (.ini) を選ぶ", Filter = "アプリ定義 (*.ini)|*.ini" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return null;
                ini = d.FileName;
            }
        }
        try
        {
            var a = AppDef.FromIni(ini);
            if (a.Id != entry.Id) throw new Exception(ini + " は " + a.Id + " のアプリ定義です (" + entry.Id + " ではありません)");
            a.Title = entry.Title;
            settings["ini." + a.Id] = ini;
            return a;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return null; }
    }

    // SD リンクを使って ESERAMair も書く仕事。quit = 終わったら SD リンクを終わらせて MSX をランチャーに戻す
    async Task<bool> SdAppTask(string what, Action<SdLink, EseramClient> work, bool quit)
    {
        string host = hostBox.Text;
        bool ok = await SdRunTask(what, s => work(s, new EseramClient(host)));
        if (quit) await SdQuitQuiet();
        RefreshShelf(true);
        return ok;
    }

    async Task SdQuitQuiet()
    {
        if (sd == null) return;
        var s = sd;
        sd = null;
        await Task.Run(() => s.Quit());
        SdShow(null);
        Log("SD リンクを終わりました (MSX はランチャーに戻ります)");
    }

    // SD リンクにつないで (動いていなければ MSX で起動して)、SD カードのいちばん上のフォルダを読む。できなければ null
    async Task<List<string>> SdTopDirs()
    {
        List<string> dirs = null;
        if (!await SdRunTask("SD カードのフォルダを読む", s => dirs = s.List("").Where(x => x.Dir).Select(x => x.Name).ToList())) return null;
        return dirs;
    }

    // 移す先のフォルダを選ぶ画面。選んだフォルダの中に <ID> のフォルダを作る。戻り値 = 選んだフォルダ ("APPS"、"" = いちばん上)。やめたら null
    string PickSdFolder(string title, string note, string id, List<string> dirs)
    {
        string last;
        if (!settings.TryGetValue("sdAppDir", out last)) last = SdApps.Root;
        using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                                  StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12), ShowInTaskbar = false })
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(0, 0, 0, 10), Text = note });
            flow.Controls.Add(new Label { AutoSize = true, Text = "移す先のフォルダ (この中に " + id + " のフォルダを作ります)", Margin = new Padding(0, 0, 0, 2) });
            var list = new ListBox { Width = 500, Height = 150, Margin = new Padding(0, 0, 0, 6) };
            const string top = "(いちばん上)";
            list.Items.Add(top);
            foreach (var d in dirs.OrderBy(x => x)) list.Items.Add(d);
            if (!dirs.Any(d => string.Equals(d, SdApps.Root, StringComparison.OrdinalIgnoreCase))) list.Items.Add(SdApps.Root + "  (新しく作る)");
            var box = new TextBox { Width = 500, Text = last, Margin = new Padding(0, 0, 0, 4) };
            var path = new Label { AutoSize = true, ForeColor = Accent, Margin = new Padding(0, 0, 0, 8) };
            Action show = () =>
            {
                string p = box.Text.Trim().Trim('\\').ToUpperInvariant();
                path.Text = "移す先: " + (sd != null ? sd.Drive : "B:") + "\\" + SdApps.Rel(id, p);
            };
            list.SelectedIndexChanged += (s, e) =>
            {
                if (list.SelectedItem == null) return;
                string v = (string)list.SelectedItem;
                box.Text = v == top ? "" : v.Split(' ')[0];
            };
            box.TextChanged += (s, e) => show();
            show();
            flow.Controls.Add(list);
            flow.Controls.Add(new Label { AutoSize = true, ForeColor = Color.DimGray, Text = "一覧にない深いフォルダは \"GAMES\\MSX2\" のように入れてください (なければ作ります)", Margin = new Padding(0, 0, 0, 2) });
            flow.Controls.Add(box);
            flow.Controls.Add(path);
            var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90, FlatStyle = FlatStyle.System };
            var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, Width = 90, FlatStyle = FlatStyle.System };
            row.Controls.Add(ok);
            row.Controls.Add(cancel);
            flow.Controls.Add(row);
            f.Controls.Add(flow);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            while (f.ShowDialog(this) == DialogResult.OK)
            {
                string p = box.Text.Trim().Trim('\\').ToUpperInvariant();
                var bad = p.Length == 0 ? null : p.Split('\\').FirstOrDefault(x => !SdLink.ValidName(x));
                if (bad != null) { MessageBox.Show(this, "フォルダの名前は半角英数字 8 文字 (+ 拡張子 3 文字) にしてください: " + bad, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); continue; }
                if (SdApps.Rel(id, p).Length > 60) { MessageBox.Show(this, "フォルダが深すぎます (60 文字まで)", AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); continue; }
                settings["sdAppDir"] = p;
                return p;
            }
            return null;
        }
    }

    async Task<bool> SdMoveRun(AppDef a, string title, string rel, bool quit)
    {
        a.Title = title;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = await SdAppTask("SD カードへ移す", (s, c) => SdApps.Move(s, c, a, rel, Log, (done, all) => SetProgress((int)(done / 1024), (int)(all / 1024) + 1)), quit);
        if (ok) Log(string.Format("{0} を SD カードの {1} に置きました ({2:N0} 秒)。MSX のランチャーから起動すると SD カードから読みます", a.Id, rel, sw.Elapsed.TotalSeconds));
        return ok;
    }

    async void SdMoveSelected()
    {
        ShelfApp e;
        var a = SelectedDef("SD カードへ移す", out e);
        if (a == null) return;
        if (e.Kind == 'S') { SetStatus(a.Id + " はもう SD カードにあります (「選んだアプリを更新」で SD カードのファイルを書き直せます)"); return; }
        if (e.Kind == 'D') { SetStatus(a.Id + " は SD カードの DSK です"); return; }
        bool launched = sd == null || !sd.Connected;
        var dirs = await SdTopDirs();
        if (dirs == null) return;
        long bytes = a.Files.Sum(f => f.Length);
        var msg = new StringBuilder();
        msg.AppendLine(a.Id + " のファイルを SD カードに移して、これからは SD カードから起動します。");
        msg.AppendLine("ESERAMair からはアプリのファイル (" + string.Join(", ", a.Files.Take(6).Select(x => x.Name)) + (a.Files.Count > 6 ? " ほか" : "") + ") を消して、起動ファイル " + a.Id + ".APP だけを残します (空きが約 " + Kb(bytes) + " 増えます)。");
        msg.AppendLine("アプリが自分で ESERAMair に作ったファイル (セーブなど) は移しません。開発を続けるときは「ESERAMair へ戻す…」で戻せます。");
        string parent = PickSdFolder(a.Id + " を SD カードへ移す", msg.ToString(), a.Id, dirs);
        if (parent == null) { if (launched) await SdQuitQuiet(); return; }
        await SdMoveRun(a, e.Title, SdApps.Rel(a.Id, parent), launched);
    }

    async void SdBackSelected()
    {
        ShelfApp e;
        var ids = SelectedIds();
        if (ids.Count == 1 && KindOf(ids[0]) == ' ') { SetStatus(ids[0] + " はもう ESERAMair にあります"); return; }
        if (ids.Count == 1 && KindOf(ids[0]) == 'D') { SetStatus(ids[0] + " は SD カードの DSK です (ESERAMair には戻せません)"); return; }
        var a = SelectedDef("ESERAMair へ戻す", out e);
        if (a == null) return;
        string note = e.Kind == 'W'
            ? a.Id + " の作業フォルダをやめて、ESERAMair だけで動かします。\n今の作業フォルダ (" + e.Where + ") の中身は SD カードに残します。"
            : a.Id + " のファイルを PC から ESERAMair に書き込んで、ESERAMair から起動するようにします (約 " + Kb(a.Files.Sum(f => f.Length)) + ")。\nSD カードのフォルダ (" + e.Where + ") はそのまま残します (要らなければ SD カードのタブで消してください)。";
        if (MessageBox.Show(this, note + "\n\nよろしいですか？", AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        string ini = IniFor(a.Id);
        if (await AddAppsTask(new[] { ini }, false)) Log(a.Id + " を ESERAMair から起動するようにしました");
    }

    async void SdWorkSelected()
    {
        ShelfApp e;
        var ids = SelectedIds();
        if (ids.Count == 1 && (KindOf(ids[0]) == 'S' || KindOf(ids[0]) == 'D'))
        {
            SetStatus(ids[0] + " は SD カードから起動するので、今いる場所はもう SD カードのフォルダです (作業フォルダは要りません)");
            return;
        }
        if (ids.Count == 1 && KindOf(ids[0]) == 'W')
        {
            var cur = shelf.Find(ids[0]);
            int k = AskChoice(cur.Id + " の SD 作業フォルダ",
                cur.Id + " は SD カードの " + cur.Where + " を作業フォルダにしています。\n" +
                "テストデータは、SD カードのタブでこのフォルダを開いて「追加…」「消す…」で入れ替えられます。",
                "SD カードのタブで開く", "作業フォルダをやめる", "閉じる");
            if (k == 0)
            {
                tabs.SelectedTab = sdPage;
                sdDir = SdApps.RelOf(cur.Where);
                SdRun("作業フォルダを開く", null);
            }
            else if (k == 1) SdBackSelected();
            return;
        }
        var a = SelectedDef("SD 作業フォルダを使う", out e);
        if (a == null) return;
        bool launched = sd == null || !sd.Connected;
        var dirs = await SdTopDirs();
        if (dirs == null) return;
        string parent = PickSdFolder(a.Id + " の SD 作業フォルダ",
            a.Id + " は ESERAMair のまま、SD カードのフォルダを作業フォルダにします。\n\n" +
            "・起動するときに、今いる場所をそのフォルダにします。アプリが名前だけで読み書きするファイル (一時ファイル・テストデータ・セーブ) は SD カードに入ります\n" +
            "・アプリ自身のファイルは \"A:" + (a.Files.Count > 0 ? a.Files[0].Name : "XXX.BIN") + "\" のように A: を付けて読んでください (起動の行には自動で付けます)\n" +
            "・アプリのファイルはこれまでどおり ESERAMair に書き込みます (「選んだアプリを更新」もそのまま使えます)\n\n" +
            "OK を押すと、SD カードにフォルダを作ります (終わると MSX はランチャーに戻ります)。", a.Id, dirs);
        if (parent == null) { if (launched) await SdQuitQuiet(); return; }
        string rel = SdApps.Rel(a.Id, parent);
        if (await SdAppTask("SD 作業フォルダを作る", (s, c) => SdApps.UseWork(s, c, a, rel, false, Log), launched))
            Log(a.Id + " の作業フォルダを SD カードに作りました: " + rel);
    }

    // ボタンを並べた小さな画面 -> 押したボタンの番号 (閉じたら -1)
    int AskChoice(string title, string text, params string[] buttons)
    {
        using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                                  StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12), ShowInTaskbar = false })
        {
            int pick = -1;
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 0, 0, 12), Text = text });
            var row = new FlowLayoutPanel { AutoSize = true };
            for (int i = 0; i < buttons.Length; i++)
            {
                int n = i;
                var b = new Button { Text = buttons[i], AutoSize = true, MinimumSize = new Size(90, 28), FlatStyle = FlatStyle.System };
                b.Click += (s, e) => { pick = n; f.Close(); };
                row.Controls.Add(b);
            }
            flow.Controls.Add(row);
            f.Controls.Add(flow);
            f.ShowDialog(this);
            return pick == buttons.Length - 1 ? -1 : pick;
        }
    }

    void PushSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) { SetStatus("書き込むアプリを一覧で選んでください"); return; }
        var direct = ids.Where(id => KindOf(id) == 'D' || (KindOf(id) == 'S' && IniFor(id) == null)).ToList();
        if (direct.Count > 0) { SetStatus(string.Join(", ", direct) + " は SD カードのファイルをそのまま起動しています (更新するものはありません)"); return; }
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

    async void Install()
    {
        if (MessageBox.Show(this,
            "MSX (ESERAMair) にランチャーを入れます。もう入っていれば、この ERA Launcher の版に新しくします。\n\n" +
            "  AUTOEXEC.BAS … 電源 ON でランチャーを開く\n" +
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
            "3. MSX の電源を入れるとランチャーが開きます\n" +
            "4. MSX がランチャーのメニュー画面にいれば、「▶ MSX で起動」で PC からアプリを起動できます\n\n" +
            "【ESERAMair】\n" +
            "ESERAMair の使用量と、ランチャー・アプリのファイルを用途ごとに見られます。アプリのファイルを消せます。\n" +
            "「丸ごとバックアップ…」で中身を全部 PC に保存し、「バックアップから戻す…」で戻せます。戻したあとは MSX の電源を入れ直してください。\n\n" +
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

    // ---------------------------------------------------------------- SD カード (SD Mapper の SD カードを PC から読み書きする)
    //  MSX で SD リンク (SDLINK.BIN) を動かし、ESERAMair の TCP/IP で直接つなぐ (AirDeskCore.cs の SdLink)
    TabPage sdPage;
    ListView sdList;
    Label sdSummary, sdPathLabel;
    SdLink sd;                      // つないでいる SD リンク (null = つないでいない)
    string sdDir = "";              // いま見ているフォルダ ("" = いちばん上、"GAMES" など)

    TabPage BuildSdTab()
    {
        sdPage = new TabPage("SD カード") { Padding = new Padding(8), UseVisualStyleBackColor = true };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var row1 = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        var start = MakeButton("▶ SD リンクを始める", (s, e) => SdStart(), 180, 32);
        start.Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Bold); start.ForeColor = Accent;
        var stop = MakeButton("■ 終わる (MSX をランチャーに戻す)", (s, e) => SdQuit(), 230, 32);
        foreach (var b in new[] { start, stop }) { b.Margin = new Padding(0, 0, 8, 6); row1.Controls.Add(b); }
        sdSummary = new Label { AutoSize = true, Text = "SD リンク: つないでいません", Margin = new Padding(8, 8, 0, 0) };
        row1.Controls.Add(sdSummary);
        var row2 = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        var up = MakeButton("↑ 上へ", (s, e) => SdGo(".."), 80);
        var reload = MakeButton("読み直す", (s, e) => SdRun("SD カードを読む", null), 90);
        var mkdir = MakeButton("フォルダを作る…", (s, e) => SdMakeDir(), 120);
        foreach (var b in new[] { up, reload, mkdir }) { b.Margin = new Padding(0, 0, 8, 6); row2.Controls.Add(b); }
        sdPathLabel = new Label { AutoSize = true, Text = "場所: -", Margin = new Padding(8, 8, 0, 0), Font = new Font("BIZ UDGothic", 9.5f) };
        row2.Controls.Add(sdPathLabel);
        top.Controls.Add(row1);
        top.Controls.Add(row2);

        sdList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, AllowDrop = true };
        sdList.Columns.Add("名前", 160);
        sdList.Columns.Add("大きさ", 90, HorizontalAlignment.Right);
        sdList.Columns.Add("種類", 120);
        sdList.DoubleClick += (s, e) => { var it = sdList.SelectedItems.Cast<ListViewItem>().FirstOrDefault(); if (it != null && ((SdEntry)it.Tag).Dir) SdGo(((SdEntry)it.Tag).Name); };
        sdList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) SdDelete(); else if (e.KeyCode == Keys.Back) SdGo(".."); else if (e.KeyCode == Keys.F5) SdRun("SD カードを読む", null); };
        sdList.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        sdList.DragDrop += (s, e) => SdAdd((e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0]).Where(File.Exists).ToArray());
        actionControls.Add(sdList);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        var row3 = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        var add = MakeButton("追加…", (s, e) => SdAddDialog(), 110);
        var del = MakeButton("消す…", (s, e) => SdDelete(), 90);
        var reg = MakeButton("ランチャーに登録…", (s, e) => SdRegister(), 150);
        var defrag = MakeButton("デフラグ…", (s, e) => SdDefrag(), 110);
        foreach (var b in new[] { add, del, reg, defrag }) { b.Margin = new Padding(0, 0, 8, 4); row3.Controls.Add(b); }
        bottom.Controls.Add(row3);
        bottom.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(820, 0), ForeColor = Color.DimGray,
            Text = "ファイルはここにドラッグ＆ドロップしても SD カードに書き込めます (名前は 8 文字 + 拡張子 3 文字)。ESERAMair のディスクは通りません。\n" +
                   "「ランチャーに登録…」は SD カードの BAS / BIN / COM / DSK を MSX のランチャーから起動できるようにします (ESERAMair には小さな起動ファイルだけを置きます)。\n" +
                   "DSK は SD カードの中で断片化している (とびとびに置かれている) と起動できません。「デフラグ…」で MSX の中で並べ直せます。\n" +
                   "使うもの: SD Mapper (SD カードが B: などに見える)、ESERAMair の FW v1.4 以上 (TCP/IP)。" });
        sdPage.Controls.Add(sdList);
        sdPage.Controls.Add(bottom);
        sdPage.Controls.Add(top);
        return sdPage;
    }

    // SD リンクを使う仕事を裏で動かす。つないでいなければ、MSX で SD リンクを起動してつなぐ (launch = false なら動いているときだけ)。
    //  終わったら今のフォルダを読み直す。成功したら true
    async Task<bool> SdRunTask(string what, Action<SdLink> work, bool launch = true, bool quiet = false)
    {
        if (busy) return false;
        string host = hostBox.Text;
        byte[] bin = Resource("SDLINK.BIN");
        SetBusy(true);
        SetStatus(what + "…");
        List<SdEntry> list = null;
        string dir = sdDir;
        try
        {
            await Task.Run(() =>
            {
                if (sd == null || !sd.Connected)
                {
                    if (sd != null) sd.Dispose();
                    sd = null;
                    var c = new EseramClient(host);
                    if (launch) sd = SdLink.Connect(c, bin, Log);
                    else
                    {
                        string ip = c.HostIp();
                        sd = ip == null ? null : SdLink.TryOpen(ip, SdLink.Port, 1500);
                        if (sd == null) return;
                    }
                    Log("SD リンクにつなぎました (" + sd.Drive + ")");
                }
                if (work != null) work(sd);
                try { list = sd.List(dir); }
                catch (Exception) { dir = ""; sdDir = ""; list = sd.List(""); }
                sd.Hello();
            });
            settings["host"] = host;
            SdShow(list);
            if (sd != null) SetStatus("SD カード " + sd.Drive + ": 空き " + SdSize(sd.FreeKb));
            return sd != null;
        }
        catch (Exception ex)
        {
            if (sd != null && !sd.Connected) { sd.Dispose(); sd = null; }
            SdShow(null);
            SetStatus("「" + what + "」ができませんでした");
            Log("エラー: " + ex.Message);
            if (!quiet) MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally { SetBusy(false); SetProgress(0, 1); }
    }
    async void SdRun(string what, Action<SdLink> work) { await SdRunTask(what, work); }

    static string SdSize(long kb) { return kb >= 10240 ? (kb / 1024.0).ToString("N1") + " MB" : kb.ToString("N0") + " KB"; }

    void SdShow(List<SdEntry> list)
    {
        if (sd == null)
        {
            sdSummary.Text = "SD リンク: つないでいません";
            sdPathLabel.Text = "場所: -";
            sdList.Items.Clear();
            return;
        }
        sdSummary.Text = string.Format("SD カード {0}  空き {1} / {2}", sd.Drive, SdSize(sd.FreeKb), SdSize(sd.TotalKb));
        sdPathLabel.Text = "場所: " + sd.Drive + "\\" + (sdDir.Length > 0 ? sdDir + "\\" : "");
        if (list == null) return;
        sdList.BeginUpdate();
        sdList.Items.Clear();
        foreach (var e in list)
        {
            string kind = e.Dir ? "フォルダ" : Path.GetExtension(e.Name).TrimStart('.');
            var it = new ListViewItem(new[] { e.Dir ? "[" + e.Name + "]" : e.Name, e.Dir ? "" : Kb(e.Size), kind }) { Tag = e };
            if (e.Dir) it.ForeColor = Accent;
            sdList.Items.Add(it);
        }
        sdList.EndUpdate();
    }

    string SdRel(string name) { return sdDir.Length > 0 ? sdDir + "\\" + name : name; }

    async void SdStart() { await SdRunTask("SD リンクを始める", null); }

    async void SdQuit()
    {
        if (busy) return;
        if (sd == null)
        {
            // つないでいなくても、MSX で動いていれば終わらせる
            await SdRunTask("SD リンクを探す", null, false, true);
            if (sd == null) { SetStatus("SD リンクは動いていません"); return; }
        }
        var s = sd;
        sd = null;
        await Task.Run(() => s.Quit());
        SdShow(null);
        Log("SD リンクを終わりました (MSX はランチャーに戻ります)");
        SetStatus("SD リンクを終わりました");
    }

    void SdGo(string name)
    {
        if (sd == null) return;
        string old = sdDir;
        if (name == "..") { if (sdDir.Length == 0) return; int p = sdDir.LastIndexOf('\\'); sdDir = p < 0 ? "" : sdDir.Substring(0, p); }
        else sdDir = SdRel(name);
        SdRun("フォルダを開く", null);
    }

    async void SdMakeDir()
    {
        if (sd == null) { SetStatus("先に「▶ SD リンクを始める」を押してください"); return; }
        var v = AskFields("フォルダを作る", "新しいフォルダの名前 (半角英数字 8 文字まで)", new[] { "名前", "" });
        if (v == null || v[0].Trim().Length == 0) return;
        string n = v[0].Trim().ToUpperInvariant();
        if (await SdRunTask("フォルダを作る", s => s.MakeDir(SdRel(n)))) Log("SD カードにフォルダを作りました: " + sd.Full(SdRel(n)));
    }

    void SdAddDialog()
    {
        if (sd == null) { SetStatus("先に「▶ SD リンクを始める」を押してください"); return; }
        using (var d = new OpenFileDialog { Multiselect = true, Title = "SD カードに書き込むファイル", Filter = "すべてのファイル (*.*)|*.*" })
            if (d.ShowDialog(this) == DialogResult.OK) SdAdd(d.FileNames);
    }

    async void SdAdd(string[] paths)
    {
        if (paths.Length == 0) return;
        if (sd == null) { SetStatus("先に「▶ SD リンクを始める」を押してください"); return; }
        var bad = paths.Where(p => !SdLink.ValidName(Path.GetFileName(p))).Select(Path.GetFileName).ToList();
        if (bad.Count > 0)
        {
            MessageBox.Show(this, "MSX で使えない名前のファイルがあります (8 文字 + 拡張子 3 文字、半角英数字)。名前を変えてからにしてください。\n\n" + string.Join("\n", bad.Take(10)), AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var have = new HashSet<string>(sdList.Items.Cast<ListViewItem>().Select(i => ((SdEntry)i.Tag).Name));
        var over = paths.Select(p => Path.GetFileName(p).ToUpperInvariant()).Where(have.Contains).ToList();
        if (over.Count > 0 && MessageBox.Show(this, "同じ名前のファイルがあります。上書きしますか？\n\n" + string.Join("\n", over.Take(10)), AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        long total = paths.Sum(p => new FileInfo(p).Length);
        if (total / 1024 + 64 > sd.FreeKb) { MessageBox.Show(this, "SD カードの空きが足りません (必要 " + SdSize(total / 1024) + " / 空き " + SdSize(sd.FreeKb) + ")", AppName); return; }
        await SdRunTask("SD カードに書き込む", s =>
        {
            foreach (var p in paths)
            {
                var data = File.ReadAllBytes(p);
                string name = Path.GetFileName(p).ToUpperInvariant();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                s.Put(SdRel(name), data, (done, all) =>
                {
                    SetProgress((int)(done / 1024), (int)(all / 1024) + 1);
                    if (InvokeRequired) BeginInvoke((Action)(() => SetStatus(name + " を書き込み中  " + (all > 0 ? done * 100 / all : 100) + "%")));
                });
                double sec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                Log(string.Format("SD カードに書き込みました: {0} ({1:N0} バイト、{2:N1} 秒、{3:N1} KB/秒)", s.Full(SdRel(name)), data.Length, sec, data.Length / 1024.0 / sec));
                if (SdLink.IsDisk(name))
                {
                    int n = s.Fragments(SdRel(name));
                    if (n > 1) Log("  " + name + " は SD カードの中で断片化しています (" + n + " か所)。起動するには「デフラグ…」を押してください");
                }
            }
        });
    }

    async void SdDelete()
    {
        if (sd == null) return;
        var sel = sdList.SelectedItems.Cast<ListViewItem>().Select(i => (SdEntry)i.Tag).ToList();
        if (sel.Count == 0) { SetStatus("消すものを一覧で選んでください"); return; }
        // フォルダは中身ごと消す (先に中を調べて、何が消えるかを見せる)
        var trees = new Dictionary<string, List<SdEntry>>();
        if (sel.Any(e => e.Dir) && !await SdRunTask("フォルダの中を調べる", s => { foreach (var e in sel.Where(x => x.Dir)) trees[e.Name] = s.Tree(SdRel(e.Name)); })) return;
        var msg = new StringBuilder("SD カードから次のものを消します。元には戻せません。\n\n");
        foreach (var e in sel.Take(15))
        {
            if (!e.Dir) { msg.AppendLine("  " + e.Name + "  (" + Kb(e.Size) + ")"); continue; }
            var t = trees[e.Name];
            int nf = t.Count(x => !x.Dir), nd = t.Count(x => x.Dir);
            msg.AppendLine("  [" + e.Name + "] (フォルダ。" + (t.Count == 0 ? "空" : "中の" + (nf > 0 ? "ファイル " + nf + " 個 (" + Kb(t.Where(x => !x.Dir).Sum(x => x.Size)) + ")" : "") + (nf > 0 && nd > 0 ? "、" : "") + (nd > 0 ? "フォルダ " + nd + " 個" : "") + " も消します") + ")");
            foreach (var x in t.Where(x => !x.Dir).Take(5)) msg.AppendLine("      " + x.Name.Substring(SdRel(e.Name).Length + 1));
            if (nf > 5) msg.AppendLine("      ほか " + (nf - 5) + " 個");
        }
        if (sel.Count > 15) msg.AppendLine("  ほか " + (sel.Count - 15) + " 個");
        if (MessageBox.Show(this, msg.ToString(), AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        await SdRunTask("SD カードから消す", s =>
        {
            foreach (var e in sel)
            {
                if (e.Dir)
                {
                    foreach (var x in trees[e.Name]) { if (x.Dir) s.RemoveDir(x.Name); else s.Delete(x.Name); }
                    s.RemoveDir(SdRel(e.Name));
                }
                else s.Delete(SdRel(e.Name));
                Log("SD カードから消しました: " + s.Full(SdRel(e.Name)) + (e.Dir && trees[e.Name].Count > 0 ? " (中の " + trees[e.Name].Count + " 個も)" : ""));
            }
        });
    }

    // 選んだファイルを SD カードの中でひと続きにする (DSK を CALL MAPDRV で重ねられるように)
    async void SdDefrag()
    {
        if (sd == null) { SetStatus("先に「▶ SD リンクを始める」を押してください"); return; }
        var sel = sdList.SelectedItems.Cast<ListViewItem>().Select(i => (SdEntry)i.Tag).ToList();
        if (sel.Count != 1 || sel[0].Dir) { SetStatus("デフラグするファイルを一覧で 1 つ選んでください"); return; }
        string rel = SdRel(sel[0].Name);
        int frags = 0;
        if (!await SdRunTask("断片化を調べる", s => frags = s.Fragments(rel))) return;
        if (frags <= 1) { Log(sel[0].Name + " は断片化していません (デフラグは要りません)"); SetStatus(sel[0].Name + " は断片化していません"); return; }
        Log(sel[0].Name + " は断片化しています (" + frags + " か所に分かれています)");
        if (MessageBox.Show(this, sel[0].Name + " は SD カードの中で " + frags + " か所に分かれています。\n" +
            "MSX の中でデフラグします (ひと続きの場所にコピーし直します。Wi-Fi では送りません)。作業の間は SD カードに " + Kb(sel[0].Size) + " ほどの空きが要ります。",
            AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        await SdDefragRun(rel);
    }

    async Task<bool> SdDefragRun(string rel)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = await SdRunTask("デフラグ (MSX の中でコピーしています)", s => s.Defragment(rel));
        if (ok) Log(string.Format("{0} をデフラグしました ({1:N0} 秒)", sd.Full(rel), sw.Elapsed.TotalSeconds));
        return ok;
    }

    async void SdRegister()
    {
        if (sd == null) return;
        var sel = sdList.SelectedItems.Cast<ListViewItem>().Select(i => (SdEntry)i.Tag).ToList();
        string boot = sel.Count == 1 && !sel[0].Dir ? SdLink.BootLine(sd.Drive, SdRel(sel[0].Name)) : null;
        if (boot == null)
        {
            if (sel.Count == 1 && !sel[0].Dir)
                MessageBox.Show(this, sel[0].Name + " はランチャーに登録できません。\n登録できるのは BAS、BIN、COM、DSK のファイルです。",
                    AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else SetStatus("ランチャーに登録する BAS、BIN、COM、DSK のファイルを一覧で 1 つ選んでください");
            return;
        }
        bool dsk = SdLink.IsDisk(sel[0].Name);
        if (dsk)
        {
            string rel = SdRel(sel[0].Name);
            int frags = 0;
            if (!await SdRunTask("断片化を調べる", s => frags = s.Fragments(rel))) return;
            if (frags > 1)
            {
                if (MessageBox.Show(this, sel[0].Name + " は SD カードの中で断片化していて (" + frags + " か所)、このままでは起動できません。\n" +
                    "MSX の中でデフラグしてから登録しますか？ (空きが " + Kb(sel[0].Size) + " ほど要ります)",
                    AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                if (!await SdDefragRun(rel)) return;
            }
        }
        string baseName = Path.GetFileNameWithoutExtension(sel[0].Name).ToUpperInvariant();
        string id = new string(baseName.Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray());
        if (id.Length == 0) id = "SDAPP";
        var v = AskFields(sel[0].Name + " をランチャーに登録",
            "MSX のランチャーの一覧に出して、SD カードのこのファイルを起動できるようにします。\n" +
            "ESERAMair には起動ファイル (ID.APP) だけを置きます。ファイルを動かしたり消したりしたら、登録し直してください。\n" +
            (dsk ? "DSK は A: ドライブに重ねて、中の AUTOEXEC.BAS を動かします (ESERAMair は MSX をリセットすると戻ります)。\n" +
                   "AUTOEXEC.BAS のない DSK (ブートセクタから起動するゲームや MSX-DOS のディスク) は動きません。"
                 : sel[0].Name.EndsWith(".COM", StringComparison.OrdinalIgnoreCase)
                   ? "COM は、そのフォルダで MSX-DOS を起動して動かします (MSX-DOS から BASIC に戻らないプログラムは、終わったら MSX をリセットしてください)。"
                   : "BIN は BLOAD の前に CLEAR でメモリの上限を決めています。ゲームに合わせて直してください。"),
            new[] { "ID (半角英数字 8 文字まで)", id }, new[] { "タイトル", baseName }, new[] { "起動の行", boot });
        if (v == null) return;
        string newId = v[0].Trim().ToUpperInvariant(), title = v[1].Trim(), line = v[2].Trim();
        string loc = (dsk ? "D" : "S") + sd.Full(SdRel(sel[0].Name)).ToUpperInvariant();
        if (shelf != null && shelf.Find(newId) != null &&
            MessageBox.Show(this, newId + " はもうランチャーにあります。起動ファイルを置き換えますか？", AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        if (await RunOp("ランチャーに登録", c => { SdLink.Register(c, newId, title, line, Log, loc); try { new LauncherLink(c).Reload(); } catch { } }))
        {
            Log(newId + " をランチャーに登録しました: " + line);
            RefreshShelf(true);
        }
    }

    // 入力欄の並んだ小さな画面。fields = { 見出し, 最初の値 }。OK なら入力した値、やめたら null
    string[] AskFields(string title, string note, params string[][] fields)
    {
        using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                                  StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12), ShowInTaskbar = false })
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(0, 0, 0, 10), Text = note });
            var boxes = new List<TextBox>();
            foreach (var fl in fields)
            {
                flow.Controls.Add(new Label { AutoSize = true, Text = fl[0], Margin = new Padding(0, 0, 0, 2) });
                var tb = new TextBox { Width = 460, Text = fl[1], Margin = new Padding(0, 0, 0, 8) };
                boxes.Add(tb);
                flow.Controls.Add(tb);
            }
            var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90, FlatStyle = FlatStyle.System };
            var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, Width = 90, FlatStyle = FlatStyle.System };
            row.Controls.Add(ok);
            row.Controls.Add(cancel);
            flow.Controls.Add(row);
            f.Controls.Add(flow);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            return f.ShowDialog(this) == DialogResult.OK ? boxes.Select(b => b.Text).ToArray() : null;
        }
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
