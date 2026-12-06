// ERA Launcher の中身 (画面なし): ESERAMair の REST API、ランチャー、FDD リンク
//  airdesk.ps1 と同じ動き。画面 (MainForm.cs) とテスト (tests\CoreTest.cs) から使う。
//  C# 5 (.NET Framework 4.x 付属の csc) で書く。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

public class EseramResponse
{
    public int Status;
    public byte[] Bytes;
    public string Text { get { return Encoding.UTF8.GetString(Bytes); } }
    public bool Ok { get { return Status >= 200 && Status < 300; } }
}

// つながらない・途中で切れた (やり直せば直るかもしれない)
public class EseramTransientException : Exception
{
    public bool NoResponse;
    public EseramTransientException(string message, bool noResponse) : base(message) { NoResponse = noResponse; }
}

// ---------------------------------------------------------------- ESERAMair REST API
public class EseramClient
{
    public string BaseUrl;
    public int TimeoutMs = 20000;

    static EseramClient()
    {
        ServicePointManager.Expect100Continue = false;   // Pico の簡易サーバー向け
    }

    // "192.168.1.50" / "192.168.1.50:8080" / "http://eseram.local:8080/" のどれでも可
    public EseramClient(string host)
    {
        string h = (host ?? "").Trim();
        if (h.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) h = h.Substring(7);
        h = h.TrimEnd('/');
        if (h.Length == 0) throw new Exception("ESERAMair のアドレスを入力してください");
        if (h.IndexOf(':') < 0) h += ":8080";
        BaseUrl = "http://" + h;
    }

    // ESERAMair は同時に 1 つの要求しか受け付けないので、このアプリの中で順番にする
    //  (PC フォルダの共有が裏で動いている間も、ほかの操作ができるように)
    static readonly object Gate = new object();

    //  大きなファイルを書いた直後などは 503 (忙しい) が返るので、少し待ってやり直す (30 秒まで)
    //  ESERAMair の Wi-Fi は不安定なときがあり、つながらない・途中で切れる (届いた中身が
    //  Content-Length より短い) ことがある。どちらも少し待って最初からやり直す (TransientTries 回まで)。
    //  切れた中身をそのまま使うと、空や途中までのファイルを正しいものとして扱ってしまうため。
    public int BusyRetryMs = 1000;
    public int TransientTries = 5;
    public int TransientRetryMs = 1500;
    //  1 回の要求にかかる時間の目安 (ミリ秒、だんだん新しい値に寄せる)。Wi-Fi が遅いかどうかの判断に使う
    public double AvgRequestMs = 300;
    public EseramResponse Request(string method, string path, byte[] body)
    {
        int busy = 0, broken = 0;
        while (true)
        {
            EseramResponse r;
            try
            {
                var sw = Stopwatch.StartNew();
                lock (Gate) r = RequestCore(method, path, body);
                AvgRequestMs = AvgRequestMs * 0.7 + sw.ElapsedMilliseconds * 0.3;
            }
            catch (EseramTransientException ex)
            {
                AvgRequestMs = AvgRequestMs * 0.7 + TimeoutMs * 0.3;     // 切れた = 遅い
                if (++broken >= (ex.NoResponse ? 3 : TransientTries)) throw new Exception(ex.Message + (ex.NoResponse
                    ? "。続くときは ESERAMair の Pico が止まっている可能性があるので、MSX の電源を入れ直してください (MSX のリセットでは Pico は再起動しません)。"
                    : string.Format("。{0} 回やり直しても同じでした。ESERAMair の Wi-Fi が不安定です (ルーターとの距離や電波の混雑を確かめてください)。", TransientTries)));
                Thread.Sleep(TransientRetryMs);
                continue;
            }
            if (r.Status != 503 || busy++ >= 30) return r;
            Thread.Sleep(BusyRetryMs);
        }
    }

