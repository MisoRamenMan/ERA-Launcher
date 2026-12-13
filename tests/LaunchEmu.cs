// AIRDESK.BIN (ERA Launcher のメニュー、MSX2 / SCREEN 7) を Z80 エミュレータで動かして確かめる。
//  usage: LaunchEmu.exe <AIRDESK.BIN> <airdesk.sym> <PNG を書くフォルダ>
//  まねるもの: VDP (VRAM 128KB、レジスタ、パレット、HMMV)、RTC (B4h/B5h)、BIOS (キー・スティック・RDSLT・ENASLT・WRTVDP)、
//  BDOS (FCB のファイル、_ALLOC、Nextor の _GDRVR / _GDLI)、スロット 2 の SCC カートリッジ (SCC-I。書き込まれないことを確かめる)。
//  文字は Windows の MS ゴシックで作った代わりのフォント (MSX の文字そのものではない)。
//  描いた文字は render を呼んだときに横取りして 85 x 26 の表に記録し、テストはその表で確かめる。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;

public static class LaunchEmu
{
    static Z80 cpu;
    static byte[] bin;
    static Dictionary<string, int> sym = new Dictionary<string, int>();
    static Dictionary<string, byte[]> files;
    static byte[] vram;
    static int vaddr, vlatch;
    static byte[] vreg;
    static int[] pal;           // (R << 8) | (G << 4) | B、0-7
    static int palFirst = -1;
    static byte[] rtc;
    static int rtcReg, rtcMode;
    static Queue<byte> keys;
    static int stick;
    static bool trig;
    static int page1, page2;
    static byte[] sccRam;
    static int sccMode, sccWrites;
    static int highWrites, highAddr;   // D680h-EEFFh への書き込み (EF00h- はエミュレータが呼び出し元のスタックに使う。SD Mapper を挿すとメモリの上限が D811h まで下がる)
    static int gdrvrCalls;             // _GDRVR を呼んだ回数 (0 のはず)
    static bool dos2;                  // true: MSX-DOS2 で動いている (SD Mapper を挿したとき)。false なら _FLUSH を呼んだら失敗
    static List<int> bdosLog = new List<int>();   // 呼ばれた BDOS の番号 (順番)
    static int topWrites;              // BFF0h-BFF1h (AIRDESK.BAS が置いたメモリの上限) への書き込み

    static int[] sccBank;
    static byte[,] gch, gat;
    static int dta;
    static bool exited;
    static long frames;
    const ushort Sentinel = 0xFFFE;
    const int SccSlot = 2;
    static int fail;
    static string outDir;
    static Encoding sjis = Encoding.GetEncoding(932);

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
        outDir = args[2];
        try { Tests(); }
        catch (Exception ex) { Check(false, "例外: " + ex.Message + " (PC=" + (cpu != null ? cpu.PC.ToString("X4") : "-") + ")"); }
        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- テスト
    static string Cat(string auto, int wait, params string[] apps)
    {
        return "AIRDESK1\r\n" + auto + "\r\n" + wait + "\r\n" + string.Concat(apps.Select(a => a + "\r\n"));
    }
    static readonly string[] Apps = { "DRIVES,ﾄﾞﾗｲﾌﾞ ﾁｪｯｸ", "AIRDECK,AirDeck  SCC ﾌﾟﾚｲﾔｰ", "AIRFRAME,AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ", "KEYCHK,KEYﾁｪｯｶｰ" };

