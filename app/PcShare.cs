// PC のフォルダを MSX のファイラー (AIRDESK.BIN の PCﾌｫﾙﾀﾞ 画面、入口は AIRPC.BAS) に見せる。ESERAMair はキャッシュとして使う。
//
//  MSX -> PC: AIRFS.REQ "AIRFS <seq> LIST <ページ|-1>" (-1 = 今のページ) / "OPEN <番号>" (フォルダに入る) / "UP"
//                       "RUN <番号>" (BAS / BIN を起動) / "COPY <番号>" (ファイルを FDD にコピー) / "FDD <番号>" (DSK を FDD に書く)
//  PC -> MSX: AIRFS.STS "AIRFS <seq> LIST"        AIRFS.LST に一覧を書いた
//                       "AIRFS <seq> WAIT <秒>"   これからファイルを書き込むので、その秒数ディスクに触らずに待つ
//                       "AIRFS <seq> RUN"         AIRRUN.BAS を用意した (RUN"AIRRUN.BAS" で起動。COPY のときはコピーする BASIC)
//                       "AIRFS <seq> FDD"         DSK を FDD に書く。MSX は AIRRUN.BAS (FDD リンク。終わるとファイラーに戻る) を起動する
//                       "AIRFS <seq> ERR <説明>"  (半角)
//  AIRFS.LST: 1 行目 AIRFS1 / 2 行目 今のフォルダ / 3 行目 "ページ,ページ数,項目数" / 4 行目から "<種類><名前>"
//             種類: U = 上のフォルダへ (..)  D = フォルダ  B = BAS  N = BIN  K = DSK  R = ROM  - = そのほか
//  キャッシュ: 送ったファイルは ESERAMair のルートに残し、AIRFS.CAC に控える。同じファイルなら送り直さない。
//             空きが足りないときは、使っていない順に消す (AIRFS.CAC にないファイルには触らない)。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualBasic;

public class PcShare
{
    readonly EseramClient c;
    public readonly string Root;
    public const int MsxPageSize = 16;      // MSX の PCﾌｫﾙﾀﾞ の 1 画面の行数 (src/airfiler.inc の FROWS と同じ)
    public int PageSize = MsxPageSize;
    public int GraceMs = 2000;              // WAIT を返してから書き始めるまで (MSX が WAIT を読んで待ちに入るまで)
    public int PollMs = 1000;
    public const long DefaultMaxFile = 600 * 1024;
    public long MaxFile = DefaultMaxFile;
    public Action<string> Log;
    public Action<string, int> Listed;      // MSX に一覧を渡したとき (フォルダ, ページ)
    public Action<FddLink> PrepareFdd;      // DSK を FDD に書くときの FddLink の設定 (進み具合の表示など)
    public byte[] AirFdBin;                 // FDD のドライブ文字を調べる AIRFD.BIN (COPY のときに ESERAMair に置く)
    public byte[] SccRomBin;                // ROM を SCC カートリッジの RAM に読み込んで起動する SCCROM.BIN
    double bytesPerSec = 16000;            // ESERAMair への書き込みの速さ (書くたびに測り直す)

    string cur = "";                        // Root からの相対パス
    int page;
    int lastSeq = -1;

    public PcShare(EseramClient client, string root)
    {
        c = client;
        Root = Path.GetFullPath(root);
    }

    void Say(string s) { if (Log != null) Log(s); }

    // 始めるときに残っていた依頼は実行しない
    public void Start()
    {
        lastSeq = ReadSeq();
        cur = ""; page = 0;
    }

    int ReadSeq()
    {
        var b = c.GetFile("AIRFS.REQ");
        Match m;
        return b != null && (m = Regex.Match(Encoding.ASCII.GetString(b), @"^AIRFS (\d+)")).Success ? int.Parse(m.Groups[1].Value) : -1;
    }

    // stop が true を返すまで依頼を待つ
    public void Run(Func<bool> stop)
    {
        Start();
        while (!stop())
        {
            try { Step(); }
            catch (Exception ex) { Say("PC フォルダ: " + ex.Message); }
            for (int i = 0; i < PollMs / 100 && !stop(); i++) Thread.Sleep(100);
        }
    }

    // 依頼を 1 回見る。新しい依頼を処理したら true
    public bool Step()
    {
        var b = c.GetFile("AIRFS.REQ");
        if (b == null) return false;
        var m = Regex.Match(Encoding.ASCII.GetString(b), @"^AIRFS (\d+) (\w+) ?([^\r\n]*)");
        if (!m.Success) return false;
        int seq = int.Parse(m.Groups[1].Value);
        if (seq == lastSeq) return false;
        lastSeq = seq;
        string cmd = m.Groups[2].Value, arg = m.Groups[3].Value.Trim();
        try { Handle(seq, cmd, arg); }
        catch (Exception ex)
        {
            Say("PC フォルダ: " + ex.Message);
            Reply(seq, "ERR " + MsxMessage(ex));
        }
        return true;
    }

