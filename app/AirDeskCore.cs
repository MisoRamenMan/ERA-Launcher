// ERA Launcher の中身 (画面なし): ESERAMair の REST API、ランチャー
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
    public long Got = -1;       // 応答が途中で切れたとき、届いたバイト数 (わからなければ -1)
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

    // つないでいる ESERAMair の IPv4 アドレス ("192.168.1.9")。名前 (eseram.local) なら引き直す。わからなければ null
    public string HostIp()
    {
        string h = new Uri(BaseUrl).Host;
        IPAddress a;
        if (IPAddress.TryParse(h, out a)) return a.ToString();
        try
        {
            var v4 = Dns.GetHostAddresses(h).FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            return v4 == null ? null : v4.ToString();
        }
        catch { return null; }
    }

    // ESERAMair は同時に 1 つの要求しか受け付けないので、このアプリの中で順番にする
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
        bool allEmpty = true;       // 切れた応答がどれも中身 0 バイトだったか (ファイルが壊れているしるし)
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
                if (ex.Got != 0) allEmpty = false;
                if (++broken >= (ex.NoResponse ? 3 : TransientTries)) throw new EseramTransientException(ex.Message + (ex.NoResponse
                    ? "。続くときは ESERAMair の Pico が止まっている可能性があるので、MSX の電源を入れ直してください (MSX のリセットでは Pico は再起動しません)。"
                    : string.Format("。{0} 回やり直しても同じでした。ESERAMair の Wi-Fi が不安定です (ルーターとの距離や電波の混雑を確かめてください)。", TransientTries)),
                    ex.NoResponse) { Got = allEmpty ? 0 : ex.Got };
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
                    method, path, ms.Length, want < 0 ? "?" : want.ToString()), false) { Got = ms.Length };
            }
            if (want >= 0 && ms.Length != want)
                throw new EseramTransientException(string.Format("{0} {1} の応答が途中で切れました ({2} / {3} バイト)",
                    method, path, ms.Length, want), false) { Got = ms.Length };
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
    public string Id, Title, Loc = "";
    // 場所 (AIRDESK.CAT の 3 つ目の欄): "" = ESERAMair、"S<パス>" = SD カードのアプリ (ファイルかフォルダ)、"D<パス>" = SD カードの DSK、
    //  "W<パス>" = アプリは ESERAMair のまま、SD カードのフォルダを作業フォルダにする。MSX のランチャーは一覧の色と右下の表示に使う
    public char Kind { get { return Loc.Length > 0 ? Loc[0] : ' '; } }
    public string Where { get { return Loc.Length > 1 ? Loc.Substring(1) : ""; } }
}

// AIRDESK.CAT: 1 行目 AIRDESK1 / 2・3 行目 前の版の自動起動の ID と待ち秒数 (2026-12-14 に自動起動をやめた。読み飛ばし、空と 0 を書く) / 4 行目から "ID,タイトル" か "ID,タイトル,場所" (ShelfApp.Loc)
public class Catalog
{
    public const string FileName = "AIRDESK.CAT";
    const string Magic = "AIRDESK1";
    public List<ShelfApp> Apps = new List<ShelfApp>();

    public static Catalog Parse(byte[] b)
    {
        string t = MsxChars.Decode(b.Where(x => x != 0x1A).ToArray());
        var lines = t.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 3 || lines[0] != Magic) throw new Exception(FileName + " の形式が違います");
        var c = new Catalog();
        for (int i = 3; i < lines.Length; i++)
        {
            int p = lines[i].IndexOf(',');
            if (p <= 0) continue;
            string rest = lines[i].Substring(p + 1);
            int q = rest.IndexOf(',');      // タイトルには "," が使えないので、2 つ目の "," からが場所
            c.Apps.Add(new ShelfApp { Id = lines[i].Substring(0, p), Title = q < 0 ? rest : rest.Substring(0, q), Loc = q < 0 ? "" : rest.Substring(q + 1).Trim() });
        }
        return c;
    }

    public byte[] ToBytes()
    {
        var lines = new List<string> { Magic, "", "0" };
        lines.AddRange(Apps.Select(a => a.Id + "," + a.Title + (string.IsNullOrEmpty(a.Loc) ? "" : "," + a.Loc)));
        return MsxChars.Encode(string.Join("\r\n", lines) + "\r\n", FileName);   // MSX の文字コード (ひらがなも書ける)
    }

    public ShelfApp Find(string id) { return Apps.FirstOrDefault(a => a.Id == id); }
}

// ランチャーの並べ替え (どれも新しい並びを返す)
public static class ShelfOrder
{
    // ids の順に並べる。ids にないアプリは、今の順のまま後ろに残す
    public static List<ShelfApp> Sort(IList<ShelfApp> apps, IList<string> ids)
    {
        return apps.Select((a, i) => { int p = ids.IndexOf(a.Id); return new { a, k = p < 0 ? ids.Count + i : p }; }).OrderBy(x => x.k).Select(x => x.a).ToList();
    }