    EseramResponse RequestCore(string method, string path, byte[] body)
    {
        var req =(HttpWebRequest)WebRequest.Create(BaseUrl + path);
        req.Method = method;
        req.Timeout = TimeoutMs;
        req.ReadWriteTimeout = TimeoutMs;
        req.KeepAlive = false;          // 同時に 1 リクエストしか受け付けないため
        HttpWebResponse res;
        try
        {
            if (body != null)
            {
                req.ContentType = "application/octet-stream";
                req.ContentLength = body.Length;
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            }
            else if (method != "GET")
            {
                req.ContentLength = 0;
            }
            res = (HttpWebResponse)req.GetResponse();
        }
        catch (WebException ex)
        {
            res = ex.Response as HttpWebResponse;
            if (res == null)
                throw new EseramTransientException(BaseUrl + " が応答しません (" + ex.Message + ")", true);
        }
        catch (IOException ex)           // 送っている途中で切れた
        {
            throw new EseramTransientException(BaseUrl + " との通信が途中で切れました (" + ex.Message + ")", true);
        }
        using (res)
        using (var ms = new MemoryStream())
        {
            long want = res.ContentLength;   // 分からない (chunked) ときは -1
            try { res.GetResponseStream().CopyTo(ms); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is WebException)) throw;
                throw new EseramTransientException(string.Format("{0} {1} の応答が途中で切れました ({2} / {3} バイト)",
                    method, path, ms.Length, want < 0 ? "?" : want.ToString()), false);
            }
            if (want >= 0 && ms.Length != want)
                throw new EseramTransientException(string.Format("{0} {1} の応答が途中で切れました ({2} / {3} バイト)",
                    method, path, ms.Length, want), false);
            return new EseramResponse { Status = (int)res.StatusCode, Bytes = ms.ToArray() };
        }
    }

    //  大きいファイルは、書いた後に ESERAMair 側の大きさを確かめる (送る途中で切れても 200 が返ることに備えて)
    public int VerifyPutBytes = 1024;
    public void PutFile(string name, byte[] data)
    {
        for (int i = 0; ; i++)
        {
            var r = Request("POST", "/fat/files/" + name, data);
            if (!r.Ok) throw new Exception(string.Format("{0} の書き込みに失敗しました (HTTP {1}): {2}", name, r.Status, r.Text));
            if (data.Length < VerifyPutBytes) return;
            long got = FileSize(name);
            if (got == data.Length) return;
            if (i + 1 >= TransientTries)
                throw new Exception(string.Format("{0} を書きましたが、ESERAMair 側の大きさが違います ({1} / {2} バイト)。ESERAMair の Wi-Fi が不安定です。", name, got, data.Length));
            Thread.Sleep(TransientRetryMs);
        }
    }

    public byte[] GetFile(string name)
    {
        var r = Request("GET", "/fat/files/" + name, null);
        if (r.Status == 200) return r.Bytes;
        if (r.Status == 404) return null;
        throw new Exception(string.Format("{0} を読めませんでした (HTTP {1})", name, r.Status));
    }

    public void DeleteFile(string name) { Request("DELETE", "/fat/files/" + name, null); }

    // ファイルの大きさ (なければ 0)
    public long FileSize(string name)
    {
        var r = Request("GET", "/fat/files/" + name + "?stat=true", null);
        if (r.Status != 200) return 0;
        var d = new JavaScriptSerializer().DeserializeObject(r.Text) as Dictionary<string, object>;
        return (d != null && d.ContainsKey("size")) ? Convert.ToInt64(d["size"]) : 0;
    }

    // 依頼ファイル ("<magic> <seq> ...") の次の番号
    public int NextSeq(string file, string magic)
    {
        var b = GetFile(file);
        Match m;
        return b != null && (m = Regex.Match(Encoding.ASCII.GetString(b), "^" + magic + @" (\d+)")).Success ? int.Parse(m.Groups[1].Value) % 30000 + 1 : 1;
    }

    // ルートのファイル (名前, 大きさ)。フォルダは入れない
    public List<KeyValuePair<string, long>> ListFiles()
    {
        // 一覧は大きさの分からない形 (chunked) で届くので、途中で切れたかどうかは JSON として読めるかで判断し、やり直す
        object[] arr = null;
        for (int i = 0; ; i++)
        {
            var r = Request("GET", "/fat/files", null);
            if (r.Status != 200) throw new Exception("ESERAMair のファイル一覧を読めませんでした (HTTP " + r.Status + ")");
            try { arr = new JavaScriptSerializer().DeserializeObject(r.Text) as object[]; } catch (ArgumentException) { arr = null; }
            if (arr != null) break;
            if (i + 1 >= TransientTries) throw new Exception("ESERAMair のファイル一覧を最後まで読めませんでした (Wi-Fi が不安定です): " + r.Text);
            Thread.Sleep(TransientRetryMs);
        }
        var list = new List<KeyValuePair<string, long>>();
        foreach (var o in arr)
        {
            var d = o as Dictionary<string, object>;
            if (d == null || !d.ContainsKey("name")) continue;
            if (d.ContainsKey("type") && (d["type"] as string) != "file") continue;
            list.Add(new KeyValuePair<string, long>((string)d["name"], d.ContainsKey("size") ? Convert.ToInt64(d["size"]) : 0));
        }
        return list;
    }

    // RAM ディスクの全体と空き (バイト)
    public long[] DiskSize()
    {
        var r = Request("GET", "/fat/status", null);
        if (r.Status != 200) throw new Exception("ESERAMair の状態を読めませんでした (HTTP " + r.Status + ")");
        var d = new JavaScriptSerializer().DeserializeObject(r.Text) as Dictionary<string, object>;
        if (d == null || !d.ContainsKey("free_size") || !d.ContainsKey("total_size")) throw new Exception("ESERAMair の容量がわかりません: " + r.Text);
        return new[] { Convert.ToInt64(d["total_size"]), Convert.ToInt64(d["free_size"]) };
    }

    // RAM ディスクの空き (バイト)
    public long FreeSpace()
    {
        var r = Request("GET", "/fat/status", null);
        if (r.Status != 200) throw new Exception("ESERAMair の状態を読めませんでした (HTTP " + r.Status + ")");
        var d = new JavaScriptSerializer().DeserializeObject(r.Text) as Dictionary<string, object>;
        if (d == null || !d.ContainsKey("free_size")) throw new Exception("ESERAMair の空き容量がわかりません: " + r.Text);
        return Convert.ToInt64(d["free_size"]);
    }
}

// ---------------------------------------------------------------- MSX の文字コード
//  半角カナは Shift_JIS の 1 バイト文字と同じ
public static class MsxText
{
    static readonly Encoding enc = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("?"));

    public static byte[] Bytes(string text, string what)
    {
        byte[] b;
        try { b = enc.GetBytes(text); }
        catch (EncoderFallbackException) { throw new Exception(what + " に MSX で表示できない文字があります: " + text); }
        if (b.Length != text.Length) throw new Exception(what + " に全角文字があります (半角英数・半角カナだけにしてください): " + text);
        return b;
    }

    public static string Decode(byte[] b) { return enc.GetString(b); }

    // BASIC のテキストを MSX 用の ASCII セーブ形式 (CRLF + 末尾 1Ah) にする
    public static byte[] Basic(string text, string what)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        foreach (var l in lines) if (l.Length > 250) throw new Exception(what + " の行が長すぎます: " + l);
        var b = new List<byte>(Bytes(string.Join("\r\n", lines) + "\r\n", what));
        b.Add(0x1A);
        return b.ToArray();
    }
}

// MSX の文字コード (日本の MSX の文字の並び)。Shift_JIS と違い、80h-9Fh・E0h-FDh にひらがなや記号がある
//  20h-7Eh 英数字・記号 / 80h-85h ♠♥♣♦○● / 86h-8Fh をぁぃぅぇぉゃゅょっ / 91h-9Fh あ-そ / A1h-DFh 半角カナ / E0h-FDh た-ん
//  (01h-1Fh の漢字などの図形文字は、ランチャーが罫線・アイコンに置き換えて使うので扱わない)
//  ランチャーの一覧 (AIRDESK.CAT) はこの文字コードで書く。ランチャーは ROM の文字をそのまま描くので、ここにある字はすべて出る
public static class MsxChars
{
    static readonly char[] toChar = new char[256];
    static readonly Dictionary<char, byte> toByte = new Dictionary<char, byte>();
    // 全角で打った字を MSX にある字に直す (カタカナ → 半角カナ、句読点など)
    const string FullKana = "ァアィイゥウェエォオカキクケコサシスセソタチッツテトナニヌネノハヒフヘホマミムメモャヤュユョヨラリルレロワヲンー・「」、。";
    const string HalfKana = "ｧｱｨｲｩｳｪｴｫｵｶｷｸｹｺｻｼｽｾｿﾀﾁｯﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓｬﾔｭﾕｮﾖﾗﾘﾙﾚﾛﾜｦﾝｰ･｢｣､｡";

