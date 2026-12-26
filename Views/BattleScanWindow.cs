using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GameTracker.Services.Native;

namespace GameTracker.Views
{
    /// <summary>
    /// Saves what Dragon Quest I &amp; II holds during a battle to a text file on the Desktop, for
    /// working out effects that reach into the fight. It reads the game and changes nothing in it.
    /// </summary>
    public sealed class BattleScanWindow : Window
    {
        private readonly TextBox _hp = Box(), _mp = Box();
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) };
        private readonly Button _go = new() { Content = "Scan this battle", Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };

        public BattleScanWindow()
        {
            Title = "Scan battle";
            Width = 420; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Topmost = true;
            SetResourceReference(BackgroundProperty, "ThemeBg");
            SetResourceReference(ForegroundProperty, "ThemeText");

            var p = new StackPanel { Margin = new Thickness(16) };
            p.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 10),
                Text = "In Dragon Quest, get into a battle and stop at the command menu. It works best when somebody is hurt and has used some MP. " +
                       "Type that person's current HP and MP exactly as the screen shows them, then scan. It takes a few seconds and only reads the game.",
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Label("HP now")); row.Children.Add(_hp);
            row.Children.Add(Label("MP now")); row.Children.Add(_mp);
            p.Children.Add(row);
            _go.SetResourceReference(BackgroundProperty, "ThemeAccentDeep");
            _go.SetResourceReference(ForegroundProperty, "ThemeBg");
            _go.Click += Scan_Click;
            p.Children.Add(_go);
            p.Children.Add(_status);
            Content = p;
        }

        private static TextBox Box() => new() { Width = 70, FontSize = 13, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 16, 0) };
        private static TextBlock Label(string t) => new() { Text = t, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

        private async void Scan_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(_hp.Text.Trim(), out var hp) || !int.TryParse(_mp.Text.Trim(), out var mp) || hp <= 0 || mp <= 0)
            {
                _status.Text = "Type the HP and MP one person has right now (both above 0).";
                return;
            }
            _go.IsEnabled = false;
            try
            {
                var (report, why) = await Task.Run(() => DragonQuest12Native.ScanBattle(hp, mp,
                    step => Dispatcher.BeginInvoke(() => { if (!_go.IsEnabled) _status.Text = step; })));
                if (report == null) { _status.Text = why; return; }
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                                        $"dq-battle-scan-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt");
                await File.WriteAllTextAsync(path, report);
                _status.Text = "Saved to your Desktop: " + Path.GetFileName(path);
            }
            catch (Exception ex) { _status.Text = "The scan didn't work: " + ex.Message; }
            finally { _go.IsEnabled = true; }
        }
    }
}
