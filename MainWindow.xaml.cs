using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using GameTracker.Models;
using GameTracker.Services;
using GameTracker.Views;

namespace GameTracker
{
    public partial class MainWindow : Window
    {
        private List<Game> _games = new();
        private string _searchQuery = string.Empty;
        private Guid? _currentGameId;
        private Point _dragStartPoint;
        private bool _isDragging;
        private readonly DispatcherTimer _liveTimer;
        private readonly DispatcherTimer _overlayTimer;
        private readonly DispatcherTimer _reminderTimer;
        private readonly Dictionary<Guid, Views.ReminderPopup> _reminderPopups = new();
        private readonly Dictionary<Guid, Views.SessionWindow> _sessionWindows = new();
        private readonly Dictionary<Guid, Views.GuideWindow> _guideWindows = new();
        private readonly Dictionary<Guid, Views.HltbWindow> _hltbWindows = new();
        private readonly Dictionary<Guid, Views.WheelWindow> _wheelWindows = new();

        public MainWindow()
        {
            InitializeComponent();
            SuggestionTypes.Set(Services.SettingsService.LoadSuggestionTypes());
            LoadGames();
            Services.OverlayService.Initialize();

            // After an auto-update restart, bring back whatever windows were open.
            Services.UpdateService.CaptureStateBeforeRestart = SaveOpenWindows;
            Loaded += (_, _) => RestoreOpenWindows();

            // The "clip that" voice command: what happened goes in the status bar, a clip in the recap.
            Services.VoiceClipService.Said += OnVoiceClipNews;
            Services.VoiceClipService.ClipMade += OnVoiceClipMade;
            Closed += (_, _) =>
            {
                Services.VoiceClipService.Said -= OnVoiceClipNews;
                Services.VoiceClipService.ClipMade -= OnVoiceClipMade;
            };

            // While any game has a running session, keep the cards' live totals fresh.
            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _liveTimer.Tick += (_, _) =>
            {
                if (_games.Any(g => g.IsSessionActive))
                    RefreshView();
            };
            _liveTimer.Start();

            // Push the live "Now Playing" state to the OBS overlay files every second.
            _overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _overlayTimer.Tick += (_, _) => Services.OverlayService.Update(CurrentlyStreaming());
            _overlayTimer.Start();

            // Game reminders: check for due ones every few seconds (and right at startup, so one
            // that came due while the app was closed shows up once).
            _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _reminderTimer.Tick += (_, _) => CheckReminders();
            _reminderTimer.Start();
            Loaded += (_, _) =>
            {
                CheckReminders();
                // Re-point the "app closed" wake-up task (e.g. after an update moved the exe).
                Services.ReminderService.SyncWakeTask(_games);
            };

            // Quietly check GitHub releases for a newer version on launch.
            Loaded += async (_, _) =>
            {
                await Services.UpdateService.CheckForUpdatesAsync(silent: true);
                AskForTwitchLogin();   // after it, so there's only ever one of the two on screen
            };
        }

        // The active session most recently started — what the overlay shows.
        private Game? CurrentlyStreaming() =>
            _games.Where(g => g.IsSessionActive)
                  .OrderByDescending(g => g.ActiveSession!.Start)
                  .FirstOrDefault();

        #region Global hotkeys

        private const int WM_HOTKEY = 0x0312;
        private const int HK_TOGGLE = 1, HK_CLIP = 2, HK_NOTE = 3;
        // Per-redeem hotkeys (configured in Settings → Hotkeys): ids map to redeem index.
        private const int HK_REDEEM_BASE = 10;
        private const int MAX_REDEEM_HK = 24;
        private const int HK_FX_STOP = 40;
        // Per-counter hotkeys: increment ids 100.., decrement ids 140.. (index within each block).
        private const int HK_COUNTER_INC_BASE = 100;
        private const int HK_COUNTER_DEC_BASE = 140;
        private const int MAX_COUNTER_HK = 24;
        private IntPtr _hwnd;
        private HotkeyConfig _hotkeys = new();

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndHook);