    static MsxChars()
    {
        for (int i = 0x20; i <= 0x7E; i++) Map((byte)i, (char)i);
        Map(0x80, "♠♥♣♦○●をぁぃぅぇぉゃゅょっ");
        Map(0x91, "あいうえおかきくけこさしすせそ");
        for (int i = 0xA1; i <= 0xDF; i++) Map((byte)i, (char)(0xFF61 + i - 0xA1));
        Map(0xE0, "たちつてとなにぬねのはひふへほまみむめもやゆよらりるれろわん");
        toByte['¥'] = 0x5C;     // 日本の MSX では 5Ch は ¥
    }
    static void Map(byte b, char c) { toChar[b] = c; toByte[c] = b; }
    static void Map(byte first, string s) { for (int i = 0; i < s.Length; i++) Map((byte)(first + i), s[i]); }

    // 打った字を MSX にある字の形にそろえる (全角英数 → 半角、カタカナ → 半角カナ、濁点は ﾞ ﾟ に分ける)。ない字はそのまま残す
    public static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (char c0 in (s ?? "").Normalize(NormalizationForm.FormD))
        {
            char c = c0;
            int k = FullKana.IndexOf(c);
            if (k >= 0) c = HalfKana[k];
            else if (c >= 0xFF01 && c <= 0xFF5E) c = (char)(c - 0xFEE0);
            else if (c == '　') c = ' ';
            else if (c == '゙' || c == '゛') c = 'ﾞ';
            else if (c == '゚' || c == '゜') c = 'ﾟ';
            sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);   // 濁点は ﾞ ﾟ にしたので、ひらがな・カナにはくっつかない
    }

    public static bool Has(char c) { return toByte.ContainsKey(c); }

    public static byte[] Encode(string s, string what)
    {
        var b = new byte[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            byte x;
            if (s[i] == '\r' || s[i] == '\n') x = (byte)s[i];
            else if (!toByte.TryGetValue(s[i], out x)) throw new Exception(what + " に MSX で表示できない文字があります: " + s[i]);
            b[i] = x;
        }
        return b;
    }

    public static string Decode(byte[] b)
    {
        var sb = new StringBuilder(b.Length);
        foreach (byte x in b) sb.Append(x == 13 || x == 10 ? (char)x : toChar[x] != '\0' ? toChar[x] : '?');
        return sb.ToString();
    }
}

// ---------------------------------------------------------------- ランチャー
public class ShelfApp
{
    public string Id, Title;
}

// AIRDESK.CAT: 1 行目 AIRDESK1 / 2 行目 自動起動する ID (空 = しない) / 3 行目 待ち秒数 / 4 行目から "ID,タイトル"
public class Catalog
{
    public const string FileName = "AIRDESK.CAT";
    const string Magic = "AIRDESK1";
    public string Auto = "";
    public int Wait = 3;
    public List<ShelfApp> Apps = new List<ShelfApp>();

    public static Catalog Parse(byte[] b)
    {
        string t = MsxChars.Decode(b.Where(x => x != 0x1A).ToArray());
        var lines = t.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 3 || lines[0] != Magic) throw new Exception(FileName + " の形式が違います");
        var c = new Catalog { Auto = lines[1].Trim() };
        int w; c.Wait = int.TryParse(lines[2].Trim(), out w) ? w : 0;
        for (int i = 3; i < lines.Length; i++)
        {
            int p = lines[i].IndexOf(',');
            if (p > 0) c.Apps.Add(new ShelfApp { Id = lines[i].Substring(0, p), Title = lines[i].Substring(p + 1) });
        }
        return c;
    }

    public byte[] ToBytes()
    {
        var lines = new List<string> { Magic, Auto, Wait.ToString() };
        lines.AddRange(Apps.Select(a => a.Id + "," + a.Title));
        return MsxChars.Encode(string.Join("\r\n", lines) + "\r\n", FileName);   // MSX の文字コード (ひらがなも書ける)
    }

    public ShelfApp Find(string id) { return Apps.FirstOrDefault(a => a.Id == id); }
}

// PC で付けるタイトル。MSX のランチャーは「名前  説明」(空白 2 つで区切る) を、名前 24 文字・説明 34 文字の欄に出す
//  MSX で表示できる字 (MsxChars: 英数字・記号・半角カナ・ひらがな・♠♥♣♦○●) だけ。全角カタカナなどは MsxChars.Normalize で直してから渡す
//  "," は AIRDESK.CAT の区切りなので使えない。濁点 ﾞ ﾟ も 1 文字に数える (MSX の画面でも 1 文字分)
public static class AppTitle
{
    public const int NameMax = 24, DescMax = 34;

    public static string Make(string name, string desc)
    {
        name = Regex.Replace(MsxChars.Normalize(name).Trim(), " {2,}", " ");
        desc = MsxChars.Normalize(desc).Trim();
        if (name.Length == 0) throw new Exception("名前を入れてください");
        if (name.Length > NameMax) throw new Exception("名前は " + NameMax + " 文字までです (濁点も 1 文字に数えます)");
        if (desc.Length > DescMax) throw new Exception("説明は " + DescMax + " 文字までです (濁点も 1 文字に数えます)");
        foreach (var s in new[] { name, desc })
            foreach (char ch in s)
            {
                if (ch == ',') throw new Exception("「,」は使えません");
                if (!MsxChars.Has(ch)) throw new Exception("MSX で表示できない文字があります: " + ch + "\n(英数字・記号・カナ・ひらがな・♠♥♣♦○● が使えます。漢字は使えません)");
            }
        return desc.Length > 0 ? name + "  " + desc : name;
    }

    // MSX のランチャーと同じ分け方 (最初の 2 つ以上の空白で名前と説明に分ける)
    public static void Split(string title, out string name, out string desc)
    {
        var m = Regex.Match(title ?? "", "^(.*?) {2,}(.*)$");
        if (m.Success) { name = m.Groups[1].Value; desc = m.Groups[2].Value.Trim(); }
        else { name = (title ?? "").Trim(); desc = ""; }
    }
}

// ESERAMair に書き込むアプリのファイル (PC のファイルか、アプリに埋め込んだデータ)
public class AppFile
{
    public string Name;
    public string Path;
    public byte[] Data;
    public byte[] Load() { return Data ?? File.ReadAllBytes(Path); }
    public long Length { get { return Data != null ? Data.Length : new FileInfo(Path).Length; } }
}

