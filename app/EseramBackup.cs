// ESERAMair の丸ごとバックアップと復元 (画面なし)。画面は MainForm.cs、テストは tests\BackupTest.cs
//  保存するもの: SRAM 1MB 全部 (先頭 128KB = Nextor、残り 896KB = ディスク)。Web 画面の ROM Image Operation の Download と同じ中身
//  戻すもの: ディスクの 896KB だけ。Nextor とファームウェアは今の版のままにする
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// ---------------------------------------------------------------- ディスクの中身 (FAT12) を読む
public class FatImage
{
    public int Files;                       // フォルダの中も数える
    public long Used, Total;                // 使用と全体 (バイト。クラスタ単位)
    public int SystemSize;                  // 先頭の管理領域 (ブート + FAT + ルート) の大きさ
    public List<string> Broken = new List<string>();        // クラスタのつながりがおかしいファイル
    public Dictionary<string, long> Root = new Dictionary<string, long>();  // ルートのファイルと大きさ

    byte[] b; int off, cluster, clusters, fat, data;
    HashSet<int> seen;

    // disk = ディスクの先頭から。読めない形なら例外
    public static FatImage Parse(byte[] image, int offset)
    {
        var f = new FatImage { b = image, off = offset, seen = new HashSet<int>() };
        const string bad = "ESERAMair のディスクとして読めません (Nextor が入っていない、フォーマットしていない、など)";
        if (image.Length < offset + 512) throw new Exception(bad);
        int bps = f.W(11), spc = image[offset + 13], res = f.W(14), nfat = image[offset + 16], rootN = f.W(17), sectors = f.W(19), fatSec = f.W(22);
        if (bps != 512 || spc == 0 || (spc & (spc - 1)) != 0 || res == 0 || nfat == 0 || nfat > 2 || rootN == 0 || sectors == 0 || fatSec == 0
            || (long)sectors * 512 > image.Length - offset) throw new Exception(bad);
        f.fat = res * 512;
        int root = f.fat + nfat * fatSec * 512;
        f.data = root + (rootN * 32 + 511) / 512 * 512;
        f.SystemSize = f.data;
        f.cluster = spc * 512;
        f.clusters = (sectors * 512 - f.data) / f.cluster;
        if (f.clusters <= 0 || f.clusters > 4084 || (f.clusters + 2) * 3 / 2 + 1 > fatSec * 512) throw new Exception(bad);
        f.Total = (long)f.clusters * f.cluster;
        for (int c = 2; c < f.clusters + 2; c++) if (f.Next(c) != 0) f.Used += f.cluster;
        f.Dir(f.Slice(root, rootN * 32), "", 0);
        return f;
    }

    int W(int p) { return b[off + p] | b[off + p + 1] << 8; }
    int Next(int c) { int v = W(fat + c * 3 / 2); return (c & 1) == 0 ? v & 0xFFF : v >> 4; }
    byte[] Slice(int p, int n) { var r = new byte[n]; Buffer.BlockCopy(b, off + p, r, 0, n); return r; }

    // クラスタのつながり。範囲の外、ほかのファイルと同じクラスタ、輪になっているときは null
    List<int> Chain(int c)
    {
        var list = new List<int>();
        if (c == 0) return list;
        while (true)
        {
            if (c < 2 || c >= clusters + 2 || !seen.Add(c)) return null;
            list.Add(c);
            c = Next(c);
            if (c >= 0xFF8) return list;
        }
    }