    static void Tests()
    {
        // ---- 起動して画面を描く
        Boot(Cat("", 0, Apps));
        Run(60);
        Check(!exited, "起動してメニューで待つ");
        Check(Row(0).Contains("ERA Launcher"), "タイトル: " + Row(0).Trim());
        Check(Row(1).Contains("A: ESERAMair") && Row(1).Contains("123KB") && Row(1).Contains("773KB") && Row(1).Contains("896KB"), "容量: " + Row(1).Trim());
        Check(Row(2).Contains("13%"), "使用率: " + Row(2).Trim());
        Check(Row(3).Contains("A:ESERAMair") && Row(3).Contains("B:FDD"), "ドライブ: " + Row(3).Trim());
        Check(Row(4).Contains("1:ESERAMair") && Row(4).Contains("2:?"), "スロット (SCC カートリッジは読むだけなので ?): " + Row(4).Trim());
        Check(Row(4).Contains("MSX2+ 128KB"), "機種と本体のメモリ: " + Row(4).Substring(71).Trim());
        Check(mapSeg == 2 && mapRam[2 * 0x4000] == 0x77 && page1 == 0, "メモリを調べたあとセグメント・中身・スロットを元に戻す");
        Check(gat[4, 75] >> 4 == 15, "機種とメモリは白で出す: " + (gat[4, 75] >> 4));
        extbio = true;
        Boot(Cat("", 0, Apps));
        Run(60);
        extbio = false;
        Check(Row(4).Contains("MSX2+ 576KB"), "マッパーが 2 台 (本体 64KB + SD Mapper 512KB) なら合計: " + Row(4).Substring(71).Trim());
        Check(Row(25).TrimEnd().EndsWith("IP 192.168.1.9") && Row(25).Length - Row(25).TrimEnd().Length == 1 && (gat[25, 73] >> 4) == 15, "右下に ESERAMair の IP アドレス (TCP/IP UNAPI): " + Row(25).Trim());
        Boot(Cat("", 0, Apps));
        Run(60);
        Check(Row(0).IndexOf("<< ERA Launcher V1.2 >>") == 31, "ロゴ (版つき) は真ん中: " + Row(0).IndexOf("<< ERA Launcher V1.2 >>"));
        Check(Row(6).Substring(2, 15) == "ESERAMair:  4 ｺ" && Row(6).Substring(19, 8) == "SD:  0 ｺ" && Row(6).Substring(66, 11) == "ｱﾌﾟﾘ:   4 ｺ",
              "6 行目: アプリの数 (ESERAMair / SD カード / 全部): " + Row(6).Trim());
        Check(Row(6).Substring(29).StartsWith("SDｶｰﾄﾞ (SD ﾘﾝｸ ﾉ ｱﾄﾃﾞ ﾃﾞﾏｽ) ") && !Row(6).Contains("ｼﾞﾄﾞｳ") && !Row(6).Contains("ﾏﾁｼﾞｶﾝ"),
              "AIRDESK.SDC がなければ SD カードの空きは出さない (自動起動の表示はない): " + Row(6).Trim());
        Check(!Row(25).Contains("ｼﾞﾄﾞｳ") && !Row(25).Contains("ﾏﾁｼﾞｶﾝ"), "キーの説明に自動起動はない: " + Row(25).Trim());
        Check(Row(8).Contains("ﾄﾞﾗｲﾌﾞ ﾁｪｯｸ") && Row(9).Contains("AirDeck") && Row(9).Contains("SCC ﾌﾟﾚｲﾔｰ") && Row(9).Contains("AIRDECK"), "一覧: " + Row(9).Trim());
        Check((gat[8, 6] & 15) == 13 && (gat[9, 6] & 15) == 4, "カーソルの行は桃色");
        Check(Row(25).Contains("RET") && Row(25).Contains("ESC") && Row(25).Contains("BASIC"), "キーの説明: " + Row(25).Trim());
        Check(!Row(25).Contains("IP "), "TCP/IP UNAPI がなければ IP は出さない");
        Check(Row(1).Substring(71, 13).Trim() == "" && Row(2).Substring(71, 13).Trim() == "", "時計が合っていないうちは表示しない");
        Check(sccWrites == 0 && sccMode == 0 && sccBank.SequenceEqual(new[] { 0, 1, 2, 3 }) && sccRam[0] == 0x5A, "SCC カートリッジ (AirDeck 用) には何も書かない: " + sccWrites);
        Check(page1 == 0 && page2 == 3, "スロットを元に戻す");
        Png("launcher.png");

        // ---- カーソル移動 (自動起動は 2026-12-14 にやめた: A と ←→ は何もしない、AIRDESK.CAT は書かない)
        Stick(5);
        Check((gat[9, 6] & 15) == 13 && (gat[8, 6] & 15) == 4, "下でカーソルが動く");
        string cat = Text(files["AIRDESK.CAT"]);
        string row6 = Row(6);
        Key((byte)'a');
        Run(3);
        Stick(3);
        Stick(7);
        Check(Text(files["AIRDESK.CAT"]) == cat && Row(6) == row6 && gch[9, 2] != 0x0D && !exited, "A・←→ では何も変わらず、AIRDESK.CAT も書かない");

        // ---- PC からの依頼
        Req(5, "TIME 22:58:30 26/12/05");
        Check(Sts() == "AIRDESK 5 OK", "TIME に OK: " + Sts());
        Check(Rtc(0, 5) == 2 && Rtc(0, 4) == 2 && Rtc(0, 3) == 5 && Rtc(0, 2) == 8 && Rtc(0, 1) == 3 && Rtc(0, 0) == 0, "RTC の時刻");
        Check(Rtc(0, 12) == 4 && Rtc(0, 11) == 6 && Rtc(0, 10) == 1 && Rtc(0, 9) == 2 && Rtc(0, 8) == 0 && Rtc(0, 7) == 5, "RTC の日付 (1980 年から 46 年)");
        Check(Rtc(1, 10) == 1 && Rtc(1, 11) == 2, "24 時間制・うるう年");
        Check(Row(1).Contains("2026-12-05") && Row(2).Contains("22:58"), "右上に日付と時刻: " + Row(1).Substring(71).Trim() + " " + Row(2).Substring(71).Trim());
        Png("launcher-clock.png");
        Req(6, "TIME 2x:58");
        Check(Sts() == "AIRDESK 6 COMMAND", "形の違う TIME は断る");
        Req(7, "HOLD 3");
        Check(Sts() == "AIRDESK 7 HOLD", "HOLD");
        PutReq(8, "QUIT");
        Run(60);
        Check(Sts() == "AIRDESK 7 HOLD", "HOLD の間は依頼を読まない");
        Run(220);
        Check(Sts() == "AIRDESK 8 MENU", "HOLD のあとは QUIT に MENU");
        Req(9, "PING");
        Check(Sts() == "AIRDESK 9 COMMAND", "知らない依頼に COMMAND");
        files["AIRDESK.CAT"] = sjis.GetBytes(Cat("AIRDECK", 1, "DRIVES,ﾄﾞﾗｲﾌﾞ ﾁｪｯｸ", "AIRDECK,My Deck  Sound test 2", "AIRFRAME,AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ", "KEYCHK,KEYﾁｪｯｶｰ"));
        Req(50, "LOAD");
        Check(Sts() == "AIRDESK 50 OK", "LOAD に OK: " + Sts());
        Check(Row(9).Contains("My Deck") && Row(9).Contains("Sound test 2") && !Row(9).Contains("SCC"), "LOAD で PC が変えたタイトルを読み直す: " + Row(9).Trim());
        Check((gat[9, 6] & 15) == 13, "読み直してもカーソルはそのまま");
        Png("launcher-reload.png");
        Req(10, "RUN NOSUCH");
        Check(Sts() == "AIRDESK 10 NOAPP", "ないアプリに NOAPP");
        Req(11, "RUN AIRFRAME");
        Check(Sts() == "AIRDESK 11 OK" && exited, "RUN で起動して BASIC に戻る");
        Check(Mem(0x9002) == 1 && Str(0x9003) == "AIRFRAME" && Str(0x900C) == "AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ", "起動するアプリを 9002h-に置く");
        Check(pal[4] == 0x117, "パレットを元に戻す");

        // ---- 一覧にない隠れたアプリ (SDLINK) を RUNX で起動する
        Boot(Cat("", 0, Apps));
        Run(60);
        Req(12, "RUNX SDLINK");
        Check(Sts() == "AIRDESK 12 OK" && exited, "RUNX で一覧にないアプリを起動: " + Sts());
        Check(Mem(0x9002) == 1 && Str(0x9003) == "SDLINK" && Str(0x900C) == "SDLINK", "RUNX: ID をタイトルにも置く");
        Boot(Cat("", 0, Apps));
        Run(60);
        Req(13, "RUNX");
        Check(Sts() == "AIRDESK 13 NOAPP" && !exited, "RUNX に ID がなければ NOAPP");

        // ---- 起動したときに残っていた依頼は実行しない、ESC で BASIC
        Boot(Cat("AIRFRAME", 3, Apps));     // 前の版が書いた自動起動の ID と待ち秒数は読み飛ばす
        PutReq(3, "RUN DRIVES");
        Run(200);
        Check(!exited && !files.ContainsKey("AIRDESK.STS"), "残っていた依頼は実行しない");
        Check((gat[8, 6] & 15) == 13 && Row(8).Contains("ﾄﾞﾗｲﾌﾞ ﾁｪｯｸ"), "最初は先頭にカーソル (前の版の自動起動の ID があっても)");
        Stick(5); Stick(5);
        Key(13);
        Run(3);
        Check(exited && Mem(0x9002) == 1 && Str(0x9003) == "AIRFRAME", "RET で起動");
        Boot(Cat("", 0, Apps));
        Run(30);
        Key(27);
        Run(3);
        Check(exited && Mem(0x9002) == 0, "ESC で BASIC に戻る");
        Boot(Cat("", 0));
        Run(30);
        Check(Row(25).Contains("D DOS") && Row(25).IndexOf("D DOS") > Row(25).IndexOf("ESC BASIC"), "キーの説明の BASIC の隣に D DOS: " + Row(25).Trim());
        Key((byte)'d');
        Run(3);
        Check(exited && Mem(0x9002) == 3, "D で MSX-DOS を起動する (アプリがなくても): " + Mem(0x9002));

        // ---- DEL で選んだアプリを一覧から外す (確かめてから。AIRDESK.CAT の行と <ID>.APP を消し、アプリのファイルは残す)
        Boot(Cat("", 0, Apps));
        files["AIRDECK.APP"] = new byte[] { 1 }; files["AIRDECK.BIN"] = new byte[] { 2 }; files["KEYCHK.APP"] = new byte[] { 3 }; files["AIRFRAME.APP"] = new byte[] { 4 };
        Run(30);
        Check(Row(25).IndexOf("DEL ｻｸｼﾞｮ") > Row(25).IndexOf("D DOS") &&Row(25).IndexOf("ｻｸｼﾞｮ") < 56, "キーの説明に DEL ｻｸｼﾞｮ: " + Row(25).Trim());
        Stick(5);
        cat = Text(files["AIRDESK.CAT"]);
        Key(0x7F);
        Run(3);
        Check(Row(25).Contains("AirDeck ｦ ｲﾁﾗﾝｶﾗ ｹｼﾏｽｶ?") && Row(25).Contains("Y ﾊｲ") && Row(25).Contains("N ｲｲｴ") && !Row(25).Contains("RET"), "DEL で確かめる: " + Row(25).Trim());
        Png("launcher-del.png");
        Key(0x7F);
        Run(3);
        Check(Row(25).Contains("ｹｼﾏｽｶ?"), "DEL のくり返しでは答えにならない");
        Key((byte)'n');
        Run(3);
        Check(Text(files["AIRDESK.CAT"]) == cat && files.ContainsKey("AIRDECK.APP") && Row(25).Contains("DEL ｻｸｼﾞｮ") && !exited, "Y 以外ならやめる: " + Row(25).Trim());
        Key(0x7F);
        Run(3);
        Key((byte)'y');
        Run(5);
        Check(Text(files["AIRDESK.CAT"]) == Cat("", 0, Apps[0], Apps[2], Apps[3]), "Y で AIRDESK.CAT から外す: " + Text(files["AIRDESK.CAT"]).Replace("\r\n", "|"));
        Check(!files.ContainsKey("AIRDECK.APP") && files.ContainsKey("AIRDECK.BIN") && files.ContainsKey("KEYCHK.APP") && files.ContainsKey("AIRFRAME.APP"), "<ID>.APP だけ消し、アプリのファイルは残す");
        Check(Row(9).Contains("AirFrame") && (gat[9, 6] & 15) == 13 && Row(6).Substring(66, 11) == "ｱﾌﾟﾘ:   3 ｺ" && Row(25).Contains("DEL ｻｸｼﾞｮ"), "一覧を描き直し、カーソルは同じ位置: " + Row(9).Trim());
        Png("launcher-del-done.png");
        Stick(5);
        Key(0x7F); Run(3); Key((byte)'Y'); Run(5);
        Check(!Text(files["AIRDESK.CAT"]).Contains("KEYCHK") && !files.ContainsKey("KEYCHK.APP") && (gat[9, 6] & 15) == 13 && Row(9).Contains("AirFrame") && Row(10).Trim() == "",
              "最後のアプリを外すとカーソルは 1 つ上: " + Row(9).Trim());
        Key(0x7F); Run(3); Key((byte)'y'); Run(5);
        Key(0x7F); Run(3); Key((byte)'y'); Run(5);
        Check(Text(files["AIRDESK.CAT"]) == Cat("", 0) && Row(11).Contains("ｱﾌﾟﾘｶﾞ ﾄｳﾛｸｻﾚﾃｲﾏｾﾝ") && !exited, "全部外すと案内を出す");
        Key(0x7F); Run(3);
        Check(!Row(25).Contains("ｹｼﾏｽｶ"), "アプリがなければ DEL は何もしない");
        var many20 = Enumerable.Range(1, 20).Select(i => "APP" + i + ",ｱﾌﾟﾘ " + i).ToArray();
        Boot(Cat("", 0, many20));
        Run(30);
        for (int i = 0; i < 19; i++) Stick(5);
        Key(0x7F); Run(3); Key((byte)'y'); Run(5);
        Check(Row(23).Contains("ｱﾌﾟﾘ 19") && (gat[23, 6] & 15) == 13 && Row(8).Contains("ｱﾌﾟﾘ 4"), "スクロールしていても下が空かない: " + Row(8).Trim() + " / " + Row(23).Trim());

        // ---- 一覧がスクロールする
        var many = Enumerable.Range(1, 20).Select(i => "APP" + i + ",ｱﾌﾟﾘ " + i).ToArray();
        Boot(Cat("", 0, many));
        Run(30);
        Check(gch[8 + 15, 83] == 0x0C && gch[8, 83] == 0x20, "下に続きがある印");
        for (int i = 0; i < 17; i++) Stick(5);
        Check(Row(23).Contains("ｱﾌﾟﾘ 18") && Row(8).Contains("ｱﾌﾟﾘ 3") && gch[8, 83] == 0x0B, "スクロール: " + Row(23).Trim());
        Png("launcher-scroll.png");

        // ---- SD カードのアプリ (AIRDESK.CAT の 3 つ目の欄 = 場所)
        Boot(Cat("", 0, "DRIVES,ﾄﾞﾗｲﾌﾞ ﾁｪｯｸ", "GARDEN,GARDEN  ﾃｽﾄ ﾃﾞｰﾀ,SB:\\APPS\\GARDEN", "AURYN,AURYN,DB:\\GAMES\\AURYN.DSK",
                     "AF,AirFrame,WB:\\APPS\\AF", "LONG,Long,SB:\\APPS\\VERYLONG\\SUBFOLDR\\DEEPER\\X.BAS"));
        files["AIRDESK.SDC"] = Encoding.ASCII.GetBytes("B: 3123 3776\r\n\x1A");
        Run(30);
        Check(Row(6).Substring(2, 15) == "ESERAMair:  2 ｺ" && Row(6).Substring(19, 8) == "SD:  3 ｺ" && Row(6).Substring(66, 11) == "ｱﾌﾟﾘ:   5 ｺ",
              "6 行目: SD カードのアプリ (S・D) と ESERAMair のアプリ (作業フォルダの W も): " + Row(6).Trim());
        Check(Row(6).Substring(29, 34) == "SDｶｰﾄﾞ B: ｱｷ 3,123MB ｾﾞﾝﾀｲ 3,776MB", "AIRDESK.SDC の SD カードの空きと全体: " + Row(6).Trim());
        Png("launcher-sd-row6.png");
        Check(Row(8).Substring(66, 12) == "A:  DRIVES  " && (gat[8, 6] >> 4) == 15, "ESERAMair のアプリは今までどおり (ID の前に A:): " + Row(8).Substring(60).Trim());
        Check(gch[9, 4] == 0x1C && Row(9)[5] == ' ' && Row(9).Substring(6, 6) == "GARDEN" && Row(9).Contains("ﾃｽﾄ ﾃﾞｰﾀ") && Row(9).Substring(66, 12) == "SD  GARDEN  "
              && (gat[9, 4] >> 4) == 3 && (gat[9, 6] >> 4) == 3 && (gat[9, 66] >> 4) == 3, "SD カードのアプリは緑で、SD カードの印: " + Row(9).Trim());
        Check(gch[10, 4] == 0x1A && Row(10).Substring(66, 12) == "DSK AURYN   " && (gat[10, 6] >> 4) == 11, "SD カードの DSK は黄で、フロッピーの印: " + Row(10).Trim());
        Check(Row(11).Substring(66, 12) == "A:  AF      " && (gat[11, 6] >> 4) == 15, "作業フォルダのアプリは ESERAMair のアプリの表示: " + Row(11).Trim());
        Check(!Row(9).Contains(",") && !Row(9).Contains("APPS"), "場所の欄はタイトルに出さない");
        Check(!Row(25).Contains("ﾊﾞｼｮ"), "ESERAMair のアプリを選んでいるときは場所を出さない");
        Stick(5);
        Check(Row(25).TrimEnd().EndsWith("ﾊﾞｼｮ B:\\APPS\\GARDEN") && Row(25).Length - Row(25).TrimEnd().Length == 1 && (gat[25, 83] >> 4) == 3, "SD カードのアプリを選ぶと右下に場所: " + Row(25).Trim());
        Png("launcher-sd.png");
        Stick(5);
        Check(Row(25).TrimEnd().EndsWith("ﾊﾞｼｮ B:\\GAMES\\AURYN.DSK") && (gat[25, 83] >> 4) == 11, "DSK は黄で場所: " + Row(25).Trim());
        Stick(5);
        Check(Row(25).TrimEnd().EndsWith("ｻｷﾞｮｳ B:\\APPS\\AF") && !Row(25).Contains("GAMES"), "作業フォルダ: " + Row(25).Trim());
        Stick(5);
        Check(Row(25).TrimEnd().EndsWith("ﾊﾞｼｮ " + "B:\\APPS\\VERYLONG\\SUBFOLDR\\DEEPER\\X.BAS".Substring(38 - 21)) && Row(25).Substring(0, 55).Contains("ESC BASIC"),
              "長い場所は後ろだけ出して、キーの説明に重ねない: " + Row(25).Trim());
        Stick(1); Stick(1); Stick(1);
        Req(60, "LOAD");
        Check(!Row(25).Contains("IP ") && Row(25).TrimEnd().EndsWith("ﾊﾞｼｮ B:\\APPS\\GARDEN"), "描き直しても右下は選んだアプリの場所");
        files["AIRDESK.SDC"] = Encoding.ASCII.GetBytes("B: 99 3776\r\n");
        Req(61, "LOAD");
        Check(Row(6).Contains("ｱｷ    99MB "), "LOAD で AIRDESK.SDC も読み直す: " + Row(6).Trim());
        files["AIRDESK.SDC"] = Encoding.ASCII.GetBytes("XYZ\r\n");
        Req(62, "LOAD");
        Check(Row(6).Contains("(SD ﾘﾝｸ ﾉ ｱﾄﾃﾞ ﾃﾞﾏｽ)"), "形の違う AIRDESK.SDC は使わない: " + Row(6).Trim());

        // ---- アプリがないとき・AIRDESK.CAT がないとき
        Boot(Cat("", 0));
        Run(30);
        Check(Row(11).Contains("ｱﾌﾟﾘｶﾞ ﾄｳﾛｸｻﾚﾃｲﾏｾﾝ"), "アプリがないときの案内");
        Key(13);
        Run(3);
        Check(!exited, "アプリがなければ RET は何もしない");
        Boot(null);
        Run(10);
        Check(exited && Mem(0x9002) == 2, "AIRDESK.CAT がなければ 2 で戻る");

        Check(highWrites == 0, "D680h より上のメモリには書かない (SD Mapper で上限が D811h になっても動く): " + highWrites + (highWrites > 0 ? " 回、最後は " + highAddr.ToString("X4") + "h" : ""));
        Check(topWrites == 0, "BFF0h-BFF1h (BASIC に返すメモリの上限) は書き換えない: " + topWrites);
        Check(gdrvrCalls == 0, "_GDRVR は呼ばない (SD Mapper のドライバを問い合わせるとリセットする): " + gdrvrCalls);

        // ---- DOS2 (SD Mapper) では、ファイルの読み書きの前後で DOS2 の覚えを捨てる (_FLUSH)
        dos2 = true;
        bdosLog.Clear();
        Boot(Cat("", 0, Apps));
        Run(60);
        int open = bdosLog.IndexOf(0x0F);
        Check(open > 0 && bdosLog.Take(open).Contains(0x5F), "DOS2: AIRDESK.CAT を開く前に _FLUSH");
        bdosLog.Clear();
        Req(60, "LOAD");
        Check(Sts() == "AIRDESK 60 OK", "DOS2: 依頼に答える: " + Sts());
        int o2 = bdosLog.IndexOf(0x0F), c2 = bdosLog.LastIndexOf(0x10);
        Check(o2 > 0 && bdosLog[o2 - 1] == 0x5F, "DOS2: AIRDESK.REQ を開く直前に _FLUSH");
        Check(c2 >= 0 && c2 + 1 < bdosLog.Count && bdosLog[c2 + 1] == 0x5F, "DOS2: AIRDESK.STS を閉じた直後に _FLUSH");
        Check(bdosLog.Count(x => x == 0x6F) == 0, "DOS のバージョンは 1 回だけ調べる (起動のとき)");
        dos2 = false;
    }