// アプリ定義 (apps\*.ini と同じ)
public class AppDef
{
    public string Id, Title, Boot, Ini;
    public bool Hidden;                     // ランチャーの一覧には出さない (PC から起動するだけのもの。FDD リンクなど)
    public List<AppFile> Files = new List<AppFile>();

    static readonly string[] Reserved = { "AUTOEXEC.BAS", "AIRDESK.BAS", "AIRDESK.BIN", "AIRDESK.MEM", "AIRDESK.REQ", "AIRDESK.STS", "AIRPC.BAS", "AIRRUN.BAS", "AIRFS.REQ", "AIRFS.STS", "AIRFS.LST", "AIRFS.CAC", Catalog.FileName };

    public static AppDef FromIni(string path)
    {
        if (!File.Exists(path)) throw new Exception(path + " がありません");
        string full = System.IO.Path.GetFullPath(path);
        var d = new Dictionary<string, string>();
        foreach (var l in File.ReadAllLines(full, Encoding.UTF8))
        {
            string t = l.Trim();
            if (t.Length == 0 || t.StartsWith(";") || t.StartsWith("#")) continue;
            int p = t.IndexOf('=');
            if (p > 0) d[t.Substring(0, p).Trim().ToLowerInvariant()] = t.Substring(p + 1).Trim();
        }
        foreach (var k in new[] { "id", "title", "boot" })
            if (!d.ContainsKey(k) || d[k].Length == 0) throw new Exception(path + " に " + k + "= がありません");
        var a = new AppDef { Id = d["id"].ToUpperInvariant(), Title = d["title"], Boot = d["boot"], Ini = full, Hidden = d.ContainsKey("hidden") && d["hidden"] == "1" };
        a.Validate(path);
        string dir = System.IO.Path.GetDirectoryName(full);
        if (d.ContainsKey("dir") && d["dir"].Length > 0) dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, d["dir"]));
        if (d.ContainsKey("files"))
            foreach (var f0 in d["files"].Split(','))
            {
                string f = f0.Trim();
                if (f.Length == 0) continue;
                string fp = System.IO.Path.Combine(dir, f);
                if (!File.Exists(fp)) throw new Exception(fp + " がありません (先にそのアプリをビルドしてください)");
                a.AddFile(System.IO.Path.GetFileName(fp), fp, null);
            }
        return a;
    }

    public void Validate(string where)
    {
        if (!Regex.IsMatch(Id, "^[A-Z0-9_]{1,8}$")) throw new Exception(where + " の id は半角英数字 8 文字以内にしてください: " + Id);
        if (Id == "AIRDESK" || Id == "AUTOEXEC") throw new Exception(where + " の id に " + Id + " は使えません");
        MsxText.Bytes(Title, where + " の title");
    }

    public void AddFile(string name, string path, byte[] data)
    {
        string n = name.ToUpperInvariant();
        if (!Regex.IsMatch(n, @"^[A-Z0-9_\-]{1,8}(\.[A-Z0-9_\-]{1,3})?$")) throw new Exception("MSX のファイル名 (8 文字 + 拡張子 3 文字) にしてください: " + n);
        if (Reserved.Contains(n) || n == Id + ".APP") throw new Exception(n + " は ERA Launcher が使う名前なので書き込めません");
        Files.Add(new AppFile { Name = n, Path = path, Data = data });
    }

    // 起動用の小さな BASIC: アプリを起動し、BASIC に戻ってきたらランチャーに戻る
    public byte[] Launcher() { return MsxText.Basic("10 " + Boot + "\n" + ReturnLine, Id + " の boot"); }

    // アプリから戻るときの行: アプリが CLEAR で下げたメモリの上限を、電源 ON のときの値 (AUTOEXEC.BAS が AIRDESK.MEM に書いておく) に戻してからランチャーを読む
    //  (戻さないと、大きくなったランチャーが入らず Out of memory になる。AIRDESK.MEM が読めなければそのまま戻る)
    public const string ReturnLine = "20 ON ERROR GOTO 30:OPEN \"AIRDESK.MEM\" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN \"AIRDESK.BAS\"\n30 RUN \"AIRDESK.BAS\"";

    // 古い戻り方 (「20 RUN "AIRDESK.BAS"」や、前の版の F349 を使う CLEAR) を ReturnLine に直す。直さなくてよければ null
    //  (AirFrame などほかのアプリが書いた起動ファイルも直す)
    static readonly Regex OldReturn = new Regex("(?m)^20 (CLEAR 200,PEEK\\(&HF349\\)\\+PEEK\\(&HF34A\\)\\*256:)?RUN ?\"AIRDESK\\.BAS\"(?=\\r?$)");
    public static byte[] FixLauncher(byte[] app)
    {
        string t = Encoding.GetEncoding(932).GetString(app);
        if (!OldReturn.IsMatch(t)) return null;
        return Encoding.GetEncoding(932).GetBytes(OldReturn.Replace(t, ReturnLine.Replace("\n", "\r\n")));
    }

    // アプリに埋め込んだ FDD リンク (apps\fddlink.ini と同じ)
    public static AppDef FddLink(byte[] bin)
    {
        var a = new AppDef { Id = "FDDLINK", Title = "FDD ﾘﾝｸ  DSK <-> FDD", Boot = "CLEAR 200,&H8FFF:BLOAD\"FDDLINK.BIN\",R", Ini = "(ERA Launcher に内蔵)", Hidden = true };
        a.AddFile("FDDLINK.BIN", null, bin);
        return a;
    }

    // ファイラー (PC のフォルダを見る。MSX 側は AIRPC.BAS。MSX をセットアップすると一緒に入る)
    public const string PcFolderId = "AIRPC";
    public static AppDef PcFolder()
    {
        return new AppDef { Id = PcFolderId, Title = "PCﾌｫﾙﾀﾞ", Boot = "RUN\"AIRPC.BAS\"", Ini = "(ERA Launcher に内蔵)" };
    }
}

public class Shelf
{
    readonly EseramClient c;
    public Shelf(EseramClient client) { c = client; }

    public Catalog Read()
    {
        var b = c.GetFile(Catalog.FileName);
        return b == null ? null : Catalog.Parse(b);
    }

    public Catalog ReadInstalled()
    {
        var cat = Read();
        if (cat == null) throw new Exception("ランチャーがまだありません。先に「MSX をセットアップ…」を実行してください");
        return cat;
    }

    public void Write(Catalog cat) { c.PutFile(Catalog.FileName, cat.ToBytes()); }