    // 選んだもの (sel) をまとめて、at 番目の行の前 (0 - Count) に入れる
    public static List<string> MoveTo(IList<string> ids, ICollection<string> sel, int at)
    {
        var moving = ids.Where(sel.Contains).ToList();
        var rest = ids.Where(x => !sel.Contains(x)).ToList();
        rest.InsertRange(ids.Take(at).Count(x => !sel.Contains(x)), moving);
        return rest;
    }

    // 選んだものを 1 つ上 (up) か下へ。端に着いたものはそこで止まる
    public static List<string> Step(IList<string> ids, ICollection<string> sel, bool up)
    {
        var l = ids.ToList();
        if (!up) l.Reverse();
        for (int i = 1; i < l.Count; i++)
            if (sel.Contains(l[i]) && !sel.Contains(l[i - 1])) { var t = l[i]; l[i] = l[i - 1]; l[i - 1] = t; }
        if (!up) l.Reverse();
        return l;
    }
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
    public string Loc = "";                // ShelfApp.Loc (ESERAMair のアプリは "")
    public bool Hidden;                     // ランチャーの一覧には出さない (PC から起動するだけのもの。アプリ定義の hidden=1)
    public List<AppFile> Files = new List<AppFile>();

    static readonly string[] Reserved = { "AUTOEXEC.BAS", "AIRDESK.BAS", "AIRDESK.BIN", "AIRDESK.MEM", "AIRDESK.REQ", "AIRDESK.STS", "AIRDESK.SDC", Catalog.FileName };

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
    //  SD カードのものは、起動の行で今いるドライブを SD カードにするので、戻ってきたら A: (ESERAMair) に戻す
    public byte[] Launcher() { return MsxText.Basic("10 " + Boot + "\n" + (string.IsNullOrEmpty(Loc) ? "" : "15 CALL CHDRV(\"A:\")\n") + ReturnLine, Id + " の boot"); }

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

    public bool AutoexecIsOurs() { bool broken; return AutoexecIsOurs(out broken); }
    public bool AutoexecIsOurs(out bool broken) { return IsOurAutoexec(ReadAutoexec(out broken)); }

    // AUTOEXEC.BAS を読む (なければ null)。一覧には大きさがあるのに何回読んでも 0 バイトのとき (ESERAMair の
    //  ディスクの中でファイルが壊れている。2026-12-13 に SD Mapper を挿した MSX で起きた) は broken = true で null
    public byte[] ReadAutoexec(out bool broken)
    {
        broken = false;
        try { return c.GetFile("AUTOEXEC.BAS"); }
        catch (EseramTransientException ex)
        {
            if (ex.NoResponse || ex.Got != 0) throw;   // Wi-Fi が切れた・途中まで届いた: 壊れているとは言えない
            broken = true;
            return null;
        }
    }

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
        bool broken;
        var cur = ReadAutoexec(out broken);
        if (cur == null || IsOurAutoexec(cur) || c.GetFile("AUTOEXEC.BAK") == null) return null;
        return AutoexecHint(cur);
    }

    // AUTOEXEC.BAS をランチャーにする。戻り値は利用者への説明
    //  前の版の PCﾌｫﾙﾀﾞ (ファイラー) が残っていれば、ランチャーから外してそのファイルを消す
    //  airdeskBin: メニュー本体のマシン語 (AIRDESK.BIN)。AIRDESK.BAS はそれを呼ぶ入口
    public string Install(string airdeskBas, string autoexecBas, bool force, byte[] airdeskBin = null)
    {
        string msg = "MSX をセットアップしました (ランチャーを入れました)。";
        bool broken;
        var cur = ReadAutoexec(out broken);
        if (broken)
        {
            c.DeleteFile("AUTOEXEC.BAS");
            msg += "壊れて読めなくなっていた AUTOEXEC.BAS を消して、書き直しました。";
        }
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
        {
            // 登録済みのアプリの起動ファイルを、メモリを戻してから戻る形に直す。
            //  場所の欄がない前の版で SD カードのものを登録していたら、起動ファイルから場所を入れる (ランチャーの一覧で色を変えるため)
            bool locSet = false;
            foreach (var a in cat.Apps)
            {
                var b = c.GetFile(a.Id + ".APP");
                var fixedApp = b == null ? null : AppDef.FixLauncher(b);
                if (fixedApp != null) c.PutFile(a.Id + ".APP", fixedApp);
                string g = b == null || a.Loc.Length > 0 ? null : SdApps.GuessLoc(Encoding.GetEncoding(932).GetString(b));
                if (g != null) { a.Loc = g; locSet = true; }
            }
            if (locSet) Write(cat);
        }
        if (RemovePcFolder()) msg += "前の版の PCﾌｫﾙﾀﾞ を外しました。";
        if (RemoveFddLink()) msg += "前の版の FDD リンクを外しました。";
        return msg;
    }

    // PCﾌｫﾙﾀﾞ (ファイラー) は 2026-12 にやめた。前の版が入れたものを片付ける -> 何かしたら true
    //  (PC フォルダから送って ESERAMair に残した写しは、利用者のファイルかもしれないので消さない)
    static readonly string[] PcFolderFiles = { "AIRPC.BAS", "AIRPC.APP", "AIRRUN.BAS", "AIRFD.BIN", "AIRFS.REQ", "AIRFS.STS", "AIRFS.LST", "AIRFS.CAC" };
    public bool RemovePcFolder()
    {
        bool done = false;
        var cat = Read();
        if (cat != null && cat.Apps.RemoveAll(a => a.Id == "AIRPC") > 0)
        {
            Write(cat);
            done = true;
        }
        var have = new HashSet<string>(c.ListFiles().Select(x => x.Key.ToUpperInvariant()));
        foreach (var n in PcFolderFiles)
            if (have.Contains(n)) { c.DeleteFile(n); done = true; }
        return done;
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
            if (a.Hidden) { if (e != null) cat.Apps.Remove(e); }
            else if (e != null) { e.Title = a.Title; e.Loc = a.Loc ?? ""; } else cat.Apps.Add(new ShelfApp { Id = a.Id, Title = a.Title, Loc = a.Loc ?? "" });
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

    // 並び順を変える。書く直前に読み直し、いまランチャーにあるアプリの順番だけを変える (その間に MSX の DEL で外したものは戻さない)。変わらなければ書かない
    public bool SetOrder(IList<string> ids)
    {
        var cat = ReadInstalled();
        var next = ShelfOrder.Sort(cat.Apps, ids);
        if (next.SequenceEqual(cat.Apps)) return false;
        cat.Apps = next;
        Write(cat);
        return true;
    }

    public void Remove(string id)
    {
        var cat = ReadInstalled();
        var e = cat.Find(id);
        if (e == null) throw new Exception(id + " はランチャーにありません");
        cat.Apps.Remove(e);
        c.DeleteFile(id + ".APP");
        Write(cat);
    }

    // FDD リンク (DSK <-> FDD) も 2026-12 にやめた (DiskPort に任せる)。前の版が入れたものを消す -> 何か消したら true
    static readonly string[] FddLinkFiles = { "FDDLINK.BIN", "FDDLINK.APP", "DCPY.REQ", "DCPY.STS", "DCPY.DAT" };
    public bool RemoveFddLink()
    {
        var have = new HashSet<string>(c.ListFiles().Select(f => f.Key.ToUpperInvariant()));
        bool done = false;
        foreach (var n in FddLinkFiles) if (have.Contains(n)) { c.DeleteFile(n); done = true; }
        return done;
    }

    // ランチャーにあるのに起動ファイル (<ID>.APP) がないアプリ
    public bool HasLauncher(string id) { return c.FileSize(id + ".APP") > 0; }
}