    class UserError : Exception { public readonly string Msx; public UserError(string pc, string msx) : base(pc) { Msx = msx; } }
    static string MsxMessage(Exception ex) { var u = ex as UserError; return u != null ? u.Msx : "PC ﾃﾞ ｴﾗｰｶﾞ ｵｷﾏｼﾀ"; }

    void Reply(int seq, string text) { c.PutFile("AIRFS.STS", MsxText.Bytes("AIRFS " + seq + " " + text + "\r\n", "AIRFS.STS")); }

    void Handle(int seq, string cmd, string arg)
    {
        if (!Directory.Exists(Root)) throw new UserError("共有するフォルダが見つかりません: " + Root, "PCﾌｫﾙﾀﾞｶﾞ ﾐﾂｶﾘﾏｾﾝ");
        if (!Directory.Exists(Path.Combine(Root, cur))) { cur = ""; page = 0; }
        int n;
        switch (cmd)
        {
            case "LIST":
                if (int.TryParse(arg, out n) && n >= 0) page = n;
                WriteList();
                Reply(seq, "LIST");
                break;
            case "UP":
                GoUp();
                WriteList();
                Reply(seq, "LIST");
                break;
            case "OPEN": case "RUN": case "COPY": case "FDD":
                var list = Entries();
                if (!int.TryParse(arg, out n) || n < 0 || n >= list.Count) throw new UserError("一覧にない番号です: " + arg, "ｲﾁﾗﾝｶﾞ ﾌﾙｲﾖｳﾃﾞｽ");
                Open(seq, list[n], cmd);
                break;
            default:
                throw new UserError("知らない依頼です: " + cmd, "ERA Launcher ｦ ｱﾀﾗｼｸｼﾃｸﾀﾞｻｲ");
        }
    }

    void GoUp()
    {
        if (cur.Length == 0) return;
        string name = Path.GetFileName(cur);
        cur = Path.GetDirectoryName(cur) ?? "";
        // 上のフォルダでは、いたフォルダが見えるページにする
        int i = Entries().FindIndex(e => e.IsDir && e.Name == name);
        page = i < 0 ? 0 : i / PageSize;
    }

    // ---------------------------------------------------------------- 一覧
    public class Entry
    {
        public string Name, Full;
        public bool IsDir, IsUp;
        public char Kind;
        public long Size;
    }

    public static char KindOf(string name)
    {
        switch (Path.GetExtension(name).ToUpperInvariant())
        {
            case ".BAS": return 'B';
            case ".BIN": return 'N';
            case ".DSK": return 'K';
            case ".ROM": case ".MX1": case ".MX2": return 'R';
            default: return '-';
        }
    }

    public List<Entry> Entries() { return Entries(Root, cur); }

