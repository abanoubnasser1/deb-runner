using System;
using System.IO;

namespace DebRunner
{
    /// <summary>Drives the engine against a throwaway container. Usage: cli.exe workFolder install|remove|list [file or package]</summary>
    public static class Cli
    {
        [STAThread]
        public static int Main(string[] a)
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            string links = Path.Combine(a[0], "links"); Directory.CreateDirectory(links);
            var e = new Engine("DebRunnerTest", a[0], links); var t = System.Diagnostics.Stopwatch.StartNew();
            var log = new StreamWriter(Path.Combine(a[0], "log.txt"), true) { AutoFlush = true };
            e.Log = log.WriteLine; e.Step = s => Console.WriteLine("[" + t.Elapsed.TotalSeconds.ToString("0") + "s] " + s);
            try
            {
                if (a[1] == "install") foreach (var x in e.Install(a[2])) Console.WriteLine("INSTALLED " + x.Package + " | " + x.Name + " | " + Path.GetFileName(x.Shortcut));
                if (a[1] == "remove") e.Remove(a[2]);
                foreach (var x in e.List()) Console.WriteLine("LIST " + x.Name);
                Console.WriteLine("OK " + t.Elapsed.TotalSeconds.ToString("0") + "s"); return 0;
            }
            catch (UserError x) { Console.WriteLine("USER ERROR " + x.Message); return 1; }
        }
    }
}