    public static bool IsOurAutoexec(byte[] b) { return b != null && Encoding.ASCII.GetString(b).Contains("AIRDESK"); }

    public bool AutoexecIsOurs() { return IsOurAutoexec(c.GetFile("AUTOEXEC.BAS")); }

    public static string AutoexecHint(byte[] b)
    {
        string t = Encoding.ASCII.GetString(b);
        if (t.Contains("AIRDECK.BIN")) return "AirDeck";
        if (t.Contains("AIRFRAME.BIN")) return "AirFrame";
        if (t.Contains("KEYCHK.BIN")) return "KEYチェッカー";
        return "ほかのプログラム";
    }

    // 今の AUTOEXEC.BAS がほかのもので、AUTOEXEC.BAK がもうあるとき、その説明 (なければ null)。
    // これが null でなければ、force なしの Install は断る
    public string BackupConflict()
    {
        var cur = c.GetFile("AUTOEXEC.BAS");
        if (cur == null || IsOurAutoexec(cur) || c.GetFile("AUTOEXEC.BAK") == null) return null;
        return AutoexecHint(cur);
    }

    // AUTOEXEC.BAS をランチャーにする。戻り値は利用者への説明
    //  airpcBas があれば、ファイラー (AIRPC.BAS) も入れてランチャーの先頭に登録する
    //  airdeskBin: メニュー本体のマシン語 (AIRDESK.BIN)。AIRDESK.BAS はそれを呼ぶ入口
    public string Install(string airdeskBas, string autoexecBas, bool force, string airpcBas = null, byte[] airdeskBin = null)
    {
        string msg = "MSX をセットアップしました (ランチャーを入れました)。";
        var cur = c.GetFile("AUTOEXEC.BAS");
        if (cur != null && !IsOurAutoexec(cur))
        {
            string hint = AutoexecHint(cur);
            if (c.GetFile("AUTOEXEC.BAK") == null)
            {
                c.PutFile("AUTOEXEC.BAK", cur);
                msg += "今の AUTOEXEC.BAS (" + hint + ") は AUTOEXEC.BAK として残しました。";
            }
            else if (!force)
                throw new Exception("今の AUTOEXEC.BAS (" + hint + ") を残そうとしましたが、AUTOEXEC.BAK がすでにあります");
            else msg += "今の AUTOEXEC.BAS (" + hint + ") は残さずに置き換えました。";
        }
        if (airdeskBin != null) c.PutFile("AIRDESK.BIN", airdeskBin);
        c.PutFile("AIRDESK.BAS", MsxText.Basic(airdeskBas, "AIRDESK.BAS"));
        c.PutFile("AUTOEXEC.BAS", MsxText.Basic(autoexecBas, "AUTOEXEC.BAS"));
        var cat = Read();
        if (cat == null) Write(new Catalog());
        else
            // 登録済みのアプリの起動ファイルを、メモリを戻してから戻る形に直す
            foreach (var id in cat.Apps.Select(x => x.Id).Concat(new[] { "FDDLINK" }).Distinct())   // 一覧に出さない FDD リンクも
            {
                var b = c.GetFile(id + ".APP");
                var fixedApp = b == null ? null : AppDef.FixLauncher(b);
                if (fixedApp != null) c.PutFile(id + ".APP", fixedApp);
            }
        if (airpcBas != null) InstallPcFolder(airpcBas);
        return msg;
    }

    // ファイラー (AIRPC.BAS と AIRPC.APP) を書き込み、ランチャーになければ先頭に登録する
    //  PCﾌｫﾙﾀﾞ の画面はランチャー本体 (AIRDESK.BIN と入口の AIRDESK.BAS) にあるので、渡されればそれも書く
    //  (AIRPC.BAS だけ新しくすると、古い AIRDESK.BIN はランチャーの一覧に戻ってしまう)
    public void InstallPcFolder(string airpcBas, byte[] airdeskBin = null, string airdeskBas = null)
    {
        if (airdeskBin != null) c.PutFile("AIRDESK.BIN", airdeskBin);
        if (airdeskBas != null) c.PutFile("AIRDESK.BAS", MsxText.Basic(airdeskBas, "AIRDESK.BAS"));
        var pc = AppDef.PcFolder();
        c.PutFile("AIRPC.BAS", MsxText.Basic(airpcBas, "AIRPC.BAS"));
        c.PutFile(pc.Id + ".APP", pc.Launcher());
        var cat = Read() ?? new Catalog();
        var have = cat.Find(pc.Id);
        if (have == null)
        {
            cat.Apps.Insert(0, new ShelfApp { Id = pc.Id, Title = pc.Title });
            Write(cat);
        }
        else if (have.Title == "PC ﾉ ﾌｫﾙﾀﾞ") { have.Title = pc.Title; Write(cat); }   // 前の版の名前だけ直す (PC で付けたタイトルはそのまま)
    }

    // アプリを登録して、ファイルを書き込む (登録済みなら最新版に書き直す)
    public void Add(IList<AppDef> apps, Action<string> log)
    {
        var cat = ReadInstalled();
        // 空き容量 (容量不足の書き込みでも Pico が止まるので、先に確かめる)
        long need = 0;
        foreach (var a in apps) foreach (var f in a.Files) need += f.Length - c.FileSize(f.Name);
        long free = c.FreeSpace();
        if (need + 4096 > free) throw new Exception(string.Format("ESERAMair の空きが足りません (必要 約 {0}KB / 空き {1}KB)", need / 1024, free / 1024));
        // MSX がランチャーにいるときは、書き込みの間だけ依頼を見に行くのを止めてもらう (答えがなければそのまま書く)
        long bytes = apps.Sum(a => a.Files.Sum(f => f.Length));
        if (bytes > 8192 && new LauncherLink(c).Hold((int)(bytes / 16000) + 10) && log != null) log("  (MSX のランチャーに、書き込みの間だけ待ってもらいます)");
        foreach (var a in apps)
        {
            if (log != null) log(a.Id + ": " + a.Title);
            foreach (var f in a.Files)
            {
                var data = f.Load();
                c.PutFile(f.Name, data);
                if (log != null) log("  書き込みました: " + f.Name + " (" + data.Length + " バイト)");
            }
            c.PutFile(a.Id + ".APP", a.Launcher());
            var e = cat.Find(a.Id);
            if (a.Hidden) { if (e != null) { cat.Apps.Remove(e); if (cat.Auto == a.Id) cat.Auto = ""; } }
            else if (e != null) e.Title = a.Title; else cat.Apps.Add(new ShelfApp { Id = a.Id, Title = a.Title });
        }
        Write(cat);
    }

