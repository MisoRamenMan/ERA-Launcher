// AirDeskCore.cs (Windows アプリの中身) を、モックの ESERAMair と tests\fake-msx.ps1 を相手に確かめる。
//  usage: CoreTest.exe <port> <floppy.img> <src フォルダ> <FDDLINK.BIN>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public static class CoreTest
{
    static int fail;
    static void Check(bool ok, string msg)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg);
        if (!ok) fail++;
    }
    static string Throws(Action a)
    {
        try { a(); return null; } catch (Exception ex) { return ex.Message; }
    }
    static readonly Encoding sjis = Encoding.GetEncoding(932);

    public static int Main(string[] args)
    {
        var c = new EseramClient("localhost:" + args[0]);
        string floppy = args[1], src = args[2];
        byte[] fddBin = File.ReadAllBytes(args[3]);
        string airdesk = File.ReadAllText(Path.Combine(src, "AIRDESK.BAS"), Encoding.UTF8);
        string autoexec = File.ReadAllText(Path.Combine(src, "AUTOEXEC.BAS"), Encoding.UTF8);
        var sh = new Shelf(c);
        Func<string, string> text = n => { var b = c.GetFile(n); return b == null ? null : sjis.GetString(b); };

        Console.WriteLine("--- ランチャーを入れる");
        c.PutFile("AUTOEXEC.BAS", Encoding.ASCII.GetBytes("10 BLOAD \"AIRDECK.BIN\"\r\n"));
        Check(sh.Read() == null, "最初はランチャーがない");
        Check(sh.BackupConflict() == null, "BAK がなければ衝突しない");
        string msg = sh.Install(airdesk, autoexec, false);
        Check(msg.Contains("AUTOEXEC.BAK") && text("AUTOEXEC.BAK").Contains("AIRDECK"), "元の AUTOEXEC.BAS を BAK に残す: " + msg);
        Check(sh.AutoexecIsOurs() && text("AUTOEXEC.BAS").Contains("RUN \"AIRDESK.BAS\""), "AUTOEXEC.BAS がランチャー");
        var ab = c.GetFile("AIRDESK.BAS");
        Check(ab[ab.Length - 1] == 0x1A && ab[ab.Length - 2] == 10 && Array.IndexOf(ab, (byte)0xB1) >= 0, "AIRDESK.BAS は MSX の文字コード + CRLF + 1Ah");
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n3\r\n", "空のランチャー");
        c.PutFile("AUTOEXEC.BAS", Encoding.ASCII.GetBytes("10 BLOAD \"AIRFRAME.BIN\"\r\n"));
        Check(sh.BackupConflict() == "AirFrame", "BAK があるときはほかの AUTOEXEC.BAS を知らせる");
        Check(Throws(() => sh.Install(airdesk, autoexec, false)) != null, "そのままでは置き換えない");
        sh.Install(airdesk, autoexec, true);
        Check(sh.AutoexecIsOurs() && text("AUTOEXEC.BAK").Contains("AIRDECK"), "force なら置き換え、BAK はそのまま");

        Console.WriteLine("--- アプリの登録");
        var log = new List<string>();
        sh.Add(new List<AppDef> { AppDef.FddLink(fddBin) }, log.Add);
        Check(c.GetFile("FDDLINK.BIN").Length == fddBin.Length, "内蔵の FDDLINK.BIN を書き込む");
        const string ret = "20 ON ERROR GOTO 30:OPEN \"AIRDESK.MEM\" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN \"AIRDESK.BAS\"\r\n30 RUN \"AIRDESK.BAS\"\r\n";
        Check(text("FDDLINK.APP") == "10 CLEAR 200,&H8FFF:BLOAD\"FDDLINK.BIN\",R\r\n" + ret + "\x1A", "FDDLINK.APP");
        Check(text("AUTOEXEC.BAS").Contains("OPEN \"AIRDESK.MEM\" FOR OUTPUT"), "AUTOEXEC.BAS が電源 ON のときのメモリの上限を書く");
        foreach (string old in new[] { "20 RUN \"AIRDESK.BAS\"", "20 CLEAR 200,PEEK(&HF349)+PEEK(&HF34A)*256:RUN \"AIRDESK.BAS\"" })
        {
            c.PutFile("FDDLINK.APP", Encoding.ASCII.GetBytes("10 BLOAD\"X.BIN\",R\r\n" + old + "\r\n\x1A"));
            sh.Install(airdesk, autoexec, false);
            Check(text("FDDLINK.APP") == "10 BLOAD\"X.BIN\",R\r\n" + ret + "\x1A", "ランチャーを入れ直すと、古い起動ファイルの戻り方を直す: " + old);
        }
        sh.Install(airdesk, autoexec, false);
        Check(text("FDDLINK.APP") == "10 BLOAD\"X.BIN\",R\r\n" + ret + "\x1A", "直した起動ファイルはそのまま");
        Check(text("AIRDESK.CAT").EndsWith("FDDLINK,FDD ﾘﾝｸ  DSK <-> FDD\r\n"), "ランチャーに FDD リンク");
        Check(log.Any(l => l.Contains("FDDLINK.BIN")), "書き込んだファイルを知らせる");

        string tmp = Path.Combine(Path.GetTempPath(), "airdesk-core-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tmp, "proj\\build"));
        File.WriteAllBytes(Path.Combine(tmp, "proj\\build\\TEST.BIN"), Enumerable.Range(1, 100).Select(i => (byte)i).ToArray());
        string ini = Path.Combine(tmp, "test.ini");
        File.WriteAllText(ini, "; test\r\nid=test1\r\ntitle=ﾃｽﾄ ｱﾌﾟﾘ\r\ndir=proj\r\nfiles=build\\TEST.BIN\r\nboot=CLEAR 200,&HA000:BLOAD\"TEST.BIN\",R\r\n", new UTF8Encoding(false));
        sh.Add(new List<AppDef> { AppDef.FromIni(ini) }, null);
        Check(c.GetFile("TEST.BIN").Length == 100 && sh.HasLauncher("TEST1"), ".ini のアプリを書き込む");
        File.WriteAllBytes(Path.Combine(tmp, "proj\\build\\TEST.BIN"), new byte[120]);
        sh.Add(new List<AppDef> { AppDef.FromIni(ini) }, null);
        var cat = sh.Read();
        Check(c.GetFile("TEST.BIN").Length == 120 && cat.Apps.Count(a => a.Id == "TEST1") == 1, "もう一度登録すると最新版になり、重複しない");
        File.WriteAllText(ini, "id=TEST3\r\ntitle=テスト\r\nboot=END\r\n", new UTF8Encoding(false));
        Check((Throws(() => AppDef.FromIni(ini)) ?? "").Contains("全角"), "全角のタイトルは断る");
        Directory.Delete(tmp, true);

        Console.WriteLine("--- 自動起動・外す");
        sh.SetAuto("TEST1", 5);
        Check(text("AIRDESK.CAT").StartsWith("AIRDESK1\r\nTEST1\r\n5\r\n"), "自動起動と待ち秒数");
        Check(Throws(() => sh.SetAuto("NOPE", 3)) != null, "ランチャーにない ID は断る");
        Check(Throws(() => sh.SetAuto("TEST1", 31)) != null, "待ち時間は 30 秒まで");
        sh.Remove("TEST1");
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n5\r\nFDDLINK,FDD ﾘﾝｸ  DSK <-> FDD\r\n" && !sh.HasLauncher("TEST1"), "外すと自動起動も解除し、起動ファイルを消す");

        Console.WriteLine("--- ランチャーへの依頼 (MSX はランチャーのメニュー画面)");
        Check(new LauncherLink(c).Hold(3), "HOLD に答える");
        System.Threading.Thread.Sleep(500);

        Console.WriteLine("--- FDD リンク (MSX 側は fake-msx.ps1。最初はランチャーにいる)");
        bool confirmed = false;
        var progress = new List<int>();
        var flog = new List<string>();
        var link = new FddLink(c) { PollMs = 150, Confirm = () => confirmed = true, Progress = (d, t) => progress.Add(d), Log = flog.Add };
        var dsk = new byte[1440 * 512];
        new Random(21).NextBytes(dsk);
        dsk[0x13] = 1440 & 255; dsk[0x14] = 1440 >> 8; dsk[0x15] = 0xF9;
        link.Write(dsk);
        Check(flog.Any(l => l.Contains("ランチャーから起動")) && flog.Any(l => l.Contains("起動しました")), "FDD リンクが動いていなければランチャーから起動する: " + string.Join(" / ", flog));
        Check(File.ReadAllBytes(floppy).SequenceEqual(dsk), "書き込むと FDD が DSK と同じ");
        Check(confirmed, "MSX での確認を知らせる");
        Check(progress.Last() == 1440 && progress.Count == 6, "進み具合: " + string.Join(",", progress));
        Check(c.GetFile("DCPY.DAT") == null, "終わったら DCPY.DAT を消す");
        Check(link.Read().SequenceEqual(dsk), "吸い出すと FDD と同じ");
        var ch = link.Choices();
        Check(ch.Count == 2 && ch[1] == "2 - 2 sides", "フォーマットの種類: " + string.Join(" / ", ch));
        Check(FddLink.PickDoubleSided(ch) == 2, "2DD を選ぶ");
        Check(FddLink.PickDoubleSided(new List<string> { "1 - Single sided, 9 sectors", "2 - Double sided, 9 sectors" }) == 2, "実機の文字列でも 2DD を選ぶ");
        Check(FddLink.PickDoubleSided(new List<string> { "1 - A", "2 - B" }) == 0, "わからなければ 0");
        var info = link.Format(1);
        Check(info != null && info[0] == 720 && info[1] == 0xF8, "1DD でフォーマット");
        string err = Throws(() => link.Write(dsk));
        Check(err != null && err.Contains("フォーマットが DSK と違います"), "フォーマット違いを伝える: " + err);
        info = link.Format(2);
        Check(info != null && info[0] == 1440, "2DD でフォーマット");
        Check(Throws(() => link.Write(new byte[100])).Contains("512 バイト単位"), "大きさがおかしい DSK は断る");

        Console.WriteLine("--- PC からアプリを終わらせる");
        Check(LauncherLink.Stop(c).Contains("FDD リンクを終わらせました"), "FDD リンクを終わらせる");
        System.Threading.Thread.Sleep(500);
        Check(LauncherLink.Stop(c).Contains("動いているアプリはありません"), "ランチャーのメニュー画面なら、そう伝える");
        Check(LauncherLink.Launch(c, "TEST2", null).Contains("起動しました"), "PC から終わらせられるアプリを起動");
        var qlog = new List<string>();
        string q2 = LauncherLink.Launch(c, "TEST2", qlog.Add);
        Check(q2.Contains("起動しました") && qlog.Any(l => l.Contains("動いていたアプリを終わらせて")), "動いているアプリ (BUSY) を終わらせてから起動する: " + string.Join(" / ", qlog));
        Check(LauncherLink.Stop(c).Contains("アプリを終わらせました"), "アプリを終わらせる");
        System.Threading.Thread.Sleep(500);
        Check(new FddLink(c) { PollMs = 150 }.Read().SequenceEqual(File.ReadAllBytes(floppy)), "ランチャーに戻ったので FDD リンクをまた起動できる");

        Console.WriteLine("--- PC から MSX のアプリを起動");
        var llog = new List<string>();
        string lm = LauncherLink.Launch(c, "TEST1", llog.Add);
        Check(lm.Contains("起動しました") && llog.Any(l => l.Contains("FDD リンクを終わらせて")), "FDD リンクが動いていたら終わらせてから起動する: " + lm + " / " + string.Join(" / ", llog));
        string le = Throws(() => LauncherLink.Launch(c, "TEST1", null));
        Check(le != null && le.Contains("応答しません"), "ほかのアプリが動いているときは、ランチャーに戻すよう伝える: " + le);
        string fe = Throws(() => new FddLink(c) { PollMs = 150 }.Read());
        Check(fe != null && fe.Contains("ランチャーのメニュー画面"), "FDD 操作でも同じ: " + fe);

        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }
}