    // MSX の一覧に出る順 (rel は Root からの相対パス。PC の画面の「MSX からの見え方」もこれを使う)
    public static List<Entry> Entries(string root, string rel)
    {
        string dir = Path.Combine(root, rel);
        var list = new List<Entry>();
        if (rel.Length > 0) list.Add(new Entry { Name = "..", IsUp = true, Kind = 'U' });
        var di = new DirectoryInfo(dir);
        Func<FileSystemInfo, bool> visible = f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        list.AddRange(di.GetDirectories().Where(visible).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new Entry { Name = d.Name, Full = d.FullName, IsDir = true, Kind = 'D' }));
        list.AddRange(di.GetFiles().Where(visible).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Entry { Name = f.Name, Full = f.FullName, Kind = KindOf(f.Name), Size = ((FileInfo)f).Length }));
        return list;
    }

    // MSX の一覧に出る名前 (31 文字より長いと切って ~ を付ける)
    public static string ListName(string name)
    {
        string s = MsxName(name);
        return s.Length > 31 ? s.Substring(0, 30) + "~" : s;
    }

    // MSX のメニューに出る操作 (src/airfiler.inc の mt_bin などと合わせる)
    public static string Actions(Entry e, long maxFile)
    {
        switch (e.Kind)
        {
            case 'U': return "上のフォルダへ";
            case 'D': return "開く";
            case 'K': return "FDD に書き込む";
        }
        if (e.Size > maxFile) return "大きすぎて送れません";
        if (e.Kind == 'R') return e.Size <= 65536 ? "SCC で起動 / FDD にコピー" : "FDD にコピー (SCC には大きすぎ)";
        return e.Kind == 'B' || e.Kind == 'N' ? "起動 / FDD にコピー" : "FDD にコピー";
    }

    // MSX で表示できる文字にする (全角カナ・英数字は半角に、表示できない文字は ?)
    public static string MsxName(string s)
    {
        string t;
        try { t = Strings.StrConv(Strings.StrConv(s, VbStrConv.Katakana, 0x411), VbStrConv.Narrow, 0x411); }
        catch { t = s; }
        var enc = Encoding.GetEncoding(932);
        var sb = new StringBuilder();
        foreach (char ch in t)
        {
            if (ch >= 0x20 && ch < 0x7F) sb.Append(ch);
            else if (ch >= 0xFF61 && ch <= 0xFF9F) sb.Append(ch);      // 半角カナ
            else sb.Append('?');
        }
        return sb.ToString();
    }

    void WriteList()
    {
        var list = Entries();
        int pages = Math.Max(1, (list.Count + PageSize - 1) / PageSize);
        page = Math.Max(0, Math.Min(page, pages - 1));
        string path = MsxName("\\" + cur);
        if (path.Length > 38) path = ".." + path.Substring(path.Length - 36);
        var sb = new StringBuilder();
        sb.Append("AIRFS1\r\n").Append(path).Append("\r\n").Append(page + "," + pages + "," + list.Count + "\r\n");
        foreach (var e in list.Skip(page * PageSize).Take(PageSize))
        {
            sb.Append(e.Kind).Append(ListName(e.Name)).Append("\r\n");
        }
        c.PutFile("AIRFS.LST", MsxText.Bytes(sb.ToString(), "AIRFS.LST"));
        if (Listed != null) Listed(cur, page);
    }

    // ---------------------------------------------------------------- 開く
    void Open(int seq, Entry e, string cmd)
    {
        if (cmd != "OPEN" && (e.IsDir || e.IsUp)) throw new UserError("フォルダです: " + e.Name, "ﾌｫﾙﾀﾞﾃﾞｽ");
        if (e.IsUp) { GoUp(); WriteList(); Reply(seq, "LIST"); return; }
        if (e.IsDir)
        {
            cur = cur.Length == 0 ? e.Name : Path.Combine(cur, e.Name);
            page = 0;
            WriteList();
            Reply(seq, "LIST");
            return;
        }
        if (cmd == "COPY") { CopyFile(seq, e); return; }
        if (cmd == "FDD" && e.Kind != 'K') throw new UserError("DSK ではありません: " + e.Name, "DSK ﾃﾞﾊ ｱﾘﾏｾﾝ");
        switch (e.Kind)
        {
            case 'B': case 'N': RunFile(seq, e); break;
            case 'K':
                if (cmd == "RUN") throw new UserError("DSK からの起動には対応していません (FDD に書き込んでください)", "DSK ﾊ FDD ﾆ ｶｷｺﾝﾃﾞｸﾀﾞｻｲ");
                WriteFdd(seq, e); break;
            case 'R': RomBoot(seq, e); break;
            default: throw new UserError("起動できない種類のファイルです: " + e.Name, "ｺﾉ ﾌｧｲﾙﾊ ｷﾄﾞｳ ﾃﾞｷﾏｾﾝ");
        }
    }

    // BAS / BIN を ESERAMair に置き (キャッシュにあればそのまま)、起動用の AIRRUN.BAS を書く
    void RunFile(int seq, Entry e)
    {
        string name = Place(seq, e, d => { if (e.Kind == 'N') BinBoot(d, "X"); }, null, null);
        byte[] data = File.ReadAllBytes(e.Full);
        string boot = e.Kind == 'N' ? BinBoot(data, name) : "10 RUN \"" + name + "\"";
        c.PutFile("AIRRUN.BAS", MsxText.Basic(boot, "AIRRUN.BAS"));
        Reply(seq, "RUN");
        Say("PC フォルダ: " + e.Name + " を MSX で起動します (" + name + ")");
    }

    // ROM: ESERAMair に置いて、SCCROM.BIN で SCC カートリッジ (SCC-I) の RAM に読み込んで起動してもらう
    void RomBoot(int seq, Entry e)
    {
        if (SccRomBin == null) throw new UserError("SCCROM.BIN がありません", "ERA Launcher ｦ ｱﾀﾗｼｸｼﾃｸﾀﾞｻｲ");
        int[] layout = null;
        string name = Place(seq, e, d => layout = RomLayout(d), "SCCROM.BIN", SccRomBin);
        c.PutFile("AIRRUN.BAS", MsxText.Basic(RomBasic(name, layout[0], layout[1]), "AIRRUN.BAS"));
        Reply(seq, "RUN");
        Say(string.Format("PC フォルダ: {0} を SCC カートリッジに読み込んで起動します ({1}KB、{2})", e.Name, layout[1] * 8, layout[2] == 1 ? "SCC の MegaROM" : layout[0] == 2 ? "8000h からの ROM" : "4000h からの ROM"));
    }

    public static string RomBasic(string file, int first, int count)
    {
        string b = Path.GetFileNameWithoutExtension(file), x = Path.GetExtension(file).TrimStart('.');
        string fcb = b.PadRight(8).Substring(0, 8) + x.PadRight(3).Substring(0, 3);
        return string.Format("10 CLEAR 200,&H9FFF:BLOAD\"SCCROM.BIN\":POKE &HC003,{0}:POKE &HC004,{1}:F$=\"{2}\":FOR I=1 TO 11:POKE &HC004+I,ASC(MID$(F$,I,1)):NEXT:DEFUSR=&HC000:A=USR(0)\n{3}",
            first, count, fcb, ReturnLine);
    }

    // SCC カートリッジ (64KB = 8KB x 8) に入る ROM か調べ、{最初のブロック, ブロック数, 1 = SCC の MegaROM} を返す
    //  16KB 以下で起動番地が 8000h-BFFFh なら 8000h から (ブロック 2-3)。32KB を超えるのはコナミ SCC 方式の MegaROM だけ
    public static int[] RomLayout(byte[] d)
    {
        if (d.Length == 0) throw new UserError("空のファイルです", "ｶﾗﾉ ﾌｧｲﾙﾃﾞｽ");
        if (d.Length > 65536) throw new UserError(string.Format("SCC カートリッジ (64KB) に入りません ({0}KB)", d.Length / 1024), "SCC ﾆﾊ 64KB ﾏﾃﾞﾃﾞｽ");
        if (d.Length < 4 || d[0] != 'A' || d[1] != 'B') throw new UserError("ROM のヘッダ (AB) がありません", "ROM ﾉ ﾍｯﾀﾞｶﾞ ｱﾘﾏｾﾝ");
        int blocks = (d.Length + 8191) / 8192;
        int init = d[2] | d[3] << 8;
        if (d.Length <= 16384 && init >= 0x8000 && init < 0xC000) return new[] { 2, blocks, 0 };
        if (d.Length <= 32768) return new[] { 0, blocks, 0 };
        // MegaROM: バンク切り替えの書き込み (LD (nnnn),A) の番地で見分ける
        int scc = 0, other = 0;
        for (int i = 0; i + 2 < d.Length; i++)
        {
            if (d[i] != 0x32) continue;
            int a = d[i + 1] | d[i + 2] << 8;
            if (a == 0x5000 || a == 0x9000 || a == 0xB000) scc++;
            else if (a == 0x6000 || a == 0x6800 || a == 0x7800 || a == 0x8000 || a == 0xA000) other++;
        }
        if (scc == 0 || other > scc) throw new UserError("コナミ SCC 方式の MegaROM ではないようです (ほかの方式は SCC カートリッジでは動きません)", "SCC ﾎｳｼｷﾉ ROM ﾃﾞﾊ ｱﾘﾏｾﾝ");
        return new[] { 0, blocks, 1 };
    }

    // ファイルを FDD にコピーする: ESERAMair に置いて、コピーする BASIC (AIRRUN.BAS) を MSX に実行してもらう
    void CopyFile(int seq, Entry e)
    {
        if (e.IsDir || e.IsUp) throw new UserError("フォルダはコピーできません", "ﾌｫﾙﾀﾞﾊ ｺﾋﾟｰ ﾃﾞｷﾏｾﾝ");
        if (AirFdBin == null) throw new UserError("AIRFD.BIN がありません", "ERA Launcher ｦ ｱﾀﾗｼｸｼﾃｸﾀﾞｻｲ");
        string name = Place(seq, e, null, "AIRFD.BIN", AirFdBin);
        string dst = DosName(e.Name, name);
        long size = new FileInfo(e.Full).Length;
        c.PutFile("AIRRUN.BAS", MsxText.Basic(CopyBasic(name, dst, MsxName(e.Name)), "AIRRUN.BAS"));
        Reply(seq, "RUN");
        Say("PC フォルダ: " + e.Name + " を MSX の FDD に " + dst + " としてコピーします (" + (size + 1023) / 1024 + "KB)");
    }

    // ファイルを ESERAMair に置き (キャッシュにあればそのまま)、ESERAMair での名前を返す
    //  check: 送る前に中身を確かめる (だめなら例外)。helper: 一緒に置く道具 (AIRFD.BIN など。なければ置く)
    string Place(int seq, Entry e, Action<byte[]> check, string helper, byte[] helperData)
    {
        var fi = new FileInfo(e.Full);
        if (fi.Length > MaxFile) throw new UserError("大きすぎるファイルです (" + fi.Length / 1024 + "KB)", "ﾌｧｲﾙｶﾞ ｵｵｷｽｷﾞﾏｽ");
        byte[] data = File.ReadAllBytes(e.Full);
        if (check != null) check(data);
        var cache = Cache.Load(c);
        string name = CacheName(cache, e.Full);
        var hit = cache.Find(name);
        bool fresh = hit != null && hit.Path == e.Full && hit.Size == fi.Length && hit.Mtime == fi.LastWriteTimeUtc.Ticks && c.FileSize(name) == fi.Length;
        bool needFd = helper != null && !(c.GetFile(helper) ?? new byte[0]).SequenceEqual(helperData);   // 古い版なら置き直す
        if (!fresh || needFd)
        {
            long bytes = (fresh ? 0 : data.Length) + (needFd ? helperData.Length : 0);
            if (!fresh) MakeRoom(cache, name, data.Length + 2048);
            int secs = (int)Math.Ceiling(GraceMs / 1000.0 + bytes / bytesPerSec * 1.5) + 2;
            Reply(seq, "WAIT " + secs);
            Say(string.Format("PC フォルダ: {0} を送ります ({1}KB、MSX は {2} 秒待ちます)", fresh ? helper : e.Name, (bytes + 1023) / 1024, secs));
            Thread.Sleep(GraceMs);
            if (needFd) c.PutFile(helper, helperData);
            if (!fresh)
            {
                var sw = Stopwatch.StartNew();
                c.PutFile(name, data);
                if (data.Length >= 8192 && sw.ElapsedMilliseconds > 0)
                    bytesPerSec = Math.Max(4000, Math.Min(200000, data.Length * 1000.0 / sw.ElapsedMilliseconds));
                cache.Set(new CacheEntry { Name = name, Path = e.Full, Size = fi.Length, Mtime = fi.LastWriteTimeUtc.Ticks });
            }
        }
        else Say("PC フォルダ: " + e.Name + " は ESERAMair にあるので、送らずに使います");
        cache.Touch(name);
        cache.Save(c);
        return name;
    }

    // FDD でのファイル名 (8.3)。元の名前から MSX で使える文字だけを残す。何も残らなければ ESERAMair での名前
    public static string DosName(string original, string fallback)
    {
        string n = MsxName(original).ToUpperInvariant();
        Func<string, int, string> clean = (s, max) => new string(s.Where(ch => ch < 0x80 ? Name83.IsMatch(ch.ToString()) : ch >= 0xFF66 && ch <= 0xFF9F).Take(max).ToArray());
        int dot = n.LastIndexOf('.');
        string b = clean(dot < 0 ? n : n.Substring(0, dot), 8), x = dot < 0 ? "" : clean(n.Substring(dot + 1), 3);
        if (b.Length == 0) return fallback;
        return x.Length > 0 ? b + "." + x : b;
    }

    // FDD にコピーする BASIC。FDD のドライブは AIRFD.BIN で調べる。ランダムファイルで 128 バイトずつ、端数は 1 バイトずつ写す
    //  (MSX-DOS 1 の Disk BASIC には COPY がないため)。終わったらメモリを戻してファイラーに戻る
    static string CopyBasic(string src, string dst, string shown)
    {
        shown = shown.Replace("\"", "'");
        if (shown.Length > 38) shown = shown.Substring(0, 38);
        var l = new List<string> {
            "10 CLEAR 300,&HBFFF:MAXFILES=2:SCREEN 0:WIDTH 40:COLOR 15,4,7:KEY OFF:CLS",
            "20 S$=\"" + src + "\":T$=\"" + dst + "\":PRINT \"FDD ﾆ ｺﾋﾟｰｼﾃｲﾏｽ\":PRINT:PRINT \"" + shown + "\"",
            "30 ON ERROR GOTO 900:PH=0:BLOAD \"AIRFD.BIN\",R:D=PEEK(&HC003):IF D>7 THEN M$=\"FDD ｶﾞ ﾐﾂｶﾘﾏｾﾝ\":GOTO 950",
            "40 T$=CHR$(65+D)+\":\"+T$:PRINT \"-> \";T$",
            "50 PH=1:OPEN T$ FOR INPUT AS #2:CLOSE #2:PH=0:PRINT:PRINT \"ｵﾅｼﾞ ﾅﾏｴﾉ ﾌｧｲﾙｶﾞ FDD ﾆ ｱﾘﾏｽ\":PRINT \"ｳﾜｶﾞｷ ｼﾏｽｶ? (Y/N)\"",
            "60 K$=INPUT$(1):IF K$=\"Y\" OR K$=\"y\" THEN KILL T$ ELSE M$=\"ﾔﾒﾏｼﾀ\":GOTO 950",
            "70 PH=0:OPEN S$ AS #1 LEN=128:FIELD #1,128 AS A$:OPEN T$ AS #2 LEN=128:FIELD #2,128 AS B$",
            "80 L!=LOF(1):N!=INT(L!/128):FOR I!=1 TO N!:GET #1,I!:LSET B$=A$:PUT #2,I!:IF I! MOD 16=0 THEN LOCATE 0,6:PRINT INT(I!*12800/L!);\"%\"",
            "90 NEXT:CLOSE:R=L!-N!*128:IF R=0 GOTO 120",
            "100 OPEN S$ AS #1 LEN=1:FIELD #1,1 AS A$:OPEN T$ AS #2 LEN=1:FIELD #2,1 AS B$",
            "110 FOR I=1 TO R:K!=N!*128+I:GET #1,K!:LSET B$=A$:PUT #2,K!:NEXT:CLOSE",
            "120 LOCATE 0,6:PRINT \"100 %\":M$=\"ｺﾋﾟｰ ｼﾏｼﾀ\":GOTO 950",
            "900 E=ERR:IF PH=1 AND E=53 THEN RESUME 70",
            "910 M$=\"ｺﾋﾟｰ ﾃﾞｷﾏｾﾝ (ｴﾗｰ\"+STR$(E)+\")\":IF E=66 OR E=67 THEN M$=\"FDD ﾉ ｱｷｶﾞ ﾀﾘﾏｾﾝ\"",
            "920 IF E=68 THEN M$=\"FDD ｶﾞ ｶｷｺﾐ ｷﾝｼﾃﾞｽ\" ELSE IF E=70 THEN M$=\"FDD ﾆ ﾃﾞｨｽｸｶﾞ ﾊｲｯﾃｲﾏｾﾝ\"",
            "930 RESUME 950",
            "950 ON ERROR GOTO 0:CLOSE:PRINT:PRINT M$:PRINT:PRINT \"ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾓﾄﾞﾘﾏｽ\":K$=INPUT$(1):MAXFILES=1",
            "960 ON ERROR GOTO 970:OPEN \"AIRDESK.MEM\" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN \"AIRPC.BAS\"",
            "970 RUN \"AIRPC.BAS\"",
        };
        return string.Join("\n", l);
    }

    // BIN: ヘッダ (FE, 始め, 終わり, 実行) を見て、メモリの上限を下げてから BLOAD する。終わったらファイラーに戻る
    public const string ReturnLine = "20 ON ERROR GOTO 30:OPEN \"AIRDESK.MEM\" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN \"AIRPC.BAS\"\n30 RUN \"AIRPC.BAS\"";
    string BinBoot(byte[] d, string name)
    {
        if (d.Length < 7 || d[0] != 0xFE) throw new UserError("BLOAD の形式ではありません", "BLOAD ﾉ ｹｲｼｷﾃﾞﾊ ｱﾘﾏｾﾝ");
        int start = d[1] | d[2] << 8, end = d[3] | d[4] << 8;
        if (end < start) throw new UserError("BIN のヘッダがおかしいです", "BIN ﾉ ﾍｯﾀﾞｶﾞ ｵｶｼｲﾃﾞｽ");
        if (start < 0x8800) throw new UserError(string.Format("読み込む番地 ({0:X4}h) が低すぎて、BASIC からは起動できません", start), "ﾖﾐｺﾑ ﾊﾞﾝﾁｶﾞ ﾋｸｽｷﾞﾏｽ");
        int top = MemTop();
        if (top > 0 && end >= top) throw new UserError(string.Format("読み込む範囲 ({0:X4}h-{1:X4}h) がメモリの上限 ({2:X4}h) を超えます", start, end, top), "ﾒﾓﾘﾆ ﾊｲﾘﾏｾﾝ");
        return string.Format("10 CLEAR 200,&H{0:X4}:BLOAD\"{1}\",R\n{2}", start - 1, name, ReturnLine);
    }

    // 電源 ON のときのメモリの上限 (AUTOEXEC.BAS が AIRDESK.MEM に書く)。わからなければ 0
    int MemTop()
    {
        var b = c.GetFile("AIRDESK.MEM");
        double v;
        return b != null && double.TryParse(Encoding.ASCII.GetString(b).Trim('\x1A', ' ', '\r', '\n'), out v) ? (int)v : 0;
    }

    // DSK: MSX にファイラーから FDD リンクを起動してもらい、FDD に書き込む
    void WriteFdd(int seq, Entry e)
    {
        var fi = new FileInfo(e.Full);
        if (fi.Length % 512 != 0 || fi.Length == 0 || fi.Length > 1440 * 512) throw new UserError("DSK の大きさがおかしいです (" + fi.Length + " バイト)", "DSK ﾉ ｵｵｷｻｶﾞ ｵｶｼｲﾃﾞｽ");
        byte[] dsk = File.ReadAllBytes(e.Full);
        if (c.FileSize("FDDLINK.BIN") == 0) throw new UserError("ランチャーに FDD リンクがありません", "FDD ﾘﾝｸｶﾞ ｱﾘﾏｾﾝ");
        c.DeleteFile("DCPY.STS");
        c.PutFile("AIRRUN.BAS", MsxText.Basic("10 CLEAR 200,&H8FFF:BLOAD\"FDDLINK.BIN\",R\n" + ReturnLine, "AIRRUN.BAS"));
        Reply(seq, "FDD");
        Say("PC フォルダ: " + e.Name + " を FDD に書き込みます (MSX の画面で RET を押してください)");
        var link = new FddLink(c) { AutoStart = false, AwaitStart = true };
        if (PrepareFdd != null) PrepareFdd(link);
        link.Write(dsk);
        link.Quit();          // 書けたら FDD リンクを終わらせて、ファイラーに戻す (失敗したときは MSX にエラーを出したままにする)
        Say("PC フォルダ: " + e.Name + " を FDD に書き込みました");
    }

    // ---------------------------------------------------------------- キャッシュ
    public class CacheEntry
    {
        public string Name, Path;
        public long Size, Mtime, Used;
    }

    public class Cache
    {
        public const string FileName = "AIRFS.CAC";
        public List<CacheEntry> Items = new List<CacheEntry>();

        public static Cache Load(EseramClient c)
        {
            var k = new Cache();
            var b = c.GetFile(FileName);
            if (b == null) return k;
            foreach (var line in Encoding.UTF8.GetString(b).Split('\n'))
            {
                var p = line.TrimEnd('\r').Split('\t');
                long size, mtime, used;
                if (p.Length == 5 && long.TryParse(p[1], out size) && long.TryParse(p[2], out mtime) && long.TryParse(p[3], out used))
                    k.Items.Add(new CacheEntry { Name = p[0], Size = size, Mtime = mtime, Used = used, Path = p[4] });
            }
            return k;
        }

        public void Save(EseramClient c)
        {
            c.PutFile(FileName, Encoding.UTF8.GetBytes(string.Join("\n", Items.Select(i => i.Name + "\t" + i.Size + "\t" + i.Mtime + "\t" + i.Used + "\t" + i.Path)) + "\n"));
        }

        public CacheEntry Find(string name) { return Items.FirstOrDefault(i => i.Name == name); }
        public CacheEntry FindPath(string path) { return Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)); }
        public void Set(CacheEntry e) { Items.RemoveAll(i => i.Name == e.Name); Items.Add(e); }
        public void Touch(string name) { var e = Find(name); if (e != null) e.Used = DateTime.UtcNow.Ticks; }
    }

    static readonly Regex Name83 = new Regex(@"^[A-Z0-9_\-!#$%&'()@^`{}~]{1,8}(\.[A-Z0-9_\-!#$%&'()@^`{}~]{1,3})?$");
    static readonly string[] ReservedPrefix = { "AUTOEXEC.", "AIRDESK.", "AIRFS.", "AIRPC.", "AIRRUN.", "AIRFD.", "SCCROM.", "COMMAND.", "MSXDOS.", "NEXTOR." };

    // ESERAMair での名前: 元の名前が MSX の 8.3 で使えて、ほかのファイルとぶつからなければそのまま
    //  (BASIC のゲームがほかのファイルを元の名前で読むことがあるため)。だめなら AFxxxxxx.拡張子
    string CacheName(Cache cache, string full)
    {
        var same = cache.FindPath(full);
        if (same != null) return same.Name;
        string n = Path.GetFileName(full).ToUpperInvariant();
        bool ok = Name83.IsMatch(n) && !ReservedPrefix.Any(p => n.StartsWith(p)) && !n.EndsWith(".APP");
        if (ok)
        {
            var e = cache.Find(n);
            if (e != null) return n;                        // キャッシュの別のファイル: 置き換える
            if (c.FileSize(n) == 0) return n;               // ESERAMair にない
        }
        string ext = Path.GetExtension(n).TrimStart('.');
        ext = new string(ext.Where(ch => Name83.IsMatch(ch.ToString())).Take(3).ToArray());
        uint h = 2166136261;
        foreach (char ch in full.ToUpperInvariant()) { h ^= ch; h *= 16777619; }
        return "AF" + (h & 0xFFFFFF).ToString("X6") + (ext.Length > 0 ? "." + ext : "");
    }

    // 空きが need バイトになるまで、使っていない順にキャッシュのファイルを消す (keep は消さない)
    void MakeRoom(Cache cache, string keep, long need)
    {
        long free = c.FreeSpace();
        var k = cache.Find(keep);
        if (k != null) free += c.FileSize(keep);            // 上書きするので、その分は空く
        foreach (var e in cache.Items.Where(i => i.Name != keep).OrderBy(i => i.Used).ToList())
        {
            if (free >= need + 8192) break;
            long sz = c.FileSize(e.Name);
            c.DeleteFile(e.Name);
            cache.Items.Remove(e);
            free += sz;
            Say("PC フォルダ: 空きを作るため、キャッシュの " + e.Name + " を消しました");
        }
        cache.Save(c);
        if (free < need + 8192) throw new UserError(string.Format("ESERAMair の空きが足りません (必要 約 {0}KB)", need / 1024), "ESERAMair ﾉ ｱｷｶﾞ ﾀﾘﾏｾﾝ");
    }
}