    // タイトルを変える (PC で付けたタイトル。AppTitle.Make で作ったもの)
    public void SetTitle(string id, string title)
    {
        title = MsxChars.Normalize(title);
        MsxChars.Encode(title, "タイトル");
        var cat = ReadInstalled();
        var e = cat.Find(id);
        if (e == null) throw new Exception(id + " はランチャーにありません");
        e.Title = title;
        Write(cat);
    }

    public void Remove(string id)
    {
        var cat = ReadInstalled();
        var e = cat.Find(id);
        if (e == null) throw new Exception(id + " はランチャーにありません");
        cat.Apps.Remove(e);
        if (cat.Auto == id) cat.Auto = "";
        c.DeleteFile(id + ".APP");
        Write(cat);
    }

    // id = "" で自動起動しない
    public void SetAuto(string id, int wait)
    {
        if (wait < 0 || wait > 30) throw new Exception("待ち時間は 0〜30 秒にしてください");
        var cat = ReadInstalled();
        if (id.Length > 0 && cat.Find(id) == null) throw new Exception(id + " はランチャーにありません");
        cat.Auto = id;
        cat.Wait = wait;
        Write(cat);
    }

    // ランチャーにあるのに起動ファイル (<ID>.APP) がないアプリ
    public bool HasLauncher(string id) { return c.FileSize(id + ".APP") > 0; }
}

// ---------------------------------------------------------------- FDD リンク (MSX 側は FDDLINK.BIN)
//  PC -> MSX: DCPY.REQ "FDDLINK <seq> INFO | WRITE <k> <first> <count> <total> | READ <k> <first> <count> | FORMAT <n>"
//  MSX -> PC: DCPY.STS "FDDLINK <seq> DONE | INFO <total> <media> | CHOICES <選択肢 (改行は |)> | BUSY CONFIRM | ABORT | ERR <理由> ..."
//  DSK は DCPY.DAT で 288 セクタ (144KB) ずつやり取りする (ESERAMair の空きに 720KB を置かなくて済むように)
public class FddLink
{
    public const int ChunkSec = 288;
    readonly EseramClient c;
    public int PollMs = 2000;
    public Action<string> Log;              // 進み具合の文
    public Action Confirm;                  // MSX の画面で確認を待っているとき (1 回だけ呼ぶ)
    public Action<int, int> Progress;       // (済んだセクタ, 全部)
    int seq;

    public FddLink(EseramClient client) { c = client; }

    void Say(string s) { if (Log != null) Log(s); }

    public bool AutoStart = true;           // FDD リンクが動いていなければ、MSX のランチャーから起動する
    public bool AwaitStart;                 // MSX 側 (ファイラー) が FDD リンクを起動するので、READY を待つだけ
    bool running;                           // 動いているのを確かめた

    void StartSeq() { seq = c.NextSeq("DCPY.REQ", "FDDLINK"); }
    void NextSeq() { seq = seq % 30000 + 1; }

    // 依頼を書いて、同じ番号の返事が来るまで待つ。返事 (DONE などの部分) を返す
    string Call(string request, int firstTimeoutSec, int timeoutSec)
    {
        string r = TryCall(request, firstTimeoutSec, timeoutSec);
        if (r == null) throw new Exception("MSX が応答しません。MSX でランチャーの「FDD ﾘﾝｸ」を起動してから、もう一度やってください");
        return r;
    }

    // 最初の返事が firstTimeoutSec 秒のうちに来なければ null
    string TryCall(string request, int firstTimeoutSec, int timeoutSec)
    {
        c.PutFile("DCPY.REQ", Encoding.ASCII.GetBytes("FDDLINK " + seq + " " + request + "\r\n"));
        var sw = Stopwatch.StartNew();
        bool heard = false, told = false;
        while (true)
        {
            Thread.Sleep(PollMs);
            var b = c.GetFile("DCPY.STS");
            if (b != null)
            {
                var m = Regex.Match(MsxText.Decode(b), "^FDDLINK " + seq + @" (.*?)\s*$");
                if (m.Success)
                {
                    string r = m.Groups[1].Value;
                    if (r != "BUSY CONFIRM") return r;
                    if (!told) { told = true; if (Confirm != null) Confirm(); }
                    heard = true;
                    continue;                   // 確認を待つ (時間切れにしない)
                }
            }
            int limit = heard ? timeoutSec : firstTimeoutSec;
            if (sw.Elapsed.TotalSeconds > limit)
            {
                if (heard) throw new Exception("MSX から返事がありません (" + limit + " 秒)。MSX の画面を確かめてください");
                return null;
            }
        }
    }

    // FDD リンクが動いているか確かめ、動いていなければランチャーから起動する
    public void EnsureRunning()
    {
        if (running) return;
        StartSeq();
        if (AwaitStart)
        {
            // MSX のファイラーが FDD リンクを起動する (DCPY.STS は呼ぶ側が先に消してある)
            WaitReady();
            StartSeq();
            return;
        }
        if (TryCall("PING", 5, 5) != null) { running = true; return; }      // 古い FDDLINK.BIN は ERR COMMAND を返すが、動いてはいる
        if (!AutoStart) throw new Exception("MSX が応答しません。MSX でランチャーの「FDD ﾘﾝｸ」を起動してから、もう一度やってください");
        Say("FDD リンクが動いていないので、MSX のランチャーから起動します");
        c.DeleteFile("DCPY.STS");
        string r = new LauncherLink(c).Run("FDDLINK");
        if (r == null) throw new Exception("MSX が応答しません。MSX をランチャーのメニュー画面にしてから、もう一度やってください (ほかのアプリが動いているときは、ESC などでランチャーに戻してください)");
        if (r == "NOAPP") throw new Exception("ランチャーに FDD リンクがありません。FDD タブの「FDD リンクをランチャーに入れる」で入れてください");
        if (r != "OK") throw new Exception("ランチャーが FDD リンクを起動できませんでした (" + r + ")");
        WaitReady();
    }