// ---------------------------------------------------------------- ランチャー (MSX の AIRDESK.BAS) への依頼
//  PC -> MSX: AIRDESK.REQ "AIRDESK <seq> RUN <ID>" (アプリを起動) / "RUNX <ID>" (一覧にない隠れたアプリを起動) / "AIRDESK <seq> HOLD <秒>" (しばらく依頼を見ない)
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
    //  hidden = true: ランチャーの一覧にない隠れたアプリ (SDLINK など)。"RUNX <ID>" で <ID>.APP をそのまま起動してもらう
    public string Run(string id, int tries = 3, bool hidden = false)
    {
        for (int i = 0; i < tries; i++)
        {
            string r = Ask((hidden ? "RUNX " : "RUN ") + id, 4500);
            if (r != null) return r;
        }
        return null;
    }

    // 大きなファイルを書き込む間、ランチャーに依頼を見に行かせない (読み込みと重なると ESERAMair が止まることがあるため)
    public bool Hold(int seconds) { return Ask("HOLD " + Math.Max(1, Math.Min(300, seconds)), 4000) == "HOLD"; }

    // MSX の時計 (MSX2 の RTC) を PC の時刻 (Windows がネットで合わせたもの) に合わせる。"TIME HH:MM:SS YY/MM/DD"。ランチャーのメニュー画面のときだけ "OK" が返る
    public bool SetTime(int timeoutMs = 3000) { return Ask("TIME " + DateTime.Now.ToString("HH:mm:ss yy/MM/dd", System.Globalization.CultureInfo.InvariantCulture), timeoutMs) == "OK"; }

    // AIRDESK.CAT を読み直してもらう (タイトルを変えたときなど)。ランチャーが開いていれば "OK"
    public bool Reload(int timeoutMs = 3000) { return Ask("LOAD", timeoutMs) == "OK"; }

    // 動いているアプリに終わってもらう。"OK" (対応したアプリが終わった) / "MENU" (ランチャーのメニュー画面) / null (返事なし)
    public static string QuitApp(EseramClient c)
    {
        return new LauncherLink(c).Ask("QUIT", 4500);
    }

    // 「アプリを終わらせる」ボタン。戻り値は利用者への説明
    public static string Stop(EseramClient c)
    {
        string r = QuitApp(c);
        if (r == "OK") return "アプリを終わらせました (MSX はランチャーに戻ります)";
        if (r == "MENU") return "動いているアプリはありません (MSX はランチャーのメニュー画面です)";
        if (r == null) throw new Exception("MSX が応答しません。動いているアプリは PC から終わらせられないようです。MSX で ESC などを押して、ランチャーに戻してください");
        throw new Exception("アプリを終わらせられませんでした (" + r + ")");
    }

    // MSX でアプリを起動する。ほかのアプリが動いていたら (終わらせられるものなら) 終わらせてから。戻り値は利用者への説明
    public static string Launch(EseramClient c, string id, Action<string> log, bool hidden = false)
    {
        var l = new LauncherLink(c);
        string r = l.Run(id, 2, hidden);
        if (r == null || r == "BUSY")
        {
            string q = QuitApp(c);
            if (q == "OK")
            {
                if (log != null) log("動いていたアプリを終わらせて、ランチャーに戻しました");
                Thread.Sleep(2000);
                r = l.Run(id, 4, hidden);
            }
            else if (q == "MENU") r = l.Run(id, 2, hidden);
            else if (r == "BUSY") r = null;
        }
        if (r == null) throw new Exception("MSX のランチャーが応答しません。MSX をランチャーのメニュー画面にしてから、もう一度やってください (ほかのアプリが動いているときは、ESC などでランチャーに戻してください)");
        if (r == "NOAPP") throw new Exception(id + " はランチャーにありません (MSX の AIRDESK.CAT が古いのかもしれません)");
        if (r == "COMMAND") throw new Exception("MSX のランチャーが古いようです。ランチャータブの「MSX をセットアップ…」でランチャーを入れ直してから、もう一度やってください");
        if (r != "OK") throw new Exception("ランチャーが起動できませんでした (" + r + ")。ランチャーを入れ直してください");
        return id + " を MSX で起動しました";
    }
}