    void Dir(byte[] d, string path, int depth)
    {
        for (int p = 0; p + 32 <= d.Length; p += 32)
        {
            if (d[p] == 0) return;
            int attr = d[p + 11];
            if (d[p] == 0xE5 || d[p] == '.' || (attr & 8) != 0) continue;
            string n = MsxText.Decode(d.Skip(p).Take(8).ToArray()).TrimEnd(), e = MsxText.Decode(d.Skip(p + 8).Take(3).ToArray()).TrimEnd();
            string name = path + n + (e.Length > 0 ? "." + e : "");
            long size = BitConverter.ToUInt32(d, p + 28);
            var chain = Chain(BitConverter.ToUInt16(d, p + 26));
            if ((attr & 16) != 0)
            {
                if (chain == null || chain.Count == 0 || depth > 16) { Broken.Add(name); continue; }
                Dir(chain.SelectMany(c => Slice(data + (c - 2) * cluster, cluster)).ToArray(), name + "\\", depth + 1);
                continue;
            }
            Files++;
            if (path.Length == 0) Root[name] = size;
            if (chain == null || chain.Count != (size + cluster - 1) / cluster) Broken.Add(name);
        }
    }
}

// ---------------------------------------------------------------- PC に保存したバックアップ
public class BackupFile
{
    public string Path, Memo = "", Sha = "";
    public bool Auto;               // 戻す前に自動で保存したもの
    public DateTime Time;
    public FatImage Disk;           // null = 読めない
    public string Label { get { return Time.ToString("yyyy/MM/dd HH:mm") + (Memo.Length > 0 ? "  " + Memo : ""); } }

    static string Info(string bin) { return System.IO.Path.ChangeExtension(bin, ".txt"); }

    public static string Hash(byte[] d)
    {
        using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(d)).Replace("-", "").ToLowerInvariant();
    }

    // 途中までのファイルが一覧に出ないよう、別の名前で書いてから名前を変える
    public static BackupFile Save(string dir, byte[] sram, string memo, bool auto)
    {
        Directory.CreateDirectory(dir);
        var t = DateTime.Now;
        string bin;
        while (true)
        {
            bin = System.IO.Path.Combine(dir, "ESERAMair-" + t.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bin");
            if (!File.Exists(bin)) break;
            t = t.AddSeconds(1);
        }
        memo = Regex.Replace(memo ?? "", @"\s+", " ").Trim();
        File.WriteAllBytes(bin + ".tmp", sram);
        string sha = Hash(sram);
        if (Hash(File.ReadAllBytes(bin + ".tmp")) != sha) throw new Exception("PC に正しく保存できませんでした: " + bin);
        File.WriteAllLines(Info(bin), new[] { "memo=" + memo, "auto=" + (auto ? "1" : "0"), "sha256=" + sha }, Encoding.UTF8);
        File.Move(bin + ".tmp", bin);
        return Read(bin);
    }

    public static BackupFile Read(string bin)
    {
        var f = new BackupFile { Path = bin };
        var m = Regex.Match(System.IO.Path.GetFileName(bin), @"(\d{8}-\d{6})");
        if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out f.Time)) f.Time = File.GetLastWriteTime(bin);
        if (File.Exists(Info(bin)))
            foreach (var l in File.ReadAllLines(Info(bin), Encoding.UTF8))
            {
                if (l.StartsWith("memo=")) f.Memo = l.Substring(5);
                else if (l == "auto=1") f.Auto = true;
                else if (l.StartsWith("sha256=")) f.Sha = l.Substring(7).Trim();
            }
        else f.Memo = System.IO.Path.GetFileName(bin);      // Web 画面で保存したものなど
        try { f.Disk = FatImage.Parse(DiskPart(File.ReadAllBytes(bin)), 0); } catch { }
        return f;
    }

    // 1MB (SRAM 全部) か 896KB (Web 画面の FAT Image) から、ディスクの部分を取り出す
    static byte[] DiskPart(byte[] d)
    {
        if (d.Length == EseramBackup.DiskSize) return d;
        if (d.Length != EseramBackup.SramSize) throw new Exception("バックアップの大きさが違います (" + d.Length + " バイト)");
        var r = new byte[EseramBackup.DiskSize];
        Buffer.BlockCopy(d, EseramBackup.DiskStart, r, 0, r.Length);
        return r;
    }

    // 戻すための中身。保存したときから変わっていたら例外
    public byte[] LoadDisk()
    {
        var d = File.ReadAllBytes(Path);
        if (Sha.Length > 0 && Hash(d) != Sha) throw new Exception("このバックアップは、保存したときから中身が変わっています (壊れています)。戻すのをやめました。");
        var r = DiskPart(d);
        FatImage.Parse(r, 0);
        return r;
    }

    // 新しい順
    public static List<BackupFile> List(string dir)
    {
        if (!Directory.Exists(dir)) return new List<BackupFile>();
        return new DirectoryInfo(dir).GetFiles("*.bin").Where(x => x.Length == EseramBackup.SramSize || x.Length == EseramBackup.DiskSize)
            .Select(x => Read(x.FullName)).OrderByDescending(x => x.Time).ToList();
    }

    public IEnumerable<string> Paths() { yield return Path; if (File.Exists(Info(Path))) yield return Info(Path); }
}