    static IEnumerable<string> Rows() { return Enumerable.Range(0, 26).Select(Row); }

    // ---------------------------------------------------------------- 操作
    static void Run(int n)
    {
        long guard = 0;
        while (n > 0 && !exited)
        {
            if (cpu.PC == Sentinel) { exited = true; break; }
            cpu.Step();
            if (cpu.Halted)
            {
                cpu.Halted = false;
                n--;
                frames++;
                int j = cpu.Mem[0xFC9E] | cpu.Mem[0xFC9F] << 8;
                j++;
                cpu.Mem[0xFC9E] = (byte)j; cpu.Mem[0xFC9F] = (byte)(j >> 8);
            }
            if (++guard > 400000000) throw new Exception("止まらない");
        }
    }
    static void Key(byte k) { keys.Enqueue(k); }
    static void Stick(int d) { stick = d; Run(2); stick = 0; Run(2); }
    static void PutReq(int seq, string r) { files["AIRDESK.REQ"] = Encoding.ASCII.GetBytes("AIRDESK " + seq + " " + r + "\r\n"); }
    static void Req(int seq, string r) { PutReq(seq, r); Run(100); }
    static string Sts() { byte[] b; return files.TryGetValue("AIRDESK.STS", out b) ? Encoding.ASCII.GetString(b).Trim() : "(なし)"; }
    static int Rtc(int block, int reg) { return rtc[block * 16 + reg]; }
    static byte Mem(int a) { return cpu.Mem[a]; }
    static string Str(int a) { var l = new List<byte>(); while (cpu.Mem[a] != 0) l.Add(cpu.Mem[a++]); return sjis.GetString(l.ToArray()); }
    static string Text(byte[] b) { return sjis.GetString(b); }
    static string Row(int r)
    {
        var sb = new StringBuilder();
        for (int c = 0; c < 85; c++) { byte b = gch[r, c]; sb.Append(b < 0x20 ? '#' : sjis.GetString(new[] { b })[0]); }
        return sb.ToString();
    }