// ---------------------------------------------------------------- ESERAMair の中身
//  ルートのファイルを、何のためのファイルかで分けて見せる (Windows アプリの「ESERAMair」タブ)
public class EseramFile
{
    public string Name, Use, Detail;
    public long Size;
    public bool System;         // ERA Launcher が動くのに要るファイル (消させない)
    public string AppId;        // アプリのファイル (消すとそのアプリが動かなくなる)
}

public static class EseramContents
{
    public const string UseAirDesk = "ERA Launcher", UseOther = "その他";

    static readonly Dictionary<string, string> SystemFiles = new Dictionary<string, string>
    {
        { "AUTOEXEC.BAS", "起動時に動く (ランチャーを呼ぶ)" },
        { "AUTOEXEC.BAK", "元の AUTOEXEC.BAS の控え" },
        { "AIRDESK.BAS", "ランチャーの入口" },
        { "AIRDESK.BIN", "ランチャー本体 (マシン語)" },
        { Catalog.FileName, "ランチャーのアプリ一覧" },
        { "AIRDESK.MEM", "ランチャーの設定" },
        { "AIRDESK.SDC", "SD カードの空き (ランチャーに出す)" },
        { "AIRDESK.REQ", "PC とのやりとり" },
        { "AIRDESK.STS", "PC とのやりとり" },
    };

    public static List<EseramFile> Classify(IEnumerable<KeyValuePair<string, long>> files, Catalog cat)
    {
        var apps = new List<ShelfApp>(cat != null ? cat.Apps : new List<ShelfApp>());
        var list = new List<EseramFile>();
        foreach (var f in files)
        {
            string n = f.Key.ToUpperInvariant();
            var e = new EseramFile { Name = f.Key, Size = f.Value };
            string d;
            var app = apps.FirstOrDefault(a => Path.GetFileNameWithoutExtension(n) == a.Id || n.StartsWith(a.Id));
            if (SystemFiles.TryGetValue(n, out d)) { e.Use = UseAirDesk; e.Detail = d; e.System = true; }
            else if (app != null)
            {
                e.Use = "アプリ: " + app.Title;
                e.Detail = n == app.Id + ".APP" ? "ランチャーから起動するファイル" : "アプリのファイル";
                e.AppId = app.Id;
            }
            else { e.Use = UseOther; e.Detail = ""; }
            list.Add(e);
        }
        return list.OrderBy(x => x.System ? 0 : x.AppId != null ? 1 : 2).ThenBy(x => x.Use).ThenBy(x => x.Name).ToList();
    }

    public static List<EseramFile> Read(EseramClient c, out long total, out long free)
    {
        var size = c.DiskSize();
        total = size[0]; free = size[1];
        Catalog cat = null;
        try { cat = new Shelf(c).Read(); } catch { }
        return Classify(c.ListFiles(), cat);
    }

    // 消す (ERA Launcher のファイルは断る)
    public static void Delete(EseramClient c, IList<EseramFile> files)
    {
        if (files.Any(f => f.System)) throw new Exception("ERA Launcher が使うファイルは消せません: " + string.Join(", ", files.Where(f => f.System).Select(f => f.Name)));
        foreach (var f in files) c.DeleteFile(f.Name);
    }
}

