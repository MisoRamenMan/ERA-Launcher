// アプリのアイコンを作る: app\AirDesk.ico (16/32/48/64/128/256) と docs\icon.png (256)
//  デザイン: 紺の角丸の上に、MSX の青い画面に出たランチャーの一覧 (カーソルと 3 行) と、右下に 3.5 インチ FD。
//  画面の上から WiFi の電波 (Air シリーズ共通)。
//  32x32 のドット絵として描き (色は MSX の 512 色の範囲)、大きいサイズは整数倍に拡大する。16x16 は専用に簡略化した図。
// ビルド: csc /r:System.Drawing.dll tools\MakeIcon.cs  実行: MakeIcon.exe <出力フォルダ (リポジトリの直下)>
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

static class MakeIcon
{
    // MSX の 3bit レベル (0-7) から色を作る
    static readonly int[] Lv = { 0, 36, 73, 109, 146, 182, 219, 255 };
    static Color C(int r, int g, int b) { return Color.FromArgb(Lv[r], Lv[g], Lv[b]); }

    static readonly Color Clear = Color.Transparent;
    static readonly Color Bg = C(1, 1, 3);
    static readonly Color Wave = C(3, 6, 7);
    static readonly Color FrameHi = C(6, 6, 7), FrameLo = C(4, 4, 5), Screen = C(1, 1, 6);
    static readonly Color Text = C(6, 6, 7), Sel = C(7, 7, 2), Cursor = C(7, 7, 7);
    static readonly Color Disk = C(7, 2, 1), DiskLo = C(4, 1, 0), Shutter = C(5, 5, 6), Slot = C(2, 2, 3), Label = C(7, 7, 7), LabelLine = C(5, 5, 6);

    static readonly string[] Wifi32 =
        {
            "....########....",
            "..##........##..",
            ".#....####....#.",
            "....##....##....",
            "................",
            ".......##.......",
            ".......##.......",
        };
    static readonly string[] Wifi16 =
    {
        "..####..",
        ".#....#.",
        "...##...",
    };

    // 3.5 インチ FD (左上 x0, y0、大きさ n。n = 13 / 8)
    static Color Floppy(int x, int y, int n)
    {
        if (x == n - 1 || y == n - 1) return DiskLo;            // 右と下の影
        if (n >= 13)
        {
            if (y <= 4 && x >= 3 && x <= 9) return (x >= 7 && x <= 8 && y >= 1 && y <= 3) ? Slot : Shutter;
            if (y >= 7 && x >= 2 && x <= 10) return (y == 9 || y == 11) ? LabelLine : Label;
            return Disk;
        }
        if (y <= 2 && x >= 2 && x <= 5) return x == 4 && y >= 1 ? Slot : Shutter;
        if (y >= 4 && x >= 1 && x <= 6) return Label;
        return Disk;
    }

    // 32x32 のドット (x, y は 0-31)
    static Color Px32(int x, int y)
    {
        if (!InRound(x, y, 32, 5)) return Clear;
        if (y >= 1 && y <= 7 && x >= 8 && x <= 23 && Wifi32[y - 1][x - 8] == '#') return Wave;
        // FD (画面の右下に重ねる) x 17-29, y 17-29
        if (x >= 17 && x <= 29 && y >= 17 && y <= 29) return Floppy(x - 17, y - 17, 13);
        // 画面 x 2-27, y 9-27 (枠 2 ドット)
        if (x >= 2 && x <= 27 && y >= 9 && y <= 27)
        {
            if (x == 2 || y == 9) return FrameHi;
            if (x == 27 || y == 27) return FrameLo;
            if (x == 3 || x == 26 || y == 10 || y == 26) return FrameLo;
            // 一覧: 3 行 (y 13-14 / 17-18 / 21-22)。2 行目が選ばれている
            int[] rows = { 13, 17, 21 };
            int[] len = { 15, 13, 9 };
            for (int i = 0; i < 3; i++)
                if (y == rows[i] || y == rows[i] + 1)
                {
                    if (i == 1 && (x == 5 && y == rows[i] || x == 6 && y == rows[i] + 1 || x == 6 && y == rows[i] || x == 5 && y == rows[i] + 1)) return Cursor;
                    if (x >= 8 && x < 8 + len[i]) return i == 1 ? Sel : Text;
                }
            return Screen;
        }
        return Bg;
    }

    // 16x16 用 (細部を省いた図)
    static Color Px16(int x, int y)
    {
        if (!InRound(x, y, 16, 3)) return Clear;
        if (y <= 2 && x >= 4 && x <= 11 && Wifi16[y][x - 4] == '#') return Wave;
        if (x >= 8 && x <= 15 && y >= 8 && y <= 15) return Floppy(x - 8, y - 8, 8);
        if (x >= 1 && x <= 13 && y >= 4 && y <= 14)
        {
            if (x == 1 || y == 4) return FrameHi;
            if (x == 13 || y == 14) return FrameLo;
            if ((y == 7 || y == 10) && x >= 5 && x <= 11) return y == 10 ? Sel : Text;
            if (y == 10 && x == 3) return Cursor;
            return Screen;
        }
        return Bg;
    }

    static bool InRound(int x, int y, int n, int rad)
    {
        double cx = Math.Min(Math.Max(x + 0.5, rad), n - rad), cy = Math.Min(Math.Max(y + 0.5, rad), n - rad);
        double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
        return dx * dx + dy * dy <= rad * rad;
    }

    static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        if (size == 16) { for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) bmp.SetPixel(x, y, Px16(x, y)); return bmp; }
        if (size == 48)
        {
            // 48 は 32 の整数倍にならないので、16x16 の図を 3 倍にする (ぼかさずにくっきり)
            for (int y = 0; y < 48; y++) for (int x = 0; x < 48; x++) bmp.SetPixel(x, y, Px16(x / 3, y / 3));
            return bmp;
        }
        int k = size / 32;
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) bmp.SetPixel(x, y, Px32(x / k, y / k));
        return bmp;
    }

    // ICO (16-64 は BMP 形式、128 と 256 は PNG 形式で格納)
    static void WriteIco(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var b = Draw(sizes[i])) images[i] = sizes[i] >= 128 ? Png(b) : Dib(b);
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var im in images) w.Write(im);
        }
    }

    static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

    static byte[] Dib(Bitmap b)
    {
        int n = b.Width, maskStride = ((n + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = n - 1; y >= 0; y--)
                for (int x = 0; x < n; x++) { var c = b.GetPixel(x, y); w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A); }
            for (int y = n - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (int x = 0; x < n; x++) if (b.GetPixel(x, y).A == 0) row[x >> 3] |= (byte)(0x80 >> (x & 7));
                w.Write(row);
            }
            return ms.ToArray();
        }
    }

    static int Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        WriteIco(Path.Combine(root, "app", "AirDesk.ico"), new[] { 16, 32, 48, 64, 128, 256 });
        using (var b = Draw(256)) b.Save(Path.Combine(root, "docs", "icon.png"), ImageFormat.Png);
        // 確認用: 各サイズを並べた画像
        using (var sheet = new Bitmap(16 + 32 + 48 + 64 + 128 + 256 + 70, 266))
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(235, 235, 240));
            int x = 5;
            foreach (int s in new[] { 256, 128, 64, 48, 32, 16 })
                using (var b = Draw(s)) { g.DrawImageUnscaled(b, x, 5); x += s + 10; }
            sheet.Save(Path.Combine(root, "build", "icon-sizes.png"), ImageFormat.Png);
        }
        Console.WriteLine("wrote app\\AirDesk.ico, docs\\icon.png");
        return 0;
    }
}