// ---------------------------------------------------------------- ESERAMair との読み書き
public class EseramBackup
{
    public const int SramSize = 0x100000, DiskStart = 0x20000, DiskSize = SramSize - DiskStart;
    const int ReadChunk = 0x10000, WriteChunk = 0x8000;

    readonly EseramClient c;
    readonly Action<string> log;
    readonly Action<string, int, int> step;     // 今していること、済んだ量、全体 (バイト)
    public int RetryMs = 1500, AskMs = 4000;

    public EseramBackup(EseramClient client, Action<string> log, Action<string, int, int> step)
    {
        c = client; this.log = log ?? (s => { }); this.step = step ?? ((s, a, b) => { });
    }

    byte[] ReadRam(int start, int size)
    {
        string why = "";
        for (int i = 0; i < c.TransientTries; i++)
        {
            if (i > 0) Thread.Sleep(RetryMs);
            var r = c.Request("GET", "/ram?start=" + start + "&size=" + size, null);
            if (r.Status == 200 && r.Bytes.Length == size) return r.Bytes;
            why = r.Status == 200 ? r.Bytes.Length + " / " + size + " バイト" : "HTTP " + r.Status;
        }
        throw new Exception("ESERAMair の SRAM を読めませんでした (" + why + ")");
    }

    // 書いて、読み戻して同じになるまで
    void WriteRam(int start, byte[] part)
    {
        string why = "";
        for (int i = 0; i < c.TransientTries; i++)
        {
            if (i > 0) Thread.Sleep(RetryMs);
            var r = c.Request("POST", "/ram?start=" + start, part);
            if (!r.Ok) { why = "HTTP " + r.Status; continue; }
            if (ReadRam(start, part.Length).SequenceEqual(part)) return;
            why = "読み戻すと中身が違います";
        }
        throw new Exception("ESERAMair の SRAM に書けませんでした (" + why + ")。DIP スイッチの書き込み禁止が ON になっていないかも確かめてください");
    }

    // SRAM 全部を読む。読んでいる間に MSX がディスクを書き換えていたら、最初から読み直す
    //  raw = true: ディスクとして読めなくても (壊れていても) そのまま返す
    byte[] ReadAll(string what, bool raw)
    {
        for (int t = 0; t < 3; t++)
        {
            var all = new byte[SramSize];
            step(what, 0, SramSize);
            for (int p = 0; p < SramSize; p += ReadChunk)
            {
                Buffer.BlockCopy(ReadRam(p, ReadChunk), 0, all, p, ReadChunk);
                step(what, p + ReadChunk, SramSize);
            }
            int sys;
            try { sys = FatImage.Parse(all, DiskStart).SystemSize; }
            catch { if (raw) return all; throw; }
            if (ReadRam(DiskStart, sys).SequenceEqual(all.Skip(DiskStart).Take(sys))) return all;
            log("読んでいる間にディスクが書き換わったので、読み直します");
        }
        throw new Exception("読んでいる間に MSX がディスクを書き換えています。MSX をランチャー画面か BASIC の Ok で止めてから、もう一度やってください");
    }

