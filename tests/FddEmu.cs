// FDDLINK.BIN を Z80 エミュレータで動かし、PC 側の役もこのプログラムがやって確かめる。
//  usage: FddEmu.exe <FDDLINK.BIN>
//  BIOS (CHPUT / CHSNS / CHGET / KILBUF / RDSLT / CALSLT)、BDOS (FCB のファイル、絶対セクタ、Nextor の _GDLI / _GDRVR / _FORMAT) をまねる。
//  ディスク ROM の CHOICE (4019h) / DSKFMT (401Ch) は CALSLT で呼ばれたときにまねる。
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
    static bool noNextorFormat;         // true なら _FORMAT で選択肢が取れない (ディスク ROM を直接呼ぶ)
    static bool writeProtect;
    static string formatPath;           // 最後のフォーマットの方法 ("NEXTOR" / "DSKFMT")
    static byte[] choiceStr = Encoding.ASCII.GetBytes("1 - 1 side\r\n2 - 2 sides\r\n\0");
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
            case 0x000C:                                            // RDSLT (A = スロット, HL = アドレス)
                if (cpu.A != 0x8B || cpu.HL < 0x7F00 || cpu.HL >= 0x7F00 + choiceStr.Length) throw new Exception("想定外の RDSLT " + cpu.A.ToString("X2") + ":" + cpu.HL.ToString("X4"));
                cpu.A = choiceStr[cpu.HL - 0x7F00];
                break;
            case 0x001C:                                            // CALSLT (IY の上位 = スロット, IX = アドレス)
                if (cpu.IY >> 8 != 0x8B) throw new Exception("CALSLT のスロットが FDD ではない: " + cpu.IY.ToString("X4"));
                if (cpu.IX == 0x4019) cpu.HL = 0x7F00;              // CHOICE
                else if (cpu.IX == 0x401C)                          // DSKFMT (A = 選択, D = ドライブ, HL / BC = 作業領域)
                {
                    if (cpu.D != 0) throw new Exception("DSKFMT のドライブ番号: " + cpu.D);
                    CheckWork(cpu.HL, cpu.BC);
                    int err = Format(cpu.A);
                    formatPath = "DSKFMT";
                    if (err < 0) cpu.F &= 0xFE; else { cpu.F |= 0x01; cpu.A = (byte)err; }
                }
                else throw new Exception("想定外の CALSLT " + cpu.IX.ToString("X4"));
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
                    if (cpu.A == 1) { cpu.Mem[hl] = 1; cpu.Mem[hl + 1] = 0x8B; cpu.Mem[hl + 2] = 0xFF; cpu.Mem[hl + 3] = 0; }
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
            case 0x67:                                              // _FORMAT (B = ドライブ 1 = A:, A = 0: 選択肢 / 1..9: フォーマット)
                {
                    if (cpu.B != 2) throw new Exception("_FORMAT のドライブが FDD (B:) ではない: " + cpu.B);
                    if (cpu.A == 0)
                    {
                        if (noNextorFormat) { cpu.HL = 0; cpu.B = 0; }
                        else { cpu.B = 0x8B; cpu.HL = 0x7F00; }
                        cpu.A = 0;
                        break;
                    }
                    if (noNextorFormat) throw new Exception("選択肢が取れないのに _FORMAT でフォーマットした");
                    CheckWork(cpu.HL, cpu.DE);
                    int err = Format(cpu.A);
                    formatPath = "NEXTOR";
                    cpu.A = (byte)(err < 0 ? 0 : err == 0 ? 0xF8 : err == 2 ? 0xFC : 0xFE);
                    break;
                }
            default: throw new Exception("想定外の BDOS " + cpu.C.ToString("X2"));
        }
    }

    static void CheckWork(int addr, int len)
    {
        if (addr < 0x8000 || addr + len > 0xC000 || len < 4096) throw new Exception("フォーマットの作業領域がおかしい: " + addr.ToString("X4") + " " + len);
    }

    // フォーマット: -1 = 成功、0 以上 = ディスク ROM のエラーの種類 (0 = 書き込み禁止, 2 = ディスクなし)
    static int Format(int choice)
    {
        if (floppy == null) return 2;
        if (writeProtect) return 0;
        if (choice == 1) floppy = MakeBlank(720, 0xF8);
        else if (choice == 2) floppy = MakeBlank(1440, 0xF9);
        else return 12;
        return -1;
    }

    static byte[] MakeBlank(int total, byte media)
    {
        var d = new byte[total * 512];
        d[0x13] = (byte)total; d[0x14] = (byte)(total >> 8); d[0x15] = media;
        return d;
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
    // PC の役: FORMAT n を送る。確認には key で答える
    static string FormatReq(int n, byte key)
    {
        seq++;
        Req("FDDLINK " + seq + " FORMAT " + n);
        Run(70);
        if (Sts() == "FDDLINK " + seq + " BUSY CONFIRM\r\n")
        {
            keys.Enqueue(key);
            Run(70);
        }
        return Sts();
    }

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

    // src\airdeskq.inc (PC から終わらせる依頼に答える部品) を tests\aqtest.asm で確かめる
    static int AqTest()
    {
        Func<string> sts = () => files.ContainsKey("AIRDESK.STS") ? Encoding.ASCII.GetString(files["AIRDESK.STS"]) : null;
        Action<string> req = s => files["AIRDESK.REQ"] = Encoding.ASCII.GetBytes(s + "\r\n");
        Console.WriteLine("--- airdeskq.inc");
        Boot();
        req("AIRDESK 5 QUIT");
        Run(300);
        Check(!exited && sts() == null, "起動したときに残っていた QUIT では終わらない");
        req("AIRDESK 6 RUN AIRDECK"); Run(130);
        Check(!exited && sts() == "AIRDESK 6 BUSY\r\n", "RUN には BUSY: " + sts());
        req("AIRDESK 7 HOLD 4"); Run(130);
        Check(!exited && sts() == "AIRDESK 7 HOLD\r\n", "HOLD: " + sts());
        req("AIRDESK 8 QUIT"); Run(130);
        Check(!exited && sts() == "AIRDESK 7 HOLD\r\n", "HOLD の間は読まない");
        Run(400);
        Check(exited && sts() == "AIRDESK 8 OK\r\n", "HOLD のあとの QUIT で終わる: " + sts());
        Check(cpu.SP == 0xF000, "スタックが元どおり");
        Boot();
        Run(300);
        req("AIRDESK 1 QUIT"); Run(130);
        Check(exited && sts() == "AIRDESK 1 OK\r\n", "起動時にファイルがなくても、あとの QUIT で終わる: " + sts());
        Boot();
        Run(10);
        req("AIRDESK 9  HOLD  2"); Run(130);
        req("AIRDESK 10 QUIT"); Run(130);
        Check(!exited, "空白が多くても HOLD を読む (2 秒)");
        Run(300);
        Check(exited && sts() == "AIRDESK 10 OK\r\n", "HOLD 2 秒のあと QUIT で終わる: " + sts());
        if (fail > 0) { Console.WriteLine(fail + " 件失敗"); return 1; }
        Console.WriteLine("all passed");
        return 0;
    }

    public static int Main(string[] args)
    {
        bin = System.IO.File.ReadAllBytes(args[0]);
        if (args.Length > 1 && args[1] == "aq") return AqTest();

        Console.WriteLine("--- 起動");
        Boot();
        floppy = MakeDisk(1440, 0xF9, 1);
        Req("FDDLINK 5 INFO");                  // 起動前から残っている依頼
        Run(150);
        Check(Screen().Contains("FDD: B:") && Screen().Contains("ESERAMair: A:"), "FDD = B:、ESERAMair = A: と表示");
        Check(Sts() == "FDDLINK 5 READY\r\n", "起動前の依頼は実行せず、起動したことを知らせる: " + Sts());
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

        Console.WriteLine("--- FORMAT: 選択肢 (Nextor の _FORMAT)");
        floppy = MakeDisk(720, 0xF8, 11);
        r = FormatReq(0, 0);
        Check(r == "FDDLINK " + seq + " CHOICES 1 - 1 side|2 - 2 sides|\r\n", "選択肢を返す: " + r);

        Console.WriteLine("--- FORMAT 2 (Nextor の _FORMAT)");
        formatPath = null;
        r = FormatReq(2, 13);
        Check(r == "FDDLINK " + seq + " DONE\r\n", "フォーマットした: " + r);
        Check(formatPath == "NEXTOR", "_FORMAT を使う: " + formatPath);
        Check(Screen().Contains("ﾌｫｰﾏｯﾄ ｼﾏｽ"), "MSX で確認する");
        seq++; Req("FDDLINK " + seq + " INFO"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " INFO 1440 249\r\n", "2DD になった: " + Sts());

        Console.WriteLine("--- FORMAT で ESC");
        before = (byte[])floppy.Clone();
        formatPath = null;
        r = FormatReq(1, 27);
        Check(r == "FDDLINK " + seq + " ABORT\r\n", "中止を返す: " + r);
        Check(formatPath == null && floppy.SequenceEqual(before), "フォーマットしない");

        Console.WriteLine("--- FORMAT: 書き込み禁止 (Nextor)");
        writeProtect = true;
        r = FormatReq(2, 13);
        Check(r == "FDDLINK " + seq + " ERR FMTFAIL 248\r\n", "FMTFAIL: " + r);
        writeProtect = false;

        Console.WriteLine("--- FORMAT: _FORMAT で選択肢が取れない構成 (ディスク ROM)");
        noNextorFormat = true;
        r = FormatReq(0, 0);
        Check(r == "FDDLINK " + seq + " CHOICES 1 - 1 side|2 - 2 sides|\r\n", "ディスク ROM から選択肢: " + r);
        formatPath = null;
        r = FormatReq(1, 13);
        Check(r == "FDDLINK " + seq + " DONE\r\n" && formatPath == "DSKFMT", "DSKFMT でフォーマット: " + r + " " + formatPath);
        Check(floppy.Length == 720 * 512 && floppy[0x15] == 0xF8, "1DD になった");
        writeProtect = true;
        r = FormatReq(2, 13);
        Check(r == "FDDLINK " + seq + " ERR FMTFAIL 0\r\n", "書き込み禁止: " + r);
        writeProtect = false;
        noNextorFormat = false;

        Console.WriteLine("--- FORMAT: 選択の番号がおかしい");
        r = FormatReq(10, 13);
        Check(r == "FDDLINK " + seq + " ERR CHOICE\r\n", "CHOICE: " + r);

        Console.WriteLine("--- 知らない命令");
        seq++; Req("FDDLINK " + seq + " ERASE"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " ERR COMMAND\r\n", "COMMAND: " + Sts());

        Console.WriteLine("--- PING");
        seq++; Req("FDDLINK " + seq + " PING"); Run(70);
        Check(Sts() == "FDDLINK " + seq + " DONE\r\n" && !exited, "動いていれば DONE: " + Sts());

        Console.WriteLine("--- ESC で終了");
        keys.Enqueue(27);
        Run(70);
        Check(exited, "BASIC に戻る");
        Check((cpu.Mem[0xF323] | cpu.Mem[0xF324] << 8) == 0xF100, "ディスクエラーの処理を元に戻す");

        Console.WriteLine("--- QUIT (PC から終わらせる)");
        Boot();
        Run(150);
        Check(Sts() == "FDDLINK 0 READY\r\n", "依頼が残っていないときの READY: " + Sts());
        Req("FDDLINK 7 QUIT"); Run(70);
        Check(Sts() == "FDDLINK 7 DONE\r\n" && exited, "DONE を返して BASIC に戻る: " + Sts());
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