// ---------------------------------------------------------------- SD リンク (SD Mapper の SD カードを PC から読み書きする)
//  MSX で SDLINK.BIN (ランチャーの隠れたアプリ) を動かし、ESERAMair の TCP/IP (FW v1.4 から) の 8001 番に直接つなぐ。
//  ESERAMair のディスクは通らない。1 行ずつ (CR LF) やりとりする:
//    HELLO -> "SDLINK 1 B: <空き KB> <全体 KB>"    LIST <フォルダ> -> "D 名前" / "F 名前 大きさ" ... "."
//    PUT <パス> <大きさ> -> "GO" -> 中身をそのまま送る -> "OK"    DEL / MKDIR / RMDIR <パス> -> "OK"    QUIT -> "BYE"
//    失敗は "ERR <DOS のエラー 16 進 2 桁>" / "ERR DRIVE" (SD カード以外のドライブ) / "ERR PARAM" / "ERR COMMAND"
public class SdEntry
{
    public string Name;
    public bool Dir;
    public long Size;
}

public class SdLink : IDisposable
{
    public const int Port = 8001;
    public const string AppId = "SDLINK";
    public const string Boot = "CLEAR 200,&H8FFF:BLOAD\"SDLINK.BIN\",R";
    public string Drive = "B:";
    public long FreeKb, TotalKb;
    System.Net.Sockets.TcpClient tcp;
    System.Net.Sockets.NetworkStream ns;
    readonly byte[] rbuf = new byte[4096];
    int rpos, rlen;