    static void Boot(string cat)
    {
        cpu = new Z80();
        files = new Dictionary<string, byte[]>();
        if (cat != null) files["AIRDESK.CAT"] = sjis.GetBytes(cat);
        keys = new Queue<byte>();
        stick = 0; trig = false; exited = false; dta = 0x80;
        vram = new byte[0x20000]; vreg = new byte[64]; vlatch = -1; vaddr = 0;
        pal = new[] { 0x000, 0x000, 0x161, 0x373, 0x117, 0x237, 0x511, 0x267, 0x711, 0x733, 0x661, 0x664, 0x141, 0x625, 0x555, 0x777 };
        rtc = new byte[64]; rtcReg = 0; rtcMode = 0;
        sccRam = new byte[0x10000]; sccRam[0] = 0x5A; sccMode = 0; sccWrites = 0; sccBank = new[] { 0, 1, 2, 3 };
        page1 = 0; page2 = 3;
        mapSeg = 2; mapRam = new byte[8 * 0x4000]; mapRam[2 * 0x4000] = 0x77;
        if (extbio) cpu.Mem[0xFB20] = 1;
        gch = new byte[26, 85]; gat = new byte[26, 85];
        for (int r = 0; r < 26; r++) for (int c = 0; c < 85; c++) gch[r, c] = 0x20;
        int start = bin[1] | bin[2] << 8;
        Array.Copy(bin, 7, cpu.Mem, start, bin.Length - 7);
        MakeFont(0x1000);
        cpu.Mem[0x0004] = 0x00; cpu.Mem[0x0005] = 0x10;    // CGTABL
        cpu.Mem[0x002D] = 2;                               // MSX2+
        cpu.Mem[0xFCC1] = 0x00; cpu.Mem[0xFCC2] = 0x00; cpu.Mem[0xFCC3] = 0x00; cpu.Mem[0xFCC4] = 0x80;  // EXPTBL
        cpu.Mem[0xF343] = 3; cpu.Mem[0xF344] = 3;          // RAMAD2 / RAMAD3
        cpu.Trap = Trap;
        cpu.In = In;
        cpu.Out = Out;
        cpu.ReadHook = Read;
        cpu.WriteHook = Write;
        cpu.SP = 0xF000;
        cpu.Push(Sentinel);
        cpu.PC = (ushort)start;
        cpu.IFF = true;
    }

