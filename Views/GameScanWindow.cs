using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GameTracker.Services.Native;

namespace GameTracker.Views
{
    /// <summary>
    /// Saves what Palworld is made of (version, function and type names, item and Pal ids) to a file on
    /// the Desktop, for working out Tavern Control effects. It reads the game and changes nothing in it.
    /// </summary>
    public sealed class GameScanWindow : Window
    {
        private readonly TextBlock _status = Text("", 10);
        private readonly Button _go = Button("Scan Palworld"), _show = Button("Show the file");
        private string? _saved;

        /// <summary>Where the file goes. The Desktop, except in tests.</summary>
        public static string SaveFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        public static Func<Process?> FindGame { get; set; } = UnrealSurvey.FindPalworld;

        public GameScanWindow()
        {
            Title = "Scan Palworld";
            Width = 460; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "ThemeBg");
            SetResourceReference(ForegroundProperty, "ThemeText");

            var p = new StackPanel { Margin = new Thickness(16) };
            p.Children.Add(Text("Tavern Control for Palworld is being worked on, and this collects what's needed to build it.", 0));
            p.Children.Add(Text("1.  Start Palworld and load a world of your own, not a server.\n" +
                                "2.  Once you're walking around, press Scan. It can take a minute or two.\n" +
                                "3.  Send the zip it leaves on your Desktop to whoever asked you for it.", 10));
            p.Children.Add(Text("It only reads the game and changes nothing in it. The file holds the game's version and the names of its functions, " +
                                "types, items and Pals, and whether a mod loader is installed. Your name, your saves and your chat aren't in it. " +
                                "It's plain text inside the zip, so you can look through it first.", 10));
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            _show.Visibility = Visibility.Collapsed;
            _go.Click += async (_, _) => await ScanAsync();
            _show.Click += (_, _) => { if (File.Exists(_saved)) Process.Start("explorer.exe", $"/select,\"{_saved}\""); };
            row.Children.Add(_go); row.Children.Add(_show);
            p.Children.Add(row);
            p.Children.Add(_status);
            Content = p;
        }

        private static TextBlock Text(string t, double top) =>
            new() { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, top, 0, 0) };

        private static Button Button(string t)
        {
            var b = new Button { Content = t, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
            b.SetResourceReference(BackgroundProperty, "ThemeAccentDeep");
            b.SetResourceReference(ForegroundProperty, "ThemeBg");
            return b;
        }

        public string Status => _status.Text;

        public async Task ScanAsync()
        {
            _go.IsEnabled = false;
            _show.Visibility = Visibility.Collapsed;
            _status.Text = "Looking for Palworld…";
            try
            {
                var (r, path) = await Task.Run(() =>
                {
                    using var game = FindGame();
                    if (game == null) return (new UnrealSurvey.Result(null, false, "Palworld isn't running. Start it, load a world, then scan."), "");
                    var got = UnrealSurvey.Take(game, "Pal", step => Dispatcher.BeginInvoke(() => { if (!_go.IsEnabled) _status.Text = step; }));
                    return (got, got.Text == null ? "" : Save(got.Text));
                });
                if (r.Text == null) { _status.Text = r.Message; return; }
                _saved = path;
                _show.Visibility = Visibility.Visible;
                _status.Text = r.Complete
                    ? $"Done. Saved to your Desktop: {Path.GetFileName(path)}"
                    : $"{r.Message} The file still says what was found, so send it anyway: {Path.GetFileName(path)}, on your Desktop. If the game was still loading, scan again once you're in a world.";
            }
            catch (Exception ex) { _status.Text = "The scan didn't work: " + ex.Message; }
            finally { _go.IsEnabled = true; }
        }

        private static string Save(string text)
        {
            var name = $"palworld-scan-{DateTime.Now:yyyy-MM-dd-HHmmss}";
            var path = Path.Combine(SaveFolder, name + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var w = new StreamWriter(zip.CreateEntry(name + ".txt", CompressionLevel.Optimal).Open());
            w.Write(text);
            return path;
        }
    }
}