            _hotkeys = Services.SettingsService.LoadHotkeys();
            RegisterHotkeys();
        }

        private void RegisterHotkeys()
        {
            if (_hwnd == IntPtr.Zero) return;
            UnregisterHotkeys();
            RegisterHotKey(_hwnd, HK_TOGGLE, _hotkeys.Toggle.Win32Modifiers, _hotkeys.Toggle.VirtualKey);
            RegisterHotKey(_hwnd, HK_CLIP, _hotkeys.Clip.Win32Modifiers, _hotkeys.Clip.VirtualKey);
            RegisterHotKey(_hwnd, HK_NOTE, _hotkeys.Note.Win32Modifiers, _hotkeys.Note.VirtualKey);
            RegisterHotKey(_hwnd, HK_FX_STOP, _hotkeys.FxStop.Win32Modifiers, _hotkeys.FxStop.VirtualKey);

            // Per-redeem hotkeys, as configured in Settings → Hotkeys.
            var redeems = Services.SettingsService.LoadChatFeatures().Redeems;
            for (int i = 0; i < redeems.Count && i < MAX_REDEEM_HK; i++)
            {
                var hk = redeems[i].Hotkey;
                if (hk != null && hk.VirtualKey != 0)
                    RegisterHotKey(_hwnd, HK_REDEEM_BASE + i, hk.Win32Modifiers, hk.VirtualKey);
            }

            // Per-counter +/- hotkeys.
            var counters = Services.SettingsService.LoadCounters();
            for (int i = 0; i < counters.Count && i < MAX_COUNTER_HK; i++)
            {
                var inc = counters[i].IncHotkey;
                if (inc != null && inc.VirtualKey != 0)
                    RegisterHotKey(_hwnd, HK_COUNTER_INC_BASE + i, inc.Win32Modifiers, inc.VirtualKey);
                var dec = counters[i].DecHotkey;
                if (dec != null && dec.VirtualKey != 0)
                    RegisterHotKey(_hwnd, HK_COUNTER_DEC_BASE + i, dec.Win32Modifiers, dec.VirtualKey);
            }
        }

        /// <summary>Distinct game titles (for the counters editor's per-game picker).</summary>
        public System.Collections.Generic.List<string> AllGameTitles() =>
            _games.Select(g => g.Title).Where(t => !string.IsNullOrWhiteSpace(t))
                  .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToList();

        /// <summary>The title of the game currently being streamed (empty if none).</summary>
        public string CurrentGameTitle() => CurrentlyStreaming()?.Title ?? string.Empty;

        /// <summary>Game titles grouped by board status (Hunting → Devoured → Dormant), for the counters picker.</summary>
        public List<(string category, List<string> titles)> GamesByStatus()
        {
            static string Cat(GameStatus s) => s switch
            {
                GameStatus.InProgress => "Hunting",
                GameStatus.Beaten => "Devoured",
                _ => "Dormant",
            };
            return new[] { "Hunting", "Devoured", "Dormant" }
                .Select(cat => (cat, _games
                    .Where(g => !string.IsNullOrWhiteSpace(g.Title) && Cat(g.Status) == cat)
                    .Select(g => g.Title)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
                .ToList();
        }

        /// <summary>Re-read hotkey config + redeem hotkeys and re-register (Settings uses this).</summary>
        public void RefreshHotkeys()
        {
            _hotkeys = Services.SettingsService.LoadHotkeys();
            RegisterHotkeys();
        }

        /// <summary>Temporarily release all global hotkeys (so a capture box can read combos).</summary>
        public void PauseHotkeys() => UnregisterHotkeys();

        private void UnregisterHotkeys()
        {
            if (_hwnd == IntPtr.Zero) return;
            UnregisterHotKey(_hwnd, HK_TOGGLE);
            UnregisterHotKey(_hwnd, HK_CLIP);
            UnregisterHotKey(_hwnd, HK_NOTE);
            for (int i = 0; i < MAX_REDEEM_HK; i++) UnregisterHotKey(_hwnd, HK_REDEEM_BASE + i);
            for (int i = 0; i < MAX_COUNTER_HK; i++)
            {
                UnregisterHotKey(_hwnd, HK_COUNTER_INC_BASE + i);
                UnregisterHotKey(_hwnd, HK_COUNTER_DEC_BASE + i);
            }
            UnregisterHotKey(_hwnd, HK_FX_STOP);
        }

        private const int WM_QUERYENDSESSION = 0x0011;
        private const long ENDSESSION_CLOSEAPP = 0x1;

        private IntPtr WndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // An installer is closing the app so it can update it (Windows Restart Manager sends
            // "close app"): e.g. the streamer ran the installer over the running app instead of
            // using the auto-updater. Save the open windows and live chat exactly like the
            // auto-updater does, so they come back after the install. Not set as handled — the
            // normal close continues. (A plain quit or PC shutdown doesn't carry this flag.)
            if (msg == WM_QUERYENDSESSION && (lParam.ToInt64() & ENDSESSION_CLOSEAPP) != 0)
            {
                try { SaveOpenWindows(); } catch { /* best-effort — never block the install */ }
            }

            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                switch (id)
                {
                    case HK_TOGGLE: HotkeyToggle(); handled = true; break;
                    case HK_CLIP: HotkeyClip(); handled = true; break;
                    case HK_NOTE: HotkeyNote(); handled = true; break;
                    case HK_FX_STOP: HotkeyStopEffects(); handled = true; break;
                    default:
                        if (id >= HK_REDEEM_BASE && id < HK_REDEEM_BASE + MAX_REDEEM_HK)
                        {
                            HotkeyRedeem(id - HK_REDEEM_BASE);
                            handled = true;
                        }
                        else if (id >= HK_COUNTER_INC_BASE && id < HK_COUNTER_INC_BASE + MAX_COUNTER_HK)
                        {
                            CounterBump(id - HK_COUNTER_INC_BASE, +1);
                            handled = true;
                        }
                        else if (id >= HK_COUNTER_DEC_BASE && id < HK_COUNTER_DEC_BASE + MAX_COUNTER_HK)
                        {
                            CounterBump(id - HK_COUNTER_DEC_BASE, -1);
                            handled = true;
                        }
                        break;
                }
            }
            return IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs e)
        {
            UnregisterHotkeys();
            _hotkeySound.Dispose();
            base.OnClosed(e);
        }

        private Game? ResolveCurrentGame()
        {
            var active = CurrentlyStreaming();
            if (active != null) return active;
            if (_currentGameId is Guid id)
            {
                var g = _games.FirstOrDefault(x => x.Id == id);
                if (g != null) return g;
            }
            return _games.Where(g => g.LastPlayed != null)
                         .OrderByDescending(g => g.LastPlayed)
                         .FirstOrDefault()
                   ?? _games.FirstOrDefault(g => g.Status == GameStatus.InProgress);
        }

        // Ctrl+Shift+N: the streamer fires redeem slot N themselves (no point cost).
        private readonly Services.SoundService _hotkeySound = new();

        private void HotkeyRedeem(int index)
        {
            var redeems = Services.SettingsService.LoadChatFeatures().Redeems;
            if (index < 0 || index >= redeems.Count)
            {
                StatusText.Text = $"Hotkey: no redeem in slot {index + 1}.";
                return;
            }
            var r = redeems[index];

            // If this redeem reaches into the game, it does so now and without a cooldown --
            // the hotkey is the streamer's own hand, not a viewer spending points.
            if (!string.IsNullOrWhiteSpace(r.GameEffect))
            {
                var outcome = Services.GameEffectService.Fire(r.GameEffect, "you",
                    r.GameEffectSeconds > 0 ? r.GameEffectSeconds : null,
                    string.IsNullOrWhiteSpace(r.GameEffectArgs) ? null : r.GameEffectArgs,
                    ignoreCooldown: true);
                if (outcome != Services.GameEffectService.FireResult.Fired)
                    StatusText.Text = "Hotkey: " + Services.GameEffectService.Explain(outcome, r.Command);
            }

            // Same stage as chat redeems: it waits its turn behind anything already playing
            // and behind the chat voice, rather than landing on top of them.
            var (snd, vid) = Services.RedeemMedia.Next(r);
            Services.AlertQueue.Enqueue(Services.AlertQueue.LengthOf(snd, vid), () =>
            {
                if (!string.IsNullOrWhiteSpace(snd))
                {
                    // The same speakers as when chat redeems it, not always the Windows default.
                    _hotkeySound.OutputDevice = Services.SettingsService.LoadSoundAlertsOutputDevice();
                    _hotkeySound.Play(snd, r.Volume);
                }
                Services.OverlayServer.TriggerEffect(r.Effect,
                    r.Effect == "custom" && !string.IsNullOrWhiteSpace(r.ImagePath) ? "/fx/" + index : null);
                if (!string.IsNullOrWhiteSpace(vid))
                    Services.OverlayServer.PlayVideo(Services.OverlayServer.PickedVideoUrl(vid), (int)(Math.Clamp(r.Volume, 0, 1) * 100));
                if (!string.IsNullOrWhiteSpace(r.MorphPreset))
                    Services.VoiceMorphService.ActivateByName(r.MorphPreset);
                Services.StreamStatsService.CountRedeem();
            }, audible: Services.AlertQueue.IsAudible(snd, vid));
            StatusText.Text = Services.AlertQueue.Queued > 0
                ? $"Hotkey: {r.Command} queued (slot {index + 1})."
                : $"Hotkey: fired {r.Command} (slot {index + 1}).";
        }

        // A per-counter +/- hotkey fired. If the editor is open it owns the value (keeps its UI
        // in sync); otherwise bump + save + push straight to the overlay.
        private void CounterBump(int index, int delta)
        {
            if (Views.CountersWindow.Current is { } w)
            {
                var open = Services.SettingsService.LoadCounters();
                w.BumpByIndex(index, delta);
                if (index >= 0 && index < open.Count)
                    StatusText.Text = $"Counter: {open[index].Name} {(delta > 0 ? "+" : "")}{delta}.";
                return;
            }
            var list = Services.SettingsService.LoadCounters();
            if (index < 0 || index >= list.Count) return;
            var game = CurrentGameTitle();
            var c = list[index];
            c.SetValue(game, c.ValueFor(game) + delta);
            Services.SettingsService.SaveCounters(list);
            Services.OverlayServer.PushCounters(list);
            StatusText.Text = $"Counter: {c.Name} = {c.ValueFor(game)}" + (string.IsNullOrEmpty(game) ? "" : $" ({game})") + ".";
        }

        // Ctrl+Shift+0: end the active morph and stop hotkey sounds.
        private void HotkeyStopEffects()
        {
            Services.VoiceMorphService.ClearMorph();
            _hotkeySound.StopAll();
            StatusText.Text = "Hotkey: effects stopped, morph ended.";
        }

        private void HotkeyToggle()
        {
            var game = ResolveCurrentGame();
            if (game == null)
            {
                StatusText.Text = "Hotkey: no game to start — pick one first.";
                return;
            }
            if (game.IsSessionActive) StopSession(game);
            else StartSession(game);
        }

        private void HotkeyClip()
        {
            var game = CurrentlyStreaming();
            if (game?.ActiveSession == null)
            {
                StatusText.Text = "Hotkey: no active session to clip.";
                return;
            }
            game.ActiveSession.Markers.Add(new SessionMarker { At = DateTime.Now, Text = string.Empty });
            Save();
            RefreshView();
            StatusText.Text = $"Clip marked for \"{game.Title}\" at {DateTime.Now:h:mm tt}";
        }

        private void HotkeyNote()
        {
            var game = CurrentlyStreaming();
            if (game?.ActiveSession == null)
            {
                StatusText.Text = "Hotkey: no active session for a note.";
                return;
            }
            var win = new Views.QuickNoteWindow { Owner = this };
            if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.NoteText))
            {
                game.ActiveSession.Markers.Add(new SessionMarker
                {
                    At = DateTime.Now,
                    Text = win.NoteText.Trim()
                });
                Save();
                RefreshView();
                StatusText.Text = $"Note clipped for \"{game.Title}\".";
            }
        }

        #endregion

        private Views.HelpWindow? _helpWindow;

        private Views.SettingsWindow? _settingsWindow;

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
            _settingsWindow = new Views.SettingsWindow { Owner = this };
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            if (_helpWindow != null) { _helpWindow.Activate(); return; }

            _helpWindow = new Views.HelpWindow(_hotkeys,
                onBeginCapture: UnregisterHotkeys,           // free the keys so the new combo can be read
                onApply: () =>
                {
                    Services.SettingsService.SaveHotkeys(_hotkeys);
                    RegisterHotkeys();
                })
            { Owner = this };
            _helpWindow.Closed += (_, _) => _helpWindow = null;
            _helpWindow.Show();
        }

        private void Overlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Services.OverlayService.FolderPath);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Services.OverlayService.FolderPath) { UseShellExecute = true });
            }
            catch { /* ignore */ }

            MessageBox.Show(
                "Stream overlay files are in the folder that just opened.\n\n" +
                "OBS Text source: add a Text (GDI+) source, check \"Read from file\", and pick " +
                "game.txt, elapsed.txt, requester.txt, or now_playing.txt.\n\n" +
                "OBS Browser source: add a Browser source, check \"Local file\", and select " +
                "overlay.html (transparent styled card; ~600x120).\n\n" +
                "They update live while a session is running and clear when you stop. " +
                "See README.txt in the folder.",
                "Stream Overlay (OBS)", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "Checking for updates…";
            await Services.UpdateService.CheckForUpdatesAsync(silent: false);
        }

        private void PopOutSession_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button btn && btn.Tag is Guid id) OpenSessionFor(id);
        }

        private void OpenSessionFor(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null || !game.IsSessionActive) return;
            _currentGameId = id;

            if (_sessionWindows.TryGetValue(id, out var existing))
            {
                existing.Activate();
                return;
            }

            var win = new Views.SessionWindow(game, () => { Save(); RefreshView(); }) { Owner = this };
            _sessionWindows[id] = win;
            win.Closed += (_, _) => _sessionWindows.Remove(id);
            win.Show();
        }

        private void OpenGuide_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button btn && btn.Tag is Guid id) OpenGuideFor(id);
        }

        private void OpenGuideFor(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            if (_guideWindows.TryGetValue(id, out var existing))
            {
                existing.Activate();
                return;
            }

            var win = new Views.GuideWindow(game.Title, game.GuideUrl, game.GuideScroll,
                (url, scroll) =>
                {
                    game.GuideUrl = url;
                    game.GuideScroll = scroll;
                    Save();
                    RefreshView();
                })
            { Owner = this };
            _guideWindows[id] = win;
            win.Closed += (_, _) => _guideWindows.Remove(id);
            win.Show();
        }

        private void OpenHltb_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button btn && btn.Tag is Guid id) OpenHltbFor(id);
        }

        private void OpenHltbFor(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            if (_hltbWindows.TryGetValue(id, out var existing))
            {
                existing.Activate();
                return;
            }

            var win = new Views.HltbWindow(game.Title) { Owner = this };
            _hltbWindows[id] = win;
            win.Closed += (_, _) => _hltbWindows.Remove(id);
            win.Show();
        }

        private void LoadGames()
        {
            _games = GameDataService.Load();

            // Add any bundled shared games (e.g. the Final Fantasy Renaissance challenge
            // wheel) — but only if the library loaded cleanly, so a failed read is never
            // overwritten. SeedService only appends; it never edits or removes games.
            if (GameDataService.LastLoadSucceeded && SeedService.ApplySeeds(_games))
                GameDataService.Save(_games);

            RefreshView();
        }

        private void Save()
        {
            GameDataService.Save(_games);
        }

        private void RefreshView()
        {
            var filtered = string.IsNullOrWhiteSpace(_searchQuery)
                ? _games
                : _games.Where(g =>
                    g.Title.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    g.Platform.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    g.Genre.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    g.Requester.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)).ToList();

            var notStarted = filtered.Where(g => g.Status == GameStatus.NotStarted)
                                     .OrderBy(g => g.Title).ToList();
            var inProgress = filtered.Where(g => g.Status == GameStatus.InProgress)
                                     .OrderByDescending(g => g.LastPlayed).ToList();
            var beaten = filtered.Where(g => g.Status == GameStatus.Beaten)
                                  .OrderByDescending(g => g.LastPlayed).ToList();

            NotStartedList.ItemsSource = notStarted;
            InProgressList.ItemsSource = inProgress;
            BeatenList.ItemsSource = beaten;

            NotStartedCount.Text = notStarted.Count.ToString();
            InProgressCount.Text = inProgress.Count.ToString();
            BeatenCount.Text = beaten.Count.ToString();

            var total = _games.Count;
            var played = _games.Count(g => g.PlaySessions.Count > 0);
            StatusText.Text = $"{total} games total  -  {played} played  -  {beaten.Count} beaten  -  {inProgress.Count} in progress";
        }

        private void AddGame_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new AddEditGameWindow { Owner = this };
            if (dialog.ShowDialog() == true && dialog.ResultGame != null)
            {
                _games.Add(dialog.ResultGame);
                Save();
                RefreshView();
            }
        }

        private void GameCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                return;
            }
            if (sender is Border border && border.Tag is Guid id)
            {
                OpenInfoDialog(id);
            }
        }

        private void OpenInfoDialog(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            var info = new Views.GameInfoWindow(game) { Owner = this };
            info.ShowDialog();

            // "Edit" in the info window hands off to the full edit dialog.
            if (info.EditRequested)
                OpenEditDialog(id);
        }

        private void GameCard_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(null);
        }

        private void GameCard_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            if (sender is Border border && border.Tag is Guid id)
            {
                _isDragging = true;
                DragDrop.DoDragDrop(border, id.ToString(), DragDropEffects.Move);
            }
        }

        private void Column_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.StringFormat)
                ? DragDropEffects.Move
                : DragDropEffects.None;
            if (sender is Border b && e.Effects == DragDropEffects.Move)
                b.Opacity = 0.75;
            e.Handled = true;
        }

        private void Column_DragLeave(object sender, DragEventArgs e)
        {
            if (sender is Border b) b.Opacity = 1.0;
        }

        private void Column_Drop(object sender, DragEventArgs e)
        {
            if (sender is Border b) b.Opacity = 1.0;
            if (sender is Border target &&
                target.Tag is string statusName &&
                Enum.TryParse<GameStatus>(statusName, out var status) &&
                e.Data.GetData(DataFormats.StringFormat) is string idStr &&
                Guid.TryParse(idStr, out var id))
            {
                MoveGameTo(id, status);
            }
        }

        private void MoveGameTo(Guid id, GameStatus status)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null || game.Status == status) return;
            game.Status = status;
            Save();
            RefreshView();
            StatusText.Text = $"Moved \"{game.Title}\" to {ColumnLabel(status)}";
        }

        private static string ColumnLabel(GameStatus s) => s switch
        {
            GameStatus.NotStarted => "DORMANT",
            GameStatus.InProgress => "HUNTING",
            GameStatus.Beaten     => "DEVOURED",
            _ => s.ToString()
        };

        private Guid? GetMenuItemGameId(object sender)
        {
            if (sender is MenuItem mi &&
                mi.Parent is ContextMenu cm &&
                cm.PlacementTarget is Border b &&
                b.Tag is Guid id)
                return id;
            return null;
        }

        private void MoveToDormant_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is Guid id) MoveGameTo(id, GameStatus.NotStarted);
        }

        private void MoveToHunting_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is Guid id) MoveGameTo(id, GameStatus.InProgress);
        }

        private void MoveToDevoured_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is Guid id) MoveGameTo(id, GameStatus.Beaten);
        }

        private void RemoveGame_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is not Guid id) return;
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            var result = MessageBox.Show(
                $"Shed \"{game.Title}\" from your tracker?\nThis cannot be undone.",
                "Shed Game", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            _games.Remove(game);
            Save();
            RefreshView();
            StatusText.Text = $"Shed \"{game.Title}\"";
        }

        private void ToggleSession_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not Button btn || btn.Tag is not Guid id) return;
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            if (game.IsSessionActive) StopSession(game);
            else StartSession(game);
        }

        private void StartSession(Game game)
        {
            _currentGameId = game.Id;
            game.Sessions.Add(new PlaySession { Start = DateTime.Now });
            var moved = game.Status != GameStatus.InProgress;
            game.Status = GameStatus.InProgress;
            Save();
            RefreshView();
            Services.OverlayService.Update(CurrentlyStreaming());
            Services.StreamStatsService.CountGame(game.Title);
            // If a tracker board is linked to this game, bring it up without being asked.
            Services.TrackerService.SyncToGame(game.Title);
            EnsureChatAutoConnect();
            StatusText.Text = moved
                ? $"Started session for \"{game.Title}\"  -  now HUNTING"
                : $"Started session for \"{game.Title}\"  -  {DateTime.Now:h:mm tt}";
        }

        private void StopSession(Game game)
        {
            var session = game.ActiveSession;
            if (session == null) return;
            session.End = DateTime.Now;
            Save();
            RefreshView();
            Services.OverlayService.Update(CurrentlyStreaming());
            StatusText.Text =
                $"Ended session for \"{game.Title}\"  -  played {PlaySession.FormatSpan(session.Duration)} " +
                $"(total {game.TotalPlayTimeDisplay})";

            // Wrap-up: show the stream's numbers (once no session is left running).
            if (CurrentlyStreaming() == null)
            {
                try { new Views.StreamStatsWindow { Owner = this }.Show(); } catch { }
            }
        }

        private void Spin_Click(object sender, RoutedEventArgs e)
        {
            // All games are available to the wheel; Dormant ones are on it by default.
            var wheelGames = _games.Select(g => new Views.WheelGame
            {
                Id = g.Id,
                Title = g.Title,
                SuggestionType = string.IsNullOrWhiteSpace(g.SuggestionType)
                    ? SuggestionTypes.Default : g.SuggestionType,
                StatusLabel = g.Status switch
                {
                    GameStatus.NotStarted => "Dormant",
                    GameStatus.InProgress => "Hunting",
                    GameStatus.Beaten => "Devoured",
                    _ => "",
                },
                IsDefault = g.Status == GameStatus.NotStarted,
            }).ToList();

            var win = new Views.WheelWindow("Spin the Backlog",
                Array.Empty<string>(), editable: false,
                onItemsChanged: null, onChosen: null, chooseButtonText: "▶ Start playing",
                games: wheelGames,
                onStartGame: id =>
                {
                    var game = _games.FirstOrDefault(g => g.Id == id);
                    if (game != null) StartSession(game);
                })
            { Owner = this };
            win.ShowDialog();
        }

        private void OpenWheel_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is Guid id) OpenWheelFor(id);
        }

        // ----- game reminders -----

        private void OpenReminder_Click(object sender, RoutedEventArgs e)
        {
            if (GetMenuItemGameId(sender) is not Guid id) return;
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            var dlg = new Views.ReminderWindow(game) { Owner = this };
            if (dlg.ShowDialog() != true) return;

            if (dlg.TurnedOff)
            {
                game.Reminder = null;
                StatusText.Text = $"⏰ Reminder for “{game.Title}” turned off.";
            }
            else if (dlg.Result != null)
            {
                game.Reminder = dlg.Result;
                StatusText.Text = $"⏰ Reminder set for “{game.Title}” — " +
                    $"{Models.GameReminder.ShortWhen(dlg.Result.NextAt)}, {dlg.Result.RepeatDisplay}.";
            }
            Save();
            RefreshView();
            Services.ReminderService.SyncWakeTask(_games);   // so it still fires if the app is closed
            CheckReminders();   // a time that's already passed pops up right away
        }

        /// <summary>Show a pop-up for every reminder that's due, then schedule its next one.</summary>
        private void CheckReminders()
        {
            var due = Services.ReminderService.TakeDue(_games, DateTime.Now);
            if (due.Count == 0) return;
            foreach (var (game, dueAt) in due)
            {
                if (_reminderPopups.ContainsKey(game.Id)) continue;   // last one is still on screen
                var popup = new Views.ReminderPopup(game, game.Reminder!, dueAt);
                popup.Chosen += OnReminderChosen;
                _reminderPopups[game.Id] = popup;
                popup.Show();
            }
            Save();
            RefreshView();
            Services.ReminderService.SyncWakeTask(_games);
        }

        private void OnReminderChosen(Views.ReminderPopup popup, Services.ReminderService.Choice choice)
        {
            _reminderPopups.Remove(popup.GameId);
            var game = _games.FirstOrDefault(g => g.Id == popup.GameId);
            if (game == null || !Services.ReminderService.Apply(game, choice, DateTime.Now)) return;

            StatusText.Text = choice == Services.ReminderService.Choice.Snooze
                ? $"⏰ “{game.Title}” snoozed for 10 minutes."
                : $"⏰ Reminder for “{game.Title}” turned off.";
            Save();
            RefreshView();
            Services.ReminderService.SyncWakeTask(_games);
        }

        private void OpenWheelFor(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            if (_wheelWindows.TryGetValue(id, out var existing))
            {
                existing.Activate();
                return;
            }

            var win = new Views.WheelWindow($"{game.Title} Wheel", game.WheelItems, editable: true,
                onItemsChanged: items => { game.WheelItems = new List<string>(items); Save(); },
                onChosen: null, chooseButtonText: null,
                initialResults: game.WheelResults,
                onResultsChanged: results =>
                {
                    game.WheelResults = new List<string>(results);
                    Save();
                    // Rolled challenges hit the overlay immediately, session or not.
                    Services.OverlayService.SetChallenges(game.WheelResults);
                    Services.OverlayService.Update(CurrentlyStreaming());
                },
                onRolled: challenge => LogChallengeToSession(game, challenge),
                wheelMax: game.WheelMax,
                onWheelMaxChanged: max => { game.WheelMax = max; Save(); })
            { Owner = this };
            _wheelWindows[id] = win;
            win.Closed += (_, _) => _wheelWindows.Remove(id);
            win.Show();
        }

        // Record a rolled wheel challenge into the game's session notes.
        private void LogChallengeToSession(Game game, string challenge)
        {
            var line = $"🎡 {challenge}";

            // If the live pop-out is open, append through it so its notes box stays in sync.
            if (_sessionWindows.TryGetValue(game.Id, out var sw))
            {
                sw.AppendNote(line);
                return;
            }

            var session = game.ActiveSession
                          ?? game.Sessions.OrderByDescending(s => s.Start).FirstOrDefault();
            if (session == null) return;

            session.Note = string.IsNullOrWhiteSpace(session.Note)
                ? line
                : session.Note.TrimEnd() + Environment.NewLine + line;
            Save();
        }

        private void Recap_Click(object sender, RoutedEventArgs e)
        {
            var win = new Views.RecapWindow(_games) { Owner = this };
            win.Show();
        }

        private Views.ChatWindow? _chatWindow;

        private void Chat_Click(object sender, RoutedEventArgs e) => OpenChatWindow().Activate();

        private Views.ChatWindow OpenChatWindow()
        {
            if (_chatWindow == null)
            {
                _chatWindow = new Views.ChatWindow { Owner = this };
                _chatWindow.OnGameRequested = HandleGameRequest;
                _chatWindow.OnClip = HandleChatClip;
                _chatWindow.Closed += (_, _) => _chatWindow = null;
                _chatWindow.Show();
            }
            return _chatWindow;
        }

        // Logged in to Twitch from before follow alerts: say that it takes logging in once more, or
        // they'd never know why follows don't alert. Asks at every start until it's done or turned off.
        private void AskForTwitchLogin()
        {
            if (!IsVisible || !Views.TwitchLoginPrompt.IsNeeded) return;
            var ask = new Views.TwitchLoginPrompt { Owner = this };
            ask.LogIn += () =>
            {
                var chat = OpenChatWindow();
                chat.Activate();
                chat.StartTwitchLogin();
            };
            ask.Show();
        }

        // On session start: if enabled and chat sources are saved, open chat and connect them.
        private void EnsureChatAutoConnect()
        {
            var chat = Services.SettingsService.LoadChat();
            if (!chat.AutoConnect) return;

            bool hasSaved = !string.IsNullOrWhiteSpace(chat.TwitchChannel)
                         || !string.IsNullOrWhiteSpace(chat.SsnSession)
                         || !string.IsNullOrWhiteSpace(chat.RestreamToken)
                         || !string.IsNullOrWhiteSpace(chat.TikTokUser) || chat.TikTokUseFinity
                         || Services.Chat.YouTubeAuthService.CanSend;
            if (!hasSaved) return;

            OpenChatWindow().ConnectSaved();
        }

        // ----- reopen windows after an update restart -----

        private void SaveOpenWindows()
        {
            var open = new List<Services.OpenWindow>();
            if (_chatWindow != null) open.Add(new Services.OpenWindow { Type = "chat" });
            foreach (var id in _wheelWindows.Keys) open.Add(new() { Type = "wheel", GameId = id.ToString() });
            foreach (var id in _guideWindows.Keys) open.Add(new() { Type = "guide", GameId = id.ToString() });
            foreach (var id in _hltbWindows.Keys) open.Add(new() { Type = "hltb", GameId = id.ToString() });
            foreach (var id in _sessionWindows.Keys) open.Add(new() { Type = "session", GameId = id.ToString() });
            Services.WindowStateService.Save(open);
            // Keep the live chat too, so it comes back showing what was there.
            if (_chatWindow != null) Services.ChatHistoryService.Save(_chatWindow.Snapshot());
        }

        private void RestoreOpenWindows()
        {
            // Always consume the chat snapshot (so a stale one never lingers); it's applied
            // only if the chat window is among the windows being reopened.
            var chatHistory = Services.ChatHistoryService.LoadAndClear();
            foreach (var w in Services.WindowStateService.LoadAndClear())
            {
                Guid.TryParse(w.GameId, out var id);
                switch (w.Type)
                {
                    case "chat": OpenChatWindow().RestoreHistory(chatHistory); break;
                    case "wheel": OpenWheelFor(id); break;
                    case "guide": OpenGuideFor(id); break;
                    case "hltb": OpenHltbFor(id); break;
                    case "session": OpenSessionFor(id); break;
                }
            }
        }

        // A viewer typed "!request <game>". Add it to Dormant if we don't already have it.
        // A viewer ran "!clip" — drop a marker on the active session so it shows in the recap.
        private void HandleChatClip(string user, string note)
        {
            Dispatcher.Invoke(() =>
            {
                var game = CurrentlyStreaming();
                if (game?.ActiveSession == null) return;
                var who = string.IsNullOrWhiteSpace(user) ? "chat" : user;
                var text = string.IsNullOrWhiteSpace(note) ? $"clip by {who}" : $"{note} (by {who})";
                game.ActiveSession.Markers.Add(new SessionMarker { At = DateTime.Now, Text = text });
                Save();
                RefreshView();
            });
        }

        private void OnVoiceClipNews(string news) =>
            Dispatcher.BeginInvoke(() => StatusText.Text = "🎬 " + news);

        // Marked at the moment the phrase was said, not when Twitch finished the clip.
        private void OnVoiceClipMade(DateTime saidAt, string url, string? chatter) => Dispatcher.BeginInvoke(() =>
        {
            var game = CurrentlyStreaming();
            if (game?.ActiveSession == null) return;
            game.ActiveSession.Markers.Add(new SessionMarker { At = saidAt, Text = (chatter == null ? "voice clip " : $"clip by {chatter} ") + url });
            Save();
            RefreshView();
        });

        private void HandleGameRequest(string title, string requester, string platform)
        {
            title = (title ?? string.Empty).Trim();
            if (title.Length == 0) return;

            if (_games.Any(g => string.Equals(g.Title?.Trim(), title, StringComparison.OrdinalIgnoreCase)))
            {
                StatusText.Text = $"“{title}” is already in the list (requested by {requester}).";
                Services.OverlayServer.Toast($"{title} is already on the list, {requester}!");
                _chatWindow?.SendChatReply($"@{requester} {title} is already on the list!", platform);
                return;
            }

            _games.Add(new Game
            {
                Title = title,
                Status = GameStatus.NotStarted,
                Requester = requester ?? string.Empty,
                SuggestionType = SuggestionTypes.Default,
            });
            Save();
            RefreshView();
            StatusText.Text = $"Added “{title}” to Dormant (requested by {requester}).";
            Services.StreamStatsService.CountRequest();
            Services.OverlayServer.Toast($"✔ {title} added — requested by {requester}!", confetti: true);
            _chatWindow?.SendChatReply($"@{requester} ✔ {title} was added to the request list!", platform);
        }

        private void OpenEditDialog(Guid id)
        {
            var game = _games.FirstOrDefault(g => g.Id == id);
            if (game == null) return;

            var dialog = new AddEditGameWindow(game) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                if (dialog.Deleted)
                {
                    _games.Remove(game);
                }
                else if (dialog.ResultGame != null)
                {
                    var idx = _games.IndexOf(game);
                    _games[idx] = dialog.ResultGame;
                }
                Save();
                RefreshView();
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchQuery = SearchBox.Text;
            RefreshView();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState.Minimized;

        private void MaxRestore_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            MaxRestoreButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