    // ---------------------------------------------------------------- メモリ (スロット 2 = SCC-I)
    // 本体 RAM (スロット 3) のマッパー 128KB: ページ 1 をスロット 3 にしたとき、ポート FDh のセグメントが見える
    //  (セグメント 0 / 1 はページ 3 / 2 と同じ RAM)
    static int mapSeg = 2;
    static byte[] mapRam = new byte[8 * 0x4000];
    static bool Map(int a) { return a >= 0x4000 && a < 0x8000 && page1 == 3; }
    static int MapAddr(int a, out byte[] arr) { int s = mapSeg & 7, o = a & 0x3FFF; if (s == 0) { arr = cpu.Mem; return 0xC000 + o; } if (s == 1) { arr = cpu.Mem; return 0x8000 + o; } arr = mapRam; return s * 0x4000 + o; }
    static bool Scc(int a) { return (a >= 0x4000 && a < 0x8000 && page1 == SccSlot) || (a >= 0x8000 && a < 0xC000 && page2 == SccSlot); }
    static byte Read(int a)
    {
        if (Map(a)) { byte[] m; int i = MapAddr(a, out m); return m[i]; }
        if (!Scc(a)) return cpu.Mem[a];
        if (a == 0xBFFE || a == 0xBFFF) return 0xFF;
        return sccRam[(sccBank[(a - 0x4000) >> 13] & 7) * 0x2000 + (a & 0x1FFF)];
    }
    static void Write(int a, byte v)
    {
        if (Map(a)) { byte[] m; int i = MapAddr(a, out m); m[i] = v; return; }
        if (!Scc(a)) { if (a >= 0xD680 && a < 0xEF00) { highWrites++; highAddr = a; } if (a == 0xBFF0 || a == 0xBFF1) topWrites++; cpu.Mem[a] = v; return; }
        sccWrites++;
        if (a == 0xBFFE || a == 0xBFFF) { sccMode = v; return; }
        int blk = (a - 0x4000) >> 13;
        if ((sccMode & 0x10) != 0) { sccRam[(sccBank[blk] & 7) * 0x2000 + (a & 0x1FFF)] = v; return; }
        if ((a & 0x1FFF) >= 0x1000 && (a & 0x1FFF) < 0x1800) sccBank[blk] = v;
    }
    static byte SlotRead(int slot, int a)
    {
        if (slot == SccSlot) { int p1 = page1, p2 = page2; page1 = page2 = SccSlot; byte b = Read(a); page1 = p1; page2 = p2; return b; }
        if (slot == 1 && a >= 0x4000 && a < 0x4002) return (byte)"AB"[a - 0x4000];
        if (slot == 1) return 0x00;
        return 0xFF;
    }