    // FDD リンクが起動して READY を書くのを待つ (30 秒)
    void WaitReady()
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 30)
        {
            Thread.Sleep(Math.Min(PollMs, 1000));
            var b = c.GetFile("DCPY.STS");
            if (b != null && Regex.IsMatch(MsxText.Decode(b), @"^FDDLINK \d+ READY"))
            {
                Say("FDD リンクが起動しました");
                running = true;
                return;
            }
        }
        throw new Exception("FDD リンクが起動しませんでした (30 秒)。MSX の画面を確かめてください");
    }

    // 動いている FDD リンクを終わらせて、ランチャーに戻す。動いていなければ false
    public bool Quit()
    {
        StartSeq();
        string r = TryCall("QUIT", 4, 10);
        running = false;
        return r == "DONE";
    }

    public static string ErrorText(string r, int dskSectors)
    {
        var w = r.Split(' ');
        string a = w.Length > 2 ? w[2] : "";
        switch (w.Length > 1 ? w[1] : "")
        {
            case "FORMAT": return "FDD のフォーマットが DSK と違います (FDD は " + a + " セクタ、DSK は " + dskSectors + " セクタ)。FDD を DSK と同じ形式 (720KB の DSK なら 2DD) でフォーマットしてください";
            case "READ": return "FDD のセクタ " + a + " 付近を読めませんでした (ディスクが入っていない・フォーマットされていない・傷んでいる)";
            case "WRITE": return "FDD のセクタ " + a + " 付近に書き込めませんでした (書き込み禁止になっていないか、ディスクが傷んでいないか確かめてください)";
            case "NODATA": return "MSX が DCPY.DAT を見つけられませんでした";
            case "SHORT": return "DCPY.DAT が途中で切れていました";
            case "CREATE": return "MSX が ESERAMair に DCPY.DAT を作れませんでした";
            case "FULL": return "ESERAMair の空きが足りず、MSX が DCPY.DAT を書けませんでした";
            case "COMMAND": return "MSX 側の FDDLINK.BIN が古いようです (FDD タブの「FDD リンクをランチャーに入れる」で入れ直してください)";
            case "CHOICE": return "フォーマットの種類の番号が違います";
            case "FMTFAIL":
                {
                    int code; int.TryParse(a, out code);
                    string why = code == 0 || code == 248 ? "書き込み禁止になっています" : code == 2 || code == 252 ? "ディスクが入っていません" : "エラーの種類 " + a;
                    return "フォーマットできませんでした (" + why + ")";
                }
        }
        return "MSX でエラー: " + r;
    }

    static Exception Fail(string r, int dskSectors)
    {
        return new Exception(r == "ABORT" ? "MSX で中止しました" : ErrorText(r, dskSectors));
    }

    void CheckChunkSpace()
    {
        long free = c.FreeSpace() + c.FileSize("DCPY.DAT");
        long need = ChunkSec * 512 + 32 * 1024;
        if (free < need) throw new Exception(string.Format("ESERAMair の空きが足りません (必要 {0}KB / 空き {1}KB)。不要なファイルを消してください", need / 1024, free / 1024));
    }

    void Report(int done, int total) { if (Progress != null) Progress(done, total); }

    // DSK イメージを実 FDD に書き込む (最初に MSX の画面で確認する)
    public void Write(byte[] dsk)
    {
        if (dsk.Length == 0 || dsk.Length % 512 != 0) throw new Exception("DSK の大きさが 512 バイト単位ではありません (" + dsk.Length + " バイト)");
        int total = dsk.Length / 512;
        int bpb = BitConverter.ToUInt16(dsk, 0x13);
        if (bpb != total) Say("注意: DSK の中の総セクタ数 (" + bpb + ") とファイルの大きさ (" + total + " セクタ) が違います。ファイルの大きさで書き込みます");
        EnsureRunning();
        CheckChunkSpace();
        StartSeq();
        Report(0, total);
        try
        {
            for (int k = 0; k * ChunkSec < total; k++)
            {
                int first = k * ChunkSec, count = Math.Min(ChunkSec, total - first);
                var part = new byte[count * 512];
                Array.Copy(dsk, first * 512, part, 0, part.Length);
                c.PutFile("DCPY.DAT", part);
                string r = Call(string.Format("WRITE {0} {1} {2} {3}", k, first, count, total), 20, 300);
                if (r != "DONE") throw Fail(r, total);
                Report(first + count, total);
                NextSeq();
            }
        }
        finally { c.DeleteFile("DCPY.DAT"); }
    }

    // FDD の総セクタ数とメディア ID
    public int[] Info()
    {
        string r = Call("INFO", 20, 60);
        var m = Regex.Match(r, @"^INFO (\d+) (\d+)$");
        if (!m.Success) throw Fail(r, 0);
        return new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value) };
    }

    // 実 FDD を DSK イメージに吸い出す
    public byte[] Read()
    {
        EnsureRunning();
        StartSeq();
        var info = Info();
        int total = info[0];
        if (total <= 0 || total > 65535) throw new Exception("FDD の総セクタ数がおかしいです (" + total + ")");
        Say(string.Format("FDD: {0} セクタ ({1}KB、メディア ID {2:X2}h) を吸い出します", total, total / 2, info[1]));
        CheckChunkSpace();
        var all = new MemoryStream();
        Report(0, total);
        try
        {
            for (int k = 0; k * ChunkSec < total; k++)
            {
                NextSeq();
                int first = k * ChunkSec, count = Math.Min(ChunkSec, total - first);
                string r = Call(string.Format("READ {0} {1} {2}", k, first, count), 20, 300);
                if (r != "DONE") throw Fail(r, total);
                var part = c.GetFile("DCPY.DAT");
                if (part == null || part.Length != count * 512)
                    throw new Exception(string.Format("DCPY.DAT の大きさが違います ({0} バイト、{1} バイトのはず)", part == null ? 0 : part.Length, count * 512));
                all.Write(part, 0, part.Length);
                Report(first + count, total);
            }
        }
        finally { c.DeleteFile("DCPY.DAT"); }
        return all.ToArray();
    }

    // フォーマットの種類 (MSX のディスク ROM が持っている選択肢。例 "2 - Double sided, 9 sectors")
    public List<string> Choices()
    {
        EnsureRunning();
        StartSeq();
        string r = Call("FORMAT 0", 20, 60);
        var m = Regex.Match(r, "^CHOICES ?(.*)$");
        if (!m.Success) throw Fail(r, 0);
        return m.Groups[1].Value.Split('|').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    // 2DD (両面) の番号。わからなければ 0
    public static int PickDoubleSided(List<string> choices)
    {
        if (choices.Count <= 1) return 1;
        var hit = choices.Where(s => Regex.IsMatch(s, @"(?i)double|2dd|720|2 ?sides?")).ToList();
        if (hit.Count == 1)
        {
            var m = Regex.Match(hit[0], @"^(\d)");
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }
        return 0;
    }

    // 実 FDD をフォーマットする (MSX の画面で確認してから)。戻り値はフォーマット後の [総セクタ数, メディア ID] (読めなければ null)
    public int[] Format(int choice)
    {
        if (choice < 1 || choice > 9) throw new Exception("フォーマットの種類は 1〜9 です");
        EnsureRunning();
        StartSeq();
        string r = Call("FORMAT " + choice, 20, 300);
        if (r != "DONE") throw Fail(r, 0);
        NextSeq();
        try { return Info(); }
        catch (Exception ex) { Say("フォーマットは終わりましたが、確かめのための読み込みに失敗しました: " + ex.Message); return null; }
    }
}

