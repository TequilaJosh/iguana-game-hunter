using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GameTracker.Models;
using GameTracker.Services;
using GameTracker.Services.Native;

namespace GameTracker.Views
{
    /// <summary>
    /// Tavern Control: effects chat buys with their own commands. The streamer sees names, not
    /// addresses — whether each is on, the command, and its price in points or premium gems.
    ///
    /// The game list holds the ready-made packs, ★ Any game (the universal effects, for every
    /// game), and the streamer's own games: ones added here by name, and any game they made
    /// pokes for on the Game Effects page. Each game also has "Any game effects here", where the
    /// universal effects can be switched off, re-priced or given other commands for that game
    /// alone. Saved with the game-effect settings.
    /// </summary>
    public partial class TavernControlWindow : Window
    {
        private GameEffectSettings _working;
        private readonly ObservableCollection<Row> _rows = new();
        private readonly ObservableCollection<PackItem> _packs = new();
        private PackItem? _current;
        private bool _currentAnyHere;     // the list shows the Any game effects for _current
        private bool _switching;
        private bool _dirty;      // something changed since it was opened (or last saved)
        private bool _decided;    // Save or Cancel was pressed: closing asks nothing

        public TavernControlWindow()
        {
            InitializeComponent();
            _working = SettingsService.LoadGameEffects();
            EffectList.ItemsSource = _rows;
            EffectSearch.Attach(_rows, r => (RedeemMedia.All(r.Command, r.MorePhrases.Prepend(r.Second)), new[] { r.Label, r.Note }));
            EffectSearch.Searched += ShowElsewhere;
            GameBox.ItemsSource = _packs;
            // Every change counts the moment it's made, as on the Game Effects page: a new
            // price is what !effects, the menu overlay and chat's buys see straight away.
            // Save keeps it; Cancel puts back what was saved.
            _rows.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null) foreach (Row r in e.NewItems) r.PropertyChanged += Row_Changed;
            };
            LiveChk.Click += (_, _) => Edited();
            FillGames(null);
            GameEffectService.UseSettings(_working);