    // ip:port に 1 回つないでみる (MSX で SDLINK が動いていなければ null)
    public static SdLink TryOpen(string host, int port, int timeoutMs)
    {
        var t = new System.Net.Sockets.TcpClient();
        try
        {
            var ar = t.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs) || !t.Connected) { t.Close(); return null; }
            t.EndConnect(ar);
            t.NoDelay = true;
            var s = new SdLink { tcp = t, ns = t.GetStream() };
            s.ns.ReadTimeout = 10000;
            s.ns.WriteTimeout = 30000;
            s.Hello();
            return s;
        }
        catch { t.Close(); return null; }
    }

    // SD リンクにつなぐ。MSX で動いていなければ、SDLINK.BIN を ESERAMair に入れて (違っていれば入れ直して) ランチャーから起動する
    public static SdLink Connect(EseramClient c, byte[] sdlinkBin, Action<string> log)
    {
        string ip = c.HostIp();
        if (ip == null) throw new Exception("ESERAMair の IP アドレスがわかりません");
        var s = TryOpen(ip, Port, 2500);
        if (s != null) return s;
        Install(c, sdlinkBin, log);
        if (log != null) log("MSX で SD リンクを起動します");
        LauncherLink.Launch(c, AppId, log, true);
        var sw = Stopwatch.StartNew();
        // MSX は待ち受けを断られると 3 分までやり直す (前の接続の後片付けが ESERAMair に残っているとき) ので、それより少し長く待つ
        while (sw.ElapsedMilliseconds < 200000)
        {
            Thread.Sleep(1000);
            s = TryOpen(ip, Port, 2500);
            if (s != null) return s;
        }
        throw new Exception("MSX の SD リンクにつながりません。MSX の画面を見てください (SD Mapper が挿さっていない、ESERAMair の FW が v1.4 より前、など)");
    }

    // SDLINK.BIN と起動ファイル (SDLINK.APP) を ESERAMair に入れる (同じものが入っていれば何もしない)
    public static void Install(EseramClient c, byte[] sdlinkBin, Action<string> log)
    {
        var def = new AppDef { Id = AppId, Title = "SD LINK", Boot = Boot, Hidden = true };
        var have = c.GetFile("SDLINK.BIN");
        var app = c.GetFile(AppId + ".APP");
        if (have != null && have.SequenceEqual(sdlinkBin) && app != null && app.SequenceEqual(def.Launcher())) return;
        def.AddFile("SDLINK.BIN", null, sdlinkBin);
        new Shelf(c).Add(new[] { def }, log);
    }

    public void Dispose()
    {
        try { if (tcp != null) tcp.Close(); } catch { }
        tcp = null;
    }
    public bool Connected { get { return tcp != null && tcp.Connected; } }

    // ---- 1 行ずつ
    void SendLine(string s)
    {
        var b = Encoding.ASCII.GetBytes(s + "\r\n");
        ns.Write(b, 0, b.Length);
    }
    string ReadLine()
    {
        var sb = new StringBuilder();
        while (true)
        {
            if (rpos >= rlen)
            {
                rlen = ns.Read(rbuf, 0, rbuf.Length);
                rpos = 0;
                if (rlen <= 0) { Dispose(); throw new Exception("MSX の SD リンクとの接続が切れました"); }
            }
            byte b = rbuf[rpos++];
            if (b == 0x0A) return sb.ToString();
            if (b != 0x0D) sb.Append((char)b);
        }
    }
    string Ask(string line)
    {
        SendLine(line);
        string r = ReadLine();
        if (r.StartsWith("ERR")) throw new Exception(ErrorText(r));
        return r;
    }

    // "ERR D7" -> わかる文
    public static string ErrorText(string r)
    {
        string code = r.Length > 4 ? r.Substring(4).Trim() : "";
        switch (code)
        {
            case "D7": return "ファイルがありません";
            case "D6": return "フォルダがありません";
            case "D4": return "SD カードがいっぱいです";
            case "D3": return "SD カードのいちばん上のフォルダに、これ以上ファイルを置けません";
            case "CC": return "同じ名前のフォルダがもうあります";
            case "CB": return "同じ名前のファイルがもうあります";
            case "D0": return "フォルダが空ではありません (先に中のファイルを消してください)";   // .DIRNE
            case "DA": case "D9": case "DB": return "MSX で使えない名前です (8 文字 + 拡張子 3 文字)";
            case "DRIVE": return "SD カードのドライブではありません";
            case "FRAG": return "何度コピーし直しても、断片化が直りませんでした (SD カードの空きが細切れです。いらないファイルを消してから、もう一度試してください)";
            case "B0": return "SD カードのファイルのつながりがおかしいです (Windows でエラーチェックをしてください)";
            case "PARAM": case "COMMAND": return "SD リンクが依頼を受け付けませんでした (" + code + ")";
        }
        return "SD カードの読み書きでエラーになりました (DOS のエラー " + code + ")";
    }

    // HELLO: ドライブと空き
    public void Hello()
    {
        var m = Regex.Match(Ask("HELLO"), @"^SDLINK 1 ([A-H]:) (\d+) (\d+)$");
        if (!m.Success) throw new Exception("SD リンクの返事がおかしいです");
        Drive = m.Groups[1].Value;
        FreeKb = long.Parse(m.Groups[2].Value);
        TotalKb = long.Parse(m.Groups[3].Value);
    }

    // "GAMES\X.BIN" や "" (いちばん上) -> "B:\GAMES\X.BIN"
    public string Full(string rel) { return Drive + "\\" + rel.Trim('\\'); }

    public List<SdEntry> List(string dir)
    {
        SendLine("LIST " + Full(dir));
        var r = new List<SdEntry>();
        while (true)
        {
            string l = ReadLine();
            if (l == ".") break;
            if (l.StartsWith("ERR")) throw new Exception(ErrorText(l));
            var m = Regex.Match(l, @"^([DF]) (\S+)(?: (\d+))?$");
            if (!m.Success) continue;
            r.Add(new SdEntry { Name = m.Groups[2].Value, Dir = m.Groups[1].Value == "D", Size = m.Groups[3].Success ? long.Parse(m.Groups[3].Value) : 0 });
        }
        return r.OrderBy(e => e.Dir ? 0 : 1).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    // MSX のファイル名 (8 + 3) か
    public static bool ValidName(string n) { return Regex.IsMatch(n.ToUpperInvariant(), @"^[A-Z0-9_\-!#$%&'()@^{}~]{1,8}(\.[A-Z0-9_\-!#$%&'()@^{}~]{1,3})?$"); }

    public void Put(string rel, byte[] data, Action<long, long> progress)
    {
        string name = rel.Substring(rel.LastIndexOf('\\') + 1);
        if (!ValidName(name)) throw new Exception(name + ": MSX のファイル名 (8 文字 + 拡張子 3 文字) にしてください");
        Ask("PUT " + Full(rel).ToUpperInvariant() + " " + data.Length);   // "GO"
        for (int p = 0; p < data.Length; p += 4096)
        {
            int n = Math.Min(4096, data.Length - p);
            ns.Write(data, p, n);
            if (progress != null) progress(p + n, data.Length);
        }
        int old = ns.ReadTimeout;
        ns.ReadTimeout = 60000;          // 最後の 4KB を SD カードに書くまで待つ
        try
        {
            string r = ReadLine();
            if (r != "OK") throw new Exception(name + ": " + ErrorText(r));
        }
        finally { ns.ReadTimeout = old; }
    }
    public void Delete(string rel) { Ask("DEL " + Full(rel)); }
    public void MakeDir(string rel)
    {
        string name = rel.Substring(rel.LastIndexOf('\\') + 1);
        if (!ValidName(name)) throw new Exception(name + ": MSX のフォルダ名 (8 文字 + 拡張子 3 文字) にしてください");
        Ask("MKDIR " + Full(rel).ToUpperInvariant());
    }
    public void RemoveDir(string rel) { Ask("RMDIR " + Full(rel)); }
    // フォルダの中のもの全部 (中のフォルダの中も)。消す順 (中のものが先) に並べる。Name は rel からのパス
    public List<SdEntry> Tree(string rel)
    {
        var r = new List<SdEntry>();
        foreach (var e in List(rel))
        {
            string p = rel.TrimEnd('\\') + "\\" + e.Name;
            if (e.Dir) r.AddRange(Tree(p));
            r.Add(new SdEntry { Name = p, Dir = e.Dir, Size = e.Size });
        }
        return r;
    }

    // フォルダを上から順に、なければ作る ("APPS\X" なら APPS と APPS\X)
    public void EnsureDirs(string rel)
    {
        var parts = rel.Trim('\\').Split('\\');
        for (int i = 1; i <= parts.Length; i++) EnsureDir(string.Join("\\", parts.Take(i)));
    }
    // フォルダがなければ作る
    public void EnsureDir(string rel)
    {
        rel = rel.Trim('\\');
        int k = rel.LastIndexOf('\\');
        string parent = k < 0 ? "" : rel.Substring(0, k), name = rel.Substring(k + 1);
        if (List(parent).Any(e => e.Dir && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))) return;
        MakeDir(rel);
    }

    // SD カードの中で、ファイルがいくつのかたまりに分かれているか (1 = ひと続き。DSK は 1 でないと CALL MAPDRV で重ねられない)
    public int Fragments(string rel)
    {
        var m = Regex.Match(Ask("FRAG " + Full(rel).ToUpperInvariant()), @"^OK (\d+)$");
        if (!m.Success) throw new Exception("SD リンクの返事がおかしいです");
        return int.Parse(m.Groups[1].Value);
    }

    // MSX の中で、ひと続きの場所にコピーし直す (SD カードの中だけでコピーするので、大きいファイルでも Wi-Fi では送らない)
    public void Defragment(string rel)
    {
        int old = ns.ReadTimeout;
        ns.ReadTimeout = 15 * 60 * 1000;     // 32MB を何回かコピーし直すこともある
        try { Ask("DEFRAG " + Full(rel).ToUpperInvariant()); }
        finally { ns.ReadTimeout = old; }
    }
    public static bool IsDisk(string name) { return name.EndsWith(".DSK", StringComparison.OrdinalIgnoreCase); }

    // MSX の SD リンクを終わらせる (MSX はランチャーに戻る)
    public void Quit()
    {
        try { SendLine("QUIT"); ReadLine(); } catch { }
        Dispose();
    }

    // SD カードのファイルをランチャーから起動する行 ("RUN"B:\GAMES\X.BAS"" など)。起動できない種類なら null
    public static string BootLine(string drive, string rel)
    {
        string p = drive + "\\" + rel.Trim('\\').ToUpperInvariant();
        string ext = Path.GetExtension(p);
        // BAS / BIN は、今いる場所を SD カードのそのフォルダにしてから起動する (ゲームが同じフォルダのファイルを名前だけで読めるように)
        int k = p.LastIndexOf('\\');
        string dir = p.Substring(0, k), name = p.Substring(k + 1);
        if (ext == ".BAS") return SdApps.Wrap(dir, "RUN\"" + name + "\"", false);
        if (ext == ".BIN") return SdApps.Wrap(dir, "CLEAR 200,&HBFFF:BLOAD\"" + name + "\",R", false);
        // COM (MSX-DOS のプログラム。SofaRun など) は、そのフォルダで MSX-DOS を起動して動かす (MSX-DOS の起動ファイルは SD カードにある)
        if (ext == ".COM") return SdApps.Wrap(dir, "CALL SYSTEM(\"" + Path.GetFileNameWithoutExtension(name) + "\")", false);
        // DSK は Nextor の CALL MAPDRV で A: に重ねて (A: の ESERAMair は MSX をリセットするまで隠れる)、
        //  DSK の中の AUTOEXEC.BAS を動かす (2026-12-14 に実機で確認)。ブートセクタから起動する DSK は動かない
        if (ext == ".DSK") return "CALL MAPDRV(\"A:\",\"" + p + "\"):RUN\"A:AUTOEXEC.BAS\"";
        return null;
    }

    // SD カードのアプリをランチャーに登録する (ESERAMair には起動ファイル <ID>.APP だけを置く)
    //  loc = ShelfApp.Loc ("S<パス>" / "D<パス>")
    public static void Register(EseramClient c, string id, string title, string boot, Action<string> log, string loc = "")
    {
        var def = new AppDef { Id = id.ToUpperInvariant(), Title = MsxChars.Normalize(title), Boot = boot, Loc = loc ?? "" };
        def.Validate("登録");
        MsxText.Basic("10 " + boot, "起動の行");
        new Shelf(c).Add(new[] { def }, log);
    }
}