// ---------------------------------------------------------------- ランチャー (MSX の AIRDESK.BAS) への依頼
//  PC -> MSX: AIRDESK.REQ "AIRDESK <seq> RUN <ID>" (アプリを起動) / "AIRDESK <seq> HOLD <秒>" (しばらく依頼を見ない)
//             / "AIRDESK <seq> QUIT" (動いているアプリを終わらせる)
//  MSX -> PC: AIRDESK.STS "AIRDESK <seq> OK / NOAPP / HOLD / MENU / COMMAND"
//  ランチャーは約 1.5 秒ごとに AIRDESK.REQ を見る (起動したときに残っていた依頼は実行しない)。QUIT には MENU と答える。
//  対応したアプリも同じファイルを見る: QUIT → OK と答えて終わる、HOLD → HOLD と答えて見るのを休む、ほか → BUSY。
public class LauncherLink
{
    readonly EseramClient c;
    public int PollMs = 500;

    public LauncherLink(EseramClient client) { c = client; }

    // 依頼を書いて返事を待つ。timeoutMs のうちに返事がなければ null
    public string Ask(string request, int timeoutMs)
    {
        int seq = c.NextSeq("AIRDESK.REQ", "AIRDESK");
        c.PutFile("AIRDESK.REQ", Encoding.ASCII.GetBytes("AIRDESK " + seq + " " + request + "\r\n"));
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(PollMs);
            var b = c.GetFile("AIRDESK.STS");
            if (b == null) continue;
            var m = Regex.Match(MsxText.Decode(b), "^AIRDESK " + seq + @" (\S+)");
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    // アプリを起動する。返事 (OK / NOAPP) か、ランチャーが答えなければ null。
    //  ランチャーが起動した直後の依頼は「残っていた依頼」として捨てられることがあるので、何回か出し直す
    public string Run(string id, int tries = 3)
    {
        for (int i = 0; i < tries; i++)
        {
            string r = Ask("RUN " + id, 4500);
            if (r != null) return r;
        }
        return null;
    }

    // 大きなファイルを書き込む間、ランチャーに依頼を見に行かせない (読み込みと重なると ESERAMair が止まることがあるため)
    public bool Hold(int seconds) { return Ask("HOLD " + Math.Max(1, Math.Min(300, seconds)), 4000) == "HOLD"; }

    // MSX の時計 (MSX2 の RTC) を PC の時刻 (Windows がネットで合わせたもの) に合わせる。"TIME HH:MM:SS YY/MM/DD"。ランチャーのメニュー画面のときだけ "OK" が返る
    public bool SetTime(int timeoutMs = 3000) { return Ask("TIME " + DateTime.Now.ToString("HH:mm:ss yy/MM/dd", System.Globalization.CultureInfo.InvariantCulture), timeoutMs) == "OK"; }

    // AIRDESK.CAT を読み直してもらう (タイトルを変えたときなど)。ランチャーが開いていれば "OK" (PCﾌｫﾙﾀﾞ の中ならランチャーに戻ったときに読み直す)
    public bool Reload(int timeoutMs = 3000) { return Ask("LOAD", timeoutMs) == "OK"; }

    // 動いているアプリに終わってもらう。"OK" (対応したアプリが終わった) / "FDD" (FDD リンクを終わらせた) / "MENU" (ランチャーのメニュー画面) / null (返事なし)
    public static string QuitApp(EseramClient c)
    {
        string r = new LauncherLink(c).Ask("QUIT", 4500);
        if (r == null && new FddLink(c) { PollMs = 500, AutoStart = false }.Quit()) r = "FDD";
        return r;
    }

    // 「アプリを終わらせる」ボタン。戻り値は利用者への説明
    public static string Stop(EseramClient c)
    {
        string r = QuitApp(c);
        if (r == "OK") return "アプリを終わらせました (MSX はランチャーに戻ります)";
        if (r == "FDD") return "FDD リンクを終わらせました (MSX はランチャーに戻ります)";
        if (r == "MENU") return "動いているアプリはありません (MSX はランチャーのメニュー画面です)";
        if (r == null) throw new Exception("MSX が応答しません。動いているアプリは PC から終わらせられないようです。MSX で ESC などを押して、ランチャーに戻してください");
        throw new Exception("アプリを終わらせられませんでした (" + r + ")");
    }

    // MSX でアプリを起動する。ほかのアプリが動いていたら (終わらせられるものなら) 終わらせてから。戻り値は利用者への説明
    public static string Launch(EseramClient c, string id, Action<string> log)
    {
        var l = new LauncherLink(c);
        string r = l.Run(id, 2);
        if (r == null || r == "BUSY")
        {
            string q = QuitApp(c);
            if (q == "OK" || q == "FDD")
            {
                if (log != null) log((q == "FDD" ? "FDD リンク" : "動いていたアプリ") + "を終わらせて、ランチャーに戻しました");
                Thread.Sleep(2000);
                r = l.Run(id, 4);
            }
            else if (q == "MENU") r = l.Run(id, 2);
            else if (r == "BUSY") r = null;
        }
        if (r == null) throw new Exception("MSX のランチャーが応答しません。MSX をランチャーのメニュー画面にしてから、もう一度やってください (ほかのアプリが動いているときは、ESC などでランチャーに戻してください)");
        if (r == "NOAPP") throw new Exception(id + " はランチャーにありません (MSX の AIRDESK.CAT が古いのかもしれません)");
        if (r != "OK") throw new Exception("ランチャーが起動できませんでした (" + r + ")。ランチャーを入れ直してください");
        return id + " を MSX で起動しました";
    }
}