    // ---------------------------------------------------------------- I/O (VDP・RTC)
    static void Out(byte p, byte v)
    {
        switch (p)
        {
            case 0x98: vram[vaddr] = v; vaddr = (vaddr + 1) & 0x1FFFF; break;
            case 0x99:
                if (vlatch < 0) { vlatch = v; break; }
                if ((v & 0x80) != 0) WriteReg(v & 0x3F, (byte)vlatch);
                else vaddr = (vreg[14] & 7) << 14 | (v & 0x3F) << 8 | vlatch;
                vlatch = -1;
                break;
            case 0x9A:
                if (palFirst < 0) { palFirst = v; break; }
                pal[vreg[16] & 15] = (palFirst >> 4 & 7) << 8 | (v & 7) << 4 | (palFirst & 7);
                palFirst = -1;
                vreg[16] = (byte)((vreg[16] + 1) & 15);
                break;
            case 0x9B:
                {
                    int r = vreg[17] & 0x3F;
                    if (r != 17) WriteReg(r, v);
                    if ((vreg[17] & 0x80) == 0) vreg[17] = (byte)((vreg[17] & 0xC0) | ((r + 1) & 0x3F));
                    break;
                }
            case 0xFD: mapSeg = v; break;
            case 0xB4: rtcReg = v & 15; break;
            case 0xB5:
                if (rtcReg == 13) rtcMode = v & 15;
                else if (rtcReg < 13) rtc[(rtcMode & 3) * 16 + rtcReg] = (byte)(v & 15);
                break;
        }
    }
    static byte In(byte p)
    {
        if (p == 0x99) { vlatch = -1; return 0; }          // S#2: CE = 0 (コマンドはすぐ終わる)
        if (p == 0xB5) return rtcReg == 13 ? (byte)rtcMode : rtc[(rtcMode & 3) * 16 + rtcReg];
        return 0xFF;
    }
    static void WriteReg(int r, byte v)
    {
        vreg[r] = v;
        if (r == 16) palFirst = -1;
        if (r == 46)
        {
            if ((v >> 4) != 0xC) throw new Exception("想定外の VDP コマンド " + v.ToString("X2"));
            int dx = vreg[36] | vreg[37] << 8, dy = vreg[38] | vreg[39] << 8, nx = vreg[40] | vreg[41] << 8, ny = vreg[42] | vreg[43] << 8;
            if (dx + nx > 512 || dy + ny > 212 || nx <= 0 || ny <= 0) throw new Exception(string.Format("HMMV が画面の外: {0},{1} {2}x{3}", dx, dy, nx, ny));
            for (int y = dy; y < dy + ny; y++) for (int x = dx / 2; x < (dx + nx) / 2; x++) vram[y * 256 + x] = vreg[44];
            // 塗った文字の升は空白にする (テストの文字の表も画面に合わせる)
            for (int cr = (dy + 7) / 8; cr < Math.Min(26, (dy + ny) / 8); cr++)
                for (int c = (dx + 5) / 6; c < Math.Min(85, (dx + nx) / 6); c++) { gch[cr, c] = 0x20; gat[cr, c] = (byte)(vreg[44] & 15); }
        }
    }

