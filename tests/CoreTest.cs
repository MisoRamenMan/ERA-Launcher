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

    // ファイラー (PcShare): MSX の代わりに AIRFS.REQ を書いて 1 回ずつ処理させる
    static void PcShareTest(EseramClient c, Func<string, string> text, byte[] airfd)
    {
        Console.WriteLine("--- PC フォルダ (ファイラー)");
        string root = Path.Combine(Path.GetTempPath(), "airdesk-pc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "GAMES"));
        Directory.CreateDirectory(Path.Combine(root, "ｹﾞｰﾑ集"));
        File.WriteAllText(Path.Combine(root, "HELLO.BAS"), "10 PRINT \"HI\"\r\n");
        var rom = new byte[16384]; rom[0] = (byte)'A'; rom[1] = (byte)'B'; rom[2] = 0x10; rom[3] = 0x40;
        File.WriteAllBytes(Path.Combine(root, "TOOL.ROM"), rom);
        File.WriteAllText(Path.Combine(root, "readme.txt"), "x");
        File.WriteAllText(Path.Combine(root, "長い名前のゲーム.bas"), "10 END\r\n");
        Func<int, int, int, byte[]> bin = (start, end, pad) =>
        {
            var d = new byte[7 + pad]; d[0] = 0xFE; d[1] = (byte)start; d[2] = (byte)(start >> 8); d[3] = (byte)end; d[4] = (byte)(end >> 8); d[5] = (byte)start; d[6] = (byte)(start >> 8);
            return d;
        };
        File.WriteAllBytes(Path.Combine(root, "GAMES", "SHOOT.BIN"), bin(0x9000, 0x9FFF, 4096));
        File.WriteAllBytes(Path.Combine(root, "GAMES", "LOW.BIN"), bin(0x8000, 0x8FFF, 4096));
        for (int i = 1; i <= 3; i++) File.WriteAllBytes(Path.Combine(root, "GAMES", "BIG" + i + ".BIN"), bin(0x9000, 0xBFFF, 300 * 1024));
        var dsk = new byte[360 * 1024]; dsk[11] = 0; dsk[12] = 2; File.WriteAllBytes(Path.Combine(root, "GAMES", "ZZBOOT.DSK"), dsk);
        File.WriteAllBytes(Path.Combine(root, "GAMES", "ZZBAD.DSK"), new byte[1000]);
        c.PutFile("AIRDESK.MEM", Encoding.ASCII.GetBytes(" 56000\r\n\x1A"));   // DAC0h
        c.PutFile("HELLO.BAS", Encoding.ASCII.GetBytes("10 REM USER FILE\r\n"));  // 利用者のファイルとぶつかる
        foreach (var n in new[] { "AIRFS.REQ", "AIRFS.STS", "AIRFS.LST", "AIRFS.CAC" }) c.DeleteFile(n);

        var log = new List<string>();
        var share = new PcShare(c, root) { GraceMs = 0, AirFdBin = airfd, Log = s => log.Add(s) };
        c.PutFile("AIRFS.REQ", Encoding.ASCII.GetBytes("AIRFS 7 LIST -1\r\n"));
        share.Start();
        Check(!share.Step(), "始める前からあった依頼は実行しない");
        int seq = 7;
        Func<string, string> ask = cmd =>
        {
            seq++;
            c.PutFile("AIRFS.REQ", Encoding.ASCII.GetBytes("AIRFS " + seq + " " + cmd + "\r\n"));
            share.Step();
            string s = text("AIRFS.STS") ?? "";
            string head = "AIRFS " + seq + " ";
            return s.StartsWith(head) ? s.Substring(head.Length).TrimEnd('\r', '\n') : "(" + s + ")";
        };
        Check(ask("LIST -1") == "LIST", "LIST に答える");
        string lst = text("AIRFS.LST");
        Check(lst.StartsWith("AIRFS1\r\n\\\r\n0,1,6\r\n"), "一覧の頭: " + lst);
        Check(lst.Contains("DGAMES\r\nDｹﾞｰﾑ?\r\nBHELLO.BAS\r\n-readme.txt\r\nRTOOL.ROM\r\n"), "フォルダが先、名前順、種類つき、半角カナに変換: " + lst);
        Check(lst.Contains("\r\nB?ｲ??ﾉｹﾞｰﾑ.bas\r\n"), "全角の名前は半角カナと ? に: " + lst);
        Check(PcShare.MsxName("げーむ１.BAS") == "ｹﾞｰﾑ" + "1.BAS", "ひらがな・全角数字を半角に: " + PcShare.MsxName("げーむ１.BAS"));

        Check(ask("OPEN 0") == "LIST" && text("AIRFS.LST").StartsWith("AIRFS1\r\n\\GAMES\r\n0,1,8\r\nU..\r\nNBIG1.BIN"), "フォルダを開く: " + text("AIRFS.LST"));
        Check(ask("UP") == "LIST" && text("AIRFS.LST").Contains("\r\nDGAMES\r\n"), "上のフォルダに戻る");
        share.SlowMs = 0; log.Clear();
        Check(ask("LIST 0") == "LIST" && log.Any(s => s.Contains("待ってもらって")), "Wi-Fi が遅いときは、先に WAIT を返してから書く: " + string.Join(" / ", log));
        share.SlowMs = 400;

        Check(ask("RUN 2") == "RUN", "BAS を起動");
        string run = text("AIRRUN.BAS");
        Check(run != null && run.StartsWith("10 RUN \"AF") && run.Contains(".BAS\""), "利用者の HELLO.BAS とぶつかるので AF 名で送る: " + run);
        Check(text("HELLO.BAS").Contains("USER FILE"), "利用者のファイルは上書きしない");
        Check(log.Any(l => l.Contains("秒待ちます")), "送る前に MSX を待たせる (WAIT)");
        int sent = log.Count(l => l.Contains("を送ります"));
        Check(ask("OPEN 2") == "RUN" && log.Count(l => l.Contains("を送ります")) == sent, "2 回目はキャッシュから起動し、送らない");
        Check(ask("RUN 4").StartsWith("ERR "), "ROM は起動しない (FDD へのコピーだけ)");
        Check(ask("RUN 3").StartsWith("ERR "), "起動できない種類はエラー");
        Check(ask("OPEN 99").StartsWith("ERR "), "一覧にない番号はエラー");
        Check(ask("FDD 2").StartsWith("ERR "), "DSK でなければ FDD に書かない");
        c.DeleteFile("AIRFD.BIN");
        sent = log.Count(l => l.Contains("を送ります"));
        Check(ask("COPY 2") == "RUN", "BAS を FDD にコピー");
        string cp = text("AIRRUN.BAS");
        Check(cp.Contains("BLOAD \"AIRFD.BIN\",R") && cp.Contains("T$=\"HELLO.BAS\"") && cp.Contains("S$=\"AF") && cp.Contains("RUN \"AIRPC.BAS\""),
            "コピーする BASIC: FDD を探し、元の名前で写して、ファイラーに戻る: " + cp);
        Check(c.FileSize("AIRFD.BIN") == airfd.Length && log.Count(l => l.Contains("を送ります")) == sent + 1, "キャッシュにあっても AIRFD.BIN がなければ送る (MSX を待たせる)");
        Check(cp.Split('\n').All(l => l.Length < 250), "BASIC の行は 250 文字まで");
        Check(ask("COPY 2") == "RUN" && log.Count(l => l.Contains("を送ります")) == sent + 1, "2 回目は何も送らない");
        Check(ask("COPY 4") == "RUN" && text("AIRRUN.BAS").Contains("T$=\"TOOL.ROM\""), "ROM も FDD にコピーできる");
        Check(ask("COPY 5") == "RUN" && text("AIRRUN.BAS").Contains("T$=\"?ｲ??ﾉｹﾞｰﾑ.BAS\"") == false && text("AIRRUN.BAS").Contains("T$=\"ｲﾉｹﾞｰﾑ.BAS\""), "FDD での名前は使える文字だけ: " + text("AIRRUN.BAS"));
        Check(ask("COPY 0").StartsWith("ERR "), "フォルダはコピーしない");
        Check(PcShare.DosName("very long name.text", "AF1.X") == "VERYLONG.TEX" && PcShare.DosName("漢字.BIN", "AF123456.BIN") == "AF123456.BIN", "8.3 の名前にする");

        ask("OPEN 0");   // GAMES
        Check(ask("RUN 5") == "RUN" && text("AIRRUN.BAS").StartsWith("10 CLEAR 200,&H8FFF:BLOAD\"SHOOT.BIN\",R\r\n20 ON ERROR GOTO 30") && text("AIRRUN.BAS").Contains("RUN \"AIRPC.BAS\""),
            "BIN は元の名前で送り、メモリの上限を下げて BLOAD、終わったらファイラーに戻る: " + text("AIRRUN.BAS"));
        File.SetLastWriteTimeUtc(Path.Combine(root, "GAMES", "SHOOT.BIN"), DateTime.UtcNow.AddMinutes(1));
        sent = log.Count(l => l.Contains("を送ります"));
        Check(ask("RUN 5") == "RUN" && log.Count(l => l.Contains("を送ります")) == sent + 1, "PC のファイルが変わったら送り直す");
        Check(ask("RUN 4").StartsWith("ERR ") && c.FileSize("LOW.BIN") == 0, "低い番地の BIN は断り、送らない");
        Check(ask("RUN 1") == "RUN" && ask("RUN 2") == "RUN", "大きい BIN を 2 つ送る");
        Check(ask("RUN 3") == "RUN" && c.FileSize("BIG3.BIN") > 0, "3 つめも送れる");
        Check(c.FileSize("BIG1.BIN") == 0 && c.FileSize("BIG2.BIN") > 0, "空きが足りないと、使っていない順にキャッシュを消す");
        Check(text("HELLO.BAS").Contains("USER FILE") && c.FileSize("AUTOEXEC.BAS") > 0, "キャッシュでないファイルは消さない");
        Check(text("AIRFS.CAC").Contains("BIG3.BIN\t") && !text("AIRFS.CAC").Contains("BIG1.BIN\t"), "キャッシュの一覧を ESERAMair に残す");

        foreach (var e in PcShare.Cache.Load(c).Items) c.DeleteFile(e.Name);
        Console.WriteLine("--- DSK");
        Check(ask("RUN 7").StartsWith("ERR ") && c.FileSize("ZZBOOT.DSK") == 0, "DSK からの起動は断り、送らない (ESERAMair では DSK がひと続きに置かれないため)");
        Check(ask("FDD 6").StartsWith("ERR "), "FDD に書くときは DSK の大きさを確かめる");
        foreach (var n in new[] { "BIG1.BIN", "BIG2.BIN", "BIG3.BIN", "SHOOT.BIN", "AIRFS.REQ", "AIRFS.STS", "AIRFS.LST", "AIRFS.CAC", "AIRRUN.BAS", "HELLO.BAS", "AIRDESK.MEM" }) c.DeleteFile(n);
        try { Directory.Delete(root, true); } catch { }
    }

    // Wi-Fi で応答が途中で切れたとき: 気づいてやり直す。ずっと切れるなら、切れた中身を返さずに知らせる
    //  serve(n) = n 回目の接続で送る本体の長さ (Content-Length は常に full)
    static int FlakyServer(Func<int, int> serve, int full, out System.Net.Sockets.TcpListener listener, List<int> hits)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        listener = l;
        var t = new System.Threading.Thread(() =>
        {
            try
            {
                for (int n = 1; ; n++)
                {
                    using (var cl = l.AcceptTcpClient())
                    {
                        var s = cl.GetStream();
                        var hdr = new StringBuilder();
                        while (!hdr.ToString().EndsWith("\r\n\r\n")) { int b = s.ReadByte(); if (b < 0) break; hdr.Append((char)b); }
                        lock (hits) hits.Add(n);
                        int len = serve(n);
                        var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " + full + "\r\nConnection: close\r\n\r\n");
                        s.Write(head, 0, head.Length);
                        var body = new byte[len];
                        for (int i = 0; i < len; i++) body[i] = (byte)i;
                        s.Write(body, 0, len);
                        s.Flush();
                        cl.Client.Shutdown(System.Net.Sockets.SocketShutdown.Both);
                    }
                }
            }
            catch { }
        }) { IsBackground = true };
        t.Start();
        return ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
    }

    static void TruncationTest()
    {
        Console.WriteLine("--- Wi-Fi で応答が途中で切れたとき");
        System.Net.Sockets.TcpListener l;
        var hits = new List<int>();
        int port = FlakyServer(n => n <= 2 ? (n == 1 ? 0 : 600) : 1175, 1175, out l, hits);
        var c = new EseramClient("localhost:" + port) { TransientRetryMs = 10, TimeoutMs = 5000 };
        byte[] b = null;
        string err = Throws(() => b = c.GetFile("AUTOEXEC.BAS"));
        Check(err == null && b != null && b.Length == 1175 && hits.Count == 3, "空・途中までの応答はやり直して、3 回目の全部を使う (接続 " + hits.Count + " 回, " + (b == null ? "-" : b.Length.ToString()) + " バイト) " + err);
        l.Stop();

        hits.Clear();
        port = FlakyServer(n => 100, 1175, out l, hits);
        c = new EseramClient("localhost:" + port) { TransientRetryMs = 10, TimeoutMs = 5000 };
        b = null;
        err = Throws(() => b = c.GetFile("AUTOEXEC.BAS"));
        Check(err != null && err.Contains("途中で切れ") && b == null && hits.Count == c.TransientTries, "ずっと切れるなら、切れた中身は返さずに知らせる (" + hits.Count + " 回): " + err);
        l.Stop();
    }

    public static int Main(string[] args)
    {
        TruncationTest();
        var c = new EseramClient("localhost:" + args[0]);
        string floppy = args[1], src = args[2];
        byte[] fddBin = File.ReadAllBytes(args[3]);
        string airdesk = File.ReadAllText(Path.Combine(src, "AIRDESK.BAS"), Encoding.UTF8);
        string autoexec = File.ReadAllText(Path.Combine(src, "AUTOEXEC.BAS"), Encoding.UTF8);
        var sh = new Shelf(c);
        Func<string, string> text = n => { var b = c.GetFile(n); return b == null ? null : sjis.GetString(b); };

        Console.WriteLine("--- MSX をセットアップ (ランチャーを入れる)");
        c.PutFile("AUTOEXEC.BAS", Encoding.ASCII.GetBytes("10 BLOAD \"AIRDECK.BIN\"\r\n"));
        Check(sh.Read() == null, "最初はランチャーがない");
        Check(sh.BackupConflict() == null, "BAK がなければ衝突しない");
        var menuBin = new byte[] { 0xFE, 0x00, 0x90, 0x01, 0x90, 0x00, 0x90, 0xC9, 0x00 };
        string msg = sh.Install(airdesk, autoexec, false, null, menuBin);
        Check(msg.Contains("AUTOEXEC.BAK") && text("AUTOEXEC.BAK").Contains("AIRDECK"), "元の AUTOEXEC.BAS を BAK に残す: " + msg);
        Check(sh.AutoexecIsOurs() && text("AUTOEXEC.BAS").Contains("RUN \"AIRDESK.BAS\""), "AUTOEXEC.BAS がランチャー");
        var ab = c.GetFile("AIRDESK.BAS");
        Check(ab[ab.Length - 1] == 0x1A && ab[ab.Length - 2] == 10 && Array.Exists(ab, x => x >= 0xA6 && x <= 0xDF), "AIRDESK.BAS は MSX の文字コード + CRLF + 1Ah");
        Check(text("AIRDESK.BAS").Contains("BLOAD \"AIRDESK.BIN\",R") && c.GetFile("AIRDESK.BIN").Length == menuBin.Length, "メニュー本体 AIRDESK.BIN も書き込む");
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
        Check(!text("AIRDESK.CAT").Contains("FDDLINK") && sh.HasLauncher("FDDLINK"), "FDD リンクは入れるが、ランチャーの一覧には出さない");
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
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n5\r\n" && !sh.HasLauncher("TEST1"), "外すと自動起動も解除し、起動ファイルを消す");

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

        Console.WriteLine("--- ファイラーを入れる");
        string airpc = File.ReadAllText(Path.Combine(src, "AIRPC.BAS"), Encoding.UTF8);
        sh.InstallPcFolder(airpc);
        sh.InstallPcFolder(airpc);
        var pb = c.GetFile("AIRPC.BAS");
        Check(pb != null && pb[pb.Length - 1] == 0x1A && text("AIRPC.BAS").Contains("ﾌｫﾙﾀﾞ"), "AIRPC.BAS を MSX の文字コードで書き込む");
        Check(text("AIRPC.APP") != null && text("AIRPC.APP").StartsWith("10 RUN\"AIRPC.BAS\""), "AIRPC.APP: " + text("AIRPC.APP"));
        var pcat = sh.Read();
        Check(pcat.Apps[0].Id == "AIRPC" && pcat.Apps.Count(a => a.Id == "AIRPC") == 1, "ランチャーの先頭に 1 つだけ登録");

        Console.WriteLine("--- タイトルを変える");
        Check(AppTitle.Make(" My  Folder ", " files on PC ") == "My Folder  files on PC", "名前と説明を空白 2 つでつなぐ (名前の中の連続した空白は 1 つに)");
        Check(AppTitle.Make("Tool", "") == "Tool", "説明なし");
        Check(AppTitle.Make("ﾂｰﾙ", "") == "ﾂｰﾙ", "半角カナはそのまま");
        Check(AppTitle.Make("プレイヤー", "ガイド・ヴ") == "ﾌﾟﾚｲﾔｰ  ｶﾞｲﾄﾞ･ｳﾞ", "全角カタカナは半角カナに (濁点は分ける): " + AppTitle.Make("プレイヤー", "ガイド・ヴ"));
        Check(AppTitle.Make("ぱそこん", "ＭＳＸ　２＋") == "はﾟそこん  MSX 2+", "ひらがなはそのまま (濁点は ﾟ)、全角英数は半角に");
        Check(AppTitle.Make("♠♥ あ", "") == "♠♥ あ", "トランプの記号");
        Check(Throws(() => AppTitle.Make("漢字", "")) != null, "漢字は断る");
        Check(Throws(() => AppTitle.Make("ゐ", "")) != null, "MSX にない字は断る");
        var mb = MsxChars.Encode("AIRDECK,をあそたんｱﾝ♠●¥", "t");
        Check(mb.SequenceEqual(new byte[] { 0x41, 0x49, 0x52, 0x44, 0x45, 0x43, 0x4B, 0x2C, 0x86, 0x91, 0x9F, 0xE0, 0xFD, 0xB1, 0xDD, 0x80, 0x85, 0x5C }), "MSX の文字コード: " + BitConverter.ToString(mb));
        Check(MsxChars.Decode(mb) == "AIRDECK,をあそたんｱﾝ♠●\\", "MSX の文字コードから戻す");
        sh.SetTitle("AIRPC", "ぱそこん  ﾌｫﾙﾀﾞ");
        var rawCat = c.GetFile(Catalog.FileName);
        Check(sh.Read().Find("AIRPC").Title == "はﾟそこん  ﾌｫﾙﾀﾞ", "ひらがなのタイトルを AIRDESK.CAT に書いて読み戻す (濁点は分ける)");
        Check(rawCat.Contains((byte)0xEA) && rawCat.Contains((byte)0xDF) && rawCat.Contains((byte)0x9F), "ひらがなは MSX の文字コード (は = EAh、ﾟ = DFh、そ = 9Fh) で書く");
        Check(Throws(() => AppTitle.Make("A,B", "")) != null, "「,」は断る");
        Check(Throws(() => AppTitle.Make("", "x")) != null, "名前なしは断る");
        Check(Throws(() => AppTitle.Make(new string('A', 25), "")) != null && Throws(() => AppTitle.Make("A", new string('B', 35))) != null, "名前 24 文字・説明 34 文字まで");
        string tn, td;
        AppTitle.Split("AirDeck  SCC ﾌﾟﾚｲﾔｰ", out tn, out td);
        Check(tn == "AirDeck" && td == "SCC ﾌﾟﾚｲﾔｰ", "名前と説明に分ける: " + tn + " / " + td);
        sh.SetTitle("AIRPC", "My Folder  files on PC");
        Check(sh.Read().Find("AIRPC").Title == "My Folder  files on PC", "AIRDESK.CAT のタイトルを書き換える");
        sh.InstallPcFolder(airpc);
        Check(sh.Read().Find("AIRPC").Title == "My Folder  files on PC", "MSX をセットアップし直しても PC で付けたタイトルは残る");
        Check(Throws(() => sh.SetTitle("NOSUCH", "X")) != null, "ランチャーにない ID は断る");
        sh.SetTitle("AIRPC", AppDef.PcFolder().Title);
        string bdir = Path.GetDirectoryName(args[3]);
        PcShareTest(c, text, File.ReadAllBytes(Path.Combine(bdir, "AIRFD.BIN")));

        Console.WriteLine("--- ESERAMair の中身");
        long total, free;
        var ef = EseramContents.Read(c, out total, out free);
        Check(total == 917504 && free > 0 && free < total, "全体と空き: " + total + " / " + free);
        var byName = ef.ToDictionary(f => f.Name.ToUpperInvariant());
        Check(byName.ContainsKey("AIRDESK.BAS") && byName["AIRDESK.BAS"].System && byName["AIRPC.APP"].System, "ERA Launcher のファイル");
        var cat2 = new Catalog(); cat2.Apps.Add(new ShelfApp { Id = "GAME", Title = "GAME" });
        var cl = EseramContents.Classify(new[] { new KeyValuePair<string, long>("GAME.APP", 10), new KeyValuePair<string, long>("GAME.DAT", 10), new KeyValuePair<string, long>("FDDLINK.BIN", 10), new KeyValuePair<string, long>("DCPY.STS", 10), new KeyValuePair<string, long>("XYZ.TXT", 10) }, cat2, null);
        Check(cl.Count(x => x.AppId == "GAME") == 2 && cl.Count(x => x.AppId == "FDDLINK") == 2 && cl.Single(x => x.Name == "XYZ.TXT").Use == EseramContents.UseOther, "アプリのファイルとその他");
        var kc = PcShare.Cache.Load(c);
        kc.Set(new PcShare.CacheEntry { Name = "AF000001.BIN", Path = "C:/x/GAME.BIN", Size = 3 });
        kc.Save(c);
        c.PutFile("AF000001.BIN", new byte[] { 1, 2, 3 });
        var cachedFiles = EseramContents.Read(c, out total, out free).Where(f => f.Cached).ToList();
        Check(cachedFiles.Count > 0 && cachedFiles.All(f => f.Detail.Length > 0), "PC フォルダの保管 (元のパス付き): " + cachedFiles.Count);
        Check(Throws(() => EseramContents.Delete(c, new[] { byName["AIRDESK.BAS"] })).Contains("消せません") && c.GetFile("AIRDESK.BAS") != null, "ERA Launcher のファイルは消さない");
        EseramContents.Delete(c, new[] { cachedFiles[0] });
        Check(c.GetFile(cachedFiles[0].Name) == null && PcShare.Cache.Load(c).Find(cachedFiles[0].Name) == null, "保管を消すと目録からも外す");

        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }
}
