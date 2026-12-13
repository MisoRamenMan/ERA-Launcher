// SDLINK.BIN (SD カードを PC から読み書きする MSX 側) を Z80 エミュレータで動かして確かめる。
//  usage: SdEmu.exe <SDLINK.BIN> <sdlink.sym>
//  まねるもの: BIOS (SCREEN 0 の文字表示・キー・CALSLT)、EXTBIO と TCP/IP UNAPI (ESERAMair、スロット 1 の ROM、入口 4100h)、
//  MSX-DOS2 の BDOS (_GDLI、_ALLOC、_FFIRST/_FNEXT、_CREATE、_WRITE、_CLOSE、_DELETE と、airdeskq.inc の FCB の呼び出し)。
//  ドライブ: A: = ESERAMair (スロット 1)、B: = SD Mapper の SD カード (スロット 2)、C: = FDD (昔の MSX-DOS ドライバ)。
//  TCP は 1 本だけ。PC 役のテストが ESTABLISHED にしてバイトを入れ、MSX が送った行を読む。受け取りは細切れ (1-300 バイト) で渡す。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public static class SdEmu
{
    static Z80 cpu;
    static byte[] bin;
    static Dictionary<string, int> sym = new Dictionary<string, int>();
    static Encoding sjis = Encoding.GetEncoding(932);
    static int fail;
    const ushort Sentinel = 0xFFFE;

    // 画面 (40 x 24)
    static char[,] scr;
    static int cx, cy;
    static Queue<byte> keys;
    // ファイル: "A:\X.BIN" や "B:\GAMES\Y.BIN" (大文字) -> 中身。フォルダは dirs
    static Dictionary<string, byte[]> files;
    static HashSet<string> dirs;
    static Dictionary<int, string> handles;
    static Dictionary<int, Queue<string[]>> finds;
    static int nextHandle;
    static int diskLimit;           // B: に置ける合計バイト (これを超えると _WRITE が途中までしか書かない)
    static int dta;
    // TCP
    static bool tcpip;
    static int conn, state, opens, sendBusy;
    static int lastOpenPort, lastOpenFlags;
    static Queue<byte> toMsx;
    static List<byte> fromMsx;
    static Random rnd = new Random(1);
    static bool exited;
    static int highWrites, highAddr;
    static int gdrvrCalls;
    static int allocCalls;
    // SD カード (B:) の FAT のまね: クラスタ 4KB、最初から空いている場所に置く (隙間があればとびとびになる)
    const int CL = 4096;
    static int[] fat;               // クラスタ -> 次 (0 = 空き、0xFFFF = 最後)
    static Dictionary<string, int> startCl;
    static Dictionary<int, int> readPos;
    static List<int> Chain(string p)
    {
        var l = new List<int>();
        int c;
        if (!startCl.TryGetValue(p, out c)) return l;
        while (c != 0 && c != 0xFFFF) { l.Add(c); c = fat[c]; }
        return l;
    }
    static void FreeChain(string p) { foreach (var c in Chain(p)) fat[c] = 0; startCl.Remove(p); }
    static void Grow(string p, int len)
    {
        if (!p.StartsWith("B:")) return;
        var ch = Chain(p);
        while (ch.Count < (len + CL - 1) / CL)
        {
            int f = Array.IndexOf(fat, 0, 2);
            fat[f] = 0xFFFF;
            if (ch.Count == 0) startCl[p] = f; else fat[ch[ch.Count - 1]] = f;
            ch.Add(f);
        }
    }
    static int Extents(string p) { var ch = Chain(p); int n = ch.Count == 0 ? 1 : 1; for (int i = 1; i < ch.Count; i++) if (ch[i] != ch[i - 1] + 1) n++; return n; }
    static string StartOf(string p) { int c; return startCl.TryGetValue(p, out c) ? c.ToString() : "0"; }

    static void Check(bool ok, string msg)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg);
        if (!ok) fail++;
    }

    public static int Main(string[] args)
    {
        bin = File.ReadAllBytes(args[0]);
        foreach (var l in File.ReadAllLines(args[1]))
        {
            var p = l.Split(new[] { ": EQU " }, StringSplitOptions.None);
            if (p.Length == 2) sym[p[0].Trim()] = Convert.ToInt32(p[1].Trim(), 16);
        }
        try { Tests(); }
        catch (Exception ex) { Check(false, "例外: " + ex.Message + " (PC=" + (cpu != null ? cpu.PC.ToString("X4") : "-") + ")"); }
        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- テスト
    static void Tests()
    {
        Boot(true);
        Run(30);
        Check(!exited, "起動して PC を待つ");
        Check(Row(1).Contains("SD LINK"), "タイトル: " + Row(1).Trim());
        Check(Row(3).Contains("IP 192.168.1.9:8001") && Row(3).Contains("SD B:"), "IP とポートと SD のドライブ: " + Row(3).Trim());
        Check(Row(4).Contains("ｱｷ 937MB / 937MB"), "SD カードの空き: " + Row(4).Trim());
        Check(Row(6).Contains("ﾂｶﾞｯﾃｲﾏｽ") == false && Row(6).Contains("ERA Launcher"), "待っている: " + Row(6).Trim());
        Check(conn == 1 && state == 1 && lastOpenPort == 8001 && (lastOpenFlags & 1) == 1, "ポート 8001 で待ち受け (passive)");

        // ---- つながる
        state = 4;
        Check(Ask("HELLO").SequenceEqual(new[] { "SDLINK 1 B: 960000 960000" }), "HELLO -> " + Last());
        Check(Row(6).Contains("PC ﾄ ﾂﾅｶﾞｯﾃｲﾏｽ"), "つながった表示: " + Row(6).Trim());
        Check(Ask("MKDIR B:\\GAMES")[0] == "OK" && dirs.Contains("B:\\GAMES"), "MKDIR でフォルダを作る");
        Check(Ask("MKDIR B:\\GAMES")[0].StartsWith("ERR "), "同じフォルダはもう作れない: " + Last());

        // ---- 書き込み
        var d1 = Data(10000);
        Check(Put("B:\\GAMES\\TEST.BIN", d1) == "GO OK" && Same("B:\\GAMES\\TEST.BIN", d1), "PUT 10000 バイト");
        var d2 = Data(70000);
        Check(Put("b:\\GAMES\\BIG.BIN", d2) == "GO OK" && Same("B:\\GAMES\\BIG.BIN", d2), "PUT 70000 バイト (64KB を超える、ドライブ文字は小文字でも)");
        Check(Put("B:\\GAMES\\ZERO.BIN", new byte[0]) == "GO OK" && Same("B:\\GAMES\\ZERO.BIN", new byte[0]), "PUT 0 バイト");
        var d3 = Data(5000);
        Check(Put("B:\\GAMES\\TEST.BIN", d3) == "GO OK" && Same("B:\\GAMES\\TEST.BIN", d3), "同じ名前は上書き");
        Check(Rows().Any(r => r.Contains("ｶｷｺﾐ b:\\GAMES\\BIG.BIN 68KB")), "書き込みの記録と大きさ (KB)");

        // ---- 一覧
        var l = Ask("LIST B:\\GAMES", true);
        Check(l.SequenceEqual(new[] { "F TEST.BIN 5000", "F BIG.BIN 70000", "F ZERO.BIN 0", "." }), "LIST B:\\GAMES: " + string.Join(" | ", l));
        l = Ask("LIST B:\\", true);
        Check(l.SequenceEqual(new[] { "D GAMES", "." }), "LIST B:\\ (\".\" と \"..\" は出さない): " + string.Join(" | ", l));
        l = Ask("LIST B:\\NONE", true);
        Check(l.Length == 1 && l[0].StartsWith("ERR "), "ないフォルダの LIST: " + l[0]);
        Check(Ask("HELLO")[0] == "SDLINK 1 B: " + (30000 - 4) * 32 + " 960000", "書いたぶん空きが減る (ファイルごとにクラスタに切り上げ、上書きは前のぶんを戻す): " + Last());

        // ---- SD カード以外には触らない
        Check(Ask("PUT A:\\X.BIN 10")[0] == "ERR DRIVE" && !files.ContainsKey("A:\\X.BIN"), "ESERAMair (A:) には書かない");
        Check(Ask("PUT C:\\X.BIN 10")[0] == "ERR DRIVE", "FDD (C:) には書かない");
        Check(Ask("DEL A:\\AUTOEXEC.BAS")[0] == "ERR DRIVE" && files.ContainsKey("A:\\AUTOEXEC.BAS"), "A: のファイルは消さない");
        Check(Ask("LIST A:\\")[0] == "ERR DRIVE", "A: の一覧は出さない");
        Check(Ask("PUT B:\\X.BIN")[0] == "ERR PARAM", "PUT の大きさがない");
        Check(Ask("PUT B:\\X.BIN abc")[0] == "ERR PARAM", "PUT の大きさが数でない");
        Check(Ask("FORMAT B:")[0] == "ERR COMMAND", "知らない命令");
        Check(Ask("")[0] == "ERR COMMAND", "空の行");

        // ---- 消す
        Check(Ask("RMDIR B:\\GAMES")[0].StartsWith("ERR ") && dirs.Contains("B:\\GAMES"), "中身のあるフォルダは消せない: " + Last());
        Check(Ask("DEL B:\\GAMES\\TEST.BIN")[0] == "OK" && !files.ContainsKey("B:\\GAMES\\TEST.BIN"), "DEL でファイルを消す");
        Check(Ask("DEL B:\\GAMES\\TEST.BIN")[0] == "ERR D7", "ないファイルの DEL: " + Last());
        Ask("DEL B:\\GAMES\\BIG.BIN"); Ask("DEL B:\\GAMES\\ZERO.BIN");
        Check(Ask("RMDIR B:\\GAMES")[0] == "OK" && !dirs.Contains("B:\\GAMES"), "空のフォルダは RMDIR で消せる");
        Check(Ask("HELLO")[0] == "SDLINK 1 B: 960000 960000", "消したぶん空きが戻る: " + Last());
        Check(allocCalls == 1, "空きを数える (_ALLOC) のは起動したときの 1 回だけ (" + allocCalls + " 回)");

        // ---- 書き込みの途中で切れる -> 書きかけを消して、待ち受けに戻る
        int before = opens;
        Send("PUT B:\\CUT.BIN 20000\r\n");
        RunUntil(() => Lines().Contains("GO"));
        Send(Data(9000));
        RunUntil(() => files.ContainsKey("B:\\CUT.BIN") && files["B:\\CUT.BIN"].Length == 8192);
        Check(files["B:\\CUT.BIN"].Length == 8192, "途中まで書いている (8KB ずつ)");
        state = 7;                                         // CLOSE-WAIT (PC が切った)
        RunUntil(() => opens > before);
        Check(!files.ContainsKey("B:\\CUT.BIN") && handles.Count == 0, "切れたら書きかけのファイルを閉じて消す");
        Check(conn == opens && state == 1, "もう一度待ち受ける");
        Check(Rows().Any(r => r.Contains("ｷﾚﾀ  B:\\CUT.BIN")), "切れた記録");
        state = 4;
        Check(Ask("HELLO")[0].StartsWith("SDLINK 1 "), "つなぎ直して続けられる");

        // ---- データが来なくなった (約 30 秒) -> やめて待ち受けに戻る
        before = opens;
        Send("PUT B:\\SLOW.BIN 100\r\n");
        RunUntil(() => Lines().Contains("GO"));
        long f0 = frames;
        RunUntil(() => opens > before);
        Check(!files.ContainsKey("B:\\SLOW.BIN") && frames - f0 >= 1800 && frames - f0 < 2100, "データが来ないと約 30 秒 (1800 フレーム余り) でやめて書きかけを消す: " + (frames - f0));
        state = 4;

        // ---- SD カードがいっぱい
        diskLimit = 30000;
        Check(Put("B:\\FULL.BIN", Data(50000)).StartsWith("GO ERR ") && !files.ContainsKey("B:\\FULL.BIN"), "いっぱいで書けないとき ERR、書きかけは消す: " + Last());
        diskLimit = int.MaxValue;
        RunUntil(() => opens > 0 && state == 1);
        state = 4;
        Check(Ask("HELLO")[0].StartsWith("SDLINK 1 "), "いっぱいのあとも続けられる");

        // ---- 送るときに出口がいっぱい
        sendBusy = 3;
        Check(Ask("HELLO")[0].StartsWith("SDLINK 1 "), "送れないとき (ERR_BUFFER) は待って送り直す");

        // ---- とびとびのファイル (FRAG / DEFRAG)
        foreach (var k in files.Keys.Where(k => k.StartsWith("B:")).ToList()) { FreeChain(k); files.Remove(k); }
        Ask("MKDIR B:\\DSK");
        for (int i = 1; i <= 6; i++) Put("B:\\DSK\\F" + i + ".BIN", Data(CL));     // 1 クラスタずつ並べる
        Ask("DEL B:\\DSK\\F1.BIN");                                               // 隙間 1 つ
        var dsk = Data(CL * 2);
        Put("B:\\DSK\\GAME.DSK", dsk);                                            // 隙間と、F6 の後ろに分かれる
        Check(Extents("B:\\DSK\\GAME.DSK") == 2, "(試験の準備: GAME.DSK は 2 つに分かれている)");
        Check(Ask("FRAG B:\\DSK\\GAME.DSK")[0] == "OK 2", "FRAG でとびとびと分かる: " + Last());
        Check(Ask("FRAG B:\\DSK\\F2.BIN")[0] == "OK 1", "FRAG: ひと続きなら 1: " + Last());
        Check(Ask("FRAG B:\\DSK\\NONE.DSK")[0] == "ERR D7", "FRAG: ないファイル: " + Last());
        Check(Ask("FRAG A:\\AUTOEXEC.BAS")[0] == "ERR DRIVE", "FRAG: A: は調べない");
        Ask("DEL B:\\DSK\\F3.BIN");
        Ask("DEL B:\\DSK\\F5.BIN");                                               // 1 つずつの隙間を 2 つ (最初のコピーはとびとびになる)
        Check(Ask("DEFRAG B:\\DSK\\GAME.DSK")[0] == "OK 1", "DEFRAG でひと続きにする: " + Last());
        Check(Same("B:\\DSK\\GAME.DSK", dsk) && Extents("B:\\DSK\\GAME.DSK") == 1, "DEFRAG のあと、中身は同じでひと続き");
        Check(!files.Keys.Any(k => k.Contains("SDLTMP")) && handles.Count == 0, "途中のコピーは残らず、ファイルも閉じている: " + string.Join(",", files.Keys.Where(k => k.StartsWith("B:"))));
        Check(Rows().Any(r => r.Contains("ﾃﾞﾌﾗｸﾞｽﾞﾐ B:\\DSK\\GAME.DSK")), "DEFRAG の記録");
        Check(Ask("FRAG B:\\DSK\\GAME.DSK")[0] == "OK 1", "DEFRAG のあとの FRAG は 1");
        Check(Ask("DEFRAG B:\\DSK\\GAME.DSK")[0] == "OK 1" && Same("B:\\DSK\\GAME.DSK", dsk), "ひと続きなら DEFRAG は何もしない");
        Check(Ask("DEFRAG B:\\DSK\\NONE.DSK")[0] == "ERR D7", "DEFRAG: ないファイル");
        // 空きが足りない: 元はそのまま、コピーは残さない
        Ask("DEL B:\\DSK\\F4.BIN");
        var big = Data(CL * 3);
        Put("B:\\DSK\\BIG.DSK", big);
        Check(Extents("B:\\DSK\\BIG.DSK") > 1, "(試験の準備: BIG.DSK はとびとび)");
        diskLimit = files.Where(f => f.Key.StartsWith("B:")).Sum(f => f.Value.Length) + CL;
        var dr = Ask("DEFRAG B:\\DSK\\BIG.DSK")[0];
        diskLimit = int.MaxValue;
        Check(dr == "ERR D4" && Same("B:\\DSK\\BIG.DSK", big) && !files.Keys.Any(k => k.Contains("SDLTMP")) && handles.Count == 0, "空きが足りないと ERR D4、元はそのまま、コピーは消す: " + dr);
        foreach (var k in files.Keys.Where(k => k.StartsWith("B:")).ToList()) { FreeChain(k); files.Remove(k); }
        dirs.Remove("B:\\DSK");

        // ---- QUIT
        var hello = Ask("HELLO")[0].Split(' ');
        files.Remove("A:\\AIRDESK.SDC");
        Check(Ask("QUIT")[0] == "BYE", "QUIT -> BYE");
        RunUntil(() => exited);
        Check(exited, "QUIT で BASIC に戻る");
        string sdc = files.ContainsKey("A:\\AIRDESK.SDC") ? Encoding.ASCII.GetString(files["A:\\AIRDESK.SDC"]) : "(なし)";
        Check(sdc == "B: " + (long.Parse(hello[3]) >> 10) + " " + (long.Parse(hello[4]) >> 10) + "\r\n" && handles.Count == 0,
              "終わるとき A:\\AIRDESK.SDC に SD カードのドライブと空き・全体 (MB) を書く (ランチャーの 6 行目): " + sdc.Trim());
        Check(highWrites == 0, "D600h-EEFFh には書かない" + (highWrites > 0 ? " (" + highAddr.ToString("X4") + ")" : ""));
        Check(gdrvrCalls == 0, "_GDRVR は呼ばない");

        // ---- ESC
        Boot(true);
        Run(10);
        keys.Enqueue(0x1B);
        Run(10);
        Check(exited && state == 0, "ESC で終わる (待ち受けも捨てる)");

        Check(files.ContainsKey("A:\\AIRDESK.SDC"), "ESC で終わっても AIRDESK.SDC を書く");

        // ---- PC からの QUIT (AIRDESK.REQ)
        Boot(true);
        Run(10);
        files["A:\\AIRDESK.REQ"] = Encoding.ASCII.GetBytes("AIRDESK 7 QUIT\r\n");
        Run(300);
        Check(exited && Encoding.ASCII.GetString(files["A:\\AIRDESK.STS"]).Trim() == "AIRDESK 7 OK", "AIRDESK.REQ の QUIT で終わる");

        // ---- PC の SdLink (app\AirDeskCore.cs) と本物の TCP でつなぐ
        Boot(true);
        Run(10);
        PcSide();

        // ---- TCP/IP がない
        Boot(false);
        Run(10);
        Check(!exited && Row(6).Contains("TCP/IP ｶﾞ ﾂｶｴﾏｾﾝ"), "TCP/IP UNAPI がないとき: " + Row(6).Trim());
        keys.Enqueue((byte)' ');
        Run(5);
        Check(exited, "キーで終わる");
        Check(!files.ContainsKey("A:\\AIRDESK.SDC"), "空きを数える前に終わったら AIRDESK.SDC は書かない");
    }

    // ---------------------------------------------------------------- PC の SdLink と本物の TCP (127.0.0.1) でつなぐ
    //  エミュレータは別のスレッドで動かし、ソケットと fake TCP の間でバイトを運ぶ
    static void PcSide()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        bool stop = false;
        Exception emuErr = null;
        var th = new System.Threading.Thread(() =>
        {
            try
            {
                System.Net.Sockets.Socket sock = null;
                var buf = new byte[8192];
                while (!stop && !exited)
                {
                    if (sock == null && state == 1 && listener.Pending()) { sock = listener.AcceptSocket(); sock.Blocking = false; state = 4; }
                    if (sock != null)
                    {
                        try
                        {
                            if (toMsx.Count < 16384 && sock.Available > 0) { int n = sock.Receive(buf); for (int i = 0; i < n; i++) toMsx.Enqueue(buf[i]); }
                            else if (sock.Poll(0, System.Net.Sockets.SelectMode.SelectRead) && sock.Available == 0) { sock.Close(); sock = null; if (state == 4) state = 7; }
                        }
                        catch (System.Net.Sockets.SocketException) { }
                        if (sock != null && fromMsx.Count > 0) { sock.Blocking = true; sock.Send(fromMsx.ToArray()); fromMsx.Clear(); sock.Blocking = false; }
                        if (sock != null && state == 0) { sock.Close(); sock = null; }
                    }
                    for (int i = 0; i < 20000 && !exited; i++) Step();
                }
                if (sock != null) { if (fromMsx.Count > 0) { sock.Blocking = true; sock.Send(fromMsx.ToArray()); } sock.Close(); }
            }
            catch (Exception ex) { emuErr = ex; }
        });
        th.Start();
        try
        {
            var sd = SdLink.TryOpen("127.0.0.1", port, 3000);
            Check(sd != null && sd.Drive == "B:" && sd.TotalKb == 960000, "PC: TryOpen と HELLO (" + (sd != null ? sd.Drive + " " + sd.FreeKb + "/" + sd.TotalKb : "null") + ")");
            sd.MakeDir("GAMES");
            var d = Data(100000);
            long last = 0;
            sd.Put("GAMES\\Big.bin", d, (a, b) => last = a);
            Check(Same("B:\\GAMES\\BIG.BIN", d) && last == d.Length, "PC: Put 100000 バイト (名前は大文字にして送る)");
            var l = sd.List("GAMES");
            Check(l.Count == 1 && l[0].Name == "BIG.BIN" && l[0].Size == 100000 && !l[0].Dir, "PC: List");
            sd.Put("GAMES\\A.DSK", Data(CL), null);
            sd.Put("GAMES\\B.DSK", Data(CL), null);
            sd.Delete("GAMES\\A.DSK");
            var gd = Data(CL * 3);
            sd.Put("GAMES\\G.DSK", gd, null);
            Check(sd.Fragments("GAMES\\G.DSK") == 2 && sd.Fragments("GAMES\\B.DSK") == 1, "PC: Fragments");
            sd.Defragment("GAMES\\G.DSK");
            Check(sd.Fragments("GAMES\\G.DSK") == 1 && Same("B:\\GAMES\\G.DSK", gd), "PC: Defragment");
            try { sd.Fragments("GAMES\\NONE.DSK"); Check(false, "PC: ない DSK"); }
            catch (Exception ex) { Check(ex.Message.Contains("ファイルがありません"), "PC: ない DSK はエラーの文: " + ex.Message); }
            sd.Delete("GAMES\\B.DSK");
            sd.Delete("GAMES\\G.DSK");
            Check(SdLink.IsDisk("x.dsk") && !SdLink.IsDisk("x.bin"), "PC: DSK か");
            var root = sd.List("");
            Check(root.Count == 1 && root[0].Dir && root[0].Name == "GAMES", "PC: List (いちばん上)");
            try { sd.RemoveDir("GAMES"); Check(false, "PC: 中身のあるフォルダ"); }
            catch (Exception ex) { Check(ex.Message.Contains("空ではありません"), "PC: エラーを文にする: " + ex.Message); }
            try { sd.Put("LONGNAME1.BIN", new byte[1], null); Check(false, "PC: 長い名前"); }
            catch (Exception ex) { Check(ex.Message.Contains("8 文字"), "PC: 長い名前は送る前に止める"); }
            sd.Delete("GAMES\\BIG.BIN");
            sd.RemoveDir("GAMES");
            Check(!dirs.Contains("B:\\GAMES") && files.Keys.All(k => !k.StartsWith("B:")), "PC: Delete と RemoveDir");
            // フォルダを中身ごと消す (PC の「消す…」と同じ順: Tree の順に消してから、そのフォルダ)
            sd.EnsureDirs("APPS\\KEYCHK\\SUB");
            sd.Put("APPS\\KEYCHK\\AIRDESK.BAS", new byte[10], null);
            sd.Put("APPS\\KEYCHK\\SUB\\T.DAT", new byte[20], null);
            var tree = sd.Tree("APPS\\KEYCHK");
            Check(tree.Count == 3 && tree.FindIndex(x => x.Name == "APPS\\KEYCHK\\SUB\\T.DAT") < tree.FindIndex(x => x.Name == "APPS\\KEYCHK\\SUB"), "PC: Tree (中のものが先): " + string.Join(" ", tree.Select(x => x.Name)));
            foreach (var x in tree) { if (x.Dir) sd.RemoveDir(x.Name); else sd.Delete(x.Name); }
            sd.RemoveDir("APPS\\KEYCHK");
            sd.RemoveDir("APPS");
            Check(!dirs.Any(dn => dn.StartsWith("B:\\APPS")) && files.Keys.All(k => !k.StartsWith("B:")), "PC: フォルダを中身ごと消す");
            sd.Dispose();
            // 切ったあと、MSX はもう一度待ち受け、またつなげる
            System.Threading.Thread.Sleep(300);
            var sd2 = SdLink.TryOpen("127.0.0.1", port, 3000);
            Check(sd2 != null, "PC: 切ってからつなぎ直せる");
            sd2.Quit();
            th.Join(10000);
            Check(exited, "PC: Quit で MSX の SD リンクが終わる");
        }
        finally { stop = true; th.Join(5000); listener.Stop(); }
        if (emuErr != null) throw emuErr;
        Check(SdLink.BootLine("B:", "GAMES\\x.bas") == "CALL CHDRV(\"B:\"):CALL CHDIR(\"\\GAMES\"):RUN\"X.BAS\""
           && SdLink.BootLine("B:", "a.bin") == "CALL CHDRV(\"B:\"):CALL CHDIR(\"\\\"):CLEAR 200,&HBFFF:BLOAD\"A.BIN\",R"
           && SdLink.BootLine("B:", "SOFARUN\\sofarun.com") == "CALL CHDRV(\"B:\"):CALL CHDIR(\"\\SOFARUN\"):CALL SYSTEM(\"SOFARUN\")"
           && SdLink.BootLine("B:", "a.rom") == null, "PC: 起動の行 (今いる場所をファイルのフォルダにしてから)");
        // SD カードに置くアプリ
        Check(SdApps.Wrap("B:\\APPS\\AF", "CLEAR 200,&HA000:BLOAD\"AIRFRAME.BIN\",R", true) == "CALL CHDRV(\"B:\"):CALL CHDIR(\"\\APPS\\AF\"):CLEAR 200,&HA000:BLOAD\"A:AIRFRAME.BIN\",R"
           && SdApps.Wrap("B:\\APPS\\G", "RUN \"G.BAS\"", true).EndsWith("RUN \"A:G.BAS\"")
           && SdApps.Wrap("B:\\APPS\\G", "RUN\"C:X.BAS\"", true).EndsWith("RUN\"C:X.BAS\"")
           && SdApps.Wrap("B:\\APPS\\G", "BLOAD\"G.BIN\",R", false).EndsWith(":BLOAD\"G.BIN\",R"), "PC: SD 作業フォルダの起動の行 (自分のファイルに A: を付ける)");
        Check(SdApps.Rel("cybermem") == "APPS\\CYBERMEM" && SdApps.Rel("X", "GAMES\\MSX2\\") == "GAMES\\MSX2\\X" && SdApps.Rel("X", "") == "X"
           && SdApps.RelOf("B:\\GAMES\\X") == "GAMES\\X", "PC: 移す先のフォルダ");
        string stub = Encoding.ASCII.GetString(SdApps.ReturnStub());
        Check(stub.StartsWith("10 CALL CHDRV(\"A:\")") && stub.Contains("RUN \"AIRDESK.BAS\""), "PC: SD のフォルダの AIRDESK.BAS は A: のランチャーに戻る");
        Check(SdApps.GuessLoc("10 CALL MAPDRV(\"A:\",\"B:\\GAMES\\AURYN.DSK\"):RUN\"A:AUTOEXEC.BAS\"\r\n20 ...") == "DB:\\GAMES\\AURYN.DSK"
           && SdApps.GuessLoc("10 RUN\"B:\\GAMES\\X.BAS\"\r\n") == "SB:\\GAMES\\X.BAS"
           && SdApps.GuessLoc("10 CLEAR 200,&HBFFF:BLOAD\"B:\\A.BIN\",R\r\n") == "SB:\\A.BIN"
           && SdApps.GuessLoc("10 CLEAR 200,&HA000:BLOAD\"AIRFRAME.BIN\",R\r\n") == null, "PC: 前の版の起動ファイルから場所を見つける");
        var cat = Catalog.Parse(Encoding.ASCII.GetBytes("AIRDESK1\r\n\r\n3\r\nAIRDECK,AirDeck  SCC\r\nAURYN,AURYN,DB:\\GAMES\\AURYN.DSK\r\n"));
        Check(cat.Apps.Count == 2 && cat.Apps[0].Loc == "" && cat.Apps[1].Title == "AURYN" && cat.Apps[1].Kind == 'D' && cat.Apps[1].Where == "B:\\GAMES\\AURYN.DSK"
           && Encoding.ASCII.GetString(cat.ToBytes()).Contains("AURYN,AURYN,DB:\\GAMES\\AURYN.DSK\r\nAIRDECK") == false
           && Encoding.ASCII.GetString(cat.ToBytes()).EndsWith("AIRDECK,AirDeck  SCC\r\nAURYN,AURYN,DB:\\GAMES\\AURYN.DSK\r\n"), "PC: AIRDESK.CAT の場所の欄");
        var sdDef = new AppDef { Id = "G", Title = "G", Boot = "RUN\"G.BAS\"", Loc = "SB:\\APPS\\G" };
        string app = Encoding.ASCII.GetString(sdDef.Launcher());
        Check(app.Contains("\r\n15 CALL CHDRV(\"A:\")\r\n20 ") && !Encoding.ASCII.GetString(new AppDef { Id = "G", Title = "G", Boot = "RUN\"G.BAS\"" }.Launcher()).Contains("15 "), "PC: SD カードのアプリの起動ファイルは戻ると A: に戻す");
        Check(SdLink.BootLine("B:", "DSK\\testdisk.dsk") == "CALL MAPDRV(\"A:\",\"B:\\DSK\\TESTDISK.DSK\"):RUN\"A:AUTOEXEC.BAS\"", "PC: DSK は A: に重ねて AUTOEXEC.BAS を動かす");
    }

    // ---------------------------------------------------------------- PC 役
    static byte[] Data(int n) { var b = new byte[n]; rnd.NextBytes(b); return b; }
    static bool Same(string path, byte[] d) { byte[] f; return files.TryGetValue(path, out f) && f.SequenceEqual(d); }
    static void Send(string s) { foreach (var b in Encoding.ASCII.GetBytes(s)) toMsx.Enqueue(b); }
    static void Send(byte[] d) { foreach (var b in d) toMsx.Enqueue(b); }
    static List<string> Lines()
    {
        var s = Encoding.ASCII.GetString(fromMsx.ToArray());
        var parts = s.Split(new[] { "\r\n" }, StringSplitOptions.None).ToList();
        parts.RemoveAt(parts.Count - 1);   // 最後の行はまだ終わっていない
        return parts;
    }
    static string last = "";
    static string Last() { return last; }
    // 1 行送って返事を待つ (LIST なら "." か ERR まで)
    static string[] Ask(string line, bool list = false)
    {
        fromMsx.Clear();
        Send(line + "\r\n");
        Func<bool> done = () => { var ls = Lines(); return ls.Count > 0 && (!list || ls.Last() == "." || ls.Last().StartsWith("ERR")); };
        RunUntil(done);
        var r = Lines().ToArray();
        last = string.Join(" | ", r);
        return r.Length > 0 ? r : new[] { "(返事なし)" };
    }
    static string Put(string path, byte[] d)
    {
        fromMsx.Clear();
        Send("PUT " + path + " " + d.Length + "\r\n");
        RunUntil(() => Lines().Count > 0);
        if (Lines()[0] != "GO") { last = Lines()[0]; return last; }
        Send(d);
        RunUntil(() => Lines().Count > 1);
        last = string.Join(" ", Lines());
        return last;
    }

    // ---------------------------------------------------------------- 動かす
    static void Step()
    {
        if (cpu.PC == Sentinel) { exited = true; return; }
        cpu.Step();
        if (cpu.Halted)
        {
            cpu.Halted = false;
            int j = cpu.Mem[0xFC9E] | cpu.Mem[0xFC9F] << 8;
            j++;
            cpu.Mem[0xFC9E] = (byte)j; cpu.Mem[0xFC9F] = (byte)(j >> 8);
            frames++;
        }
    }
    static long frames;
    static void Run(int n)
    {
        long end = frames + n, guard = 0;
        while (frames < end && !exited) { Step(); if (++guard > 200000000) throw new Exception("止まらない"); }
    }
    static void RunSteps(long n) { while (n-- > 0 && !exited) Step(); }
    static void RunUntil(Func<bool> cond)
    {
        long guard = 0;
        while (!cond() && !exited) { Step(); if (++guard > 300000000) throw new Exception("返事がない"); }
        if (!exited) RunSteps(20000);
    }

    static string Row(int r) { var sb = new StringBuilder(); for (int c = 1; c <= 40; c++) sb.Append(scr[r, c]); return sb.ToString(); }
    static IEnumerable<string> Rows() { return Enumerable.Range(1, 24).Select(Row); }

    static void Boot(bool withTcp)
    {
        cpu = new Z80();
        scr = new char[25, 42];
        for (int r = 0; r < 25; r++) for (int c = 0; c < 42; c++) scr[r, c] = ' ';
        cx = 1; cy = 1;
        keys = new Queue<byte>();
        files = new Dictionary<string, byte[]>();
        files["A:\\AUTOEXEC.BAS"] = new byte[1175];
        dirs = new HashSet<string> { "A:", "B:", "C:" };
        handles = new Dictionary<int, string>();
        finds = new Dictionary<int, Queue<string[]>>();
        nextHandle = 5;
        fat = new int[20000];
        startCl = new Dictionary<string, int>();
        readPos = new Dictionary<int, int>();
        diskLimit = int.MaxValue;
        dta = 0x80;
        tcpip = withTcp;
        conn = 0; state = 0; opens = 0; sendBusy = 0;
        toMsx = new Queue<byte>();
        fromMsx = new List<byte>();
        exited = false;
        highWrites = 0; gdrvrCalls = 0; allocCalls = 0;
        if (withTcp) cpu.Mem[0xFB20] = 1;
        int start = bin[1] | bin[2] << 8;
        Array.Copy(bin, 7, cpu.Mem, start, bin.Length - 7);
        cpu.Trap = Trap;
        cpu.WriteHook = (a, v) => { if (a >= 0xD600 && a < 0xEF00) { highWrites++; highAddr = a; } cpu.Mem[a] = v; };
        cpu.SP = 0xF000;
        cpu.Push(Sentinel);
        cpu.PC = (ushort)start;
        cpu.IFF = true;
    }

    // ---------------------------------------------------------------- BIOS / BDOS / UNAPI
    static bool Trap(ushort pc)
    {
        if (pc >= 0x0200 && pc != 0xF37D && pc != 0xFFCA) return false;
        switch (pc)
        {
            case 0xF37D: Bdos(); break;
            case 0xFFCA:
                if (tcpip && cpu.D == 0x22 && cpu.E == 0x22 && Encoding.ASCII.GetString(cpu.Mem, 0xF847, 7) == "TCP/IP\0")
                {
                    if (cpu.A == 0) cpu.B = 1;
                    else if (cpu.A == 1) { cpu.A = 1; cpu.B = 0xFF; cpu.HL = 0x4100; }
                }
                break;
            case 0x001C:
                if (cpu.IY >> 8 != 1 || cpu.IX != 0x4100) throw new Exception(string.Format("想定外の CALSLT {0:X4} {1:X4}", cpu.IY, cpu.IX));
                Unapi();
                break;
            case 0x006C: for (int r = 0; r < 25; r++) for (int c = 0; c < 42; c++) scr[r, c] = ' '; cx = 1; cy = 1; break;   // INITXT
            case 0x00CC: break;                                                  // ERAFNK
            case 0x00C6: cx = cpu.H; cy = cpu.L; break;                          // POSIT
            case 0x00A2:                                                         // CHPUT
                if (cy < 1 || cy > 24 || cx < 1 || cx > 40) throw new Exception(string.Format("画面の外に書く: {0},{1}", cx, cy));
                scr[cy, cx] = sjis.GetString(new[] { cpu.A })[0];
                cx++;
                break;
            case 0x009C: if (keys.Count > 0) cpu.F &= 0xBF; else cpu.F |= 0x40; break;   // CHSNS
            case 0x009F:
                if (keys.Count == 0) throw new Exception("キーがないのに CHGET");
                cpu.A = keys.Dequeue();
                break;
            default: throw new Exception("想定外の BIOS 呼び出し " + pc.ToString("X4"));
        }
        cpu.PC = cpu.Pop();
        return true;
    }

    static void Unapi()
    {
        switch (cpu.A)
        {
            case 2:                                         // TCPIP_GET_IPINFO
                if (cpu.B != 1) throw new Exception("IPINFO B=" + cpu.B);
                cpu.A = 0; cpu.L = 192; cpu.H = 168; cpu.E = 1; cpu.D = 9;
                break;
            case 13:                                        // TCPIP_TCP_OPEN
                {
                    int p = cpu.HL;
                    if (conn != 0) { cpu.A = 9; break; }
                    lastOpenPort = cpu.Mem[p + 6] | cpu.Mem[p + 7] << 8;
                    lastOpenFlags = cpu.Mem[p + 10];
                    opens++;
                    conn = opens; state = 1;
                    toMsx.Clear();
                    cpu.A = 0; cpu.B = (byte)conn;
                    break;
                }
            case 14:                                        // TCPIP_TCP_CLOSE
                if (cpu.B != conn || conn == 0) { cpu.A = 11; break; }
                state = 9; cpu.A = 0;
                break;
            case 15:                                        // TCPIP_TCP_ABORT
                if (conn == 0 || (cpu.B != 0 && cpu.B != conn)) { cpu.A = cpu.B == 0 ? (byte)0 : (byte)11; break; }
                conn = 0; state = 0; toMsx.Clear(); cpu.A = 0;
                break;
            case 16:                                        // TCPIP_TCP_STATE
                if (conn == 0 || cpu.B != conn) { cpu.A = 11; cpu.C = 3; break; }
                cpu.A = 0; cpu.B = (byte)state; cpu.HL = (ushort)Math.Min(toMsx.Count, 0xFFFF); cpu.IX = 0x0800;
                break;
            case 17:                                        // TCPIP_TCP_SEND
                if (conn == 0 || cpu.B != conn) { cpu.A = 11; break; }
                if (state != 4 && state != 7) { cpu.A = 12; break; }
                if (sendBusy > 0) { sendBusy--; cpu.A = 13; break; }
                for (int i = 0; i < cpu.HL; i++) fromMsx.Add(cpu.Mem[cpu.DE + i]);
                cpu.A = 0;
                break;
            case 18:                                        // TCPIP_TCP_RCV
                {
                    if (conn == 0 || cpu.B != conn) { cpu.A = 11; break; }
                    if (cpu.DE >= 0x4000 && cpu.DE < 0x8000) throw new Exception("RCV の行き先がページ 1");
                    int n = Math.Min(Math.Min(cpu.HL, toMsx.Count), rnd.Next(1, 301));
                    if (state != 4 && state != 7) n = 0;
                    for (int i = 0; i < n; i++) cpu.Mem[cpu.DE + i] = toMsx.Dequeue();
                    cpu.A = 0; cpu.BC = (ushort)n; cpu.HL = 0;
                    break;
                }
            case 29: cpu.A = 0; break;                      // TCPIP_WAIT
            default: throw new Exception("想定外の UNAPI " + cpu.A);
        }
    }

    static string Str(int a) { var l = new List<byte>(); while (cpu.Mem[a] != 0) l.Add(cpu.Mem[a++]); return Encoding.ASCII.GetString(l.ToArray()); }
    static string Norm(string p) { p = p.ToUpperInvariant(); return p.EndsWith("\\") ? p.TrimEnd('\\') : p; }
    static string Parent(string p) { int i = p.LastIndexOf('\\'); return i < 0 ? "" : p.Substring(0, i); }
    static string Name(string p) { return p.Substring(p.LastIndexOf('\\') + 1); }
    static int Used() { return files.Where(f => f.Key.StartsWith("B:")).Sum(f => (f.Value.Length + 1023) / 1024 * 1024); }

    static string FcbName(int fcb)
    {
        string n = Encoding.ASCII.GetString(cpu.Mem, fcb + 1, 8).Trim();
        string e = Encoding.ASCII.GetString(cpu.Mem, fcb + 9, 3).Trim();
        return "A:\\" + (e.Length > 0 ? n + "." + e : n);
    }

    static void Bdos()
    {
        int de = cpu.DE;
        switch (cpu.C)
        {
            // ---- airdeskq.inc (FCB、今のドライブ = A:)
            case 0x0F:
                if (!files.ContainsKey(FcbName(de))) { cpu.A = 0xFF; break; }
                cpu.Mem[de + 0x0E] = 1; cpu.Mem[de + 0x0F] = 0; cpu.A = 0;
                break;
            case 0x10: cpu.A = 0; break;
            case 0x16: files[FcbName(de)] = new byte[0]; cpu.Mem[de + 0x0E] = 1; cpu.Mem[de + 0x0F] = 0; cpu.A = 0; break;
            case 0x1A: dta = de; break;
            case 0x27:
                {
                    byte[] f = files[FcbName(de)];
                    int want = cpu.HL;
                    int pos = cpu.Mem[de + 0x21] | cpu.Mem[de + 0x22] << 8;
                    int n = Math.Max(0, Math.Min(want, f.Length - pos));
                    Array.Copy(f, pos, cpu.Mem, dta, n);
                    cpu.HL = (ushort)n;
                    cpu.A = (byte)(n == want ? 0 : 1);
                    break;
                }
            case 0x26:
                {
                    string name = FcbName(de);
                    int n = cpu.HL;
                    var b = new byte[n];
                    Array.Copy(cpu.Mem, dta, b, 0, n);
                    files[name] = b;
                    cpu.A = 0;
                    break;
                }
            // ---- DOS2
            case 0x19: cpu.A = 0; break;                    // _CURDRV: A:
            case 0x6F: cpu.A = 0; cpu.B = 2; cpu.C = 0x31; break;   // _DOSVER
            case 0x1B:                                      // _ALLOC
                {
                    if (cpu.E != 2) throw new Exception("_ALLOC のドライブ " + cpu.E);
                    allocCalls++;
                    int total = 30000, free = Math.Max(0, total - files.Where(f => f.Key.StartsWith("B:")).Sum(f => (f.Value.Length + 32767) / 32768));
                    cpu.A = 64; cpu.BC = 512; cpu.DE = (ushort)total; cpu.HL = (ushort)free;
                    break;
                }
            case 0x78: gdrvrCalls++; cpu.A = 0xB6; break;
            case 0x5F:                                      // _FLUSH
                if (cpu.B != 0xFF || cpu.D != 0xFF) throw new Exception(string.Format("_FLUSH B={0:X2} D={1:X2}", cpu.B, cpu.D));
                if (handles.Count > 0) throw new Exception("SD カードのファイルを開いたまま _FLUSH");
                cpu.A = 0;
                break;
            case 0x79:                                      // _GDLI
                {
                    int hl = cpu.HL;
                    for (int i = 0; i < 64; i++) cpu.Mem[hl + i] = 0;
                    if (cpu.A == 0) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x01; cpu.Mem[hl + 2] = 0xFF; cpu.Mem[hl + 4] = 1; }   // ESERAMair
                    if (cpu.A == 1) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x02; cpu.Mem[hl + 2] = 0xFF; cpu.Mem[hl + 4] = 1; }   // SD Mapper
                    if (cpu.A == 2) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x8B; cpu.Mem[hl + 2] = 0xFF; }                       // FDD
                    cpu.A = 0;
                    break;
                }
            case 0x40:                                      // _FFIRST (DE = パターン、IX = FIB)
                {
                    string pat = Norm(Str(de));
                    if (!pat.Contains("*"))                 // ファイルの名前そのもの
                    {
                        if (cpu.B != 0) throw new Exception("_FFIRST (名前) の B " + cpu.B);
                        if (!files.ContainsKey(pat)) { cpu.A = 0xD7; break; }
                        var q1 = new Queue<string[]>();
                        q1.Enqueue(new[] { Name(pat), "F", files[pat].Length.ToString(), StartOf(pat) });
                        finds[cpu.IX] = q1;
                        NextFib();
                        break;
                    }
                    if (!pat.EndsWith("\\*.*")) throw new Exception("_FFIRST のパターン " + pat);
                    string dir = pat.Substring(0, pat.Length - 4);
                    if (!dirs.Contains(dir)) { cpu.A = 0xD6; break; }    // .NODIR
                    var q = new Queue<string[]>();
                    if (dir.Length > 2) { q.Enqueue(new[] { ".", "D", "0" }); q.Enqueue(new[] { "..", "D", "0" }); }
                    foreach (var d in dirs.Where(x => Parent(x) == dir)) q.Enqueue(new[] { Name(d), "D", "0" });
                    foreach (var f in files.Where(x => Parent(x.Key) == dir)) q.Enqueue(new[] { Name(f.Key), "F", f.Value.Length.ToString(), StartOf(f.Key) });
                    finds[cpu.IX] = q;
                    NextFib();
                    break;
                }
            case 0x41: NextFib(); break;                    // _FNEXT
            case 0x44:                                      // _CREATE
                {
                    string p = Norm(Str(de));
                    if (!dirs.Contains(Parent(p))) { cpu.A = 0xD6; break; }
                    if ((cpu.B & 0x10) != 0)
                    {
                        if (dirs.Contains(p) || files.ContainsKey(p)) { cpu.A = 0xCC; break; }   // .DIRX
                        dirs.Add(p); cpu.A = 0; cpu.B = 0xFF;
                        break;
                    }
                    if (dirs.Contains(p)) { cpu.A = 0xCC; break; }
                    FreeChain(p); files[p] = new byte[0];
                    handles[nextHandle] = p;
                    cpu.A = 0; cpu.B = (byte)nextHandle++;
                    break;
                }
            case 0x45: handles.Remove(cpu.B); readPos.Remove(cpu.B); cpu.A = 0; break;   // _CLOSE
            case 0x43:                                      // _OPEN (A = 1: 読むだけ)
                {
                    string p = Norm(Str(de));
                    if (!files.ContainsKey(p)) { cpu.A = 0xD7; break; }
                    handles[nextHandle] = p;
                    readPos[nextHandle] = 0;
                    cpu.A = 0; cpu.B = (byte)nextHandle++;
                    break;
                }
            case 0x48:                                      // _READ
                {
                    string p = handles[cpu.B];
                    int pos = readPos[cpu.B];
                    int n = Math.Min(cpu.HL, files[p].Length - pos);
                    if (n == 0) { cpu.A = 0xC7; cpu.HL = 0; break; }   // .EOF
                    Array.Copy(files[p], pos, cpu.Mem, de, n);
                    readPos[cpu.B] = pos + n;
                    cpu.A = 0; cpu.HL = (ushort)n;
                    break;
                }
            case 0x4E:                                      // _RENAME (HL = 新しい名前だけ)
                {
                    string p = Norm(Str(de));
                    string nn = Str(cpu.HL).ToUpperInvariant();
                    if (nn.Contains("\\") || nn.Contains(":")) { cpu.A = 0xDA; break; }   // .IFNM
                    string np = Parent(p) + "\\" + nn;
                    if (!files.ContainsKey(p)) { cpu.A = 0xD7; break; }
                    if (files.ContainsKey(np) || dirs.Contains(np)) { cpu.A = 0xCB; break; }   // .DUPF
                    files[np] = files[p]; files.Remove(p);
                    int sc;
                    if (startCl.TryGetValue(p, out sc)) { startCl[np] = sc; startCl.Remove(p); }
                    cpu.A = 0;
                    break;
                }
            case 0x7E:                                      // _GETCLUS (Nextor)
                {
                    if (cpu.A != 2) throw new Exception("_GETCLUS のドライブ " + cpu.A);
                    int c = cpu.DE, hl = cpu.HL;
                    for (int i = 0; i < 16; i++) cpu.Mem[hl + i] = 0;
                    if (c < 2 || c >= fat.Length) { cpu.A = 0xB0; break; }
                    int v = fat[c];
                    cpu.Mem[hl + 8] = (byte)v; cpu.Mem[hl + 9] = (byte)(v >> 8);
                    cpu.Mem[hl + 10] = CL / 512;
                    cpu.Mem[hl + 11] = (byte)(2 | (v == 0xFFFF ? 8 : 0) | (v == 0 ? 16 : 0));
                    cpu.A = 0;
                    break;
                }
            case 0x49:                                      // _WRITE
                {
                    string p = handles[cpu.B];
                    int n = cpu.HL;
                    int room = Math.Max(0, diskLimit - files.Where(f => f.Key.StartsWith("B:")).Sum(f => f.Value.Length));
                    if (n > room) n = room;
                    var f0 = files[p];
                    var nf = new byte[f0.Length + n];
                    f0.CopyTo(nf, 0);
                    Array.Copy(cpu.Mem, de, nf, f0.Length, n);
                    files[p] = nf; Grow(p, nf.Length);
                    cpu.A = 0; cpu.HL = (ushort)n;
                    break;
                }
            case 0x4D:                                      // _DELETE
                {
                    string p = Norm(Str(de));
                    if (files.ContainsKey(p)) { if (handles.ContainsValue(p)) { cpu.A = 0xCA; break; } FreeChain(p); files.Remove(p); cpu.A = 0; break; }
                    if (dirs.Contains(p))
                    {
                        if (dirs.Any(x => Parent(x) == p) || files.Keys.Any(x => Parent(x) == p)) { cpu.A = 0xD0; break; }   // .DIRNE
                        dirs.Remove(p); cpu.A = 0; break;
                    }
                    cpu.A = 0xD7;                           // .NOFIL
                    break;
                }
            default: throw new Exception("想定外の BDOS " + cpu.C.ToString("X2"));
        }
    }
    static void NextFib()
    {
        Queue<string[]> q;
        if (!finds.TryGetValue(cpu.IX, out q) || q.Count == 0) { cpu.A = 0xD7; return; }
        var e = q.Dequeue();
        int ix = cpu.IX;
        for (int i = 0; i < 64; i++) cpu.Mem[ix + i] = 0;
        cpu.Mem[ix] = 0xFF;
        var nb = Encoding.ASCII.GetBytes(e[0]);
        Array.Copy(nb, 0, cpu.Mem, ix + 1, nb.Length);
        cpu.Mem[ix + 14] = (byte)(e[1] == "D" ? 0x10 : 0x20);
        uint size = uint.Parse(e[2]);
        cpu.Mem[ix + 21] = (byte)size; cpu.Mem[ix + 22] = (byte)(size >> 8); cpu.Mem[ix + 23] = (byte)(size >> 16); cpu.Mem[ix + 24] = (byte)(size >> 24);
        if (e.Length > 3) { int sc = int.Parse(e[3]); cpu.Mem[ix + 19] = (byte)sc; cpu.Mem[ix + 20] = (byte)(sc >> 8); }
        cpu.A = 0;
    }
}
