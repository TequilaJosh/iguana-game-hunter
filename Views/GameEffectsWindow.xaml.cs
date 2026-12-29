using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GameTracker.Models;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// The control room for chat-controlled game effects: whether chat may touch the game at
    /// all, how hard, how often, and which effects are in play. Changes apply live while the
    /// window is open (so the ▶ buttons test what you're actually looking at) and are only
    /// written to disk on Save.
    /// </summary>
    public partial class GameEffectsWindow : Window
    {
        private readonly GameEffectSettings _working;
        private readonly ObservableCollection<EffectRow> _rows = new();
        private readonly ObservableCollection<GameMemoryEffect> _pokes = new();
        private readonly DispatcherTimer _tick;
        private readonly ObservableCollection<PokeGame> _pokeGames = new();
        private string _pokeRom = string.Empty;
        private string _pokeGameName = string.Empty;
        private string _pokeSystem = string.Empty;
        private bool _fillingGames;         // guards the picker while it is being rebuilt
        private string _liveRom = string.Empty;

        /// <summary>The memory domains BizHawk says the loaded game has, for the pokes' domain box.</summary>
        public ObservableCollection<string> DomainChoices { get; } = new();

        public GameEffectsWindow()
        {
            InitializeComponent();

            _working = SettingsService.LoadGameEffects();
            GameEffectService.UseSettings(_working);   // live while we're open

            EnabledChk.IsChecked = _working.Enabled;
            DestructiveChk.IsChecked = _working.AllowDestructive;
            AnnounceChk.IsChecked = _working.AnnounceInChat;
            OverlayChk.IsChecked = _working.ShowOnOverlay;
            War2RemasterChk.IsChecked = _working.War2Remaster;
            ConcurrentBox.Text = _working.MaxConcurrent.ToString();
            QueueBox.Text = _working.MaxQueue.ToString();
            RewindBox.Text = _working.RewindSeconds.ToString();
            ChaosBox.Text = _working.ChaosMinutes.ToString();
            VoteChk.IsChecked = _working.ChaosVote;
            VoteBox.Text = _working.VoteSeconds.ToString();

            foreach (var def in GameEffectCatalog.All)
                _rows.Add(new EffectRow(def, _working.OptionFor(def.Id)));
            EffectList.ItemsSource = _rows;
            PokeList.ItemsSource = _pokes;
            PreviewList.ItemsSource = _preview;
            // Only one of the two lists has anything in it at a time.
            PokeSearch.Attach(_pokes, p => (TavernMenuService.PhrasesOf(_working, p), new[] { p.Label, p.Address, p.Id, p.Note }));
            PokeSearch.Attach(_preview, p => (TavernMenuService.PhrasesOf(_working, p.Poke), new[] { p.Label, p.Poke.Address, p.Poke.Id, p.Note }));

            // Switches take effect as they're clicked, so a test fires under the rules on screen.
            EnabledChk.Click += (_, _) => _working.Enabled = EnabledChk.IsChecked == true;
            DestructiveChk.Click += (_, _) => _working.AllowDestructive = DestructiveChk.IsChecked == true;
            AnnounceChk.Click += (_, _) => _working.AnnounceInChat = AnnounceChk.IsChecked == true;
            OverlayChk.Click += (_, _) => _working.ShowOnOverlay = OverlayChk.IsChecked == true;
            War2RemasterChk.Click += (_, _) =>
            {
                if (War2RemasterChk.IsChecked == true &&
                    MessageBox.Show(this,
                        "This changes Warcraft II Remastered's memory while you play. You're signed in to Battle.net when you do, " +
                        "and Blizzard's terms don't allow changing the game, even in single-player. They could suspend your whole " +
                        "Battle.net account.\n\nEffects only go in during single-player games and stay off in multiplayer. " +
                        "Nothing is hidden from Blizzard.\n\nThe GOG copy of Warcraft II has the same effects without that sign-in.\n\nTurn it on anyway?",
                        "Warcraft II Remastered", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    War2RemasterChk.IsChecked = false;
                _working.War2Remaster = War2RemasterChk.IsChecked == true;
            };
            VoteChk.Click += (_, _) => _working.ChaosVote = VoteChk.IsChecked == true;

            PokeGameBox.ItemsSource = _pokeGames;
            RefreshPokeGames(GameEffectService.RomHash);
            RefreshStatus();

            _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += (_, _) => { ApplyNumbers(); RefreshStatus(); };
            _tick.Start();
        }

        // ---- status strip ----

        private void RefreshStatus()
        {
            var connected = GameEffectService.IsConnected;
            var hasGame = GameEffectService.HasGame;

            StatusDot.Fill = connected
                ? new SolidColorBrush(hasGame ? Color.FromRgb(0x5c, 0xb8, 0x5c) : Color.FromRgb(0xd4, 0xa5, 0x3a))
                : new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));

            if (Services.Native.NativeGameHost.Waiting)
            {
                // A PC game (Warcraft II) is up but no match is being played: say where it's at.
                StatusText.Text = Services.Native.NativeGameHost.Status;
                StatusDetail.Text = Services.Native.NativeGameHost.Hint;
            }
            else if (!connected)
            {
                StatusText.Text = "BizHawk isn't connected";
                StatusDetail.Text = "Press ▶ Start BizHawk — it opens with the script running.";
            }
            else if (!hasGame)
            {
                StatusText.Text = "Script running, no game loaded";
                StatusDetail.Text = "Open a ROM in BizHawk.";
            }
            else
            {
                var name = GameEffectService.GameName;
                StatusText.Text = "Hooked up to " + (string.IsNullOrWhiteSpace(name) ? GameEffectService.System : name);
                var running = GameEffectService.Running;
                var left = GameChaosService.VoteOpen ? "chat is voting"
                         : GameChaosService.SecondsLeft >= 0 ? $"chaos in {GameChaosService.SecondsLeft}s"
                         : null;
                StatusDetail.Text = (running.Count == 0
                        ? $"{GameEffectService.System} · ready"
                        : $"{GameEffectService.System} · now: " +
                          string.Join(", ", running.Select(r => $"{r.Label} ({r.Remaining:0}s)")))
                    + (left != null ? " · " + left : "");
            }

            // Something the emulator couldn't do: say so for a couple of minutes, in full on hover.
            var failure = GameEffectService.LastFailure;
            var fresh = failure.Length > 0 && DateTime.UtcNow - GameEffectService.LastFailureUtc < TimeSpan.FromMinutes(2);
            if (connected && fresh)
            {
                var shortText = failure.Length > 70 ? failure[..70] + "..." : failure;
                StatusDetail.Text += " · ⚠ didn't work: " + shortText;
            }
            StatusDetail.ToolTip = connected && fresh ? "Didn't work — " + failure : null;

            var doms = GameEffectService.Domains;
            if (!doms.SequenceEqual(DomainChoices))
            {
                DomainChoices.Clear();
                foreach (var d in doms) DomainChoices.Add(d);
            }

            // A ROM change in BizHawk pulls the editor over to that game, which is what you
            // want when you have just loaded the thing you are setting up.
            var live = GameEffectService.RomHash ?? string.Empty;
            if (hasGame && !string.Equals(_liveRom, live, StringComparison.OrdinalIgnoreCase))
                RefreshPokeGames(live);
        }

        // ---- per-game pokes ----

        /// <summary>
        /// One game in the picker: the one BizHawk has open, one already saved, or a game we
        /// have ready-made pokes for that hasn't been played yet (Pack set, no RomHash) — that
        /// last kind is for looking, since pokes can only be saved against a real ROM.
        /// </summary>
        public sealed class PokeGame
        {
            public string RomHash { get; init; } = string.Empty;
            public string GameName { get; init; } = string.Empty;
            public string System { get; init; } = string.Empty;
            public bool Live { get; init; }
            public bool ByName { get; init; }
            public GamePack? Pack { get; init; }

            /// <summary>Ready-made only: nothing saved, and not the game that's loaded.</summary>
            public bool Browse => RomHash.Length == 0 && Pack != null;

            public string Name => GameName.Length > 0 ? GameName
                                : RomHash.Length > 0 ? RomHash
                                : "no game";
            public string Label => (Live ? "▶ " : "") + Name +
                                   (System.Length > 0 && System != "NULL" ? "  (" + System + ")" : "") +
                                   (Browse ? "  · ready-made" : ByName ? "  · any ROM with this name" : "");
        }

        /// <summary>One ready-made poke, as the browse list shows it.</summary>
        public sealed class PokePreview
        {
            public string Label { get; init; } = string.Empty;
            public string Status { get; init; } = string.Empty;
            public string Note { get; init; } = string.Empty;
            public bool On { get; init; }
            public GameMemoryEffect Poke { get; init; } = new();

            public static PokePreview From(GameMemoryEffect p)
            {
                var bits = new List<string> { p.Enabled ? "ready to go" : "off until you've tried it" };
                if (p.Seconds > 0) bits.Add(p.Hold ? $"held for {p.Seconds:0.#} s" : $"lasts {p.Seconds:0.#} s");
                if (p.Values.Length > 0) bits.Add("picks one at random");
                return new PokePreview
                {
                    Poke = p,
                    Label = p.Label,
                    Status = string.Join(" · ", bits),
                    Note = p.Note,
                    On = p.Enabled,
                };
            }
        }

        private readonly ObservableCollection<PokePreview> _preview = new();
        private string _pokePackId = string.Empty;

        /// <summary>
        /// Rebuild the picker: whatever BizHawk has open first, then every game with pokes
        /// saved against it — so a game can be set up before its ROM is anywhere near the
        /// emulator, and last night's pokes are still reachable this morning.
        /// </summary>
        private void RefreshPokeGames(string? select)
        {
            _liveRom = GameEffectService.RomHash ?? string.Empty;
            var want = select ?? _pokeRom;

            _fillingGames = true;
            _pokeGames.Clear();
            if (_liveRom.Length > 0)
                _pokeGames.Add(new PokeGame
                {
                    RomHash = _liveRom,
                    GameName = GameEffectService.GameName,
                    System = GameEffectService.System,
                    Live = true,
                });
            foreach (var p in _working.Profiles.OrderBy(p => p.GameName, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(p.RomHash, _liveRom, StringComparison.OrdinalIgnoreCase)) continue;
                _pokeGames.Add(new PokeGame
                {
                    RomHash = p.RomHash, GameName = p.GameName, System = p.System, ByName = p.ByName,
                    // A game added by name is "the one that's loaded" whenever the open ROM's name fits.
                    Live = p.ByName && _liveRom.Length > 0 &&
                           p.Matches(_liveRom, GameEffectService.GameName, GameEffectService.System),
                });
            }

            // Then every game with ready-made pokes that isn't up there already, so you can
            // see what a game comes with before you've got it running.
            var covered = _pokeGames.Select(g => GamePackCatalog.For(g.GameName, g.System))
                                    .Where(p => p != null).ToHashSet();
            foreach (var pack in GamePackCatalog.All
                         .Where(p => !covered.Contains(p))
                         .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                _pokeGames.Add(new PokeGame { GameName = pack.Name, System = pack.System, Pack = pack });
            _fillingGames = false;

            var wantPack = select == null ? _pokePackId : string.Empty;
            var pick = (want.Length > 0
                           ? _pokeGames.FirstOrDefault(g =>
                                 string.Equals(g.RomHash, want, StringComparison.OrdinalIgnoreCase))
                           : null)
                       ?? (wantPack.Length > 0
                           ? _pokeGames.FirstOrDefault(g => g.Browse &&
                                 string.Equals(g.Pack!.Id, wantPack, StringComparison.OrdinalIgnoreCase))
                           : null)
                       ?? _pokeGames.FirstOrDefault();
            PokeGameBox.SelectedItem = pick;        // fires PokeGame_Changed, which loads the list
            if (pick == null) LoadPokes(null);      // nothing saved, nothing loaded, no packs
            PokeGameBox.Visibility = _pokeGames.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Open on one game's pokes (Tavern Control's "Edit its pokes"), by its profile key.</summary>
        public void SelectPokeGame(string key) => RefreshPokeGames(key);

        private void PokeGame_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_fillingGames) return;
            LoadPokes(PokeGameBox.SelectedItem as PokeGame);
        }

        private void LoadPokes(PokeGame? game)
        {
            FillPokes(game);
            PokeSearch.Refresh();   // what's typed goes for this game's pokes too
        }

        private void FillPokes(PokeGame? game)
        {
            _pokeRom = game?.RomHash ?? string.Empty;
            _pokeGameName = game?.GameName ?? string.Empty;
            _pokeSystem = game?.System ?? string.Empty;
            _pokePackId = game?.Browse == true ? game.Pack!.Id : string.Empty;

            _pokes.Clear();
            _preview.Clear();
            var profile = _working.Profiles.FirstOrDefault(p =>
                string.Equals(p.RomHash, _pokeRom, StringComparison.OrdinalIgnoreCase));
            if (profile != null) foreach (var x in profile.Effects) _pokes.Add(x);

            // A ready-made game nobody has played yet: show what it comes with, read-only.
            if (game?.Browse == true)
            {
                var browse = game.Pack!;
                foreach (var x in browse.Pokes) _preview.Add(PokePreview.From(x));
                PokeList.Visibility = Visibility.Collapsed;
                PreviewList.Visibility = Visibility.Visible;
                AddPokeBtn.IsEnabled = false;
                PackBtn.Visibility = Visibility.Collapsed;
                var on = browse.Pokes.Count(x => x.Enabled);
                PokeHint.Text = $"{browse.Name} comes with {browse.Pokes.Count} pokes" +
                                (on < browse.Pokes.Count ? $" ({on} ready, the rest off until you've tried them)" : "") +
                                $". Open it in BizHawk, then press + {browse.Name} pokes to copy them in and tune them" +
                                " — or switch them on for chat in Tavern Control.";
                return;
            }
            PokeList.Visibility = Visibility.Visible;
            PreviewList.Visibility = Visibility.Collapsed;

            var known = _pokeRom.Length > 0;
            AddPokeBtn.IsEnabled = known;

            var pack = known ? GamePackCatalog.For(_pokeGameName, _pokeSystem) : null;
            PackBtn.Visibility = pack != null ? Visibility.Visible : Visibility.Collapsed;
            if (pack != null)
            {
                PackBtn.Content = "+ " + pack.Name + " pokes";
                // Hover to see what you'd get before pressing it.
                var have = _pokes.Select(x => x.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = pack.Pokes.Where(x => !have.Contains(x.Label)).Select(x => "• " + x.Label).ToList();
                PackBtn.ToolTip = missing.Count == 0
                    ? $"All the {pack.Name} pokes are in already."
                    : $"Adds {missing.Count} ready-made pokes, each yours to edit afterwards:\n" + string.Join("\n", missing);
            }

            PokeHint.Text = !known
                ? "Pokes write straight into a game's memory, so they belong to one game. " +
                  "Load a ROM in BizHawk and they'll attach to it."
                : game!.Live
                    ? $"Pokes for {game.Name}. Point a redeem at a poke's id to let chat fire it."
                    : $"Pokes for {game.Name} — not the game that's loaded, so ▶ won't do " +
                      "anything until it is. Clear a game's pokes to forget it.";
        }

        private GameRomProfile CurrentProfile()
        {
            var profile = _working.Profiles.FirstOrDefault(p =>
                string.Equals(p.RomHash, _pokeRom, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
            {
                profile = new GameRomProfile
                {
                    RomHash = _pokeRom,
                    GameName = _pokeGameName,
                    System = _pokeSystem,
                };
                _working.Profiles.Add(profile);
            }
            return profile;
        }

        private void AddPoke_Click(object sender, RoutedEventArgs e)
        {
            if (_pokeRom.Length == 0) return;
            var poke = new GameMemoryEffect
            {
                Id = NextPokeId(),
                Label = "New poke",
                Address = "0x0000",
                Value = 1,
                Size = 1,
            };
            CurrentProfile().Effects.Add(poke);
            PokeSearch.Clear();
            _pokes.Add(poke);
        }

        /// <summary>
        /// Copy a ready-made pack into this game's profile. Copies, not references: once
        /// they're in, they're the streamer's to rename and retune, and the pack itself stays
        /// as shipped. Anything already there under the same name is left alone, so pressing
        /// it twice doesn't double up.
        /// </summary>
        private void AddPack_Click(object sender, RoutedEventArgs e)
        {
            if (_pokeRom.Length == 0) return;
            var pack = GamePackCatalog.For(_pokeGameName, _pokeSystem);
            if (pack == null) return;

            var added = AddPack(CurrentProfile(), pack, _working.Profiles);
            PokeSearch.Clear();
            foreach (var p in added) _pokes.Add(p);
            PackBtn.ToolTip = $"All the {pack.Name} pokes are in already.";

            var off = added.Count(p => !p.Enabled);
            FooterHint.Text = added.Count == 0
                ? $"The {pack.Name} pokes are all here already."
                : $"Added {added.Count} {pack.Name} pokes" +
                  (off > 0 ? $" ({off} switched off until you've tried them)" : "") +
                  ". " + pack.Note;
        }

        /// <summary>The pack logic on its own, so it can be tested without a window.</summary>
        public static List<GameMemoryEffect> AddPack(GameRomProfile profile, GamePack pack,
                                                     IEnumerable<GameRomProfile> all)
        {
            var have = profile.Effects.Select(x => x.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var used = all.SelectMany(p => p.Effects).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = new List<GameMemoryEffect>();

            foreach (var src in pack.Pokes)
            {
                if (have.Contains(src.Label)) continue;
                var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<GameMemoryEffect>(
                               Newtonsoft.Json.JsonConvert.SerializeObject(src))!;

                // The pack's own id if it's free — so the same redeem works on another PC
                // with the same pack — otherwise the next free one.
                if (used.Contains(copy.Id) || GameEffectCatalog.Find(copy.Id) != null)
                {
                    for (var i = 1; ; i++)
                    {
                        var id = copy.Id + "_" + i;
                        if (!used.Contains(id)) { copy.Id = id; break; }
                    }
                }
                used.Add(copy.Id);
                profile.Effects.Add(copy);
                added.Add(copy);
            }
            return added;
        }

        // Ids are what a redeem points at, so they have to be unique and they mustn't change
        // under a redeem that's already using one.
        private string NextPokeId()
        {
            var used = _working.Profiles.SelectMany(p => p.Effects).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; ; i++)
            {
                var id = "poke" + i;
                if (!used.Contains(id) && GameEffectCatalog.Find(id) == null) return id;
            }
        }

        private void RemovePoke_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: GameMemoryEffect poke }) return;
            CurrentProfile().Effects.Remove(poke);
            _pokes.Remove(poke);
        }

        private void TestPoke_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: GameMemoryEffect poke }) return;
            Fire(poke.Id, poke.Label);
        }

        // ---- the catalog list ----

        private void Tester_Click(object sender, RoutedEventArgs e) => PokeTesterWindow.ShowTester();

        private void TestEffect_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: EffectRow row }) return;
            ApplyNumbers();
            row.Apply();
            Fire(row.Id, row.Label);
        }

        private void Fire(string id, string label)
        {
            var result = GameEffectService.Fire(id, "you", null, null, test: true);
            FooterHint.Text = result == GameEffectService.FireResult.Fired
                ? $"Sent {label} to the game." +
                  (_working.Enabled ? "" : " (Testing only — chat can't set anything off until you tick \"Let chat touch the game\".)")
                : GameEffectService.Explain(result, label, GameEffectService.CooldownLeft(id));
        }

        /// <summary>
        /// Set when the streamer asks for the guide: Settings opens the How-To page at the
        /// game-effects walkthrough once this window closes (a dialog can't be read behind).
        /// </summary>
        public bool OpenHelpRequested { get; private set; }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            OpenHelpRequested = true;
            FooterHint.Text = "Opening the guide — close this window to read it.";
        }

        private void ChaosNow_Click(object sender, RoutedEventArgs e)
        {
            ApplyNumbers();
            foreach (var row in _rows) row.Apply();   // so it picks from what's on screen

            if (!GameEffectService.HasGame)
            {
                FooterHint.Text = "Nothing to be chaotic with — BizHawk needs a game open.";
                return;
            }
            if (GameChaosService.Eligible().Count == 0)
            {
                FooterHint.Text = "Every effect the timer could pick is switched off.";
                return;
            }

            GameChaosService.Now();
            FooterHint.Text = GameChaosService.VoteOpen
                ? "Chat is voting on it now."
                : "Set one off.";
        }

        private void PanicEffects_Click(object sender, RoutedEventArgs e)
        {
            GameEffectService.Clear();
            FooterHint.Text = "Told the game to stop everything.";
        }

        // ---- the script ----

        private void StartBizHawk_Click(object sender, RoutedEventArgs e)
        {
            var path = _working.EmuHawkPath;
            var pick = string.IsNullOrWhiteSpace(path) || !File.Exists(path)
                       || (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
            if (pick)
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Where is BizHawk? Pick EmuHawk.exe",
                    Filter = "EmuHawk (EmuHawk.exe)|EmuHawk.exe|Programs (*.exe)|*.exe",
                    FileName = "EmuHawk.exe",
                };
                var dir = string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(path);
                if (dir != null && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                if (dlg.ShowDialog(this) != true) return;
                path = dlg.FileName;

                // Remembered straight away, not only when the window is saved: closing with
                // Cancel shouldn't mean being asked again next time.
                _working.EmuHawkPath = path;
                var saved = SettingsService.LoadGameEffects();
                saved.EmuHawkPath = path;
                SettingsService.SaveGameEffects(saved);
            }

            try
            {
                BizHawkLauncher.Start(path);
                FooterHint.Text = "BizHawk is starting with the script running — open your game (File → Open ROM) and it hooks up by itself.";
            }
            catch (Exception ex)
            {
                FooterHint.Text = "Couldn't start BizHawk: " + ex.Message;
            }
        }

        private void SaveScript_Click(object sender, RoutedEventArgs e)
        {
            var text = BizHawkLauncher.ScriptText();
            if (text == null)
            {
                FooterHint.Text = "Couldn't find the script inside this build — reinstall Game Hunter.";
                return;
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the BizHawk script",
                FileName = "gamehunter.lua",
                Filter = "Lua script (*.lua)|*.lua|All files (*.*)|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                File.WriteAllText(dlg.FileName, text);
                // The flag is the step everyone misses, so it goes on the clipboard too.
                try { Clipboard.SetText(BizHawkLauncher.UrlFlag); } catch { /* clipboard busy */ }
                FooterHint.Text = "Saved. Start EmuHawk with " + BizHawkLauncher.UrlFlag +
                                  " (copied), then Tools → Lua Console → Open Script → " + Path.GetFileName(dlg.FileName);
            }
            catch (Exception ex)
            {
                FooterHint.Text = "Couldn't save it: " + ex.Message;
            }
        }

        // ---- saving ----

        private void ApplyNumbers()
        {
            _working.MaxConcurrent = ReadInt(ConcurrentBox.Text, _working.MaxConcurrent, 1, 12);
            _working.MaxQueue = ReadInt(QueueBox.Text, _working.MaxQueue, 0, 50);
            _working.RewindSeconds = ReadInt(RewindBox.Text, _working.RewindSeconds, 0, 60);
            var chaos = ReadInt(ChaosBox.Text, _working.ChaosMinutes, 0, 240);
            if (chaos != _working.ChaosMinutes) { _working.ChaosMinutes = chaos; GameChaosService.Reschedule(); }
            _working.VoteSeconds = ReadInt(VoteBox.Text, _working.VoteSeconds, 5, 300);
        }

        private static int ReadInt(string? text, int fallback, int min, int max) =>
            int.TryParse((text ?? string.Empty).Trim(), out var v) ? Math.Clamp(v, min, max) : fallback;

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            ApplyNumbers();
            foreach (var row in _rows) row.Apply();

            // Drop empty per-game profiles rather than letting them pile up for every ROM
            // that was ever loaded while this window was open.
            // (A game added by name in Tavern Control stays: it was added on purpose.)
            _working.Profiles.RemoveAll(p => p.Effects.Count == 0 && !p.ByName);

            SettingsService.SaveGameEffects(_working);
            GameEffectService.ReloadSettings();
            GameChaosService.Reschedule();      // the clock follows whatever was just saved
            _tick.Stop();
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            GameEffectService.ReloadSettings();   // throw away the live copy
            _tick.Stop();
            DialogResult = false;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _tick.Stop();
            GameEffectService.ReloadSettings();
            base.OnClosed(e);
        }

        /// <summary>One row of the effect list: the catalog's description plus the streamer's choices.</summary>
        public sealed class EffectRow : INotifyPropertyChanged
        {
            private readonly GameEffectDef _def;
            private readonly GameEffectOption _opt;

            public EffectRow(GameEffectDef def, GameEffectOption opt)
            {
                _def = def;
                _opt = opt;
                _enabled = opt.Enabled;
                _seconds = opt.Seconds > 0 ? opt.Seconds.ToString("0.#") : (def.Timed ? def.Seconds.ToString("0.#") : "");
                _args = opt.Args.Length > 0 ? opt.Args : def.ArgsHint;
            }

            public string Id => _def.Id;
            public string Label => _def.Label + (_def.Destructive ? "  (rough)" : "");
            public string Blurb => _def.Blurb;
            public string ArgsHint => _def.ArgsHint.Length > 0
                ? "Options for this effect, e.g. " + _def.ArgsHint
                : "This effect takes no options.";
            public bool Timed => _def.Timed;

            private bool _enabled;
            public bool Enabled { get => _enabled; set { _enabled = value; Raise(); } }

            private string _seconds;
            public string Seconds { get => _seconds; set { _seconds = value; Raise(); } }

            private string _args;
            public string Args { get => _args; set { _args = value; Raise(); } }

            /// <summary>
            /// Write what's on screen back into the settings object. Anything left at the
            /// catalog's own suggestion is stored as "unset" rather than as that value, so a
            /// later version can retune the defaults without every saved redeem pinning the
            /// old numbers.
            /// </summary>
            public void Apply()
            {
                _opt.Id = _def.Id;
                _opt.Enabled = Enabled;

                var seconds = double.TryParse(Seconds, out var s) && s > 0 ? s : 0;
                _opt.Seconds = Math.Abs(seconds - _def.Seconds) < 0.001 ? 0 : seconds;

                var args = (Args ?? string.Empty).Trim();
                _opt.Args = args == _def.ArgsHint ? string.Empty : args;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise([CallerMemberName] string? name = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
