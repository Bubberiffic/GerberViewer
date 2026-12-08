using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using GerberViewer.Render;

namespace GerberViewer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (s, ex) =>
            {
                MessageBox.Show(ex.Exception.Message, "Gerber Viewer", MessageBoxButton.OK, MessageBoxImage.Error);
                ex.Handled = true;
            };

            var args = e.Args;
            if (args.Length >= 3 && args[0] == "--render")
            {
                // Headless: GerberViewer.exe --render <zip> <outdir> [--mask RRGGBB] [--silk RRGGBB] [--substrate RRGGBB] [--finish enig|hasl] [--thickness 1.6]
                int code = 0;
                try
                {
                    var style = new BoardStyle();
                    double thickness = 1.6;
                    for (int i = 3; i + 1 < args.Length; i += 2)
                    {
                        string v = args[i + 1];
                        switch (args[i])
                        {
                            case "--mask": style.Mask = Hex(v); break;
                            case "--silk": style.Silk = Hex(v); break;
                            case "--substrate": style.Substrate = Hex(v); break;
                            case "--finish": style.Finish = v.ToLowerInvariant().StartsWith("h") ? PadFinish.HaslLead : PadFinish.EnigGold; break;
                            case "--thickness": thickness = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture); break;
                        }
                    }
                    Exporter.RenderAll(args[1], args[2], style, thickness, Console.Out);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(Path.Combine(args[2], "error.txt"), ex.ToString());
                    code = 1;
                }
                Shutdown(code);
                return;
            }

            var w = new MainWindow();
            w.Show();
            if (args.Length >= 1 && (File.Exists(args[0]) || Directory.Exists(args[0]))) w.LoadPath(args[0]);
        }

        static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s.StartsWith("#") ? s : "#" + s);
    }
}
