// 丸ごとバックアップと復元 (app\EseramBackup.cs) を、このプログラムの中に置いた偽の ESERAMair を相手に確かめる。
//  usage: BackupTest.exe [実機から保存した 1MB のファイル ...]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

public static class BackupTest
{
    static int fail;
    static void Check(bool ok, string msg) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg); if (!ok) fail++; }
    static string Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex.Message; } }

    // ---- 偽の ESERAMair: /ram と、依頼のやりとりに使う /fat/files (SRAM とは別に持つ)
    static byte[] ram;
    static readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
    static readonly List<int> writes = new List<int>();
    static bool launcher, fatDead;              // ランチャーが返事をするか、ディスクが壊れていて書けないか
    static Action<int> onRead, onWrite;         // 読み書きの前に割り込む
    static int port;

    static void Serve(HttpListener l)
    {
        while (true)
        {
            HttpListenerContext x;
            try { x = l.GetContext(); } catch { return; }
            var q = x.Request; int code = 200; var outb = Encoding.UTF8.GetBytes("{\"result\":\"ok\"}");
            byte[] body = null;
            if (q.HasEntityBody) { var ms = new MemoryStream(); q.InputStream.CopyTo(ms); body = ms.ToArray(); }
            string path = q.Url.AbsolutePath;
            try
            {
                if (path == "/ram")
                {
                    int start = int.Parse(q.QueryString["start"] ?? "0");
                    if (q.HttpMethod == "GET")
                    {
                        if (onRead != null) onRead(start);
                        outb = ram.Skip(start).Take(int.Parse(q.QueryString["size"])).ToArray();
                    }
                    else { writes.Add(start); Buffer.BlockCopy(body, 0, ram, start, body.Length); if (onWrite != null) onWrite(start); }
                }
                else if (path.StartsWith("/fat/files/"))
                {
                    string n = path.Substring(11);
                    if (q.HttpMethod == "POST")
                    {
                        if (fatDead) code = 500;
                        else
                        {
                            files[n] = body;
                            if (launcher && n == "AIRDESK.REQ")
                            {
                                var m = Regex.Match(Encoding.ASCII.GetString(body), @"^AIRDESK (\d+) (\S+)");
                                files["AIRDESK.STS"] = Encoding.ASCII.GetBytes("AIRDESK " + m.Groups[1].Value + " " + m.Groups[2].Value + "\r\n");
                            }
                        }
                    }
                    else if (files.ContainsKey(n)) outb = files[n]; else code = 404;
                }
                else code = 404;
            }
            catch (ApplicationException) { code = 500; }
            x.Response.StatusCode = code; x.Response.ContentLength64 = outb.Length;
            x.Response.OutputStream.Write(outb, 0, outb.Length); x.Response.Close();
        }
    }

    // ---- 896KB の FAT12 (実機と同じ形: 1 クラスタ 1KB、FAT 3 セクタ x 2、ルート 112 個)
    const int Fat = 512, Root = 512 + 6 * 512, Data = Root + 112 * 32;
    static void SetFat(byte[] d, int c, int v)
    {
        for (int k = 0; k < 2; k++)
        {
            int p = Fat + k * 1536 + c * 3 / 2, w = d[p] | d[p + 1] << 8;
            w = (c & 1) == 0 ? (w & 0xF000) | v : (w & 0xF) | v << 4;
            d[p] = (byte)w; d[p + 1] = (byte)(w >> 8);
        }
    }
    static void Entry(byte[] d, int p, string n83, int attr, int cluster, int size)
    {
        Encoding.ASCII.GetBytes(n83).CopyTo(d, p); d[p + 11] = (byte)attr;
        BitConverter.GetBytes((ushort)cluster).CopyTo(d, p + 26); BitConverter.GetBytes(size).CopyTo(d, p + 28);
    }
    static byte[] Disk(int seed)
    {
        var d = new byte[EseramBackup.DiskSize];
        d[0] = 0xEB; d[12] = 2; d[13] = 2; d[14] = 1; d[16] = 2; d[17] = 112; d[20] = 7; d[21] = 0xF9; d[22] = 3;
        SetFat(d, 0, 0xFF9); SetFat(d, 1, 0xFFF);
        Entry(d, Root, "AUTOEXECBAS", 0x20, 2, 1500); SetFat(d, 2, 3); SetFat(d, 3, 0xFFF);
        Entry(d, Root + 32, "SAVES      ", 0x10, 4, 0); SetFat(d, 4, 0xFFF);
        Entry(d, Root + 64, "EMPTY   TXT", 0x20, 0, 0);
        Entry(d, Data + 2 * 1024, ".          ", 0x10, 4, 0); Entry(d, Data + 2 * 1024 + 32, "..         ", 0x10, 0, 0);
        Entry(d, Data + 2 * 1024 + 64, "GAME1   SAV", 0x20, 5, 1024); SetFat(d, 5, 0xFFF);
        var r = new byte[3000]; new Random(seed).NextBytes(r); Buffer.BlockCopy(r, 0, d, Data, 1500); Buffer.BlockCopy(r, 1500, d, Data + 3 * 1024, 1024);
        return d;
    }
    static byte[] Sram(byte[] disk, byte nextor)
    {
        var s = new byte[EseramBackup.SramSize];
        for (int i = 0; i < EseramBackup.DiskStart; i++) s[i] = nextor;
        disk.CopyTo(s, EseramBackup.DiskStart); return s;
    }
    static byte[] DiskOf(byte[] s) { return s.Skip(EseramBackup.DiskStart).ToArray(); }

    public static int Main(string[] a)
    {
        var rnd = new Random(); HttpListener l = null;
        for (int i = 0; ; i++) { port = rnd.Next(20000, 40000); l = new HttpListener(); l.Prefixes.Add("http://localhost:" + port + "/"); try { l.Start(); break; } catch { if (i > 20) throw; } }
        new Thread(() => Serve(l)) { IsBackground = true }.Start();
        string dir = Path.Combine(Path.GetTempPath(), "era-backup-" + Guid.NewGuid().ToString("N"));
        var log = new List<string>(); int last = 0; bool stepOk = true;
        Func<EseramBackup> New = () => new EseramBackup(new EseramClient("localhost:" + port) { TransientRetryMs = 10 }, s => log.Add(s), (w, d, t) => { last = d; if (d > t) stepOk = false; }) { RetryMs = 10, AskMs = 200 };
        try
        {
            var d1 = Disk(1); var fi = FatImage.Parse(d1, 0);
            Check(fi.Files == 3 && fi.Used == 4096 && fi.Root.Count == 2 && fi.Root["AUTOEXEC.BAS"] == 1500 && fi.Broken.Count == 0 && fi.SystemSize == Data, "FAT: フォルダの中も数える");
            var cross = (byte[])d1.Clone(); Entry(cross, Root + 64, "AIRDESK STS", 0x20, 3, 20);
            Check(FatImage.Parse(cross, 0).Broken.SequenceEqual(new[] { "AIRDESK.STS" }), "FAT: 同じクラスタを使うファイルを見つける");
            var loop = (byte[])d1.Clone(); SetFat(loop, 3, 2);
            Check(FatImage.Parse(loop, 0).Broken.Contains("AUTOEXEC.BAS"), "FAT: 輪になっていても止まらない");
            Check(Throws(() => FatImage.Parse(new byte[EseramBackup.DiskSize], 0)) != null, "FAT: ディスクでないものは断る");

            // バックアップ
            launcher = true; ram = Sram(d1, 0x11);
            var b1 = New().Backup(dir, " AirDeck を\r\n更新する前 ");
            Check(File.ReadAllBytes(b1.Path).SequenceEqual(ram) && b1.Memo == "AirDeck を 更新する前" && !b1.Auto && b1.Disk.Files == 3, "保存: 1MB がそのまま、メモは 1 行");
            Check(last == EseramBackup.SramSize && stepOk && log.Any(s => s.Contains("読まないよう頼みました")), "保存: 進み具合とランチャーへの依頼");
            Check(Encoding.ASCII.GetString(files["AIRDESK.REQ"]).Contains("HOLD 60"), "保存: HOLD を頼む");

            // 読んでいる間にディスクが書き換わる → 読み直す
            launcher = false; int n = 0;
            onRead = s => { if (s == 0xF0000 && n++ == 0) ram[EseramBackup.DiskStart + Root + 96] = 0xE5; };
            var b2 = New().Backup(dir, "");
            Check(File.ReadAllBytes(b2.Path).SequenceEqual(ram) && log.Any(s => s.Contains("読み直します")), "保存: 途中で書き換わったら読み直す");
            onRead = s => { if (s == 0xF0000) ram[EseramBackup.DiskStart + Root + 97]++; };
            int before = Directory.GetFiles(dir).Length;
            Check((Throws(() => New().Backup(dir, "")) ?? "").Contains("書き換えています") && Directory.GetFiles(dir).Length == before, "保存: ずっと書き換わるなら、やめて何も残さない");
            n = 0; onRead = s => { if (s == 0x30000 && n++ < 2) throw new ApplicationException(); };
            Check(Throws(() => New().Backup(dir, "")) == null, "保存: HTTP 500 はやり直す");
            onRead = null;

            // 復元
            launcher = true; ram = Sram(Disk(2), 0x22); var was = (byte[])ram.Clone(); writes.Clear();
            Check((Throws(() => New().Restore(b1, dir)) ?? "").Contains("BASIC の Ok") && ram.SequenceEqual(was) && writes.Count == 0, "復元: ランチャーが動いていたら断る");
            launcher = false; int cnt = BackupFile.List(dir).Count;
            int wrote = New().Restore(b1, dir);
            var list = BackupFile.List(dir);
            Check(DiskOf(ram).SequenceEqual(d1), "復元: ディスクが元どおり");
            Check(ram.Take(EseramBackup.DiskStart).All(x => x == 0x22) && writes.All(w => w >= EseramBackup.DiskStart), "復元: Nextor の部分には書かない");
            Check(list.Count == cnt + 1 && list[0].Auto && File.ReadAllBytes(list[0].Path).SequenceEqual(was), "復元: 先に今の中身を保存する");
            Check(wrote == 0x8000 && writes.Last() == EseramBackup.DiskStart, "復元: 違うところだけ書く");
            Check(New().Restore(list[0], null) == EseramBackup.DiskSize && ram.SequenceEqual(was) && BackupFile.List(dir).Count == cnt + 1, "復元: 保存しないときは全部書く (自動で保存したものにも戻せる)");
            Check(writes.Last() == EseramBackup.DiskStart, "復元: 管理領域は最後に書く");

            n = 0; onWrite = s => { if (n++ == 0) ram[s + 5] ^= 1; };
            New().Restore(b1, dir);
            Check(DiskOf(ram).SequenceEqual(d1), "復元: 化けて書かれたら書き直す");
            ram = Sram(Disk(2), 0x22); onWrite = s => { ram[s + 5] ^= 1; };
            Check((Throws(() => New().Restore(b1, dir)) ?? "").Contains("もう一度戻して"), "復元: 書けないときは知らせる");
            onWrite = null;

            // ディスクが壊れていても戻せる
            ram = Sram(new byte[EseramBackup.DiskSize], 0x22); fatDead = true;
            New().Restore(b1, dir);
            Check(DiskOf(ram).SequenceEqual(d1) && BackupFile.List(dir)[0].Disk == null, "復元: 今のディスクが壊れていても戻せる");
            fatDead = false;

            // 壊れたバックアップ、Web 画面で保存したもの
            var bytes = File.ReadAllBytes(b2.Path); bytes[0x90000] ^= 1; File.WriteAllBytes(b2.Path, bytes); was = (byte[])ram.Clone();
            Check((Throws(() => New().Restore(b2, dir)) ?? "").Contains("壊れています") && ram.SequenceEqual(was), "復元: 中身の変わったバックアップは断る");
            string web = Path.Combine(dir, "fatimage.bin"); File.WriteAllBytes(web, Disk(3)); File.WriteAllBytes(Path.Combine(dir, "x.bin"), new byte[100]);
            var w3 = BackupFile.List(dir).First(x => x.Path == web);
            New().Restore(w3, dir);
            Check(DiskOf(ram).SequenceEqual(Disk(3)) && w3.Memo == "fatimage.bin" && !BackupFile.List(dir).Any(x => x.Path.EndsWith("x.bin")), "一覧: Web 画面の 896KB も戻せる、違うファイルは出さない");
            Check(b1.Paths().Count() == 2 && BackupFile.List(Path.Combine(dir, "nai")).Count == 0, "一覧: 説明ファイルも組、フォルダがなければ空");

            foreach (var p in a)
            {
                var f = FatImage.Parse(File.ReadAllBytes(p), EseramBackup.DiskStart);
                Check(f.Broken.Count == 0 && f.Total == 910336, string.Format("実機の像 {0}: ルート {1} 個、全部で {2} 個、使用 {3} KB {4}", Path.GetFileName(p), f.Root.Count, f.Files, f.Used / 1024, string.Join(",", f.Broken)));
            }
        }
        finally { l.Stop(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        return fail == 0 ? 0 : 1;
    }
}
