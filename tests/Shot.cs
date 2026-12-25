using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DebRunner
{
    /// <summary>Saves pictures of the window in its main states, using a made-up list of apps. Usage: shot.exe folder icon.ico</summary>
    public static class Shot
    {
        static void Wait(int ms) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += (s, e) => { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
        static void Save(Window w, string f)
        {
            Wait(700); var r = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32); r.Render(w);
            var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(f)) p.Save(s);
        }
        static void Call(object o, string m, params object[] a) { typeof(MainWindow).GetMethod(m, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Invoke(o, a); }

        [STAThread]
        public static void Main(string[] a)
        {
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            string d = Path.Combine(a[0], "state"); Directory.CreateDirectory(d); File.Delete(Path.Combine(d, "apps.txt"));
            var e = new Engine("none", d, d); var w = new MainWindow(null, e) { ShowActivated = false }; w.Show();
            Save(w, Path.Combine(a[0], "1-empty.png")); w.Doors(true); Save(w, Path.Combine(a[0], "2-drag.png")); w.Doors(false);
            File.Copy(a[1], Path.Combine(d, "x.ico"), true);
            File.WriteAllText(Path.Combine(d, "apps.txt"), "galculator\tGalculator\tx\tx.ico\nhello\thello\tx\t\n");
            Call(w, "Refresh"); Call(w, "Choose", "C:\\Downloads\\galculator_2.1.4_amd64.deb"); e.Step("تسطيب البرنامج والمكتبات المطلوبة"); e.Progress(0.72);
            Save(w, Path.Combine(a[0], "3-apps.png")); Environment.Exit(0);
        }
    }
}
