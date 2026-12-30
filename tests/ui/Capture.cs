// This entry point is compiled only in a disposable copy by capture.py.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IO = System.IO;

namespace Pckit
{
    public partial class MainWindow
    {
        static string dest;
        static double zoom;
        public static void Capture()
        {
            var args = Environment.GetCommandLineArgs();
            dest = args[1]; zoom = Double.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture);
            IO.Directory.CreateDirectory(dest);
            var a = new App { Resources = App.Theme(args[2] == "dark"), ShutdownMode = ShutdownMode.OnExplicitShutdown };
            a.DispatcherUnhandledException += (s,e) => {
                IO.File.WriteAllText(IO.Path.Combine(dest,"error.txt"),e.Exception.ToString());
                Environment.Exit(2);
            };
            var w = new MainWindow(false) { ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -18000, Top = -18000,
                Width = Int32.Parse(args[3]), Height = Int32.Parse(args[4]), WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize };
            w.cfg.ThemeMode = args[2];
            w.Loaded += async (s,e) => { await w.Screens(); a.Shutdown(); };
            a.Run(w);
        }

        async Task Snap(string name)
        {
            await Task.Delay(340);
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)(root.ActualWidth*zoom), (int)(root.ActualHeight*zoom),
                96*zoom, 96*zoom, PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = IO.File.Create(IO.Path.Combine(dest, name+".png"))) encoder.Save(f);
        }

        async Task Screens()
        {
            root.Background = Background;
            cfg.GameModeOn = cfg.MatchOn = false;
            var data = J.Parse(IO.File.ReadAllText("catalog.json"));
            hw = J.O(data,"hw");
            BuildItems(J.A(data,"actions"));
            myths = J.A(data,"myths");
            homeHealth = new List<Dictionary<string,object>>();
            healthAt = DateTime.Now;
            ShowScan(); await Snap("scan"); scanTimer.Stop(); root.Children.Remove(scanScreen);
            BuildShell();
            var pages = new Dictionary<string, RadioButton> {
                {"home",navPc},{"advisor",navAdvisor},{"settings",navSet},{"game",navGame},
                {"match",navMatch},{"fps",navFps},{"monitor",navMon},{"check",navCheck},
                {"clean",navClean},{"startup",navStart},{"apps",navApps},{"history",navUndo},
                {"prefs",navPrefs},{"feedback",navFeedback}
            };
            foreach (var p in pages)
            {
                p.Value.IsChecked = true;
                await Snap(p.Key);
            }
        }
    }
}