    // ---------------------------------------------------------------- BIOS / BDOS
    static bool extbio;                 // true なら EXTBIO のマッパーの表を返す (本体 64KB + SD Mapper 512KB)
    static bool Trap(ushort pc)
    {
        if (sym.ContainsKey("render") && pc == sym["render"]) { Capture(); return false; }
        if (pc >= 0x0200 && pc != 0xF37D && pc != 0xFFCA) return false;
        switch (pc)
        {
            case 0xF37D: Bdos(); break;
            case 0xFFCA:                                                         // EXTBIO
                if (extbio && cpu.D == 4 && cpu.E == 1)
                {
                    var tbl = new byte[] { 0x83, 4, 0, 0, 0, 0, 0, 0, 0x8E, 32, 0, 0, 0, 0, 0, 0, 0 };
                    Array.Copy(tbl, 0, cpu.Mem, 0xF200, tbl.Length);
                    cpu.HL = 0xF200; cpu.A = 0x8E;
                }
                if (extbio && cpu.D == 0x22 && cpu.E == 0x22 && Encoding.ASCII.GetString(cpu.Mem, 0xF847, 7) == "TCP/IP\0")
                {
                    // ESERAMair の TCP/IP UNAPI (スロット 1 の ROM、入口 4100h) が 1 つ
                    if (cpu.A == 0) cpu.B = 1;
                    else if (cpu.A == 1) { cpu.A = 1; cpu.B = 0xFF; cpu.HL = 0x4100; }
                }
                break;
            case 0x001C:                                                         // CALSLT (IY の上位 = スロット, IX = アドレス)
                if (cpu.IY >> 8 != 1 || cpu.IX != 0x4100 || cpu.A != 2 || cpu.B != 1) throw new Exception(string.Format("想定外の CALSLT {0:X4} {1:X4} A={2} B={3}", cpu.IY, cpu.IX, cpu.A, cpu.B));
                cpu.A = 0; cpu.L = 192; cpu.H = 168; cpu.E = 1; cpu.D = 9;       // TCPIP_GET_IPINFO: L.H.E.D = 192.168.1.9
                break;
            case 0x000C: cpu.A = SlotRead(cpu.A, cpu.HL); break;                 // RDSLT
            case 0x0024:                                                         // ENASLT
                if (cpu.H >> 6 == 1) page1 = cpu.A; else if (cpu.H >> 6 == 2) page2 = cpu.A; else throw new Exception("ENASLT のページ " + cpu.H.ToString("X2"));
                break;
            case 0x0047: vreg[cpu.C & 0x3F] = cpu.B; break;                     // WRTVDP
            case 0x009C: if (keys.Count > 0) cpu.F &= 0xBF; else cpu.F |= 0x40; break;  // CHSNS
            case 0x009F:
                if (keys.Count == 0) throw new Exception("キーがないのに CHGET");
                cpu.A = keys.Dequeue();
                break;
            case 0x0156: keys.Clear(); break;                                    // KILBUF
            case 0x00D5: cpu.A = (byte)(cpu.A <= 1 && cpu.A == 0 ? stick : 0); break;  // GTSTCK (カーソルキー)
            case 0x00D8: cpu.A = (byte)((cpu.A == 1 || cpu.A == 2) && trig ? 0xFF : 0); break;
            default: throw new Exception("想定外の BIOS 呼び出し " + pc.ToString("X4"));
        }
        cpu.PC = cpu.Pop();
        return true;
    }

    // render を呼んだとき: linebuf の rn 文字を (tcol, trow) に tattr で
    static void Capture()
    {
        int col = cpu.Mem[sym["tcol"]], row = cpu.Mem[sym["trow"]], n = cpu.Mem[sym["rn"]], at = cpu.Mem[sym["tattr"]];
        if (row >= 26 || col + n > 85) throw new Exception(string.Format("画面の外に描く: 行 {0} 桁 {1} 長さ {2}", row, col, n));
        for (int i = 0; i < n; i++) { gch[row, col + i] = cpu.Mem[sym["linebuf"] + i]; gat[row, col + i] = (byte)at; }
    }

    static string FcbName(int fcb)
    {
        string n = Encoding.ASCII.GetString(cpu.Mem, fcb + 1, 8).Trim();
        string e = Encoding.ASCII.GetString(cpu.Mem, fcb + 9, 3).Trim();
        return e.Length > 0 ? n + "." + e : n;
    }
    static int Rs(int fcb) { return cpu.Mem[fcb + 0x0E] | cpu.Mem[fcb + 0x0F] << 8; }
    static int Rr(int fcb) { return cpu.Mem[fcb + 0x21] | cpu.Mem[fcb + 0x22] << 8 | cpu.Mem[fcb + 0x23] << 16; }
    static void SetRr(int fcb, int rr) { cpu.Mem[fcb + 0x21] = (byte)rr; cpu.Mem[fcb + 0x22] = (byte)(rr >> 8); cpu.Mem[fcb + 0x23] = (byte)(rr >> 16); }