// ---------------------------------------------------------------- SD カードに置くアプリ
//  「SD カードへ移す」: アプリのファイルを SD カードの <ドライブ>\APPS\<ID> に置き、ESERAMair には起動ファイル (<ID>.APP) だけを残す
//  「SD 作業フォルダ」: アプリは ESERAMair のまま、今いる場所を SD カードのフォルダにしてから起動する
//     (アプリが名前だけで読み書きするファイル = 一時ファイルやテストデータが SD カードに入る。自分のファイルは "A:" を付けて読む)
//  どちらも、フォルダに小さな AIRDESK.BAS を置く (アプリが RUN"AIRDESK.BAS" で戻ってきたとき、A: のランチャーに戻すため)
public static class SdApps
{
    public const string Root = "APPS";
    public const string StubName = "AIRDESK.BAS";
    // parent = 移す先に選んだフォルダ ("APPS"、"GAMES\MSX2" など。"" = いちばん上)
    public static string Rel(string id, string parent = Root) { parent = (parent ?? "").Trim('\\'); return (parent.Length > 0 ? parent + "\\" : "") + id.ToUpperInvariant(); }
    // 場所 ("B:\APPS\X") -> SD カードの中のフォルダ ("APPS\X")
    public static string RelOf(string where) { return where.Length > 2 && where[1] == ':' ? where.Substring(2).Trim('\\') : where.Trim('\\'); }