    // MSX のランチャーやアプリに、しばらくディスクを読まないよう頼む。返事がなければ (BASIC の Ok など) null
    string Hold(int seconds)
    {
        try { return new LauncherLink(c) { PollMs = Math.Min(500, AskMs / 4) }.Ask("HOLD " + seconds, AskMs); }
        catch (EseramTransientException) { throw; }
        catch (Exception ex) { log("MSX への依頼を書けませんでした (ディスクが壊れているのかもしれません): " + ex.Message); return null; }
    }

    BackupFile SaveNow(string dir, string memo, bool auto, out byte[] sram)
    {
        sram = ReadAll(auto ? "戻す前に、今の中身を保存中" : "丸ごとバックアップ中", auto);
        var f = BackupFile.Save(dir, sram, memo, auto);
        log("バックアップを保存しました: " + f.Path + (f.Disk != null ? " (" + f.Disk.Files + " 個)" : " (今のディスクは壊れていて読めないので、そのまま保存しました)"));
        if (f.Disk != null && f.Disk.Broken.Count > 0) log("注意: 壊れているファイルがあります: " + string.Join(", ", f.Disk.Broken.Take(10)));
        return f;
    }

    public BackupFile Backup(string dir, string memo)
    {
        string r = Hold(60);
        if (r == "HOLD") log("MSX に、しばらくディスクを読まないよう頼みました");
        else if (r != null) throw new Exception("MSX でアプリが動いています。ランチャー画面に戻してから、もう一度やってください");
        byte[] sram;
        return SaveNow(dir, memo, false, out sram);
    }

    // ディスクの中身を戻す。saveDir が null でなければ、先に今の中身を保存する
    //  戻り値 = 書き換えた量 (バイト)
    public int Restore(BackupFile from, string saveDir)
    {
        var disk = from.LoadDisk();
        var img = FatImage.Parse(disk, 0);
        // ランチャーやアプリが動いていると、覚えている古いディスクの情報で書き戻して壊すことがある
        if (Hold(1) != null)
            throw new Exception("MSX でランチャーが動いています。ランチャーを終わらせて BASIC の Ok にしてから、もう一度やってください (ディスクはまだ書き換えていません)");
        byte[] now = null;
        if (saveDir != null) SaveNow(saveDir, "(戻す前に自動で保存)", true, out now);

        // 今と違うところだけ書く。先頭の管理領域 (FAT とフォルダ) は最後に書く
        var parts = new List<int>();
        for (int p = DiskSize - WriteChunk; p >= 0; p -= WriteChunk)
            if (now == null || !disk.Skip(p).Take(WriteChunk).SequenceEqual(now.Skip(DiskStart + p).Take(WriteChunk))) parts.Add(p);
        try
        {
            for (int i = 0; i < parts.Count; i++)
            {
                step("ディスクに戻しています", i * WriteChunk, parts.Count * WriteChunk);
                WriteRam(DiskStart + parts[i], disk.Skip(parts[i]).Take(WriteChunk).ToArray());
            }
            // 書いている間に MSX が管理領域を書き換えていないか
            if (!ReadRam(DiskStart, img.SystemSize).SequenceEqual(disk.Take(img.SystemSize))) throw new Exception("戻している間に MSX がディスクを書き換えました");
        }
        catch (Exception ex)
        {
            throw new Exception("途中で止まりました。ESERAMair のディスクは、今は使えない状態かもしれません。\n\n" + ex.Message +
                "\n\nMSX の電源を入れ直して BASIC の Ok にしてから、同じバックアップをもう一度戻してください。");
        }
        step("ディスクに戻しています", 1, 1);
        log("バックアップを戻しました: " + from.Label + " (書き換えたのは " + parts.Count * WriteChunk / 1024 + " KB、読み戻して確認済み)");
        return parts.Count * WriteChunk;
    }
}
