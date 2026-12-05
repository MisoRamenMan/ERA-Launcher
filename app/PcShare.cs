// PC のフォルダを MSX のファイラー (AIRPC.BAS) に見せる。ESERAMair はキャッシュとして使う。
//
//  MSX -> PC: AIRFS.REQ "AIRFS <seq> LIST <ページ|-1>" (-1 = 今のページ) / "OPEN <番号>" / "UP"
//  PC -> MSX: AIRFS.STS "AIRFS <seq> LIST"        AIRFS.LST に一覧を書いた
//                       "AIRFS <seq> WAIT <秒>"   これからファイルを書き込むので、その秒数ディスクに触らずに待つ
//                       "AIRFS <seq> RUN"         AIRRUN.BAS を用意した (RUN"AIRRUN.BAS" で起動)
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
    public int PageSize = 18;
    public int GraceMs = 2000;              // WAIT を返してから書き始めるまで (MSX が WAIT を読んで待ちに入るまで)
    public int PollMs = 1000;
    public long MaxFile = 600 * 1024;
    public Action<string> Log;
    public Action<FddLink> PrepareFdd;      // DSK を FDD に書くときの FddLink の設定 (進み具合の表示など)
    double bytesPerSec = 16000;             // ESERAMair への書き込みの速さ (書くたびに測り直す)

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
        if (!Directory.Exists(Root)) throw new UserError("共有するフォルダが見つかりません: " + Root, "PC ﾉ ﾌｫﾙﾀﾞｶﾞ ﾐﾂｶﾘﾏｾﾝ");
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
            case "OPEN":
                var list = Entries();
                if (!int.TryParse(arg, out n) || n < 0 || n >= list.Count) throw new UserError("一覧にない番号です: " + arg, "ｲﾁﾗﾝｶﾞ ﾌﾙｲﾖｳﾃﾞｽ");
                Open(seq, list[n]);
                break;
            default:
                throw new UserError("知らない依頼です: " + cmd, "AirDesk ｦ ｱﾀﾗｼｸｼﾃｸﾀﾞｻｲ");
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

    public List<Entry> Entries()
    {
        string dir = Path.Combine(Root, cur);
        var list = new List<Entry>();
        if (cur.Length > 0) list.Add(new Entry { Name = "..", IsUp = true, Kind = 'U' });
        var di = new DirectoryInfo(dir);
        Func<FileSystemInfo, bool> visible = f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        list.AddRange(di.GetDirectories().Where(visible).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new Entry { Name = d.Name, Full = d.FullName, IsDir = true, Kind = 'D' }));
        list.AddRange(di.GetFiles().Where(visible).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Entry { Name = f.Name, Full = f.FullName, Kind = KindOf(f.Name) }));
        return list;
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
            string name = MsxName(e.Name);
            if (name.Length > 31) name = name.Substring(0, 30) + "~";
            sb.Append(e.Kind).Append(name).Append("\r\n");
        }
        c.PutFile("AIRFS.LST", MsxText.Bytes(sb.ToString(), "AIRFS.LST"));
    }

    // ---------------------------------------------------------------- 開く
    void Open(int seq, Entry e)
    {
        if (e.IsUp) { GoUp(); WriteList(); Reply(seq, "LIST"); return; }
        if (e.IsDir)
        {
            cur = cur.Length == 0 ? e.Name : Path.Combine(cur, e.Name);
            page = 0;
            WriteList();
            Reply(seq, "LIST");
            return;
        }
        switch (e.Kind)
        {
            case 'B': case 'N': RunFile(seq, e); break;
            case 'K': WriteFdd(seq, e); break;
            case 'R': throw new UserError("ROM の起動にはまだ対応していません: " + e.Name, "ROM ﾊ ﾏﾀﾞ ｷﾄﾞｳ ﾃﾞｷﾏｾﾝ");
            default: throw new UserError("起動できない種類のファイルです: " + e.Name, "ｺﾉ ﾌｧｲﾙﾊ ｷﾄﾞｳ ﾃﾞｷﾏｾﾝ");
        }
    }

    // BAS / BIN を ESERAMair に置き (キャッシュにあればそのまま)、起動用の AIRRUN.BAS を書く
    void RunFile(int seq, Entry e)
    {
        var fi = new FileInfo(e.Full);
        if (fi.Length > MaxFile) throw new UserError("大きすぎるファイルです (" + fi.Length / 1024 + "KB)", "ﾌｧｲﾙｶﾞ ｵｵｷｽｷﾞﾏｽ");
        byte[] data = File.ReadAllBytes(e.Full);
        var cache = Cache.Load(c);
        string name = CacheName(cache, e.Full);
        string boot;
        if (e.Kind == 'N') boot = BinBoot(data, name);
        else boot = "10 RUN \"" + name + "\"";

        var hit = cache.Find(name);
        bool fresh = hit != null && hit.Path == e.Full && hit.Size == fi.Length && hit.Mtime == fi.LastWriteTimeUtc.Ticks && c.FileSize(name) == fi.Length;
        if (!fresh)
        {
            MakeRoom(cache, name, data.Length + 2048);
            int secs = (int)Math.Ceiling(GraceMs / 1000.0 + data.Length / bytesPerSec * 1.5) + 2;
            Reply(seq, "WAIT " + secs);
            Say(string.Format("PC フォルダ: {0} を送ります ({1}KB、MSX は {2} 秒待ちます)", e.Name, (data.Length + 1023) / 1024, secs));
            Thread.Sleep(GraceMs);
            var sw = Stopwatch.StartNew();
            c.PutFile(name, data);
            if (data.Length >= 8192 && sw.ElapsedMilliseconds > 0)
                bytesPerSec = Math.Max(4000, Math.Min(200000, data.Length * 1000.0 / sw.ElapsedMilliseconds));
            cache.Set(new CacheEntry { Name = name, Path = e.Full, Size = fi.Length, Mtime = fi.LastWriteTimeUtc.Ticks });
        }
        else Say("PC フォルダ: " + e.Name + " は ESERAMair にあるので、そのまま起動します");
        cache.Touch(name);
        cache.Save(c);
        c.PutFile("AIRRUN.BAS", MsxText.Basic(boot, "AIRRUN.BAS"));
        Reply(seq, "RUN");
        Say("PC フォルダ: " + e.Name + " を MSX で起動します (" + name + ")");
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
    static readonly string[] ReservedPrefix = { "AUTOEXEC.", "AIRDESK.", "AIRFS.", "AIRPC.", "AIRRUN.", "COMMAND.", "MSXDOS.", "NEXTOR." };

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
