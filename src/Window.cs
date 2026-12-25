using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using Microsoft.Win32;
using Path = System.IO.Path;

[assembly: AssemblyTitle("Deb Runner")]
[assembly: AssemblyProduct("Deb Runner")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DebRunner
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool first; using (new Mutex(true, "DebRunner-single-instance", out first))
            {
                if (!first) { MessageBox.Show("Deb Runner مفتوح بالفعل.", "Deb Runner"); return; }
                new Application().Run(new MainWindow(args.FirstOrDefault()));
            }
        }
    }

    public class MainWindow : Window
    {
        readonly Engine engine; readonly FrameworkElement ui; string deb; bool busy;
        readonly Button pick, go; readonly TextBlock file, step; readonly TextBox log; readonly StackPanel apps; readonly Border bar, track;
        // Container paints. White text passes contrast on all of them.
        static readonly string[] Paints = { "#1F6F78", "#2B4C9B", "#A83410", "#4A6B2C", "#6B3F74" };

        T Get<T>(string n) where T : class { return (T)ui.FindName(n); }
        static Brush Paint(string c) { return (Brush)new BrushConverter().ConvertFromString(c); }

        public MainWindow(string open) : this(open, new Engine("DebRunner", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DebRunner"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))) { }

        public MainWindow(string open, Engine e0)
        {
            engine = e0;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml")) ui = (FrameworkElement)XamlReader.Load(s);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png")) Get<Image>("mark").Source = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Title = "Deb Runner"; Width = 900; Height = 610; ResizeMode = ResizeMode.CanMinimize; WindowStyle = WindowStyle.None; WindowStartupLocation = WindowStartupLocation.CenterScreen; AllowDrop = true;
            UseLayoutRounding = true; Content = ui;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 42, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0) });

            pick = Get<Button>("pick"); go = Get<Button>("go"); file = Get<TextBlock>("file"); step = Get<TextBlock>("step"); log = Get<TextBox>("log"); apps = Get<StackPanel>("apps"); bar = Get<Border>("bar"); track = Get<Border>("track");
            foreach (var n in new[] { "min", "close" }) WindowChrome.SetIsHitTestVisibleInChrome(Get<Button>(n), true);
            Get<Button>("min").Click += (s, e) => WindowState = WindowState.Minimized; Get<Button>("close").Click += (s, e) => Close();
            Get<Button>("logbtn").Click += (s, e) => { Get<Border>("logpane").Visibility = Visibility.Visible; Get<Button>("logclose").Focus(); };
            Get<Button>("logclose").Click += (s, e) => Get<Border>("logpane").Visibility = Visibility.Collapsed;
            pick.Click += (s, e) => Pick(); go.Click += (s, e) => Install();

            engine.Step = s => Ui(() => { step.Text = s; Append("== " + s); }); engine.Log = s => Ui(() => Append(s)); engine.Progress = v => Ui(() => Fill(v));
            DragEnter += (s, e) => { if (!busy) Doors(true); }; DragLeave += (s, e) => Doors(false);
            DragOver += (s, e) => { e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Drop += (s, e) => { Doors(false); var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (!busy && f != null) Choose(f[0]); };
            Closing += (s, e) => { if (busy && MessageBox.Show(this, "التسطيب لسه شغال. تقفل برضه؟", "Deb Runner", MessageBoxButton.YesNo) != MessageBoxResult.Yes) e.Cancel = true; };
            Refresh(); if (open != null) Choose(open);
        }

        void Ui(Action a) { Dispatcher.BeginInvoke(a); }
        void Append(string s) { log.AppendText(s + Environment.NewLine); log.ScrollToEnd(); }

        static void Animate(IAnimatable o, DependencyProperty p, double to, int ms)
        {
            // Follows the Windows "show animations" setting.
            o.BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 0)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        public void Doors(bool open)
        {
            foreach (var n in new[] { "leafA", "leafB" })
            {
                var l = Get<Border>(n);
                Animate((TranslateTransform)l.RenderTransform, TranslateTransform.XProperty, !open ? 0 : (n == "leafA" ? -1 : 1) * l.ActualWidth * 0.72, 320);
            }
        }
        void Fill(double v) { Animate(bar, WidthProperty, track.ActualWidth * v, 500); }

        void Pick() { var d = new OpenFileDialog { Filter = "حزمة لينكس|*.deb" }; if (d.ShowDialog(this) == true) Choose(d.FileName); }
        void Choose(string f)
        {
            if (!f.EndsWith(".deb", StringComparison.OrdinalIgnoreCase)) { MessageBox.Show(this, "اختار ملف بصيغة ‎.deb", "Deb Runner"); return; }
            deb = f; file.Text = Path.GetFileName(f); go.IsEnabled = !busy; step.Text = "الملف جاهز. دوس «تسطيب»."; Fill(0);
        }

        void Work(Action job, Action done)
        {
            busy = true; pick.IsEnabled = go.IsEnabled = apps.IsEnabled = false; Fill(0.03);
            var t = new Thread(() =>
            {
                Exception err = null; try { job(); } catch (Exception e) { err = e; }
                Ui(() =>
                {
                    busy = false; pick.IsEnabled = apps.IsEnabled = true; go.IsEnabled = deb != null; Refresh();
                    if (err == null) { Fill(1); done(); return; }
                    Fill(0); step.Text = "ماكملش. التفاصيل في السجل."; Append(err.ToString());
                    MessageBox.Show(this, err is UserError ? err.Message : "حصل خطأ غير متوقع:\n" + err.Message, "Deb Runner", MessageBoxButton.OK, MessageBoxImage.Warning);
                });
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA); t.Start(); // the shortcut COM object needs an STA thread
        }

        void Install()
        {
            string f = deb; int n = 0; log.Clear();
            Work(() => n = engine.Install(f).Count, () => step.Text = n > 0 ? "تم. الأيقونة على سطح المكتب." : "الحزمة اتسطّبت، بس مافيهاش برنامج يتفتح (غالبًا مكتبة).");
        }

        Button Small(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(12, 3, 12, 3), FontSize = 12.5, Margin = new Thickness(0, 0, 8, 0) }; b.Click += (s, e) => a(); return b; }

        void Refresh()
        {
            apps.Children.Clear(); var l = engine.List();
            if (l.Count == 0)
                apps.Children.Add(new Border { BorderBrush = Paint("#8FA2A6"), BorderThickness = new Thickness(2), Padding = new Thickness(16, 22, 16, 22), Child = new TextBlock { Text = "المكان فاضي. أول برنامج تسطّبه هيترص هنا.", TextWrapping = TextWrapping.Wrap, Foreground = Paint("#3B5058") } });
            foreach (var x in l)
            {
                var a = x; var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
                string ico = engine.IconOf(a);
                if (ico != null)
                    try
                    {
                        var im = new Image { Source = BitmapFrame.Create(new Uri(ico), BitmapCreateOptions.None, BitmapCacheOption.OnLoad), Width = 34, Height = 34, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 10, 0) };
                        RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality); head.Children.Add(im);
                    }
                    catch (Exception e) { Append("icon: " + e.Message); }
                head.Children.Add(new TextBlock { Text = a.Name, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = a.Name.Any(c => c >= 0x590 && c <= 0x8FF) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, TextAlignment = a.Name.Any(c => c >= 0x590 && c <= 0x8FF) ? TextAlignment.Left : TextAlignment.Right, ToolTip = a.Name });
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Small("فتح", () => { try { Process.Start(a.Shortcut); } catch (Exception e) { MessageBox.Show(this, "مقدرتش أفتحه. لو مسحت الأيقونة، سطّب الملف تاني.\n" + e.Message, "Deb Runner"); } }));
                row.Children.Add(Small("حذف", () =>
                {
                    if (MessageBox.Show(this, "تحذف " + a.Name + "؟ ملفاتك المحفوظة على ويندوز مش هتتأثر.", "Deb Runner", MessageBoxButton.YesNo) == MessageBoxResult.Yes) Work(() => engine.Remove(a.Package), () => step.Text = "اتحذف.");
                }));
                var body = new StackPanel { Margin = new Thickness(14, 12, 14, 12) }; body.Children.Add(head); body.Children.Add(row);
                var wall = new Grid { Background = Paint(Paints[a.Package.Sum(c => c) % Paints.Length]) };
                wall.Children.Add(new Rectangle { Fill = (Brush)ui.Resources["Ribs"], Opacity = 0.55 }); wall.Children.Add(body);
                apps.Children.Add(new Border { Child = wall, BorderBrush = Paint("#14252B"), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 0, 4) });
            }
        }
    }
}
