using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DebRunner
{
    /// <summary>A problem whose message is ready to be shown to the user.</summary>
    public class UserError : Exception { public UserError(string m) : base(m) { } }

    public class App { public string Package, Name, Shortcut, Icon; }

    /// <summary>Everything except the window: WSL, the container, packages and shortcuts.</summary>
    public class Engine
    {
        const string Url = "https://cdimage.ubuntu.com/ubuntu-base/releases/24.04/release/ubuntu-base-24.04.5-base-amd64.tar.gz";
        readonly string sha; readonly string distro, dir, shortcuts;
        public Action<string> Log = s => { }, Step = s => { };
        public Action<double> Progress = v => { }; // 0 to 1

        public Engine(string distro, string dir, string shortcuts)
        {
            this.distro = distro; this.dir = dir; this.shortcuts = shortcuts; sha = Resource("rootfs.sha256").Trim();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        }

        static string Resource(string name)
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name), Encoding.UTF8)) return r.ReadToEnd();
        }

        // ---------- processes ----------
        static string WslDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL"); } }
        static string Wsl { get { return Path.Combine(WslDir, "wsl.exe"); } }
        static bool HasWsl { get { return File.Exists(Wsl); } }

        // Windows command line quoting: backslashes only matter before a quote.
        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            return "\"" + Regex.Replace(Regex.Replace(a, @"(\\*)""", "$1$1\\\""), @"(\\+)$", "$1$1") + "\"";
        }

        int Run(Stream input, Action<string> line, params string[] args)
        {
            var si = new ProcessStartInfo(Wsl, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            si.EnvironmentVariables["WSL_UTF8"] = "1";
            using (var p = new Process { StartInfo = si })
            {
                DataReceivedEventHandler h = (s, e) => { if (e.Data != null) lock (si) line(e.Data.TrimEnd('\r')); };
                p.OutputDataReceived += h; p.ErrorDataReceived += h;
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                try { if (input != null) { p.StandardInput.BaseStream.WriteByte(10); input.CopyTo(p.StandardInput.BaseStream); } p.StandardInput.Close(); }
                catch (IOException) { } // the process ended early; its exit code tells why
                p.WaitForExit(); return p.ExitCode;
            }
        }

        int Root(Stream input, Action<string> line, params string[] cmd) { return Run(input, line, new[] { "-d", distro, "-u", "root", "--cd", "/", "--exec" }.Concat(cmd).ToArray()); }

        void Upload(Stream s, string path)
        {
            // .NET may put a byte order mark before the data. Run() sends an empty first line, and "read" drops it with the mark.
            if (Root(s, Log, "/bin/sh", "-c", "read -r mark; cat > " + path) != 0) throw new UserError("مقدرتش أنقل الملف لجوه الحاوية.");
        }

        int Script(Action<string> line, params string[] args)
        {
            Upload(new MemoryStream(new UTF8Encoding(false).GetBytes(Resource("container.sh").Replace("\r", ""))), "/root/container.sh");
            return Root(null, line, new[] { "/bin/bash", "/root/container.sh" }.Concat(args).ToArray());
        }

        // ---------- setup ----------
        void CheckWindows()
        {
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            if (arch != "AMD64") throw new UserError("التول محتاجة ويندوز 64-bit بمعالج Intel أو AMD.");
            int build; int.TryParse(Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0")), out build);
            if (build < 19044) throw new UserError("نسخة ويندوز قديمة. محتاج ويندوز 11، أو ويندوز 10 إصدار 21H2 أو أحدث.");
            var d = new DriveInfo(Path.GetPathRoot(dir));
            if (d.AvailableFreeSpace < 4L << 30) throw new UserError("المساحة قليلة على " + d.Name + " — محتاج 4 جيجا فاضية على الأقل.");
        }

        void EnsureWsl()
        {
            if (HasWsl) return;
            Progress(0.08); Step("تسطيب محرك WSL من مايكروسوفت — وافق على طلب الصلاحية");
            string stub = Path.Combine(Environment.SystemDirectory, "wsl.exe");
            if (!File.Exists(stub)) throw new UserError("WSL مش متاح في نسخة ويندوز دي. حدّث ويندوز وجرّب تاني.");
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(stub, "--install --no-distribution") { Verb = "runas", UseShellExecute = true }))
                { p.WaitForExit(); Log("wsl --install exit code: " + p.ExitCode); }
            }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode == 1223) throw new UserError("لازم توافق على طلب الصلاحية عشان WSL يتسطّب. جرّب تاني.");
                throw;
            }
            if (!HasWsl) throw new UserError("تسطيب WSL لسه ماكملش. اعمل Restart للجهاز، وبعدها افتح التول تاني وكمّل. ولو اتكررت، حدّث ويندوز.");
        }

        bool Exists()
        {
            bool f = false; Run(null, s => { if (s.Trim() == distro) f = true; }, "--list", "--quiet"); return f;
        }

        string Download()
        {
            string f = Path.Combine(dir, "base.tar.gz");
            if (File.Exists(f) && Hash(f) == sha) return f;
            Progress(0.2); Step("تحميل أساس الحاوية من Ubuntu (حوالي 30 ميجا)");
            var rq = (HttpWebRequest)WebRequest.Create(Url); rq.UserAgent = "DebRunner"; rq.Timeout = 30000; rq.ReadWriteTimeout = 60000;
            using (var rs = rq.GetResponse()) using (var i = rs.GetResponseStream()) using (var o = File.Create(f)) i.CopyTo(o);
            if (Hash(f) != sha) { File.Delete(f); throw new UserError("الملف اللي نزل مش سليم. جرّب تاني."); }
            return f;
        }
        static string Hash(string f) { using (var s = File.OpenRead(f)) using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }

        // By default WSLg stamps a penguin on every icon and adds the container's name in the Start menu.
        // Settings the user already has are left alone. Takes effect the next time WSL starts.
        public static string CleanIcons(string text)
        {
            const string head = "[system-distro-env]"; var lines = text.Replace("\r", "").TrimEnd('\n').Split('\n').Where((l, i) => text != "").ToList();
            var add = new[] { "WESTON_RDPRAIL_SHELL_BLEND_OVERLAY_ICON_TASKBAR", "WESTON_RDPRAIL_SHELL_BLEND_OVERLAY_ICON_APPLIST", "WESTON_RDPRAIL_SHELL_APPEND_DISTRONAME_STARTMENU" }
                .Where(k => !lines.Any(l => l.Split('=')[0].Trim() == k)).Select(k => k + "=0").ToList();
            if (add.Count == 0) return text;
            int at = lines.FindIndex(l => l.Trim().ToLowerInvariant() == head);
            if (at < 0) { lines.Add(head); at = lines.Count - 1; }
            lines.InsertRange(at + 1, add); return string.Join("\n", lines) + "\n";
        }

        void ConfigureIcons()
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslgconfig");
            try { string t = File.Exists(f) ? File.ReadAllText(f) : "", n = CleanIcons(t); if (n != t) File.WriteAllText(f, n, new UTF8Encoding(false)); }
            catch (Exception x) { if (!(x is IOException || x is UnauthorizedAccessException)) throw; Log("icon settings skipped: " + x.Message); }
        }

        void EnsureContainer()
        {
            Directory.CreateDirectory(dir);
            if (!Exists())
            {
                string tar = Download(); Progress(0.3); Step("إنشاء الحاوية"); var err = new List<string>();
                if (Run(null, s => { Log(s); err.Add(s); }, "--import", distro, Path.Combine(dir, "container"), tar, "--version", "2") != 0)
                    throw new UserError("الحاوية ماتعملتش. اعمل Restart وجرّب تاني. لو اتكررت، فعّل Virtualization من الـ BIOS.\n\n" + string.Join("\n", err.Where(x => x.Trim() != "")));
                File.Delete(tar);
            }
            if (Root(null, s => { }, "/usr/bin/test", "-f", "/var/lib/debrunner/ready") == 0) return;
            Progress(0.4); Step("تجهيز الحاوية (أول مرة بس، وممكن تاخد كام دقيقة)");
            var f = new List<string> { "base" };
            f.Add("Desktop=" + Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            f.Add("Documents=" + Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            f.Add("Pictures=" + Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            f.Add("Downloads=" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            if (Script(Log, f.ToArray()) != 0) throw new UserError("تجهيز الحاوية ماكملش. اتأكد من الإنترنت وجرّب تاني، والتفاصيل في السجل.");
            Run(null, Log, "--terminate", distro); // wsl.conf (the default user) is read at start
        }

        // ---------- packages ----------
        public List<App> Install(string deb)
        {
            if (!File.Exists(deb)) throw new UserError("الملف مش موجود.");
            var head = new byte[8]; using (var s = File.OpenRead(deb)) s.Read(head, 0, 8);
            if (Encoding.ASCII.GetString(head) != "!<arch>\n") throw new UserError("الملف ده مش حزمة .deb سليمة.");
            Step("فحص الجهاز"); CheckWindows(); EnsureWsl(); ConfigureIcons(); EnsureContainer();

            Progress(0.65); Step("نقل البرنامج للحاوية");
            using (var s = File.OpenRead(deb)) Upload(s, "/var/tmp/package.deb");
            Progress(0.72); Step("تسطيب البرنامج والمكتبات المطلوبة");
            var got = new List<string>();
            int code = Script(l => { if (l.StartsWith("@")) got.Add(l); else Log(l); }, "install", "/var/tmp/package.deb");
            Root(null, s => { }, "/bin/rm", "-f", "/var/tmp/package.deb");
            string er = got.FirstOrDefault(x => x.StartsWith("@ERROR"));
            if (er != null) throw new UserError(er.Contains("arch") ? "البرنامج ده معمول لمعالج مختلف (" + er.Split(' ').Last() + "). محتاج نسخة amd64." : "الملف ده مش حزمة .deb سليمة.");
            if (code != 0) throw new UserError("التسطيب فشل. غالبًا البرنامج محتاج مكتبات مش متاحة في Ubuntu 24.04. التفاصيل في السجل.");

            Progress(0.95); Step("عمل الأيقونات");
            Upload(new MemoryStream(new UTF8Encoding(false).GetBytes(Resource("icon.pl").Replace("\r", ""))), "/var/lib/debrunner/icon.pl");
            string pkg = got.First(x => x.StartsWith("@PACKAGE ")).Substring(9).Trim(); var res = new List<App>();
            Forget(pkg);
            foreach (var l in got.Where(x => x.StartsWith("@APP ")))
            {
                var p = l.Split(' '); string name = Encoding.UTF8.GetString(Convert.FromBase64String(p[3])).Trim();
                if (name == "") name = pkg;
                res.Add(Shortcut(pkg, name, p[1], p[2] == "1", p.Length > 4 ? p[4] : ""));
            }
            Save(List().Concat(res));
            return res;
        }

        App Shortcut(string pkg, string name, string script, bool terminal, string icon)
        {
            string safe = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
            string lnk = Path.Combine(shortcuts, safe + ".lnk");
            for (int i = 2; File.Exists(lnk); i++) lnk = Path.Combine(shortcuts, safe + " (" + i + ").lnk"); // never replace a shortcut that is not ours
            string own = ""; string exe = Path.Combine(WslDir, terminal ? "wsl.exe" : "wslg.exe"), ico = exe;
            if (icon != "")
                try { ico = Path.Combine(dir, Path.GetFileNameWithoutExtension(script) + ".ico"); byte[] png = Convert.FromBase64String(icon); WriteIcon(png, ico); own = Path.GetFileName(ico); Upload(new MemoryStream(WindowIcon(png)), Path.ChangeExtension(script, null) + ".xicon"); }
                catch (Exception e) { Log("icon skipped: " + e.Message); ico = exe; }
            dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(lnk);
            // wslg.exe silently ignores --exec, so use "--".
            s.TargetPath = exe; s.Arguments = "-d " + distro + " --cd ~ -- " + script; s.IconLocation = ico; s.Description = name; s.Save();
            return new App { Package = pkg, Name = name, Shortcut = lnk, Icon = own };
        }

        // What icon.pl puts on the program's windows: width, height, then ARGB pixels.
        static byte[] WindowIcon(byte[] png)
        {
            const int n = 64; var m = new MemoryStream(); var w = new BinaryWriter(m); w.Write(n); w.Write(n);
            using (var src = Image.FromStream(new MemoryStream(png))) using (var b = new Bitmap(n, n, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    float k = Math.Min((float)n / src.Width, (float)n / src.Height), x = src.Width * k, y = src.Height * k;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(src, (n - x) / 2, (n - y) / 2, x, y);
                }
                for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) w.Write(b.GetPixel(x, y).ToArgb());
            }
            return m.ToArray();
        }

        // An .ico may hold a PNG as is: 6-byte header, a 16-byte entry, then the image.
        static void WriteIcon(byte[] png, string file)
        {
            using (var src = Image.FromStream(new MemoryStream(png))) using (var b = new Bitmap(256, 256, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    float k = Math.Min(256f / src.Width, 256f / src.Height), w = src.Width * k, h = src.Height * k;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(src, (256 - w) / 2, (256 - h) / 2, w, h);
                }
                var m = new MemoryStream(); b.Save(m, ImageFormat.Png);
                using (var o = new BinaryWriter(File.Create(file)))
                { o.Write((short)0); o.Write((short)1); o.Write((short)1); o.Write(0); o.Write((short)1); o.Write((short)32); o.Write((int)m.Length); o.Write(22); o.Write(m.ToArray()); }
            }
        }

        public string IconOf(App a) { string f = Path.Combine(dir, a.Icon); return a.Icon != "" && File.Exists(f) ? f : null; }
        string StateFile { get { return Path.Combine(dir, "apps.txt"); } }
        public List<App> List()
        {
            if (!File.Exists(StateFile)) return new List<App>();
            return File.ReadAllLines(StateFile).Select(l => l.Split('\t')).Where(p => p.Length == 4).Select(p => new App { Package = p[0], Name = p[1], Shortcut = p[2], Icon = p[3] }).ToList();
        }
        void Save(IEnumerable<App> a) { File.WriteAllLines(StateFile, a.Select(x => x.Package + "\t" + x.Name.Replace("\t", " ") + "\t" + x.Shortcut + "\t" + x.Icon).ToArray(), Encoding.UTF8); }
        void Forget(string pkg)
        {
            var all = List();
            foreach (var a in all.Where(x => x.Package == pkg)) if (File.Exists(a.Shortcut)) File.Delete(a.Shortcut);
            foreach (var f in Directory.GetFiles(dir, pkg + "--*.ico")) File.Delete(f);
            Save(all.Where(x => x.Package != pkg));
        }

        // The container's disk file grows by itself but only shrinks when asked, and it must be stopped for that.
        void Shrink()
        {
            if (Root(null, s => { }, "/bin/sh", "-c", "ps -u app -o args= | grep -v icon.pl | grep -q .") == 0) { Log("disk not compacted: a program is still open"); return; }
            Progress(0.8); Step("تصغير حجم الحاوية");
            string disk = Path.Combine(dir, "container", "ext4.vhdx"); long before = File.Exists(disk) ? new FileInfo(disk).Length : 0;
            Run(null, Log, "--terminate", distro);
            if (Run(null, Log, "--manage", distro, "--compact") != 0) { Log("disk not compacted"); return; }
            if (before > 0) Log("container size: " + (before >> 20) + " MB -> " + (new FileInfo(disk).Length >> 20) + " MB");
        }

        public void Remove(string pkg)
        {
            if (!Regex.IsMatch(pkg, @"^[a-z0-9][a-z0-9+.\-]+$")) throw new UserError("اسم الحزمة مش سليم.");
            Progress(0.4); Step("حذف " + pkg);
            if (HasWsl && Exists() && Script(Log, "remove", pkg) != 0) throw new UserError("الحذف فشل. التفاصيل في السجل.");
            Forget(pkg);
            if (HasWsl && Exists()) Shrink();
        }
    }
}
