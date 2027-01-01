// AirDeskCore.cs (Windows アプリの中身) を、モックの ESERAMair と tests\fake-msx.ps1 を相手に確かめる。
//  usage: CoreTest.exe <port> <src フォルダ>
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
        Check(new EseramClient("192.168.1.9").HostIp() == "192.168.1.9" && new EseramClient("http://10.0.0.5:8080/").HostIp() == "10.0.0.5", "IP で指定したらそのまま");
        Check(c.HostIp() == "127.0.0.1", "名前なら引き直す (localhost): " + c.HostIp());
        b = null;
        err = Throws(() => b = c.GetFile("AUTOEXEC.BAS"));
        Check(err != null && err.Contains("途中で切れ") && b == null && hits.Count == c.TransientTries, "ずっと切れるなら、切れた中身は返さずに知らせる (" + hits.Count + " 回): " + err);
        bool broken = true;
        err = Throws(() => b = new Shelf(c).ReadAutoexec(out broken));
        Check(err != null && !broken, "途中まで届くなら、AUTOEXEC.BAS が壊れているとは言わない (Wi-Fi のせいかもしれない)");
        l.Stop();

        // 一覧には大きさがあるのに、何回読んでも中身が 0 バイト = ESERAMair の中で壊れている
        hits.Clear();
        port = FlakyServer(n => 0, 1175, out l, hits);
        c = new EseramClient("localhost:" + port) { TransientRetryMs = 10, TimeoutMs = 5000 };
        b = new byte[1];
        err = Throws(() => b = new Shelf(c).ReadAutoexec(out broken));
        Check(err == null && broken && b == null, "何回読んでも 0 バイトなら、AUTOEXEC.BAS は壊れている: " + err);
        string conflict = "x";
        err = Throws(() => conflict = new Shelf(c).BackupConflict());
        Check(err == null && conflict == null, "壊れた AUTOEXEC.BAS ではセットアップの確認が止まらない: " + err);
        bool ours = true;
        err = Throws(() => ours = new Shelf(c).AutoexecIsOurs(out broken));
        Check(err == null && !ours && broken, "接続確認でも、止まらずに壊れていると知らせる: " + err);
        l.Stop();
    }

    public static int Main(string[] args)
    {
        TruncationTest();
        var c = new EseramClient("localhost:" + args[0]);
        string src = args[1];
        string airdesk = File.ReadAllText(Path.Combine(src, "AIRDESK.BAS"), Encoding.UTF8);
        string autoexec = File.ReadAllText(Path.Combine(src, "AUTOEXEC.BAS"), Encoding.UTF8);
        var sh = new Shelf(c);
        Func<string, string> text = n => { var b = c.GetFile(n); return b == null ? null : sjis.GetString(b); };

        Console.WriteLine("--- MSX をセットアップ (ランチャーを入れる)");
        c.PutFile("AUTOEXEC.BAS", Encoding.ASCII.GetBytes("10 BLOAD \"AIRDECK.BIN\"\r\n"));
        Check(sh.Read() == null, "最初はランチャーがない");
        Check(sh.BackupConflict() == null, "BAK がなければ衝突しない");
        var menuBin = new byte[] { 0xFE, 0x00, 0x90, 0x01, 0x90, 0x00, 0x90, 0xC9, 0x00 };
        string msg = sh.Install(airdesk, autoexec, false, menuBin);
        Check(msg.Contains("AUTOEXEC.BAK") && text("AUTOEXEC.BAK").Contains("AIRDECK"), "元の AUTOEXEC.BAS を BAK に残す: " + msg);
        Check(sh.AutoexecIsOurs() && text("AUTOEXEC.BAS").Contains("RUN \"AIRDESK.BAS\""), "AUTOEXEC.BAS がランチャー");
        var ab = c.GetFile("AIRDESK.BAS");
        Check(ab[ab.Length - 1] == 0x1A && ab[ab.Length - 2] == 10 && Array.Exists(ab, x => x >= 0xA6 && x <= 0xDF), "AIRDESK.BAS は MSX の文字コード + CRLF + 1Ah");
        Check(text("AIRDESK.BAS").Contains("BLOAD \"AIRDESK.BIN\",R") && c.GetFile("AIRDESK.BIN").Length == menuBin.Length, "メニュー本体 AIRDESK.BIN も書き込む");
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n0\r\n", "空のランチャー (自動起動の行は空と 0)");
        c.PutFile("AUTOEXEC.BAS", Encoding.ASCII.GetBytes("10 BLOAD \"AIRFRAME.BIN\"\r\n"));
        Check(sh.BackupConflict() == "AirFrame", "BAK があるときはほかの AUTOEXEC.BAS を知らせる");
        Check(Throws(() => sh.Install(airdesk, autoexec, false)) != null, "そのままでは置き換えない");
        sh.Install(airdesk, autoexec, true);
        Check(sh.AutoexecIsOurs() && text("AUTOEXEC.BAK").Contains("AIRDECK"), "force なら置き換え、BAK はそのまま");

        Console.WriteLine("--- アプリの登録");
        const string ret = "20 ON ERROR GOTO 30:OPEN \"AIRDESK.MEM\" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN \"AIRDESK.BAS\"\r\n30 RUN \"AIRDESK.BAS\"\r\n";
        var oldCat = sh.Read();
        oldCat.Apps.Add(new ShelfApp { Id = "OLD", Title = "Old" });
        sh.Write(oldCat);
        Check(text("AUTOEXEC.BAS").Contains("OPEN \"AIRDESK.MEM\" FOR OUTPUT"), "AUTOEXEC.BAS が電源 ON のときのメモリの上限を書く");
        foreach (string old in new[] { "20 RUN \"AIRDESK.BAS\"", "20 CLEAR 200,PEEK(&HF349)+PEEK(&HF34A)*256:RUN \"AIRDESK.BAS\"" })
        {
            c.PutFile("OLD.APP", Encoding.ASCII.GetBytes("10 BLOAD\"X.BIN\",R\r\n" + old + "\r\n\x1A"));
            sh.Install(airdesk, autoexec, false);
            Check(text("OLD.APP") == "10 BLOAD\"X.BIN\",R\r\n" + ret + "\x1A", "ランチャーを入れ直すと、古い起動ファイルの戻り方を直す: " + old);
        }
        sh.Install(airdesk, autoexec, false);
        Check(text("OLD.APP") == "10 BLOAD\"X.BIN\",R\r\n" + ret + "\x1A", "直した起動ファイルはそのまま");
        sh.Remove("OLD");
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n0\r\n" && c.GetFile("OLD.APP") == null, "外すと起動ファイルも消す");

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

        Console.WriteLine("--- 外す (自動起動は 2026-12-14 にやめた)");
        c.PutFile("AIRDESK.CAT", Encoding.ASCII.GetBytes(text("AIRDESK.CAT").Replace("AIRDESK1\r\n\r\n0\r\n", "AIRDESK1\r\nTEST1\r\n5\r\n")));
        Check(sh.Read().Find("TEST1") != null, "前の版の自動起動の行があっても読める");
        sh.Remove("TEST1");
        Check(text("AIRDESK.CAT") == "AIRDESK1\r\n\r\n0\r\n" && !sh.HasLauncher("TEST1"), "外すと起動ファイルを消し、自動起動の行は空と 0 で書く: " + text("AIRDESK.CAT").Replace("\r\n", " / "));

        Console.WriteLine("--- ランチャーへの依頼 (MSX はランチャーのメニュー画面)");
        Check(new LauncherLink(c).Hold(3), "HOLD に答える");
        System.Threading.Thread.Sleep(500);

        Console.WriteLine("--- PC からアプリを終わらせる");
        Check(LauncherLink.Stop(c).Contains("動いているアプリはありません"), "ランチャーのメニュー画面なら、そう伝える");
        Check(LauncherLink.Launch(c, "TEST2", null).Contains("起動しました"), "PC から終わらせられるアプリを起動");
        var qlog = new List<string>();
        string q2 = LauncherLink.Launch(c, "TEST2", qlog.Add);
        Check(q2.Contains("起動しました") && qlog.Any(l => l.Contains("動いていたアプリを終わらせて")), "動いているアプリ (BUSY) を終わらせてから起動する: " + string.Join(" / ", qlog));
        Check(LauncherLink.Stop(c).Contains("アプリを終わらせました"), "アプリを終わらせる");
        System.Threading.Thread.Sleep(500);


        Console.WriteLine("--- PC から MSX のアプリを起動");
        var llog = new List<string>();
        string lm = LauncherLink.Launch(c, "TEST1", llog.Add);
        Check(lm.Contains("起動しました") && !llog.Any(l => l.Contains("終わらせて")), "ランチャーのメニュー画面ならそのまま起動する: " + lm + " / " + string.Join(" / ", llog));
        string le = Throws(() => LauncherLink.Launch(c, "TEST1", null));
        Check(le != null && le.Contains("応答しません"), "ほかのアプリが動いているときは、ランチャーに戻すよう伝える: " + le);


        Console.WriteLine("--- 前の版の PCﾌｫﾙﾀﾞ を片付ける");
        var oc = sh.Read();
        oc.Apps.Insert(0, new ShelfApp { Id = "AIRPC", Title = "PCﾌｫﾙﾀﾞ" });
        oc.Apps.Add(new ShelfApp { Id = "TOOL", Title = "Tool" });

        sh.Write(oc);
        foreach (var n in new[] { "AIRPC.BAS", "AIRPC.APP", "AIRRUN.BAS", "AIRFD.BIN", "AIRFS.LST", "AIRFS.CAC" }) c.PutFile(n, new byte[] { 1 });
        c.PutFile("HELLO.BAS", Encoding.ASCII.GetBytes("10 PRINT\r\n"));     // PC フォルダから送った写し (かもしれない)
        foreach (var n in new[] { "FDDLINK.BIN", "FDDLINK.APP", "DCPY.STS" }) c.PutFile(n, new byte[] { 1 });   // 前の版の FDD リンク
        string im = sh.Install(airdesk, autoexec, false);
        var nc = sh.Read();
        Check(im.Contains("PCﾌｫﾙﾀﾞ") && nc.Find("AIRPC") == null && nc.Find("TOOL") != null, "セットアップでランチャーから PCﾌｫﾙﾀﾞ を外す: " + im);
        Check(new[] { "AIRPC.BAS", "AIRPC.APP", "AIRRUN.BAS", "AIRFD.BIN", "AIRFS.LST", "AIRFS.CAC" }.All(n => c.GetFile(n) == null), "PCﾌｫﾙﾀﾞ のファイルを消す");
        Check(c.GetFile("HELLO.BAS") != null, "ほかのファイルは消さない");
        Check(im.Contains("FDD リンク") && new[] { "FDDLINK.BIN", "FDDLINK.APP", "DCPY.STS" }.All(n => c.GetFile(n) == null), "前の版の FDD リンクも消す: " + im);
        string im2 = sh.Install(airdesk, autoexec, false);
        Check(!im2.Contains("PCﾌｫﾙﾀﾞ") && !im2.Contains("FDD リンク"), "片付いていれば何もしない");
        c.DeleteFile("HELLO.BAS");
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
        sh.SetTitle("TOOL", "ぱそこん  ﾌｫﾙﾀﾞ");
        var rawCat = c.GetFile(Catalog.FileName);
        Check(sh.Read().Find("TOOL").Title == "はﾟそこん  ﾌｫﾙﾀﾞ", "ひらがなのタイトルを AIRDESK.CAT に書いて読み戻す (濁点は分ける)");
        Check(rawCat.Contains((byte)0xEA) && rawCat.Contains((byte)0xDF) && rawCat.Contains((byte)0x9F), "ひらがなは MSX の文字コード (は = EAh、ﾟ = DFh、そ = 9Fh) で書く");
        Check(Throws(() => AppTitle.Make("A,B", "")) != null, "「,」は断る");
        Check(Throws(() => AppTitle.Make("", "x")) != null, "名前なしは断る");
        Check(Throws(() => AppTitle.Make(new string('A', 25), "")) != null && Throws(() => AppTitle.Make("A", new string('B', 35))) != null, "名前 24 文字・説明 34 文字まで");
        string tn, td;
        AppTitle.Split("AirDeck  SCC ﾌﾟﾚｲﾔｰ", out tn, out td);
        Check(tn == "AirDeck" && td == "SCC ﾌﾟﾚｲﾔｰ", "名前と説明に分ける: " + tn + " / " + td);
        sh.SetTitle("TOOL", "My Folder  files on PC");
        Check(sh.Read().Find("TOOL").Title == "My Folder  files on PC", "AIRDESK.CAT のタイトルを書き換える");
        sh.Install(airdesk, autoexec, false);
        Check(sh.Read().Find("TOOL").Title == "My Folder  files on PC", "MSX をセットアップし直しても PC で付けたタイトルは残る");
        Check(Throws(() => sh.SetTitle("NOSUCH", "X")) != null, "ランチャーにない ID は断る");

        Console.WriteLine("--- 並べ替え");
        var abcd = new[] { "A", "B", "C", "D" };
        Func<IEnumerable<string>, string> join = l => string.Concat(l);
        Check(join(ShelfOrder.MoveTo(abcd, new[] { "D" }, 1)) == "ADBC" && join(ShelfOrder.MoveTo(abcd, new[] { "A" }, 4)) == "BCDA", "1 つを上へ・いちばん下へ移す");
        Check(join(ShelfOrder.MoveTo(abcd, new[] { "B" }, 1)) == "ABCD" && join(ShelfOrder.MoveTo(abcd, new[] { "B" }, 2)) == "ABCD", "自分の前後に放しても変わらない");
        Check(join(ShelfOrder.MoveTo(abcd, new[] { "D", "A" }, 2)) == "BADC", "離れた 2 つをまとめて移す (元の順のまま)");
        Check(join(ShelfOrder.Step(abcd, new[] { "C" }, true)) == "ACBD" && join(ShelfOrder.Step(abcd, new[] { "C" }, false)) == "ABDC", "1 つ上へ・下へ");
        Check(join(ShelfOrder.Step(abcd, new[] { "A", "B" }, true)) == "ABCD" && join(ShelfOrder.Step(abcd, new[] { "A", "C" }, true)) == "ACBD" && join(ShelfOrder.Step(abcd, new[] { "B", "D" }, false)) == "ACBD", "端に着いたものは止まる");
        var keepCat = sh.Read();
        var ocat = new Catalog();
        ocat.Apps.Add(new ShelfApp { Id = "A", Title = "Aa  ｾﾂﾒｲ" }); ocat.Apps.Add(new ShelfApp { Id = "B", Title = "Bb", Loc = "DB:\\GAMES\\B.DSK" }); ocat.Apps.Add(new ShelfApp { Id = "C", Title = "Cc" });
        sh.Write(ocat);
        Check(sh.SetOrder(new[] { "C", "X", "A" }), "並び順を書く");
        var oa = sh.Read().Apps;
        Check(join(oa.Select(a => a.Id)) == "CAB" && oa[1].Title == "Aa  ｾﾂﾒｲ" && oa[2].Loc == "DB:\\GAMES\\B.DSK", "外したアプリ (X) は戻らず、増えたアプリ (B) は後ろに残る。タイトルと場所はそのまま");
        Check(!sh.SetOrder(new[] { "C", "A", "B" }), "同じ並びなら書かない");
        sh.Write(keepCat);

        Console.WriteLine("--- ESERAMair の中身");
        long total, free;
        var ef = EseramContents.Read(c, out total, out free);
        Check(total == 917504 && free > 0 && free < total, "全体と空き: " + total + " / " + free);
        var byName = ef.ToDictionary(f => f.Name.ToUpperInvariant());
        Check(byName.ContainsKey("AIRDESK.BAS") && byName["AIRDESK.BAS"].System, "ERA Launcher のファイル");
        var cat2 = new Catalog(); cat2.Apps.Add(new ShelfApp { Id = "GAME", Title = "GAME" });
        var cl = EseramContents.Classify(new[] { new KeyValuePair<string, long>("GAME.APP", 10), new KeyValuePair<string, long>("GAME.DAT", 10), new KeyValuePair<string, long>("XYZ.TXT", 10) }, cat2);
        Check(cl.Count(x => x.AppId == "GAME") == 2 && cl.Single(x => x.Name == "XYZ.TXT").Use == EseramContents.UseOther, "アプリのファイルとその他");
        Check(Throws(() => EseramContents.Delete(c, new[] { byName["AIRDESK.BAS"] })).Contains("消せません") && c.GetFile("AIRDESK.BAS") != null, "ERA Launcher のファイルは消さない");
        c.PutFile("XYZ.TXT", new byte[] { 1 });
        EseramContents.Delete(c, EseramContents.Read(c, out total, out free).Where(f => f.Name == "XYZ.TXT").ToList());
        Check(c.GetFile("XYZ.TXT") == null, "その他のファイルは消せる");

        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }
}
