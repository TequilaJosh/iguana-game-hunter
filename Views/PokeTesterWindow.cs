using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GameTracker.Models;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// A small always-on-top list of the open game's pokes, each with a ▶ to try it. Made to sit
    /// over the game while you test: it has no owner, so showing or clicking it never brings the
    /// rest of Game Hunter forward, and clicking its buttons doesn't take the focus off the game
    /// (a fullscreen game would drop to the desktop otherwise). Only the search box takes focus,
    /// for as long as you're typing in it.
    /// </summary>
    public sealed class PokeTesterWindow : Window
    {
        private static PokeTesterWindow? _open;
        private static Rect? _lastBounds;

        /// <summary>Show the tester (or move the one already open into view), without activating anything.</summary>
        public static void ShowTester()
        {
            if (_open != null)
            {
                if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
                _open.Refresh();
                return;
            }
            _open = new PokeTesterWindow();
            _open.Show();
        }

        private readonly StackPanel _list = new();
        private readonly StackPanel _running = new();
        private readonly TextBlock _game = new() { FontWeight = FontWeights.Bold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        private readonly TextBox _filter = new() { FontSize = 12, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _countText = new() { Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private int _count = 1;
        private string _shownKey = "\0";
        private string _runKey = "\0";
        private readonly Dictionary<int, TextBlock> _runLabels = new();

        private PokeTesterWindow()
        {
            Title = "Poke tester";
            Width = 360; Height = 520; MinWidth = 300; MinHeight = 240;
            Topmost = true;
            ShowActivated = false;          // appearing doesn't take the focus either
            ShowInTaskbar = true;
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            SetResourceReference(BackgroundProperty, "ThemeBg");
            SetResourceReference(ForegroundProperty, "ThemeText");

            if (_lastBounds is { } b) { Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height; }
            else
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - Width - 16; Top = wa.Top + 60;
                WindowStartupLocation = WindowStartupLocation.Manual;
            }

            Content = Build();
            SourceInitialized += (_, _) => SetNoActivate(true);
            Deactivated += (_, _) => SetNoActivate(true);   // done typing: back to staying out of the way
            Closed += (_, _) =>
            {
                _timer.Stop();
                GameEffectService.Changed -= OnChanged;
                _lastBounds = new Rect(Left, Top, Width, Height);
                _open = null;
            };
            GameEffectService.Changed += OnChanged;
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Refresh();
        }

        // ---- layout ----

        private UIElement Build()
        {
            var root = new DockPanel { Margin = new Thickness(8) };

            // Top: which game, then search and how many
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            _game.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccent");
            top.Children.Add(_game);

            var bar = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            var countBox = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(countBox, Dock.Right);
            countBox.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) });
            countBox.Children.Add(Small("−", (_, _) => SetCount(_count - 1), "Fewer (for effects that come by the handful)"));
            countBox.Children.Add(_countText);
            countBox.Children.Add(Small("+", (_, _) => SetCount(_count + 1), "More (for effects that come by the handful)"));
            bar.Children.Add(countBox);

            _filter.SetResourceReference(BackgroundProperty, "ThemeSurface");
            _filter.SetResourceReference(ForegroundProperty, "ThemeText");
            _filter.SetResourceReference(BorderBrushProperty, "ThemeBorder");
            _filter.SetResourceReference(TextBoxBase.CaretBrushProperty, "ThemeAccent");
            _filter.ToolTip = "Search the pokes by chat command or name";
            // Typing needs the focus: take it while the box is clicked, give it back when you leave.
            _filter.PreviewMouseDown += (_, _) => { SetNoActivate(false); Activate(); _filter.Focus(); };
            _filter.TextChanged += (_, _) => { _shownKey = "\0"; Refresh(); };
            _filter.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _filter.Clear(); } };
            bar.Children.Add(_filter);
            top.Children.Add(bar);
            SetCount(1);
            root.Children.Add(top);

            // Bottom: what's running, stop all, the last result
            var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            bottom.Children.Add(_running);
            var stopRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var stop = Small("■ Stop everything", (_, _) =>
            {
                GameEffectService.Clear();
                Say("Stopped everything.");
            }, "Ends every running effect in the game, like the panic button");
            stop.Padding = new Thickness(8, 3, 8, 3);
            DockPanel.SetDock(stop, Dock.Right);
            stopRow.Children.Add(stop);
            var pin = new CheckBox { Content = "On top", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
            pin.SetResourceReference(ForegroundProperty, "ThemeText");
            pin.Checked += (_, _) => Topmost = true;
            pin.Unchecked += (_, _) => Topmost = false;
            stopRow.Children.Add(pin);
            bottom.Children.Add(stopRow);
            _status.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextFaint");
            bottom.Children.Add(_status);
            root.Children.Add(bottom);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
            scroll.SetResourceReference(BackgroundProperty, "ThemeSurface");
            root.Children.Add(scroll);
            return root;
        }

        private Button Small(string text, RoutedEventHandler click, string? tip = null)
        {
            var b = new Button
            {
                Content = text, MinWidth = 24, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(1, 0, 1, 0),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = tip, Focusable = false,
            };
            b.SetResourceReference(BackgroundProperty, "ThemeSurface2");
            b.SetResourceReference(ForegroundProperty, "ThemeAccent");
            b.SetResourceReference(BorderBrushProperty, "ThemeAccentDeep");
            b.Click += click;
            return b;
        }

        private void SetCount(int n)
        {
            _count = Math.Clamp(n, 1, 30);
            _countText.Text = _count.ToString();
        }

        private void Say(string text) => _status.Text = $"{DateTime.Now:HH:mm:ss}  {text}";

        // ---- contents ----

        private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

        /// <summary>The open game's pokes: its ready-made pack, then the streamer's own games for it.</summary>
        private static List<(string Group, GameMemoryEffect Poke)> Pokes()
        {
            var list = new List<(string, GameMemoryEffect)>();
            if (!GameEffectService.HasGame) return list;
            var pack = GameEffectService.LoadedPack();
            if (pack != null) list.AddRange(pack.Pokes.Select(p => (pack.Name, p)));
            foreach (var prof in GameEffectService.LoadedProfiles())
                list.AddRange(prof.Effects.Select(p => (TavernMenuService.ProfileName(prof), p)));
            return list;
        }

        private void Refresh()
        {
            // The game line
            if (GameEffectService.HasGame)
                _game.Text = $"{GameEffectService.GameName} ({GameEffectService.System})";
            else if (Services.Native.NativeGameHost.Waiting)
                _game.Text = Services.Native.NativeGameHost.Status;
            else
                _game.Text = GameEffectService.IsConnected ? "BizHawk is open, no game loaded" : "No game hooked up";

            // The list, rebuilt only when what's in it changes (so a hovered button stays put)
            var filter = _filter.Text.Trim();
            var pokes = Pokes();
            if (!SearchMatch.IsEmpty(filter))
            {
                // Best match first within each game: its commands count before its name.
                var set = GameEffectService.Settings;
                var groups = pokes.Select(x => x.Group).Distinct().ToList();
                pokes = pokes.Select(x => (x.Group, x.Poke, Rank: SearchMatch.Rank(filter, TavernMenuService.PhrasesOf(set, x.Poke), new[] { x.Poke.Label })))
                             .Where(x => x.Rank != SearchMatch.None)
                             .OrderBy(x => groups.IndexOf(x.Group)).ThenBy(x => x.Rank)
                             .Select(x => (x.Group, x.Poke)).ToList();
            }
            var key = string.Join("|", pokes.Select(x => x.Poke.Id)) + "#" + filter;
            if (key != _shownKey)
            {
                _shownKey = key;
                _list.Children.Clear();
                string? group = null;
                foreach (var (g, p) in pokes)
                {
                    if (g != group)
                    {
                        group = g;
                        var head = new TextBlock { Text = g, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 6, 4, 2) };
                        head.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccent");
                        _list.Children.Add(head);
                    }
                    _list.Children.Add(Row(p));
                }
                if (pokes.Count == 0)
                    _list.Children.Add(new TextBlock
                    {
                        Text = filter.Length > 0 ? "Nothing matches." :
                               GameEffectService.HasGame ? "This game has no pokes yet." :
                               "Open a game (BizHawk, Warcraft II or Command & Conquer in a single-player game, or Dragon Quest I & II) and its pokes show here.",
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), FontSize = 12,
                    });
            }

            // What's running, each with its own stop. Rebuilt only when that changes, so a ■ under
            // the mouse isn't swapped out between pressing and letting go; the seconds just tick.
            var running = GameEffectService.Running;
            var runKey = string.Join(",", running.Select(a => a.Id));
            if (runKey != _runKey)
            {
                _runKey = runKey;
                _running.Children.Clear();
                _runLabels.Clear();
                foreach (var a in running)
                {
                    var id = a.Id; var name = a.Label;
                    var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                    var x = Small("■", (_, _) => { GameEffectService.Cancel(id); Say($"Stopped {name}."); }, "Stop it now");
                    DockPanel.SetDock(x, Dock.Right);
                    row.Children.Add(x);
                    var t = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    row.Children.Add(t);
                    _runLabels[id] = t;
                    _running.Children.Add(row);
                }
            }
            foreach (var a in running)
                if (_runLabels.TryGetValue(a.Id, out var t)) t.Text = $"{a.Label}  {a.Remaining:0}s";
        }

        private UIElement Row(GameMemoryEffect p)
        {
            var row = new DockPanel { Margin = new Thickness(2, 1, 2, 1) };
            var play = Small("▶", (_, _) => Fire(p), "Try it in the game now");
            play.Width = 28;
            DockPanel.SetDock(play, Dock.Left);
            row.Children.Add(play);

            var extra = (p.Seconds > 0 ? $"{p.Seconds:0}s" : "") + (p.CountMax > 1 ? (p.Seconds > 0 ? " " : "") + "×n" : "");
            if (extra.Length > 0)
            {
                var t = new TextBlock { Text = extra, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0) };
                t.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextFaint");
                DockPanel.SetDock(t, Dock.Right);
                row.Children.Add(t);
            }

            var label = new TextBlock
            {
                Text = p.Label + (p.Enabled ? "" : "  (off)"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = string.IsNullOrWhiteSpace(p.Note) ? p.Label : p.Label + "\n" + p.Note,
            };
            row.Children.Add(label);
            return row;
        }

        private void Fire(GameMemoryEffect p)
        {
            var n = p.CountMax > 1 ? Math.Min(_count, p.CountMax) : 1;
            var extra = p.CountMax > 1 ? "count=" + n : null;
            var name = n > 1 ? $"{n}× {p.Label}" : p.Label;
            var result = GameEffectService.Fire(p.Id, "you", null, extra, test: true);
            Say(result == GameEffectService.FireResult.Fired
                ? $"Sent {name}."
                : GameEffectService.Explain(result, name, GameEffectService.CooldownLeft(p.Id)));
            // A failure inside the game comes back a moment later, on the next poll.
            var sent = DateTime.UtcNow;
            var check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            check.Tick += (_, _) =>
            {
                check.Stop();
                if (GameEffectService.LastFailureUtc >= sent) Say("Didn't work: " + GameEffectService.LastFailure);
            };
            check.Start();
        }

        // ---- staying out of the way ----

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr h, int i, int v);

        /// <summary>
        /// On: clicks land but the window never becomes the active one, so the game (or whatever
        /// you're in) keeps the focus. Off just while you type in the search box.
        /// </summary>
        private void SetNoActivate(bool on)
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            var ex = GetWindowLong(h, GWL_EXSTYLE);
            SetWindowLong(h, GWL_EXSTYLE, on ? ex | WS_EX_NOACTIVATE : ex & ~WS_EX_NOACTIVATE);
        }
    }
}