    static void Bdos()
    {
        int fcb = cpu.DE;
        bdosLog.Add(cpu.C);
        switch (cpu.C)
        {
            case 0x0F:
                if (!files.ContainsKey(FcbName(fcb))) { cpu.A = 0xFF; break; }
                cpu.Mem[fcb + 0x0E] = 128; cpu.Mem[fcb + 0x0F] = 0;
                cpu.A = 0;
                break;
            case 0x10: cpu.A = 0; break;
            case 0x13: cpu.A = (byte)(files.Remove(FcbName(fcb)) ? 0 : 0xFF); break;   // 消す
            case 0x16: files[FcbName(fcb)] = new byte[0]; cpu.Mem[fcb + 0x0E] = 128; cpu.Mem[fcb + 0x0F] = 0; cpu.A = 0; break;
            case 0x19: cpu.A = 0; break;
            case 0x1A: dta = cpu.DE; break;
            case 0x1B:                                      // _ALLOC: 896 クラスタ (1KB)、空き 773
                cpu.A = 2; cpu.BC = 512; cpu.DE = 896; cpu.HL = 773; cpu.IX = 0x1234; cpu.IY = 0x5678;
                break;
            case 0x27:
                {
                    byte[] f = files[FcbName(fcb)];
                    int rs = Rs(fcb), rr = Rr(fcb);
                    int want = cpu.HL * rs, pos = rr * rs;
                    int n = Math.Max(0, Math.Min(want, f.Length - pos));
                    Array.Copy(f, pos, cpu.Mem, dta, n);
                    int recs = (n + rs - 1) / rs;
                    SetRr(fcb, rr + recs);
                    cpu.HL = (ushort)recs;
                    cpu.A = (byte)(n == want ? 0 : 1);
                    break;
                }
            case 0x26:
                {
                    string name = FcbName(fcb);
                    byte[] f = files[name];
                    int rs = Rs(fcb), rr = Rr(fcb);
                    int n = cpu.HL * rs, pos = rr * rs;
                    if (pos + n > f.Length) Array.Resize(ref f, pos + n);
                    Array.Copy(cpu.Mem, dta, f, pos, n);
                    files[name] = f;
                    SetRr(fcb, rr + cpu.HL);
                    cpu.A = 0;
                    break;
                }
            case 0x78:                                      // _GDRVR: ランチャーは使わない (SD Mapper のドライバを問い合わせると実機がリセットするため)。呼ばれたら数える
                gdrvrCalls++;
                {
                    int hl = cpu.HL;
                    for (int i = 0; i < 64; i++) cpu.Mem[hl + i] = 0;
                    if (cpu.A == 1) { cpu.Mem[hl] = 0x01; cpu.Mem[hl + 1] = 0xFF; cpu.Mem[hl + 2] = 1; cpu.Mem[hl + 3] = 0; cpu.Mem[hl + 4] = 0x85; Encoding.ASCII.GetBytes("ESERAMair".PadRight(32)).CopyTo(cpu.Mem, hl + 8); cpu.A = 0; }
                    else if (cpu.A == 2) { cpu.Mem[hl] = 0x8B; cpu.Mem[hl + 1] = 0xFF; cpu.Mem[hl + 2] = 1; cpu.Mem[hl + 3] = 1; cpu.Mem[hl + 4] = 0x00; cpu.A = 0; }
                    else cpu.A = 0xB6;
                    break;
                }
            case 0x6F: if (dos2) { cpu.A = 0; cpu.B = 2; cpu.C = 0x31; } else cpu.A = 0; break;   // _DOSVER (DOS1 では B はそのまま)
            case 0x5F:                                      // _FLUSH: DOS2 だけ。すべてのドライブを書き出して捨てる
                if (!dos2) throw new Exception("DOS1 なのに _FLUSH");
                if (cpu.B != 0xFF || cpu.D != 0xFF) throw new Exception(string.Format("_FLUSH B={0:X2} D={1:X2}", cpu.B, cpu.D));
                cpu.A = 0;
                break;
            case 0x79:                                      // _GDLI: A: = ESERAMair、B: = FDD
                {
                    int hl = cpu.HL;
                    for (int i = 0; i < 64; i++) cpu.Mem[hl + i] = 0;
                    if (cpu.A == 0) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x01; cpu.Mem[hl + 2] = 0xFF; cpu.Mem[hl + 4] = 1; }   // ESERAMair: デバイス 1
                    if (cpu.A == 1) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x8B; cpu.Mem[hl + 2] = 0xFF; }
                    cpu.A = 0;
                    break;
                }
            default: throw new Exception("想定外の BDOS " + cpu.C.ToString("X2"));
        }
    }

    // ---------------------------------------------------------------- フォントと PNG
    static void MakeFont(int addr)
    {
        using (var bmp = new Bitmap(8, 8))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("MS Gothic", 8f, GraphicsUnit.Pixel))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            for (int ch = 0x20; ch < 0x100; ch++)
            {
                bool printable = ch < 0x7F || (ch >= 0xA1 && ch <= 0xDF);
                if (!printable) continue;
                g.Clear(Color.Black);
                g.DrawString(sjis.GetString(new[] { (byte)ch }), font, Brushes.White, -1, 0);
                for (int y = 0; y < 8; y++)
                {
                    int b = 0;
                    for (int x = 0; x < 6; x++) if (bmp.GetPixel(x, y).R > 128) b |= 0x80 >> x;
                    cpu.Mem[addr + ch * 8 + y] = (byte)b;
                }
            }
        }
    }
    static void Png(string name)
    {
        using (var bmp = new Bitmap(512, 424))
        {
            for (int y = 0; y < 212; y++)
                for (int x = 0; x < 512; x++)
                {
                    byte b = vram[y * 256 + x / 2];
                    int c = (x & 1) == 0 ? b >> 4 : b & 15;
                    int p = pal[c];
                    var col = Color.FromArgb((p >> 8 & 7) * 255 / 7, (p >> 4 & 7) * 255 / 7, (p & 7) * 255 / 7);
                    bmp.SetPixel(x, y * 2, col);
                    bmp.SetPixel(x, y * 2 + 1, col);
                }
            Directory.CreateDirectory(outDir);
            bmp.Save(Path.Combine(outDir, name), ImageFormat.Png);
        }
    }
}