// ---------------------------------------------------------------- ESERAMair の中身
//  ルートのファイルを、何のためのファイルかで分けて見せる (Windows アプリの「ESERAMair」タブ)
public class EseramFile
{
    public string Name, Use, Detail;
    public long Size;
    public bool System;         // ERA Launcher が動くのに要るファイル (消させない)
    public bool Cached;         // PC フォルダから送って保管しているファイル (消してもよい。次に使うとき送り直す)
    public string AppId;        // アプリのファイル (消すとそのアプリが動かなくなる)
}

public static class EseramContents
{
    public const string UseAirDesk = "ERA Launcher", UsePc = "PC フォルダの保管", UseOther = "その他";

    static readonly Dictionary<string, string> SystemFiles = new Dictionary<string, string>
    {
        { "AUTOEXEC.BAS", "起動時に動く (ランチャーを呼ぶ)" },
        { "AUTOEXEC.BAK", "元の AUTOEXEC.BAS の控え" },
        { "AIRDESK.BAS", "ランチャーの入口" },
        { "AIRDESK.BIN", "ランチャー本体 (マシン語)" },
        { Catalog.FileName, "ランチャーのアプリ一覧" },
        { "AIRDESK.MEM", "ランチャーの設定" },
        { "AIRDESK.REQ", "PC とのやりとり" },
        { "AIRDESK.STS", "PC とのやりとり" },
        { "AIRPC.BAS", "PC フォルダ (ファイラー)" },
        { "AIRPC.APP", "PC フォルダの起動ファイル" },
        { "AIRRUN.BAS", "PC フォルダから起動・コピーするとき使う" },
        { "AIRFD.BIN", "FDD のドライブを調べる" },
        { "SCCROM.BIN", "ROM を SCC カートリッジで起動する" },
        { "AIRFS.REQ", "PC フォルダとのやりとり" },
        { "AIRFS.STS", "PC フォルダとのやりとり" },
        { "AIRFS.LST", "PC フォルダの一覧" },
        { PcShare.Cache.FileName, "PC フォルダの保管の目録" },
    };

