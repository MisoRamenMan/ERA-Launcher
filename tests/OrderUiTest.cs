// ERA Launcher の画面 (MainForm) を偽の ESERAMair につないで、並べ替えを確かめる。
//  usage: OrderUiTest.exe <ポート> <PNG を書くフォルダ>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

public static class OrderUiTest
{
    static int fail;
    static MainForm form;
    static ListView list;
    static void Check(bool ok, string msg) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg); if (!ok) fail++; }
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Get(string n) { return typeof(MainForm).GetField(n, Any).GetValue(form); }
    static void Set(string n, object v) { typeof(MainForm).GetField(n, Any).SetValue(form, v); }
    static object Call(string n, params object[] a) { return typeof(MainForm).GetMethod(n, Any).Invoke(form, a); }
    static string Order() { return string.Join(" ", list.Items.Cast<ListViewItem>().Select(i => (string)i.Tag)); }
    static bool Wait(Func<bool> done, int ms) { var w = Stopwatch.StartNew(); while (!done() && w.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(10); } return done(); }
    static void Select(params string[] ids) { foreach (ListViewItem i in list.Items) i.Selected = ids.Contains((string)i.Tag); }
    static void Shot(string path) { using (var b = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); b.Save(path, ImageFormat.Png); } }

    [STAThread]
    public static int Main(string[] args)
    {
        string host = "localhost:" + args[0], dir = Path.Combine(Path.GetTempPath(), "era-order-" + Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(dir);
        try { Test(host, dir, args[1]); }
        catch (Exception ex) { Check(false, "例外: " + ex); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return fail == 0 ? 0 : 1;
    }

    static void Test(string host, string dir, string outDir)
    {
        var sh = new Shelf(new EseramClient(host));
        var cat = new Catalog();
        foreach (var id in new[] { "AAA", "BBB", "CCC", "DDD" }) cat.Apps.Add(new ShelfApp { Id = id, Title = id + "  TEST" });
        cat.Apps[2].Loc = "DB:\\GAMES\\C.DSK";
        sh.Write(cat);
        Func<string> saved = () => string.Join(" ", sh.Read().Apps.Select(a => a.Id));

        Application.EnableVisualStyles();
        form = new MainForm(dir) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false };
        list = (ListView)Get("shelfList");
        ((TextBox)Get("hostBox")).Text = host;
        form.Show();
        Wait(() => !(bool)Get("busy"), 20000);
        Call("ShowShelf", sh.Read(), null);
        Check(Order() == "AAA BBB CCC DDD", "一覧を出す: " + Order());

        Select("DDD");
        Call("StepSelected", true); Call("StepSelected", true);
        Check(Order() == "AAA DDD BBB CCC" && list.SelectedItems.Count == 1 && (string)list.SelectedItems[0].Tag == "DDD", "「上へ」2 回で動き、選んだまま: " + Order());
        Check(saved() == "AAA BBB CCC DDD", "すぐには書かない");
        Check(Wait(() => Get("newOrder") == null, 20000) && saved() == "AAA DDD BBB CCC", "落ち着いてから 1 回だけ書く: " + saved());
        Check(sh.Read().Find("CCC").Loc == "DB:\\GAMES\\C.DSK" && list.Items[3].ForeColor == Color.DarkGoldenrod, "場所と色はそのまま");

        Select("CCC", "DDD");
        Set("draggingRows", true);
        var p = list.PointToScreen(new Point(20, list.GetItemRect(0).Top + 1));
        var e = new DragEventArgs(new DataObject("ERA Launcher"), 0, p.X, p.Y, DragDropEffects.Move, DragDropEffects.None);
        typeof(Control).GetMethod("OnDragOver", Any).Invoke(list, new object[] { e });
        Check(e.Effect == DragDropEffects.Move && ((Control)Get("dropLine")).Visible, "ドラッグ中に入る場所の線を出す");
        Application.DoEvents();
        Shot(Path.Combine(outDir, "order-drag.png"));
        typeof(Control).GetMethod("OnDragDrop", Any).Invoke(list, new object[] { e });
        Set("draggingRows", false);
        Check(Order() == "DDD CCC AAA BBB" && !((Control)Get("dropLine")).Visible, "2 つ選んで先頭へドラッグ: " + Order());

        var cut = sh.Read(); cut.Apps.Remove(cut.Find("AAA")); sh.Write(cut);      // 書く前に MSX の DEL で AAA を外した
        Check(Wait(() => Get("newOrder") == null, 20000) && saved() == "DDD CCC BBB", "保存までに MSX で外したアプリは戻らない: " + saved());
        Check(Wait(() => !(bool)Get("busy") && Order() == "DDD CCC BBB", 20000), "画面からも消える: " + Order());

        Select("BBB");
        Call("StepSelected", true);
        form.Close();
        Check(Wait(() => form.IsDisposed, 20000) && saved() == "DDD BBB CCC", "すぐ閉じても、書いてから閉じる: " + saved());
    }
}