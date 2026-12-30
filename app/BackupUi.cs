// ERALauncher.exe の「丸ごとバックアップ…」「バックアップから戻す…」(ESERAMair タブ)。中身は EseramBackup.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class MainForm
{
    Label lastBackup;
    bool backupRunning;             // 途中で閉じさせない

    string BackupDir
    {
        get
        {
            string d;
            return settings.TryGetValue("backupDir", out d) && d.Trim().Length > 0 ? d
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ERA Launcher", "バックアップ");
        }
    }

    void AddBackupButtons(FlowLayoutPanel row, FlowLayoutPanel top)
    {
        var save = MakeButton("丸ごとバックアップ…", async (s, e) => await BackupAll(), 160);
        var back = MakeButton("バックアップから戻す…", async (s, e) => await RestoreAll(), 170);
        save.Margin = new Padding(24, 0, 8, 6); back.Margin = new Padding(0, 0, 8, 6);
        row.Controls.Add(save); row.Controls.Add(back);
        lastBackup = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 6) };
        top.Controls.Add(lastBackup);
        ShowLastBackup();
    }

    void ShowLastBackup()
    {
        BackupFile f = null;
        try { f = BackupFile.List(BackupDir).FirstOrDefault(); } catch { }
        lastBackup.Text = "最後のバックアップ: " + (f == null ? "まだありません" : f.Time.ToString("yyyy/MM/dd HH:mm") + (f.Memo.Length > 0 ? "  " + (f.Auto ? f.Memo : "(" + f.Memo + ")") : ""));
    }

    // ---------------------------------------------------------------- 部品
    Form BackupDialog(string title, out FlowLayoutPanel flow)
    {
        var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent,
                           AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(14), ShowInTaskbar = false };
        flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        f.Controls.Add(flow);
        return f;
    }

    static Label Note(string text, int width, Color color)
    {
        return new Label { Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color, Margin = new Padding(0, 6, 0, 4) };
    }

    static Button SmallButton(string text, int width) { return new Button { Text = text, Width = width, Height = 28, FlatStyle = FlatStyle.System, Margin = new Padding(0, 0, 8, 0) }; }

    static Button AddOkCancel(Form f, FlowLayoutPanel flow, string okText, bool okIsDefault)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        var ok = SmallButton(okText, 124); ok.DialogResult = DialogResult.OK;
        var cancel = SmallButton("やめる", 90); cancel.DialogResult = DialogResult.Cancel;
        row.Controls.Add(ok); row.Controls.Add(cancel);
        flow.Controls.Add(row);
        f.CancelButton = cancel;
        if (okIsDefault) f.AcceptButton = ok;
        return ok;
    }

    // バックアップの仕事を裏で動かす。進み具合と残り時間を出し、その間は画面を閉じさせない
    async Task<bool> RunBackup(string what, Action<EseramBackup> work)
    {
        string phase = null; var sw = new Stopwatch(); int first = 0;
        Action<string, int, int> step = (text, done, total) =>
        {
            if (text != phase || done < first) { phase = text; first = done; sw.Restart(); }
            string left = done > first && done < total ? string.Format("残り 約 {0} 秒 ", Math.Max(1, (int)(sw.Elapsed.TotalSeconds * (total - done) / (done - first)))) : "";
            SetProgress(done, total);
            BeginInvoke((Action)(() => { if (backupRunning) SetStatus(text + "… " + left + "(MSX の電源を切らないでください)"); }));
        };
        if (busy) return false;
        backupRunning = true;
        try
        {
            return await RunOp(what, c =>
            {
                for (int i = 0; clockBusy && i < 200; i++) Thread.Sleep(100);     // 時計合わせの依頼を書いている途中なら待つ
                work(new EseramBackup(c, Log, step));
            });
        }
        finally { backupRunning = false; SetProgress(0, 1); ShowLastBackup(); }
    }

    // ---------------------------------------------------------------- 保存
    async Task BackupAll()
    {
        string memo, dir = BackupDir;
        FlowLayoutPanel flow;
        using (var f = BackupDialog("丸ごとバックアップ", out flow))
        {
            flow.Controls.Add(Note("ESERAMair の中身をフォルダも含めて全部、PC に保存します。約 30 秒かかります。", 460, SystemColors.ControlText));
            flow.Controls.Add(MakeHeading("メモ (あとで見分けるため。空でもかまいません)"));
            var memoBox = new TextBox { Width = 460, MaxLength = 60 };
            flow.Controls.Add(memoBox);
            flow.Controls.Add(MakeHeading("保存先"));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var dirBox = new TextBox { Width = 372, ReadOnly = true, Text = dir, Margin = new Padding(3, 2, 8, 0) };
            var change = SmallButton("変える…", 80);
            change.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "バックアップを保存するフォルダ", SelectedPath = Directory.Exists(dir) ? dir : "" })
                    if (d.ShowDialog(f) == DialogResult.OK) { dir = d.SelectedPath; dirBox.Text = dir; }
            };
            row.Controls.Add(dirBox); row.Controls.Add(change);
            flow.Controls.Add(row);
            flow.Controls.Add(Note("MSX は、ランチャー画面か BASIC の Ok で止めておいてください。", 460, Color.Firebrick));
            AddOkCancel(f, flow, "バックアップする", true);
            f.Shown += (s, e) => memoBox.Focus();
            if (f.ShowDialog(this) != DialogResult.OK) return;
            memo = memoBox.Text;
        }
        settings["backupDir"] = dir;
        BackupFile made = null;
        if (await RunBackup("丸ごとバックアップ", b => made = b.Backup(dir, memo)))
            SetStatus("バックアップを保存しました: " + made.Path);
    }

    // ---------------------------------------------------------------- 復元
    async Task RestoreAll()
    {
        var from = PickBackup();
        if (from == null) return;
        bool save;
        if (!ConfirmRestore(from, out save)) return;
        string dir = BackupDir;
        if (!await RunBackup("バックアップから戻す", b => b.Restore(from, save ? dir : null))) return;
        // ESERAMair (Pico) も MSX も古いディスクの情報を覚えているかもしれないので、電源を入れ直すまでは読み書きしない
        //  (shelf = null にすると、2 分ごとの時計合わせも止まる)
        shelf = null;
        eseramList.Items.Clear();
        eseramSummary.Text = "MSX の電源を入れ直してから「読み直す」を押してください";
        eseramBar.Value = 0;
        SetStatus("バックアップを戻しました。MSX の電源を入れ直してください", true);
        MessageBox.Show(this, "バックアップを戻しました。\n\n" + from.Label + "\n\nMSX の電源を切って、入れ直してください (リセットボタンでは足りません)。\nランチャーが開いたら、「接続確認」を押してください。",
            AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    BackupFile PickBackup()
    {
        FlowLayoutPanel flow;
        using (var f = BackupDialog("バックアップから戻す", out flow))
        {
            flow.Controls.Add(Note("戻したいバックアップを選んでください。", 600, SystemColors.ControlText));
            var lv = new ListView { Width = 600, Height = 170, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
            lv.Columns.Add("日時", 130); lv.Columns.Add("メモ", 270); lv.Columns.Add("ファイル", 80, HorizontalAlignment.Right); lv.Columns.Add("使用", 90, HorizontalAlignment.Right);
            flow.Controls.Add(lv);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 4, 0, 0) };
            var open = SmallButton("フォルダを開く", 120); var del = SmallButton("選んだバックアップを消す…", 190);
            row.Controls.Add(open); row.Controls.Add(del);
            flow.Controls.Add(row);
            flow.Controls.Add(Note("戻るのはディスクの中身だけです。Nextor と ESERAMair のファームウェアは今のままです。", 600, Color.DimGray));
            var ok = AddOkCancel(f, flow, "次へ…", false);
            Func<BackupFile> sel = () => lv.SelectedItems.Count == 0 ? null : (BackupFile)lv.SelectedItems[0].Tag;
            Action update = () => { var x = sel(); ok.Enabled = x != null && x.Disk != null; del.Enabled = x != null; };
            Action load = () =>
            {
                lv.Items.Clear();
                try
                {
                    foreach (var b in BackupFile.List(BackupDir))
                    {
                        var it = new ListViewItem(new[] { b.Time.ToString("yyyy/MM/dd HH:mm"), b.Memo, b.Disk == null ? "-" : b.Disk.Files + " 個", b.Disk == null ? "読めません" : Kb(b.Disk.Used) }) { Tag = b };
                        if (b.Disk == null) it.ForeColor = Color.Firebrick; else if (b.Auto) it.ForeColor = Color.DimGray;
                        lv.Items.Add(it);
                    }
                }
                catch (Exception ex) { MessageBox.Show(f, "バックアップの一覧を読めませんでした: " + ex.Message, AppName); }
                if (lv.Items.Count > 0) lv.Items[0].Selected = true;
                update();
            };
            lv.SelectedIndexChanged += (s, e) => update();
            lv.DoubleClick += (s, e) => { if (ok.Enabled) f.DialogResult = DialogResult.OK; };
            open.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(BackupDir); Process.Start("explorer.exe", "\"" + BackupDir + "\""); }
                catch (Exception ex) { MessageBox.Show(f, ex.Message, AppName); }
            };
            del.Click += (s, e) =>
            {
                var x = sel();
                if (x == null || MessageBox.Show(f, "このバックアップをごみ箱に移します。\n\n" + x.Label, AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                try
                {
                    foreach (var p in x.Paths().ToList())
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (Exception ex) { MessageBox.Show(f, "消せませんでした: " + ex.Message, AppName); }
                load(); ShowLastBackup();
            };
            load();
            return f.ShowDialog(this) == DialogResult.OK ? sel() : null;
        }
    }

    bool ConfirmRestore(BackupFile from, out bool save)
    {
        FlowLayoutPanel flow;
        using (var f = BackupDialog("本当に戻しますか？", out flow))
        {
            flow.Controls.Add(new Label { Text = "今の ESERAMair の中身は、すべて置き換わります。", AutoSize = true, Font = new Font("Yu Gothic UI", 11f, FontStyle.Bold), ForeColor = Color.Firebrick, Margin = new Padding(0, 0, 0, 8) });
            flow.Controls.Add(Note("戻すもの:  " + from.Label + "  (" + from.Disk.Files + " 個、" + Kb(from.Disk.Used) + ")", 480, SystemColors.ControlText));
            if (from.Disk.Broken.Count > 0) flow.Controls.Add(Note("注意: このバックアップには壊れているファイルがあります: " + string.Join(", ", from.Disk.Broken.Take(5)), 480, Color.Firebrick));
            var keep = new CheckBox { Text = "戻す前に、今の中身も保存する (約 30 秒)", Checked = true, AutoSize = true };
            var ready = new CheckBox { Text = "MSX を BASIC の Ok で止めました (ランチャー画面なら ESC で BASIC に戻れます)", AutoSize = true };
            flow.Controls.Add(keep); flow.Controls.Add(ready);
            flow.Controls.Add(Note("途中で MSX の電源や Wi-Fi を切らないでください。終わったら、MSX の電源を入れ直します。", 480, SystemColors.ControlText));
            var ok = AddOkCancel(f, flow, "戻す", false);
            ok.Enabled = false;
            ready.CheckedChanged += (s, e) => ok.Enabled = ready.Checked;
            bool yes = f.ShowDialog(this) == DialogResult.OK;
            save = keep.Checked;
            return yes;
        }
    }
}