            var loaded = GameEffectService.LoadedPack();
            var mine = GameEffectService.LoadedProfiles();
            LoadedText.Text = Services.Native.NativeGameHost.Waiting
                ? $"{Services.Native.NativeGameHost.Status}. {Services.Native.NativeGameHost.Hint}"
                : GameEffectService.IsPcGame
                    ? $"{GameEffectService.GameName} is running, in a game: its effects are live."
                : !GameEffectService.IsConnected
                ? "BizHawk isn't connected — you can still set everything up ahead of time."
                : loaded != null
                    ? $"BizHawk has {loaded.Name} open."
                    : GameEffectService.HasGame
                        ? $"BizHawk has {GameEffectService.GameName} open" +
                          (mine.Count > 0 ? "." : " — no effects of its own yet: ★ Any game works in it, or + Add a game.")
                        : "BizHawk is connected, with no game loaded.";
        }

        /// <summary>
        /// The list, in order: what BizHawk has open (its pack, then the streamer's own games that
        /// fit it), ★ Any game, the rest of the streamer's games, then the ready-made packs.
        /// </summary>
        private void FillGames(string? selectKey)
        {
            _switching = true;
            try
            {
                _packs.Clear();
                var loaded = GameEffectService.LoadedPack();
                var openKeys = GameEffectService.LoadedProfiles()
                                   .Select(p => p.RomHash).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (loaded != null) _packs.Add(PackItem.ForPack(loaded, true));
                foreach (var p in _working.Profiles.Where(p => openKeys.Contains(p.RomHash)))
                    _packs.Add(PackItem.ForProfile(p, true));
                _packs.Add(PackItem.ForPack(TavernMenuService.AnyGame, false));
                foreach (var p in _working.Profiles.Where(p => !openKeys.Contains(p.RomHash))
                                      .OrderBy(TavernMenuService.ProfileName, StringComparer.OrdinalIgnoreCase))
                    _packs.Add(PackItem.ForProfile(p, false));
                foreach (var p in GamePackCatalog.All.Where(p => p != loaded)
                                  .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                    _packs.Add(PackItem.ForPack(p, false));
            }
            finally { _switching = false; }

            var hit = selectKey == null ? -1
                : _packs.ToList().FindIndex(p => string.Equals(p.Key, selectKey, StringComparison.OrdinalIgnoreCase));
            _current = null;    // nothing on screen to keep: the caller kept it already
            GameBox.SelectedIndex = hit >= 0 ? hit : (_packs.Count > 0 ? 0 : -1);
        }

        /// <summary>One other game with a match: how well its best one matches, and the commands that did.</summary>
        public sealed record Elsewhere(string Key, string Name, int Rank, List<string> Commands);

        /// <summary>
        /// The other games in the list with an effect matching this, the best matches first. Goes by
        /// commands and names, not notes: those would bring up half the list.
        /// </summary>
        public List<Elsewhere> FindElsewhere(string query)
        {
            var found = new List<Elsewhere>();
            if (SearchMatch.Squash(query).Length < 2) return found;
            var choices = new Dictionary<string, PackEffectChoice>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in _working.PackChoices) choices.TryAdd(c.Id, c);
            foreach (var g in _packs)
            {
                if (g == _current) continue;
                var hits = g.Pokes.Select(p => (Phrases: TavernMenuService.PhrasesOf(choices.GetValueOrDefault(p.Id), p), p.Label))
                                  .Select(x => (x.Phrases, Rank: SearchMatch.Rank(query, x.Phrases, new[] { x.Label })))
                                  .Where(x => x.Rank != SearchMatch.None).OrderBy(x => x.Rank).ToList();
                if (hits.Count > 0)
                    found.Add(new Elsewhere(g.Key, g.IsAnyGame ? "★ Any game" : g.Name, hits[0].Rank,
                                            hits.Select(h => h.Phrases.FirstOrDefault() ?? string.Empty).ToList()));
            }
            return found.OrderBy(f => f.Rank).ThenByDescending(f => f.Commands.Count).ToList();
        }

        private void ShowElsewhere()
        {
            const int most = 12;
            ElsewhereList.Children.Clear();
            var found = FindElsewhere(EffectSearch.Text);
            ElsewherePanel.Visibility = found.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var f in found.Take(most))
            {
                var b = new Button
                {
                    Content = $"{f.Name} ({f.Commands.Count})",
                    Style = (Style)FindResource("SmallBtn"),
                    FontSize = 11,
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 5, 5),
                    ToolTip = "Go to it: " + string.Join(", ", f.Commands.Take(8)) + (f.Commands.Count > 8 ? "…" : ""),
                };
                var key = f.Key;
                b.Click += (_, _) => Select(key);   // what's typed stays, so the matches show there too
                ElsewhereList.Children.Add(b);
            }
            if (found.Count > most)
            {
                var more = new TextBlock { Text = $"+{found.Count - most} more games", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                more.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextFaint");
                ElsewhereList.Children.Add(more);
            }
        }

        /// <summary>Pick a game by pack id or profile key (tests, and the guide's deep link).</summary>
        public void Select(string key)
        {
            var hit = _packs.ToList().FindIndex(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (hit >= 0) GameBox.SelectedIndex = hit;
        }

        /// <summary>Show a game's own effects (false) or its Any game effects (true). For tests.</summary>
        public void ShowAnyHere(bool anyHere)
        {
            if (anyHere) AnyHereRadio.IsChecked = true; else OwnRadio.IsChecked = true;
        }

        /// <summary>The rows on screen, for tests.</summary>
        public IReadOnlyList<Row> Rows => _rows;

        /// <summary>The settings as they'd be saved now, for tests.</summary>
        public GameEffectSettings Working { get { if (_current != null) Keep(); return _working; } }

        private void Row_Changed(object? sender, PropertyChangedEventArgs e) => Edited();

        /// <summary>Something on screen changed: count it now (it's live) and remember to ask before throwing it away.</summary>
        private void Edited()
        {
            if (_switching || _current == null) return;
            Keep();
            _dirty = true;
        }

        private void Game_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_switching) return;
            if (_current != null) Keep();
            _current = GameBox.SelectedItem as PackItem;
            // Every game opens on its own effects; ★ Any game has nothing else to show.
            _switching = true;
            OwnRadio.IsChecked = true;
            _switching = false;
            ShowCurrent(false);
        }

        private void View_Changed(object sender, RoutedEventArgs e)
        {
            if (_switching || _current == null) return;
            var anyHere = AnyHereRadio.IsChecked == true;
            if (anyHere == _currentAnyHere) return;
            Keep();
            ShowCurrent(anyHere);
        }

        /// <summary>Fill the list and the switches for the game picked, in the view picked.</summary>
        private void ShowCurrent(bool anyHere)
        {
            _switching = true;
            try
            {
                _rows.Clear();
                var item = _current;
                bool isAny = item?.IsAnyGame == true;
                _currentAnyHere = anyHere && !isAny;

                ViewBar.Visibility = item == null || isAny ? Visibility.Collapsed : Visibility.Visible;
                EditPokesBtn.Visibility = item?.Profile != null ? Visibility.Visible : Visibility.Collapsed;
                RemoveGameBtn.Visibility = item?.Profile != null ? Visibility.Visible : Visibility.Collapsed;
                ScanBattleBtn.Visibility = item?.Pack?.Name == Services.Native.DragonQuest12Native.GameTitle ? Visibility.Visible : Visibility.Collapsed;
                CncModPanel.Visibility = item?.Key == "cnc" && !_currentAnyHere ? Visibility.Visible : Visibility.Collapsed;
                RefreshMod();
                LookModPanel.Visibility = item?.Key == "lookoutside" && !_currentAnyHere ? Visibility.Visible : Visibility.Collapsed;
                RefreshLookMod();
                if (item == null) return;

                if (_currentAnyHere)
                {
                    var ov = _working.OverrideFor(item.Key);
                    LiveChk.Content = "Any game effects work in this game";
                    LiveChk.ToolTip = "Off: none of the ★ Any game effects can be bought while this game is open.";
                    LiveChk.IsChecked = ov is not { Off: true };
                    PackNote.Text = $"The ★ Any game effects as they are in {item.Name}. Start out the same as ★ Any game; " +
                                    "change any of them here and only this game changes. Put a row back to how ★ Any game has it and it follows ★ Any game again.";
                    foreach (var p in TavernMenuService.AnyGame.Pokes)
                    {
                        var global = _working.ChoiceFor(p);
                        var c = TavernMenuService.AnyChoiceFor(_working, p, ov);
                        _rows.Add(MakeRow(p, c, global.Enabled, global.Command, global.Price, global.Gems, global, timed: false));
                    }
                    return;
                }

                LiveChk.Content = "Chat can buy these with commands";
                LiveChk.ToolTip = "Off: the commands below do nothing for this game. Redeems you pointed at its effects still work.";
                LiveChk.IsChecked = _working.IsPackLive(item.Key);
                var pokes = item.Pokes;
                PackNote.Text = item.Profile == null ? item.Pack!.Note
                    : (item.Profile.ByName
                          ? $"Your game, added by name: it's on whenever BizHawk opens a ROM whose name has \"{item.Profile.GameName}\" in it. "
                          : "Your game: the pokes you made for this ROM on the Game Effects page. ") +
                      (pokes.Count == 0
                          ? "No pokes yet — press ✎ Edit its pokes to make some. Its Any game effects work already."
                          : "✎ Edit its pokes to change what each one does.");
                // ★ Any game's lengths are set on the Game Effects page, so only a game's own
                // effects get the TIME box here.
                foreach (var poke in pokes)
                {
                    var c = _working.ChoiceFor(poke);
                    _rows.Add(MakeRow(poke, c, poke.Enabled, PackEffectChoice.CommandFrom(poke.Label),
                                      PackEffectChoice.DefaultPrice, false, timed: !item.IsAnyGame));
                }
            }
            finally { _switching = false; EffectSearch.Refresh(); }
        }

        private static Row MakeRow(GameMemoryEffect p, PackEffectChoice c, bool defOn, string defCmd, int defPrice, bool defGems,
                                   PackEffectChoice? defAlert = null, bool timed = true) => new()
        {
            Timed = timed && p.HasDuration,
            DefaultSeconds = p.DurationSeconds,
            MaxSeconds = p.MaxDurationSeconds,
            IsGameTimer = p.IsTimer,
            Duration = !(timed && p.HasDuration) ? string.Empty
                     : Row.SecondsText(c.Seconds > 0 ? c.Seconds : p.DurationSeconds),
            DefaultSound = PackEffectChoice.Media(defAlert?.SoundPath) ?? string.Empty,
            DefaultVideo = PackEffectChoice.Media(defAlert?.VideoPath) ?? string.Empty,
            DefaultVolume = defAlert?.Volume ?? 100,
            SoundPath = PackEffectChoice.Media(c.SoundPath) ?? string.Empty,
            VideoPath = PackEffectChoice.Media(c.VideoPath) ?? string.Empty,
            Volume = c.Volume,
            DefaultMorePhrases = defAlert?.MorePhrases.ToList() ?? new(),
            DefaultOneCommand = defAlert?.OneCommand ?? false,
            Standard = PackEffectChoice.CommandFrom(p.Label),
            // The 2nd box: what was set there, or a copy of the standard command until it's changed.
            Second = c.MorePhrases.Count > 0 ? c.MorePhrases[0] : c.OneCommand ? string.Empty : PackEffectChoice.CommandFrom(p.Label),
            DefaultMoreSounds = defAlert?.MoreSounds.ToList() ?? new(),
            DefaultMoreVideos = defAlert?.MoreVideos.ToList() ?? new(),
            DefaultInOrder = defAlert?.MediaInOrder ?? false,
            MorePhrases = c.MorePhrases.Skip(1).ToList(),
            MoreSounds = c.MoreSounds.ToList(),
            MoreVideos = c.MoreVideos.ToList(),
            InOrder = c.MediaInOrder,
            Id = p.Id,
            Label = p.Label,
            Note = p.Note,
            Amount = timed ? EffectAmount.Of(p) : null,
            AmountsOn = c.Amounts,
            AmountStep = timed && EffectAmount.Of(p) is { } a ? EffectAmount.StepOf(c, a).ToString() : string.Empty,
            AmountMax = timed && EffectAmount.Of(p) is { } b ? EffectAmount.MaxOf(c, b).ToString() : string.Empty,
            DefaultOn = defOn,
            DefaultCommand = defCmd,
            DefaultPrice = defPrice,
            DefaultPay = defGems ? 1 : 0,
            Enabled = c.Enabled,
            Command = c.Command,
            Price = c.Price.ToString(),
            PayIndex = c.Gems ? 1 : 0,
        };

        /// <summary>Copy what's on screen into the working settings.</summary>
        private void Keep()
        {
            var item = _current;
            if (item == null) return;
            var id = item.Key;

            if (_currentAnyHere)
            {
                var ov = _working.OverrideFor(id);
                if (ov == null) { ov = new GameAnyOverride { Game = id }; _working.AnyGameOverrides.Add(ov); }
                ov.Off = LiveChk.IsChecked != true;
                Apply(ov.Choices, _rows, dropDefaults: true);
                if (!ov.Off && ov.Choices.Count == 0) _working.AnyGameOverrides.Remove(ov);   // nothing differs
                return;
            }
            if (item.IsAnyGame)
            {
                _working.AnyGameOff = LiveChk.IsChecked != true;   // on from the start; this is switching it off
                Apply(_working, _rows);
                return;
            }
            _working.LivePacks.RemoveAll(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase));
            if (LiveChk.IsChecked == true) _working.LivePacks.Add(id);
            Apply(_working, _rows);
        }

        /// <summary>
        /// Store each row's choices. A row still on all its defaults is only stored if it was
        /// stored before, so opening this window and pressing Save changes nothing for a game
        /// you didn't touch (a pack you copied into the poke editor keeps its own switches).
        /// </summary>
        public static void Apply(GameEffectSettings set, IEnumerable<Row> rows) => Apply(set.PackChoices, rows, dropDefaults: false);

        /// <summary>
        /// The same into any list of choices. With <paramref name="dropDefaults"/> a row back on its
        /// defaults is removed instead — a game's Any game changes then follow ★ Any game again.
        /// </summary>
        public static void Apply(List<PackEffectChoice> store, IEnumerable<Row> rows, bool dropDefaults)
        {
            foreach (var r in rows)
            {
                var price = int.TryParse((r.Price ?? "").Trim(), out var n) ? Math.Clamp(n, 0, 1_000_000) : r.DefaultPrice;
                var cmd = NormalizeCommand(r.Command, r.DefaultCommand);
                var stored = store.FirstOrDefault(c => string.Equals(c.Id, r.Id, StringComparison.OrdinalIgnoreCase));
                var seconds = r.SecondsToStore();   // 0 = the pack's own length
                var (phrases, oneCommand) = PhrasesToStore(r, cmd);
                bool samePhrases = SameList(phrases, r.DefaultMorePhrases) && oneCommand == r.DefaultOneCommand;
                bool sameSound = SamePath(r.SoundPath, r.DefaultSound) && SameList(r.MoreSounds, r.DefaultMoreSounds) && r.InOrder == r.DefaultInOrder;
                bool sameVideo = SamePath(r.VideoPath, r.DefaultVideo) && SameList(r.MoreVideos, r.DefaultMoreVideos) && r.InOrder == r.DefaultInOrder;
                bool isDefault = r.Enabled == r.DefaultOn && cmd == r.DefaultCommand &&
                                 price == r.DefaultPrice && r.PayIndex == r.DefaultPay &&
                                 samePhrases && sameSound && sameVideo &&
                                 r.Volume == r.DefaultVolume && seconds == 0 && !r.AmountsOn;
                if (isDefault && dropDefaults)
                {
                    if (stored != null) store.Remove(stored);
                    continue;
                }
                if (stored == null)
                {
                    if (isDefault) continue;
                    stored = new PackEffectChoice { Id = r.Id };
                    store.Add(stored);
                }
                stored.Enabled = r.Enabled;
                // Follows the name if left alone. In a game's own Any game settings an empty command
                // also means "★ Any game's phrases", so different phrases need it written out.
                stored.Command = cmd == r.DefaultCommand && (samePhrases || !dropDefaults) ? string.Empty : cmd;
                bool follow = stored.Command.Length == 0 && dropDefaults;
                stored.MorePhrases = follow ? new() : phrases;
                stored.OneCommand = !follow && oneCommand;
                // In a game's own Any game settings a price left as ★ Any game has it follows
                // ★ Any game, so a new price set there reaches this game too.
                bool followPrice = dropDefaults && price == r.DefaultPrice && r.PayIndex == r.DefaultPay;
                stored.Price = followPrice ? PackEffectChoice.FollowPrice : price;
                stored.Gems = !followPrice && r.PayIndex == 1;
                stored.SoundPath = MediaToStore(r.SoundPath, r.DefaultSound, sameSound);
                stored.VideoPath = MediaToStore(r.VideoPath, r.DefaultVideo, sameVideo);
                stored.MoreSounds = sameSound ? new() : RedeemMedia.More(r.SoundPath, r.MoreSounds);
                stored.MoreVideos = sameVideo ? new() : RedeemMedia.More(r.VideoPath, r.MoreVideos);
                stored.MediaInOrder = r.InOrder;
                stored.Volume = Math.Clamp(r.Volume, 0, 100);
                stored.Seconds = seconds;
                // Switched off, the numbers are kept for when it's switched on again.
                if (r.Amount != null) (stored.Amounts, stored.AmountStep, stored.AmountMax) = r.AmountsToStore();
            }
        }

        /// <summary>
        /// What to keep from the 2nd command box and the phrases after it. A box still holding the
        /// copy of the standard command keeps nothing: the copy is worked out when it's needed.
        /// </summary>
        private static (List<string> More, bool OneCommand) PhrasesToStore(Row r, string cmd)
        {
            var second = NormalizeCommand(r.Second, string.Empty);
            var more = RedeemMedia.More(cmd, r.MorePhrases.Select(p => NormalizeCommand(p, string.Empty)).Prepend(second));
            if (more.Count == 1 && more[0] == r.Standard) return (new(), false);
            return (more, more.Count == 0 && second != r.Standard);
        }

        private static bool SamePath(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

        private static bool SameList(List<string> a, List<string> b) => a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase);

        // Left as it came: empty (follows ★ Any game in a game's own Any game settings). Taken
        // away where the default has one: "-". Otherwise the file.
        private static string MediaToStore(string path, string dflt, bool same) =>
            same ? string.Empty
            : !string.IsNullOrWhiteSpace(path) ? path
            : string.IsNullOrWhiteSpace(dflt) ? string.Empty : PackEffectChoice.NoMedia;

        // ---- a sound / video when it starts ----

        private SoundService? _preview;

        private void Amount_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is Row r) r.AmountsOn = !r.AmountsOn;
        }

        private void Alert_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: Row r } b) return;
            var menu = AlertMenu(r);
            menu.PlacementTarget = b;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        /// <summary>The 🔔 menu for one row (built here, opened by the button).</summary>
        public ContextMenu AlertMenu(Row r, List<PackAlerts.Existing>? existing = null)
        {
            var menu = new ContextMenu();
            MenuItem Add(ItemsControl into, string header, Action act, bool enabled = true, bool check = false)
            {
                var mi = new MenuItem { Header = header.Replace("_", "__"), IsEnabled = enabled, IsChecked = check };   // "_" would vanish as a shortcut key
                mi.Click += (_, _) => act();
                into.Items.Add(mi);
                return mi;
            }

            Add(menu, "\U0001F3B2  More phrases, sounds and videos (up to 5 each)…", () => EditMedia(r));
            menu.Items.Add(new Separator());
            Add(menu, r.SoundPath.Length > 0 ? $"\U0001F50A  Sound: {RedeemMedia.Describe(r.SoundPath, r.MoreSounds)} — change…" : "\U0001F50A  Pick a sound…", () => PickAlert(r, video: false));
            Add(menu, r.VideoPath.Length > 0 ? $"\U0001F3AC  Video: {RedeemMedia.Describe(r.VideoPath, r.MoreVideos)} — change…" : "\U0001F3AC  Pick a video…", () => PickAlert(r, video: true));
            // Reuse one already set up: its sound, video and volume, all together.
            var reuse = new MenuItem { Header = "\U0001F4C2  Use an alert you already have" };
            existing ??= PackAlerts.ExistingAlerts();
            if (existing.Count == 0)
                reuse.Items.Add(new MenuItem { Header = "None yet — sound alerts, redeems and gift alerts with a sound or video show here", IsEnabled = false });
            foreach (var g in existing.GroupBy(a => a.Group))
            {
                var group = new MenuItem { Header = g.Key };
                foreach (var a in g)
                {
                    var pick = a;
                    Add(group, PackAlerts.Describe(pick), () =>
                        {
                            r.MoreSounds = pick.MoreSounds.ToList(); r.MoreVideos = pick.MoreVideos.ToList(); r.InOrder = pick.InOrder;
                            r.SoundPath = pick.Sound; r.VideoPath = pick.Video; r.Volume = pick.Volume;
                        },
                        check: SamePath(r.SoundPath, pick.Sound) && SamePath(r.VideoPath, pick.Video) &&
                               SameList(r.MoreSounds, pick.MoreSounds) && SameList(r.MoreVideos, pick.MoreVideos));
                }
                reuse.Items.Add(group);
            }
            menu.Items.Add(reuse);
            var vol = new MenuItem { Header = $"\U0001F509  Volume: {r.Volume}%" };
            foreach (var v in new[] { 100, 75, 50, 25 })
            {
                var pct = v;
                Add(vol, pct + "%", () => r.Volume = pct, check: r.Volume == pct);
            }
            menu.Items.Add(vol);
            Add(menu, "▶  Play it now", () =>
            {
                _preview ??= new SoundService { OutputDevice = SettingsService.LoadSoundAlertsOutputDevice() };
                FooterHint.Text = PackAlerts.PlayNow(new PackEffectChoice
                                  {
                                      Id = r.Id, SoundPath = r.SoundPath, VideoPath = r.VideoPath, Volume = r.Volume,
                                      MoreSounds = r.MoreSounds, MoreVideos = r.MoreVideos, MediaInOrder = r.InOrder,
                                  }, _preview)
                                  ?? $"Playing {r.Label}'s alert" + (r.VideoPath.Length > 0 ? " — the video shows on the overlay." : ".");
            }, enabled: r.HasAlert);
            menu.Items.Add(new Separator());
            Add(menu, "✕  Remove the sound", () => { r.MoreSounds = new(); r.SoundPath = string.Empty; }, enabled: r.SoundPath.Length > 0);
            Add(menu, "✕  Remove the video", () => { r.MoreVideos = new(); r.VideoPath = string.Empty; }, enabled: r.VideoPath.Length > 0);
            if (_currentAnyHere)
                Add(menu, "↺  Same as ★ Any game", () =>
                    {
                        r.MoreSounds = r.DefaultMoreSounds.ToList(); r.MoreVideos = r.DefaultMoreVideos.ToList(); r.InOrder = r.DefaultInOrder;
                        r.SoundPath = r.DefaultSound; r.VideoPath = r.DefaultVideo; r.Volume = r.DefaultVolume;
                    },
                    enabled: !SamePath(r.SoundPath, r.DefaultSound) || !SamePath(r.VideoPath, r.DefaultVideo) || r.Volume != r.DefaultVolume ||
                             !SameList(r.MoreSounds, r.DefaultMoreSounds) || !SameList(r.MoreVideos, r.DefaultMoreVideos) || r.InOrder != r.DefaultInOrder);
            return menu;
        }

        /// <summary>Up to five phrases, sounds and videos for this effect, and how to pick between the files.</summary>
        private void EditMedia(Row r)
        {
            var had = RedeemMedia.All(r.Command, r.MorePhrases.Prepend(r.Second));
            var dlg = new RedeemMediaWindow(r.Label,
                "Any of these buys it (up to 5), typed at the start of a message. The !effects list shows the first one; the menu overlay shows the first two.",
                had, RedeemMedia.All(r.SoundPath, r.MoreSounds),
                RedeemMedia.All(r.VideoPath, r.MoreVideos), r.InOrder, r.Volume / 100.0) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            var now = dlg.Phrases;
            if (!SameList(had, now))
            {
                r.Command = now[0];
                // Only one shown and only one left: the 2nd box keeps what it had (a copy of the first).
                if (now.Count > 1 || had.Count > 1) r.Second = now.Count > 1 ? now[1] : string.Empty;
                r.MorePhrases = now.Skip(2).ToList();
            }
            r.MoreSounds = dlg.Sounds.Skip(1).ToList();
            r.MoreVideos = dlg.Videos.Skip(1).ToList();
            r.InOrder = dlg.InOrder;
            r.SoundPath = dlg.Sounds.FirstOrDefault() ?? string.Empty;
            r.VideoPath = dlg.Videos.FirstOrDefault() ?? string.Empty;
        }

        private void PickAlert(Row r, bool video)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = video ? $"A video for {r.Label}" : $"A sound for {r.Label}",
                Filter = video ? "Video files|*.mp4;*.m4v;*.webm;*.ogv;*.mov;*.mkv;*.avi|All files (*.*)|*.*"
                               : "Audio files|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.aif;*.aiff|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) != true) return;
            if (video) r.VideoPath = dlg.FileName; else r.SoundPath = dlg.FileName;
        }

        /// <summary>
        /// The phrase as typed, lowercased. No "!" is added: chat matches the start of a message, so
        /// a trigger can be "1", "a" or "heal" just as well as "!heal".
        /// </summary>
        public static string NormalizeCommand(string? typed, string fallback)
        {
            var s = string.Join(' ', (typed ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (s.Length == 0 || s == "!") return fallback;
            return s.ToLowerInvariant();
        }

        private void Test_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: Row r } || _current == null) return;
            var item = _current;
            bool universal = item.IsAnyGame || _currentAnyHere;
            string? why = null;
            if (universal)
            {
                if (!GameEffectService.HasGame) why = "Open any game in BizHawk to try these.";
            }
            else if (item.Profile != null)
            {
                if (!GameEffectService.LoadedProfiles().Any(p => string.Equals(p.RomHash, item.Key, StringComparison.OrdinalIgnoreCase)))
                    why = $"Open {item.Name} in BizHawk to try its effects.";
            }
            else if (GameEffectService.LoadedPack() != item.Pack)
                why = $"Open {item.Name} in BizHawk to try its effects.";
            if (why != null) { FooterHint.Text = why; return; }

            var result = GameEffectService.Fire(r.Id, "streamer", test: true);
            FooterHint.Text = result == GameEffectService.FireResult.Fired
                ? $"Fired {r.Label}. Did it do what it says? If so, tick it on."
                : GameEffectService.Explain(result, r.Label);
        }

        // ---- Command & Conquer's mod ----
        private void RefreshMod()
        {
            if (_current?.Key != "cnc") return;
            var state = CncMod.Check();
            CncModText.Text = state switch
            {
                CncMod.State.Installed => "The mod is installed. In Red Alert and in Tiberian Dawn, switch it on once: Options, Mods, tick Tavern Control. Then start a new mission or skirmish.",
                CncMod.State.Different => "The installed mod isn't the one that goes with this version of the app. Close the game and press Update mod.",
                _ => "These effects need a small mod in Command & Conquer Remastered. Close the game and press Install mod.",
            };
            CncInstallBtn.Content = state == CncMod.State.Different ? "Update mod" : "Install mod";
            CncInstallBtn.Visibility = state == CncMod.State.Installed ? Visibility.Collapsed : Visibility.Visible;
            CncRemoveBtn.Visibility = state == CncMod.State.Missing ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CncInstall_Click(object sender, RoutedEventArgs e)
        {
            FooterHint.Text = CncMod.Install() ?? "Mod installed. Now switch it on in the game: Options, Mods, tick Tavern Control.";
            RefreshMod();
        }

        private void CncRemove_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Remove the Tavern Control mod from Command & Conquer?\n\nSaved games made with the mod on may not load without it.",
                                "Command & Conquer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            FooterHint.Text = CncMod.Remove() ?? "Mod removed.";
            RefreshMod();
        }

        private void CncSource_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "TavernControl-mod-source.zip", Filter = "Zip file|*.zip" };
            if (dlg.ShowDialog(this) == true) FooterHint.Text = CncMod.SaveSource(dlg.FileName) ?? "Saved the mod's source code and licence.";
        }

        // ---- Look Outside's plugin ----

        private void RefreshLookMod()
        {
            if (_current?.Key != "lookoutside") return;
            var state = LookOutsideMod.Check(_working.LookOutsideFolder);
            LookModText.Text = state switch
            {
                LookOutsideMod.State.NoFolder => "These effects need a small plugin in Look Outside. Close the game, press Install plugin and pick the game's Game.exe.",
                LookOutsideMod.State.Installed => "The plugin is installed. Start the game and it's picked up by itself.",
                LookOutsideMod.State.Different => "The installed plugin is switched off, or isn't the one that goes with this version of the app. Close the game and press Update plugin.",
                _ => "These effects need a small plugin in Look Outside. Close the game and press Install plugin.",
            };
            LookInstallBtn.Content = state == LookOutsideMod.State.Different ? "Update plugin" : "Install plugin";
            LookInstallBtn.Visibility = state == LookOutsideMod.State.Installed ? Visibility.Collapsed : Visibility.Visible;
            LookRemoveBtn.Visibility = state is LookOutsideMod.State.Installed or LookOutsideMod.State.Different ? Visibility.Visible : Visibility.Collapsed;
            LookFolderBtn.Visibility = state == LookOutsideMod.State.NoFolder ? Visibility.Collapsed : Visibility.Visible;
            LookFolderBtn.ToolTip = "Now: " + _working.LookOutsideFolder + "\nPick the Game.exe of another copy of Look Outside";
        }

        private bool PickLookFolder()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Where is Look Outside? Pick its Game.exe",
                Filter = "Look Outside (Game.exe)|Game.exe",
            };
            if (System.IO.Directory.Exists(_working.LookOutsideFolder)) dlg.InitialDirectory = _working.LookOutsideFolder;
            if (dlg.ShowDialog(this) != true) return false;
            var folder = System.IO.Path.GetDirectoryName(dlg.FileName);
            if (!LookOutsideMod.IsGameFolder(folder))
            {
                FooterHint.Text = "That Game.exe isn't Look Outside's. Pick the one with the js and data folders beside it.";
                return false;
            }

            // Remembered straight away, not only when the window is saved.
            _working.LookOutsideFolder = folder!;
            var saved = SettingsService.LoadGameEffects();
            saved.LookOutsideFolder = folder!;
            SettingsService.SaveGameEffects(saved);
            return true;
        }

        private void LookInstall_Click(object sender, RoutedEventArgs e)
        {
            if (!LookOutsideMod.IsGameFolder(_working.LookOutsideFolder) && !PickLookFolder()) return;
            FooterHint.Text = LookOutsideMod.Install(_working.LookOutsideFolder) ?? "Plugin installed. Start the game and load a save.";
            RefreshLookMod();
        }

        private void LookRemove_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Remove the Tavern Control plugin from Look Outside?\n\nYour saves aren't touched.",
                     "Look Outside", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            FooterHint.Text = LookOutsideMod.Remove(_working.LookOutsideFolder) ?? "Plugin removed.";
            RefreshLookMod();
        }

        private void LookFolder_Click(object sender, RoutedEventArgs e)
        {
            if (PickLookFolder()) RefreshLookMod();
        }

        private void AllOn_Click(object sender, RoutedEventArgs e) { foreach (var r in EffectSearch.Shown<Row>().ToList()) r.Enabled = true; }
        private void AllOff_Click(object sender, RoutedEventArgs e) { foreach (var r in EffectSearch.Shown<Row>().ToList()) r.Enabled = false; }

        // ---- the streamer's own games ----

        private void AddGame_Click(object sender, RoutedEventArgs e)
        {
            // Suggest the game BizHawk has open, when nothing in the list covers it yet.
            NewGameBox.Text = GameEffectService.HasGame && GameEffectService.LoadedPack() == null &&
                              GameEffectService.LoadedProfiles().Count == 0
                ? GameEffectService.GameName : string.Empty;
            AddGamePanel.Visibility = Visibility.Visible;
            NewGameBox.Focus();
            NewGameBox.SelectAll();
        }

        private void AddGameCancel_Click(object sender, RoutedEventArgs e) => AddGamePanel.Visibility = Visibility.Collapsed;

        private void AddGameOk_Click(object sender, RoutedEventArgs e)
        {
            var name = (NewGameBox.Text ?? string.Empty).Trim();
            var result = AddGame(_working, name);
            if (result == null)
            {
                FooterHint.Text = "Type the game's name the way BizHawk shows it (letters or numbers).";
                return;
            }
            if (_current != null) Keep();
            _dirty = true;
            AddGamePanel.Visibility = Visibility.Collapsed;
            FillGames(result.RomHash);
            FooterHint.Text = $"Added {name}. Its Any game effects work already; ✎ Edit its pokes to give it effects of its own.";
        }

        /// <summary>
        /// Add a game by name, switched on for chat. A name already added gives the one that's
        /// there. Null if the name has no letters or digits. The window logic, testable alone.
        /// </summary>
        public static GameRomProfile? AddGame(GameEffectSettings set, string? name)
        {
            var key = GameRomProfile.NameKey(name);
            if (key.Length == 0) return null;
            var have = set.Profiles.FirstOrDefault(p => string.Equals(p.RomHash, key, StringComparison.OrdinalIgnoreCase));
            if (have != null) return have;
            var prof = new GameRomProfile { RomHash = key, GameName = name!.Trim() };
            set.Profiles.Add(prof);
            if (!set.IsPackLive(key)) set.LivePacks.Add(key);
            return prof;
        }

        private void RemoveGame_Click(object sender, RoutedEventArgs e)
        {
            var prof = _current?.Profile;
            if (prof == null) return;
            if (prof.Effects.Count > 0 &&
                MessageBox.Show(this, $"Remove {TavernMenuService.ProfileName(prof)} and its {prof.Effects.Count} poke(s)? " +
                                      "This happens when you press Save.", "Remove game",
                                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;
            RemoveGame(_working, prof.RomHash);
            _dirty = true;
            _current = null;
            FillGames(null);
        }

        /// <summary>Forget one of the streamer's games: its pokes, its switch and its Any game changes.</summary>
        public static void RemoveGame(GameEffectSettings set, string key)
        {
            var prof = set.Profiles.FirstOrDefault(p => string.Equals(p.RomHash, key, StringComparison.OrdinalIgnoreCase));
            if (prof != null)
            {
                var ids = prof.Effects.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                set.PackChoices.RemoveAll(c => ids.Contains(c.Id) && !set.Profiles.Any(o => o != prof && o.Effects.Any(x => x.Id == c.Id)));
                set.Profiles.Remove(prof);
            }
            set.LivePacks.RemoveAll(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
            set.AnyGameOverrides.RemoveAll(o => string.Equals(o.Game, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The poke editor is the Game Effects page. It saves its own settings, so what's set here
        /// is kept aside while it's open and laid back over whatever it saved.
        /// </summary>
        private void EditPokes_Click(object sender, RoutedEventArgs e)
        {
            var prof = _current?.Profile;
            if (prof == null) return;
            Keep();
            var key = prof.RomHash;

            // The editor reads from disk: make sure a game just added here is there to pick.
            var disk = SettingsService.LoadGameEffects();
            if (!disk.Profiles.Any(p => string.Equals(p.RomHash, key, StringComparison.OrdinalIgnoreCase)))
            {
                disk.Profiles.Add(new GameRomProfile { RomHash = key, GameName = prof.GameName, System = prof.System });
                SettingsService.SaveGameEffects(disk);
            }

            var editor = new GameEffectsWindow { Owner = this };
            editor.SelectPokeGame(key);
            editor.ShowDialog();

            var fresh = SettingsService.LoadGameEffects();
            fresh.LivePacks = _working.LivePacks;
            fresh.PackChoices = _working.PackChoices;
            fresh.AnyGameOff = _working.AnyGameOff;
            fresh.AnyGameOverrides = _working.AnyGameOverrides;
            // A game removed here but not saved yet stays removed; one added here stays added.
            fresh.Profiles.RemoveAll(p => p.ByName && !_working.Profiles.Any(w => string.Equals(w.RomHash, p.RomHash, StringComparison.OrdinalIgnoreCase)));
            foreach (var w in _working.Profiles.Where(w => w.ByName))
                if (!fresh.Profiles.Any(p => string.Equals(p.RomHash, w.RomHash, StringComparison.OrdinalIgnoreCase)))
                    fresh.Profiles.Add(w);
            _working = fresh;
            _current = null;
            FillGames(key);
            GameEffectService.UseSettings(_working);   // the editor put the saved ones back as it closed
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Two effects on one command can't both be bought; say which before saving.
            var clash = ClashText();
            if (clash != null)
            {
                FooterHint.Text = clash;
                return;
            }

            if (_current != null) Keep();
            SettingsService.SaveGameEffects(_working);
            GameEffectService.ReloadSettings();
            _decided = true;
            DialogResult = true;
        }

        /// <summary>What to tell the streamer about two effects on one command, or one on the built-in !chaos. Null when fine.</summary>
        private string? ClashText()
        {
            if (Clash() is { } clash)
                return $"{clash.Key} is used by {string.Join(" and ", clash.Select(r => r.Label))} — give one another command.";
            var taken = _rows.FirstOrDefault(r => r.Enabled && RedeemMedia.All(NormalizeCommand(r.Command, r.DefaultCommand), r.MorePhrases.Prepend(r.Second))
                                                                         .Contains(ChaosRedeem.Command, StringComparer.OrdinalIgnoreCase));
            return taken == null ? null : $"{ChaosRedeem.Command} is built in, so {taken.Label} needs another command.";
        }

        /// <summary>Two enabled effects on one command, or null. Save won't go ahead with one.</summary>
        private IGrouping<string, Row>? Clash() =>
            _rows.Where(r => r.Enabled)
                 // Not the copies of standard commands: those give way by themselves, so they never stop a save.
                 .SelectMany(r =>
                 {
                     var cmd = NormalizeCommand(r.Command, r.DefaultCommand);
                     return RedeemMedia.All(cmd, PhrasesToStore(r, cmd).More).Select(p => (Phrase: p, Row: r));
                 })
                 .GroupBy(x => x.Phrase, x => x.Row).FirstOrDefault(g => g.Count() > 1);

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _decided = true;   // Cancel means "throw these changes away"
            DialogResult = false;
        }

        // The title bar's ✕ (and Alt+F4) ask first if something changed.
        private void CloseX_Click(object sender, RoutedEventArgs e) => Close();

        private void Tester_Click(object sender, RoutedEventArgs e) => PokeTesterWindow.ShowTester();

        private void ScanBattle_Click(object sender, RoutedEventArgs e) => new BattleScanWindow { Owner = this }.Show();

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || _decided || !_dirty || !IsVisible) return;
            var answer = MessageBox.Show(this, "Save your Tavern Control changes?", "Tavern Control",
                                         MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer != MessageBoxResult.Yes) return;
            var clash = ClashText();
            if (clash != null)
            {
                FooterHint.Text = clash;
                e.Cancel = true;
                return;
            }
            if (_current != null) Keep();
            SettingsService.SaveGameEffects(_working);
        }

        protected override void OnClosed(EventArgs e)
        {
            GameEffectService.ReloadSettings();   // saved: re-read them; not saved: put the saved ones back
            _preview?.Dispose();
            base.OnClosed(e);
        }

        /// <summary>One entry in the game list: a ready-made pack, ★ Any game, or one of the streamer's own games.</summary>
        public sealed class PackItem
        {
            private PackItem() { }

            public GamePack? Pack { get; private init; }
            public GameRomProfile? Profile { get; private init; }
            public string Key { get; private init; } = string.Empty;
            public string Name { get; private init; } = string.Empty;
            public string Label { get; private init; } = string.Empty;
            public bool IsAnyGame => Key == TavernMenuService.AnyGameId;
            public List<GameMemoryEffect> Pokes => Pack?.Pokes ?? Profile?.Effects ?? new();

            public static PackItem ForPack(GamePack pack, bool open) => new()
            {
                Pack = pack,
                Key = pack.Id,
                Name = pack.Name,
                Label = pack.Id == TavernMenuService.AnyGameId
                    ? "★ Any game — works in every game"
                    : $"{pack.Name} ({pack.System.Replace(",", "/")})" + (open ? "  — open now" : ""),
            };

            public static PackItem ForProfile(GameRomProfile p, bool open)
            {
                var name = TavernMenuService.ProfileName(p);
                return new PackItem
                {
                    Profile = p,
                    Key = p.RomHash,
                    Name = name,
                    Label = "✎ " + name + (p.ByName ? "" : p.System.Length > 0 && p.System != "NULL" ? $" ({p.System})" : "") +
                            "  — your game" + (open ? ", open now" : ""),
                };
            }
        }

        public sealed class Row : INotifyPropertyChanged
        {
            private bool _enabled;
            private string _command = string.Empty, _price = string.Empty;
            private int _pay;

            public string Id { get; set; } = string.Empty;
            public string Label { get; set; } = string.Empty;
            public string Note { get; set; } = string.Empty;
            public bool DefaultOn { get; set; }
            public string DefaultCommand { get; set; } = string.Empty;
            public int DefaultPrice { get; set; } = PackEffectChoice.DefaultPrice;
            /// <summary>0 = points, 1 = gems, when left alone.</summary>
            public int DefaultPay { get; set; }

            public bool Enabled { get => _enabled; set { _enabled = value; Raise(nameof(Enabled)); } }

            // ---- how long it lasts (only for effects that last a while) ----
            private string _duration = string.Empty;
            /// <summary>It lasts a while, so the TIME box shows.</summary>
            public bool Timed { get; set; }
            /// <summary>The pack's (or poke's) own length, in seconds.</summary>
            public double DefaultSeconds { get; set; }
            public double MaxSeconds { get; set; } = 3600;
            /// <summary>A timer the game counts itself (King's Field's poison): the length becomes the number written.</summary>
            public bool IsGameTimer { get; set; }
            /// <summary>The TIME box, in seconds. Empty = the pack's own length.</summary>
            public string Duration { get => _duration; set { _duration = value ?? string.Empty; Raise(nameof(Duration)); } }
            public Visibility DurationVisibility => Timed ? Visibility.Visible : Visibility.Hidden;
            public string DurationTip =>
                $"How long it lasts, in seconds. Empty = the pack's own {SecondsText(DefaultSeconds)} s." +
                (IsGameTimer ? $" The game counts this one down itself; up to {SecondsText(Math.Floor(MaxSeconds))} s." : "");

            /// <summary>What to keep from the TIME box: 0 when it's empty, not a number, or the pack's own length.</summary>
            public double SecondsToStore()
            {
                if (!Timed) return 0;
                var text = (_duration ?? string.Empty).Trim().TrimEnd('s', 'S').Trim();
                if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                                     System.Globalization.CultureInfo.InvariantCulture, out var secs) &&
                    !double.TryParse(text, out secs)) return 0;
                if (secs <= 0 || double.IsNaN(secs)) return 0;
                secs = Math.Round(Math.Clamp(secs, 0.1, MaxSeconds), 1);
                return Math.Abs(secs - DefaultSeconds) < 0.05 ? 0 : secs;
            }

            public static string SecondsText(double secs) =>
                Math.Round(secs, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            public string Command { get => _command; set { _command = value ?? string.Empty; Raise(nameof(Command)); Raise(nameof(AmountSample)); } }
            public string Price { get => _price; set { _price = value ?? string.Empty; Raise(nameof(Price)); Raise(nameof(AmountSample)); } }

            // ---- chat picks how much (only for effects that give or take an amount) ----
            private bool _amounts;
            private string _step = string.Empty, _most = string.Empty;
            /// <summary>How its amount works; null when it hasn't got one, and then none of this shows.</summary>
            public EffectAmount.Info? Amount { get; set; }
            public bool AmountsOn
            {
                get => Amount != null && _amounts;
                set
                {
                    _amounts = value;
                    foreach (var n in new[] { nameof(AmountsOn), nameof(AmountText), nameof(AmountOpacity), nameof(AmountTip), nameof(AmountRowVisibility), nameof(AmountSample) }) Raise(n);
                }
            }
            public string AmountStep { get => _step; set { _step = value ?? string.Empty; Raise(nameof(AmountStep)); Raise(nameof(AmountSample)); } }
            public string AmountMax { get => _most; set { _most = value ?? string.Empty; Raise(nameof(AmountMax)); Raise(nameof(AmountSample)); } }
            public Visibility AmountVisibility => Amount != null ? Visibility.Visible : Visibility.Collapsed;
            public Visibility AmountRowVisibility => AmountsOn ? Visibility.Visible : Visibility.Collapsed;
            public string AmountText => AmountsOn ? "± on" : "±";
            public double AmountOpacity => AmountsOn ? 1.0 : 0.45;
            public string AmountTip => AmountsOn
                ? "Chat can put a number after the command and pays for that much. Click to switch it off."
                : "Let chat put a number after the command to say how much, and pay to match. Off: a number is ignored.";

            private static int Number(string text) => (int)Math.Min(EffectAmount.Asked(text), 1_000_000);

            /// <summary>On or off, and the two boxes: 0 when they hold what they would anyway.</summary>
            public (bool On, int Step, int Most) AmountsToStore()
            {
                if (Amount is not { } i) return (false, 0, 0);
                int step = Number(_step), most = Number(_most);
                if (step > 0) step = EffectAmount.Fit(i, step);
                if (step == i.Base) step = 0;
                if (most > 0) most = EffectAmount.Fit(i, most);
                if (most == EffectAmount.MaxOf(new PackEffectChoice { AmountStep = step }, i)) most = 0;
                return (AmountsOn, step, most);
            }

            /// <summary>"!healhp 60 costs 300": the boxes as they stand, on an amount chat might type.</summary>
            public string AmountSample
            {
                get
                {
                    if (!AmountsOn || Amount is not { } i) return string.Empty;
                    var (_, s, m) = AmountsToStore();
                    var c = new PackEffectChoice { AmountStep = s, AmountMax = m };
                    int step = EffectAmount.StepOf(c, i), most = EffectAmount.MaxOf(c, i), ask = EffectAmount.Fit(i, Math.Min(3L * step, most));
                    int price = int.TryParse(_price.Trim(), out var n) ? Math.Clamp(n, 0, 1_000_000) : DefaultPrice;
                    var cmd = string.IsNullOrWhiteSpace(_command) ? DefaultCommand : _command.Trim();
                    return $"{cmd} {ask} costs {EffectAmount.PriceOf(price, ask, step):#,0}";
                }
            }
            /// <summary>0 = points, 1 = premium gems.</summary>
            public int PayIndex { get => _pay; set { _pay = value < 0 ? 0 : value; Raise(nameof(PayIndex)); } }

            private string _sound = string.Empty, _video = string.Empty;
            private int _volume = 100;
            public string DefaultSound { get; set; } = string.Empty;
            public string DefaultVideo { get; set; } = string.Empty;
            public int DefaultVolume { get; set; } = 100;
            public string SoundPath { get => _sound; set { _sound = value ?? string.Empty; RaiseAlert(); } }
            public string VideoPath { get => _video; set { _video = value ?? string.Empty; RaiseAlert(); } }
            public int Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 100); RaiseAlert(); } }
            /// <summary>The command made from the effect's name; the 2nd box starts as a copy of it.</summary>
            public string Standard { get; set; } = string.Empty;
            private string _second = string.Empty;
            /// <summary>The 2nd command box. Empty = only one command.</summary>
            public string Second { get => _second; set { _second = value ?? string.Empty; Raise(nameof(Second)); } }
            public string SecondTip => "A second command that does the same, so one can be descriptive and the other quick to type. " +
                $"Starts as a copy of the standard {Standard}; if you use that word for something else, that wins. Empty = only one command.";
            public bool DefaultOneCommand { get; set; }
            public List<string> DefaultMorePhrases { get; set; } = new();
            public List<string> DefaultMoreSounds { get; set; } = new();
            public List<string> DefaultMoreVideos { get; set; } = new();
            public bool DefaultInOrder { get; set; }
            private List<string> _morePhrases = new(), _moreSounds = new(), _moreVideos = new();
            private bool _inOrder;
            /// <summary>The third to fifth phrase, and the second to fifth sound and video.</summary>
            public List<string> MorePhrases { get => _morePhrases; set { _morePhrases = value; Raise(nameof(MorePhrases)); Raise(nameof(CommandTip)); } }
            public List<string> MoreSounds { get => _moreSounds; set { _moreSounds = value; RaiseAlert(); } }
            public List<string> MoreVideos { get => _moreVideos; set { _moreVideos = value; RaiseAlert(); } }
            public bool InOrder { get => _inOrder; set { _inOrder = value; RaiseAlert(); } }
            public string CommandTip => "What chat types to buy it: !heal, heal, or even just 1 — kept exactly as you type it." +
                (_morePhrases.Count > 0 ? "\nAlso: " + string.Join(", ", _morePhrases) : "\nThe bell can add up to three more.");
            public bool HasAlert => _sound.Length > 0 || _video.Length > 0;
            /// <summary>The bell, bright with an alert and faint without.</summary>
            public double AlertOpacity => HasAlert ? 1.0 : 0.35;
            public string AlertTip => !HasAlert
                ? "Add sounds or videos that play when chat sets this off, or more phrases for it"
                : string.Join("\n", new[]
                  {
                      _sound.Length > 0 ? "Sound: " + RedeemMedia.Describe(_sound, _moreSounds) : null,
                      _video.Length > 0 ? "Video: " + RedeemMedia.Describe(_video, _moreVideos) : null,
                      $"Volume {_volume}% — plays when it starts, in line with redeem alerts",
                  }.Where(x => x != null));
            private void RaiseAlert()
            {
                Raise(nameof(SoundPath)); Raise(nameof(VideoPath)); Raise(nameof(Volume));
                Raise(nameof(HasAlert)); Raise(nameof(AlertOpacity)); Raise(nameof(AlertTip));
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
}
