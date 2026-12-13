using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using GameTracker.Models;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// Tavern Control: the ready-made pack effects for each game, set up for chat to buy with
    /// their own commands. The streamer sees names, not addresses — whether each is on, the
    /// command, and its price in points or premium gems. Saved with the game-effect settings.
    /// </summary>
    public partial class TavernControlWindow : Window
    {
        private readonly GameEffectSettings _working;
        private readonly ObservableCollection<Row> _rows = new();
        private readonly List<PackItem> _packs = new();
        private PackItem? _current;
        private bool _switching;

        public TavernControlWindow()
        {
            InitializeComponent();
            _working = SettingsService.LoadGameEffects();
            EffectList.ItemsSource = _rows;

            // The game BizHawk has open first, then the effects that work in any game, then the
            // rest by name.
            var loaded = GameEffectService.LoadedPack();
            if (loaded != null) _packs.Add(new PackItem(loaded, true));
            _packs.Add(new PackItem(TavernMenuService.AnyGame, false));
            foreach (var p in GamePackCatalog.All
                         .Where(p => p != loaded)
                         .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                _packs.Add(new PackItem(p, false));
            GameBox.ItemsSource = _packs;
            if (_packs.Count > 0) GameBox.SelectedIndex = 0;

            LoadedText.Text = !GameEffectService.IsConnected
                ? "BizHawk isn't connected — you can still set everything up ahead of time."
                : loaded != null
                    ? $"BizHawk has {loaded.Name} open."
                    : GameEffectService.HasGame
                        ? $"BizHawk has {GameEffectService.GameName} open — no ready-made effects for it yet."
                        : "BizHawk is connected, with no game loaded.";
        }

        /// <summary>Pick a game by pack id (tests, and the guide's deep link).</summary>
        public void Select(string packId)
        {
            var hit = _packs.FindIndex(p => string.Equals(p.Pack.Id, packId, StringComparison.OrdinalIgnoreCase));
            if (hit >= 0) GameBox.SelectedIndex = hit;
        }

        /// <summary>The rows on screen, for tests.</summary>
        public IReadOnlyList<Row> Rows => _rows;

        private void Game_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_switching) return;
            _switching = true;
            try
            {
                if (_current != null) Keep(_current);
                _current = GameBox.SelectedItem as PackItem;
                _rows.Clear();
                if (_current == null) return;

                var pack = _current.Pack;
                LiveChk.IsChecked = _working.IsPackLive(pack.Id);
                PackNote.Text = pack.Note;
                foreach (var poke in pack.Pokes)
                {
                    var c = _working.ChoiceFor(poke);
                    _rows.Add(new Row
                    {
                        Id = poke.Id,
                        Label = poke.Label,
                        Note = poke.Note,
                        DefaultOn = poke.Enabled,
                        DefaultCommand = PackEffectChoice.CommandFrom(poke.Label),
                        Enabled = c.Enabled,
                        Command = c.Command,
                        Price = c.Price.ToString(),
                        PayIndex = c.Gems ? 1 : 0,
                    });
                }
            }
            finally { _switching = false; }
        }

        /// <summary>Copy what's on screen for this game into the working settings.</summary>
        private void Keep(PackItem item)
        {
            var id = item.Pack.Id;
            if (id == TavernMenuService.AnyGameId)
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
        public static void Apply(GameEffectSettings set, IEnumerable<Row> rows)
        {
            foreach (var r in rows)
            {
                var price = int.TryParse((r.Price ?? "").Trim(), out var n) ? Math.Clamp(n, 0, 1_000_000) : PackEffectChoice.DefaultPrice;
                var cmd = NormalizeCommand(r.Command, r.DefaultCommand);
                var stored = set.PackChoices.FirstOrDefault(c => string.Equals(c.Id, r.Id, StringComparison.OrdinalIgnoreCase));
                bool isDefault = r.Enabled == r.DefaultOn && cmd == r.DefaultCommand &&
                                 price == PackEffectChoice.DefaultPrice && r.PayIndex == 0;
                if (stored == null)
                {
                    if (isDefault) continue;
                    stored = new PackEffectChoice { Id = r.Id };
                    set.PackChoices.Add(stored);
                }
                stored.Enabled = r.Enabled;
                stored.Command = cmd == r.DefaultCommand ? string.Empty : cmd;   // follows the name if left alone
                stored.Price = price;
                stored.Gems = r.PayIndex == 1;
            }
        }

        private static string NormalizeCommand(string? typed, string fallback)
        {
            var s = (typed ?? string.Empty).Trim().Split(' ')[0];
            if (s.Length == 0) return fallback;
            if (!s.StartsWith('!')) s = "!" + s;
            return s.ToLowerInvariant();
        }

        private void Test_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: Row r }) return;
            if (_current?.Pack == TavernMenuService.AnyGame)
            {
                if (!GameEffectService.HasGame)
                {
                    FooterHint.Text = "Open any game in BizHawk to try these.";
                    return;
                }
            }
            else if (_current == null || GameEffectService.LoadedPack() != _current.Pack)
            {
                FooterHint.Text = $"Open {_current?.Pack.Name ?? "the game"} in BizHawk to try its effects.";
                return;
            }
            var result = GameEffectService.Fire(r.Id, "streamer", test: true);
            FooterHint.Text = result == GameEffectService.FireResult.Fired
                ? $"Fired {r.Label}. Did it do what it says? If so, tick it on."
                : GameEffectService.Explain(result, r.Label);
        }

        private void AllOn_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Enabled = true; }
        private void AllOff_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Enabled = false; }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Two effects on one command can't both be bought; say which before saving.
            var clash = _rows.Where(r => r.Enabled)
                             .GroupBy(r => NormalizeCommand(r.Command, r.DefaultCommand))
                             .FirstOrDefault(g => g.Count() > 1);
            if (clash != null)
            {
                FooterHint.Text = $"{clash.Key} is used by {string.Join(" and ", clash.Select(r => r.Label))} — give one another command.";
                return;
            }

            if (_current != null) Keep(_current);
            SettingsService.SaveGameEffects(_working);
            GameEffectService.ReloadSettings();
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        public sealed class PackItem
        {
            public PackItem(GamePack pack, bool loaded)
            {
                Pack = pack;
                Label = pack.Id == TavernMenuService.AnyGameId
                    ? "★ Any game — works in every game"
                    : $"{pack.Name} ({pack.System})" + (loaded ? "  — open now" : "");
            }
            public GamePack Pack { get; }
            public string Label { get; }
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

            public bool Enabled { get => _enabled; set { _enabled = value; Raise(nameof(Enabled)); } }
            public string Command { get => _command; set { _command = value ?? string.Empty; Raise(nameof(Command)); } }
            public string Price { get => _price; set { _price = value ?? string.Empty; Raise(nameof(Price)); } }
            /// <summary>0 = points, 1 = premium gems.</summary>
            public int PayIndex { get => _pay; set { _pay = value < 0 ? 0 : value; Raise(nameof(PayIndex)); } }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
}
