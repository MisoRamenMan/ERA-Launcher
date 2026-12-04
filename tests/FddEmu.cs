// FDDLINK.BIN を Z80 エミュレータで動かし、PC 側の役もこのプログラムがやって確かめる。
//  usage: FddEmu.exe <FDDLINK.BIN>
//  BIOS (CHPUT / CHSNS / CHGET / KILBUF)、BDOS (FCB のファイル、絶対セクタ、Nextor の _GDLI / _GDRVR) をまねる。
//  ESERAMair = A: (Nextor のドライバ)、内蔵 FDD = B: (MSX-DOS のドライバ、スロット 3-2)。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class FddEmu
{
    static Z80 cpu;
    static byte[] bin;
    static Dictionary<string, byte[]> files;
    static byte[] floppy;               // null = ディスクなし
    static int badSector = -1;          // このセクタを含む読み書きはエラー
    static bool fddIsNextor;            // true なら FDD が見つからない構成
    static int dta;
    static List<byte> console;
    static Queue<byte> keys;
    static bool exited, blocked;
    const ushort Sentinel = 0xFFFE;
    static int fail;
    static Encoding sjis = Encoding.GetEncoding(932);

    static void Check(bool ok, string msg)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg);
        if (!ok) fail++;
    }

    static void Boot()
    {
        cpu = new Z80();
        files = new Dictionary<string, byte[]>();
        console = new List<byte>();
        keys = new Queue<byte>();
        exited = false; blocked = false; dta = 0x80;
        int start = bin[1] | bin[2] << 8;
        Array.Copy(bin, 7, cpu.Mem, start, bin.Length - 7);
        cpu.Mem[0xF323] = 0x00; cpu.Mem[0xF324] = 0xF1;   // DISKVE (元のポインタ)
        cpu.Trap = Trap;
        cpu.SP = 0xF000;
        cpu.Push(Sentinel);
        cpu.PC = (ushort)start;
        cpu.IFF = true;
    }

    // frames 回の割り込み (halt) か、キー待ちか、終了まで動かす
    static void Run(int frames)
    {
        long guard = 0;
        blocked = false;
        while (frames > 0 && !exited && !blocked)
        {
            if (cpu.PC == Sentinel) { exited = true; break; }
            cpu.Step();
            if (cpu.Halted)
            {
                cpu.Halted = false;
                frames--;
            }
            if (++guard > 200000000) throw new Exception("止まらない (PC=" + cpu.PC.ToString("X4") + ")");
        }
    }

    static bool Trap(ushort pc)
    {
        if (pc >= 0x0200 && pc != 0xF37D) return false;
        switch (pc)
        {
            case 0xF37D: Bdos(); break;
            case 0x00A2: console.Add(cpu.A); break;
            case 0x0156: keys.Clear(); break;                       // KILBUF
            case 0x009C:                                            // CHSNS: キーがなければ Z
                if (keys.Count > 0) cpu.F &= 0xBF; else cpu.F |= 0x40;
                break;
            case 0x009F:                                            // CHGET
                if (keys.Count == 0) { blocked = true; return true; }   // キーが来るまでここで止める
                cpu.A = keys.Dequeue();
                break;
            default: throw new Exception("想定外の BIOS 呼び出し " + pc.ToString("X4"));
        }
        cpu.PC = cpu.Pop();
        return true;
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
        switch (cpu.C)
        {
            case 0x0F:
                {
                    byte[] f;
                    if (!files.TryGetValue(FcbName(fcb), out f)) { cpu.A = 0xFF; break; }
                    cpu.Mem[fcb + 0x0E] = 128; cpu.Mem[fcb + 0x0F] = 0;
                    int len = f.Length;
                    cpu.Mem[fcb + 0x10] = (byte)len; cpu.Mem[fcb + 0x11] = (byte)(len >> 8);
                    cpu.Mem[fcb + 0x12] = (byte)(len >> 16); cpu.Mem[fcb + 0x13] = (byte)(len >> 24);
                    cpu.A = 0;
                    break;
                }
            case 0x10: cpu.A = 0; break;
            case 0x16: files[FcbName(fcb)] = new byte[0]; cpu.Mem[fcb + 0x0E] = 128; cpu.Mem[fcb + 0x0F] = 0; cpu.A = 0; break;
            case 0x19: cpu.A = 0; break;                            // 今のドライブ = A:
            case 0x1A: dta = cpu.DE; break;
            case 0x27:
                {
                    byte[] f = files[FcbName(fcb)];
                    int rs = Rs(fcb), rr = Rr(fcb);
                    int want = cpu.HL * rs, pos = rr * rs;
                    int n = Math.Max(0, Math.Min(want, f.Length - pos));
                    if (dta + n > 0x10000) throw new Exception("DTA があふれる");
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
            case 0x2F:
            case 0x30:
                {
                    int sec = cpu.DE, n = cpu.H, drive = cpu.L;
                    if (drive != 1) throw new Exception("FDD (B:) 以外への絶対セクタの読み書き: " + drive);
                    if (dta < 0x8000 || dta + n * 512 > 0xC000) throw new Exception("DTA の場所がおかしい: " + dta.ToString("X4"));
                    bool bad = floppy == null || (badSector >= sec && badSector < sec + n) || (sec + n) * 512 > floppy.Length;
                    if (bad) { DiskError(); cpu.A = 0; break; }      // Disk BASIC の DOS1 のように、エラー処理ルーチンを呼んで「無視」で戻る
                    if (cpu.C == 0x2F) Array.Copy(floppy, sec * 512, cpu.Mem, dta, n * 512);
                    else Array.Copy(cpu.Mem, dta, floppy, sec * 512, n * 512);
                    cpu.A = 0;
                    break;
                }
            case 0x79:                                              // _GDLI
                {
                    int hl = cpu.HL;
                    for (int i = 0; i < 64; i++) cpu.Mem[hl + i] = 0;
                    if (cpu.A == 0) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x01; cpu.Mem[hl + 2] = 0xFF; }
                    if (cpu.A == 1) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x8B; cpu.Mem[hl + 2] = 0xFF; }
                    cpu.A = 0;
                    break;
                }
            case 0x78:                                              // _GDRVR (A = 0: D = スロット, E = セグメント)
                {
                    if (cpu.A != 0) throw new Exception("_GDRVR は A=0 で呼ぶはず");
                    int hl = cpu.HL;
                    for (int i = 0; i < 64; i++) cpu.Mem[hl + i] = 0;
                    cpu.Mem[hl] = cpu.D; cpu.Mem[hl + 1] = cpu.E;
                    cpu.Mem[hl + 4] = (byte)(cpu.D == 0x01 || fddIsNextor ? 0x85 : 0x00);
                    cpu.A = 0;
                    break;
                }
            default: throw new Exception("想定外の BDOS " + cpu.C.ToString("X2"));
        }
    }

    // DISKVE が指すルーチンを呼ぶ (C = エラーの種類)。戻ってきたら BDOS の呼び出し元へ
    static void DiskError()
    {
        int p = cpu.Mem[0xF323] | cpu.Mem[0xF324] << 8;
        int routine = cpu.Mem[p] | cpu.Mem[p + 1] << 8;
        ushort ret = cpu.PC;
        // BDOS の Trap の中なので、ルーチンを直接実行する
        var saveSp = cpu.SP;
        cpu.Push(0xFFFC);
        cpu.PC = (ushort)routine;
        cpu.C = 2;
        cpu.A = 1;
        int guard = 0;
        while (cpu.PC != 0xFFFC && guard++ < 10000) cpu.Step();
        if (cpu.PC != 0xFFFC) throw new Exception("DISKVE のルーチンが戻らない");
        if (cpu.C != 0) throw new Exception("DISKVE は「無視」(C=0) で戻るはず: C=" + cpu.C);
        cpu.PC = ret;
    }

    static string Sts() { byte[] b; return files.TryGetValue("DCPY.STS", out b) ? Encoding.ASCII.GetString(b) : null; }
    static string Screen() { return sjis.GetString(console.ToArray()); }
    static void Req(string s) { files["DCPY.REQ"] = Encoding.ASCII.GetBytes(s + "\r\n"); }

    static byte[] MakeDisk(int total, byte media, int seed)
    {
        var d = new byte[total * 512];
        new Random(seed).NextBytes(d);
        d[0x13] = (byte)total; d[0x14] = (byte)(total >> 8); d[0x15] = media;
        return d;
    }

    // PC の役: DSK を 288 セクタずつ送って書き込ませる。最初の確認には key で答える
    static int seq = 10;
    static string WriteDsk(byte[] dsk, byte key, bool sendData = true)
    {
        int total = dsk.Length / 512;
        for (int k = 0, first = 0; first < total; k++, first += 288)
        {
            int count = Math.Min(288, total - first);
            if (sendData) files["DCPY.DAT"] = dsk.Skip(first * 512).Take(count * 512).ToArray();
            seq++;
            Req(string.Format("FDDLINK {0} WRITE {1} {2} {3} {4}", seq, k, first, count, total));
            Run(70);
            if (first == 0 && Sts() == "FDDLINK " + seq + " BUSY CONFIRM\r\n")
            {
                keys.Enqueue(key);
                Run(70);
            }
            if (Sts() != "FDDLINK " + seq + " DONE\r\n") return Sts();
        }
        return Sts();
    }

    static byte[] ReadDsk(int total)
    {
        var all = new List<byte>();
        for (int k = 0, first = 0; first < total; k++, first += 288)
        {
            int count = Math.Min(288, total - first);
            seq++;
            Req(string.Format("FDDLINK {0} READ {1} {2} {3}", seq, k, first, count));
            Run(70);
            if (Sts() != "FDDLINK " + seq + " DONE\r\n") throw new Exception("READ に失敗: " + Sts());
            all.AddRange(files["DCPY.DAT"]);
        }
        return all.ToArray();
    }

    public static int Main(string[] args)
    {
        bin = System.IO.File.ReadAllBytes(args[0]);

        Console.WriteLine("--- 起動");
        Boot();
        floppy = MakeDisk(1440, 0xF9, 1);
        Req("FDDLINK 5 INFO");                  // 起動前から残っている依頼
        Run(150);
        Check(Screen().Contains("FDD: B:") && Screen().Contains("ESERAMair: A:"), "FDD = B:、ESERAMair = A: と表示");
        Check(Sts() == null, "起動前の依頼は実行しない");
        Check((cpu.Mem[0xF323] | cpu.Mem[0xF324] << 8) != 0xF100, "ディスクエラーの処理を差し替える");

        Console.WriteLine("--- INFO");
        seq = 6; Req("FDDLINK 6 INFO"); Run(70);
        Check(Sts() == "FDDLINK 6 INFO 1440 249\r\n", "総セクタ数とメディア ID: " + Sts());

        Console.WriteLine("--- WRITE (720KB)");
        var dsk = MakeDisk(1440, 0xF9, 2);
        string r = WriteDsk(dsk, 13);
        Check(r != null && r.EndsWith(" DONE\r\n"), "最後まで書いた: " + r);
        Check(floppy.SequenceEqual(dsk), "FDD の中身が DSK と同じ");
        Check(Screen().Contains("ｶｷｺﾐﾏｽ") && Screen().Contains("ｵﾜﾘﾏｼﾀ"), "確認とおわりの表示");

        Console.WriteLine("--- READ (720KB)");
        floppy = MakeDisk(1440, 0xF9, 3);
        var got = ReadDsk(1440);
        Check(got.SequenceEqual(floppy), "吸い出した DSK が FDD と同じ");

        Console.WriteLine("--- READ (360KB の FDD)");
        floppy = MakeDisk(720, 0xF8, 4);
        seq++; Req("FDDLINK " + seq + " INFO"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " INFO 720 248\r\n", "1DD の INFO: " + Sts());
        Check(ReadDsk(720).SequenceEqual(floppy), "1DD を吸い出せる");

        Console.WriteLine("--- 確認で ESC");
        floppy = MakeDisk(1440, 0xF9, 5);
        var before = (byte[])floppy.Clone();
        r = WriteDsk(MakeDisk(1440, 0xF9, 6), 27);
        Check(r == "FDDLINK " + seq + " ABORT\r\n", "中止を返す: " + r);
        Check(floppy.SequenceEqual(before), "FDD は書き換えない");

        Console.WriteLine("--- フォーマットが違う");
        floppy = MakeDisk(720, 0xF8, 7);
        before = (byte[])floppy.Clone();
        r = WriteDsk(MakeDisk(1440, 0xF9, 8), 13);
        Check(r == "FDDLINK " + seq + " ERR FORMAT 720\r\n", "FORMAT エラー: " + r);
        Check(floppy.SequenceEqual(before), "FDD は書き換えない");

        Console.WriteLine("--- ディスクなし");
        floppy = null;
        seq++; Req("FDDLINK " + seq + " INFO"); Run(70);
        Check(Sts() != null && Sts().StartsWith("FDDLINK " + seq + " ERR READ 0 "), "読めないとき: " + Sts());

        Console.WriteLine("--- 書き込みエラー");
        floppy = MakeDisk(1440, 0xF9, 9);
        badSector = 300;
        r = WriteDsk(MakeDisk(1440, 0xF9, 10), 13);
        Check(r == "FDDLINK " + seq + " ERR WRITE 288 2\r\n", "どこで失敗したか返す: " + r);
        badSector = -1;

        Console.WriteLine("--- DCPY.DAT がない");
        files.Remove("DCPY.DAT");
        seq++; Req("FDDLINK " + seq + " WRITE 1 288 288 1440"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " ERR NODATA\r\n", "NODATA: " + Sts());

        Console.WriteLine("--- 知らない命令");
        seq++; Req("FDDLINK " + seq + " FORMAT"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " ERR COMMAND\r\n", "COMMAND: " + Sts());

        Console.WriteLine("--- ESC で終了");
        keys.Enqueue(27);
        Run(70);
        Check(exited, "BASIC に戻る");
        Check((cpu.Mem[0xF323] | cpu.Mem[0xF324] << 8) == 0xF100, "ディスクエラーの処理を元に戻す");

        Console.WriteLine("--- FDD がない構成");
        fddIsNextor = true;
        Boot();
        Run(30);
        Check(Screen().Contains("FDD ｶﾞ ﾐﾂｶﾘﾏｾﾝ"), "見つからないと表示");
        keys.Enqueue(32);
        Run(30);
        Check(exited, "キーで BASIC に戻る");
        fddIsNextor = false;

        Console.WriteLine(fail == 0 ? "all passed" : fail + " failed");
        return fail == 0 ? 0 : 1;
    }
}