    // 起動の行の前に、今いる場所を SD カードのフォルダ (dir = "B:\APPS\X" など) にする命令を付ける
    //  bodyOnA = アプリ本体は ESERAMair のまま (作業フォルダ): 起動の行のファイル名 (RUN / LOAD / BLOAD) に A: を付ける
    public static string Wrap(string dir, string boot, bool bodyOnA)
    {
        string drv = dir.Substring(0, 2), path = dir.Length > 2 ? dir.Substring(2) : "\\";
        if (bodyOnA) boot = Regex.Replace(boot, "\\b(?:BLOAD|LOAD|RUN) *\"(?![A-Za-z]:)", m => m.Value + "A:", RegexOptions.IgnoreCase);
        return "CALL CHDRV(\"" + drv + "\"):CALL CHDIR(\"" + path + "\"):" + boot;
    }

    // SD カードのフォルダに置く AIRDESK.BAS: A: (ESERAMair) に戻って、いつもの戻り方でランチャーを読む
    public static byte[] ReturnStub() { return MsxText.Basic("10 CALL CHDRV(\"A:\")\n" + AppDef.ReturnLine, StubName); }

    // 起動ファイルの中身から場所を見つける (場所の欄がない前の版で SD カードのものを登録していたとき)。見つからなければ null
    public static string GuessLoc(string app)
    {
        var m = Regex.Match(app, "CALL MAPDRV\\(\"A:\",\"([^\"]+)\"\\)", RegexOptions.IgnoreCase);
        if (m.Success) return "D" + m.Groups[1].Value;
        m = Regex.Match(app, "^10 (?:CLEAR [^:\"]*:BLOAD|RUN) ?\"([B-Zb-z]:\\\\[^\"]+)\"", RegexOptions.Multiline);
        if (m.Success) return "S" + m.Groups[1].Value;
        return null;
    }

    // アプリを SD カードのフォルダ rel ("APPS\CYBERMEM" など) へ移す (もう移してあれば、SD カードのファイルを書き直す)
    public static void Move(SdLink s, EseramClient c, AppDef app, string rel, Action<string> log, Action<long, long> progress)
    {
        long need = app.Files.Sum(f => (f.Length + 1023) / 1024) + 64;
        if (need > s.FreeKb) throw new Exception(string.Format("SD カードの空きが足りません (必要 約 {0}KB / 空き {1}KB)", need, s.FreeKb));
        s.EnsureDirs(rel);
        foreach (var f in app.Files)
        {
            var data = f.Load();
            s.Put(rel + "\\" + f.Name, data, progress);
            if (log != null) log("  SD カードに書き込みました: " + s.Full(rel + "\\" + f.Name) + " (" + data.Length + " バイト)");
        }
        s.Put(rel + "\\" + StubName, ReturnStub(), null);
        string dir = s.Full(rel);
        var def = new AppDef { Id = app.Id, Title = app.Title, Boot = Wrap(dir, app.Boot, false), Loc = "S" + dir, Hidden = app.Hidden };
        new Shelf(c).Add(new[] { def }, log);
        // ESERAMair に残っているアプリのファイルを消す (SD カードに書けたあとで)
        var have = new HashSet<string>(c.ListFiles().Select(x => x.Key.ToUpperInvariant()));
        foreach (var f in app.Files)
            if (have.Contains(f.Name)) { c.DeleteFile(f.Name); if (log != null) log("  ESERAMair から消しました: " + f.Name); }
    }

    // 作業フォルダを使うようにする (アプリのファイルは ESERAMair に書く)。withFiles = false なら起動ファイルと一覧だけ書き直す
    public static void UseWork(SdLink s, EseramClient c, AppDef app, string rel, bool withFiles, Action<string> log)
    {
        s.EnsureDirs(rel);
        s.Put(rel + "\\" + StubName, ReturnStub(), null);
        string dir = s.Full(rel);
        var def = new AppDef { Id = app.Id, Title = app.Title, Boot = Wrap(dir, app.Boot, true), Loc = "W" + dir, Hidden = app.Hidden };
        if (withFiles) def.Files.AddRange(app.Files);
        new Shelf(c).Add(new[] { def }, log);
    }
}