    public static List<EseramFile> Classify(IEnumerable<KeyValuePair<string, long>> files, Catalog cat, PcShare.Cache cache)
    {
        var apps = new List<ShelfApp>(cat != null ? cat.Apps : new List<ShelfApp>());
        if (!apps.Any(a => a.Id == "FDDLINK")) apps.Add(new ShelfApp { Id = "FDDLINK", Title = "FDD リンク (一覧には出さない)" });
        var list = new List<EseramFile>();
        foreach (var f in files)
        {
            string n = f.Key.ToUpperInvariant();
            var e = new EseramFile { Name = f.Key, Size = f.Value };
            string d;
            var hit = cache != null ? cache.Find(n) : null;
            var app = apps.Where(a => a.Id != AppDef.PcFolderId)
                          .FirstOrDefault(a => Path.GetFileNameWithoutExtension(n) == a.Id || n.StartsWith(a.Id));
            bool dcpy = n.StartsWith("DCPY.");                // FDD リンクと PC のやりとり
            if (dcpy) app = apps.First(a => a.Id == "FDDLINK");
            if (SystemFiles.TryGetValue(n, out d)) { e.Use = UseAirDesk; e.Detail = d; e.System = true; }
            else if (hit != null) { e.Use = UsePc; e.Detail = hit.Path; e.Cached = true; }
            else if (app != null)
            {
                e.Use = "アプリ: " + app.Title;
                e.Detail = n == app.Id + ".APP" ? "ランチャーから起動するファイル" : dcpy ? "PC とのやりとり" : "アプリのファイル";
                e.AppId = app.Id;
            }
            else { e.Use = UseOther; e.Detail = ""; }
            list.Add(e);
        }
        return list.OrderBy(x => x.System ? 0 : x.AppId != null ? 1 : x.Cached ? 2 : 3).ThenBy(x => x.Use).ThenBy(x => x.Name).ToList();
    }

    public static List<EseramFile> Read(EseramClient c, out long total, out long free)
    {
        var size = c.DiskSize();
        total = size[0]; free = size[1];
        Catalog cat = null;
        try { cat = new Shelf(c).Read(); } catch { }
        return Classify(c.ListFiles(), cat, PcShare.Cache.Load(c));
    }

    // 消す (ERA Launcher のファイルは断る)。PC フォルダの保管なら目録からも外す
    public static void Delete(EseramClient c, IList<EseramFile> files)
    {
        if (files.Any(f => f.System)) throw new Exception("ERA Launcher が使うファイルは消せません: " + string.Join(", ", files.Where(f => f.System).Select(f => f.Name)));
        foreach (var f in files) c.DeleteFile(f.Name);
        if (files.Any(f => f.Cached))
        {
            var cache = PcShare.Cache.Load(c);
            cache.Items.RemoveAll(i => files.Any(f => f.Cached && string.Equals(f.Name, i.Name, StringComparison.OrdinalIgnoreCase)));
            cache.Save(c);
        }
    }
}
