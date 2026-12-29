using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// The phrases and files of one redeem, up to five of each, and whether its files play at
    /// random or in order. Shared by point redeems, sound alerts and Tavern Control. It only hands
    /// back what was picked: the window that opened it does the saving.
    /// </summary>
    public partial class RedeemMediaWindow : Window
    {
        private const int Max = RedeemMedia.Max;
        private readonly ObservableCollection<Item> _phrases = new(), _sounds = new(), _videos = new();
        private readonly double _volume;
        private SoundService? _player;

        /// <summary>What was picked, once OK is pressed: cleaned, the first one first.</summary>
        public List<string> Phrases => Texts(_phrases.Where(p => p.Text.Trim() != "!"));
        public List<string> Sounds => Texts(_sounds);
        public List<string> Videos => Texts(_videos);
        public bool InOrder => OrderRb.IsChecked == true;

        /// <param name="videos">Null when this kind of redeem has no video (sound alerts).</param>
        public RedeemMediaWindow(string name, string phraseHint, IEnumerable<string> phrases, IEnumerable<string> sounds,
                                 IEnumerable<string>? videos, bool inOrder, double volume)
        {
            InitializeComponent();
            _volume = Math.Clamp(volume, 0, 1);
            TitleText.Text = (string.IsNullOrWhiteSpace(name) || name == "!" ? "PHRASES AND FILES" : name.ToUpperInvariant() + ": PHRASES AND FILES");
            PhraseHint.Text = phraseHint;
            foreach (var p in phrases) _phrases.Add(new Item { Text = p });
            foreach (var s in sounds) _sounds.Add(new Item { Text = s });
            foreach (var v in videos ?? Enumerable.Empty<string>()) _videos.Add(new Item { Text = v, Video = true });
            VideoPanel.Visibility = BothHint.Visibility = videos == null ? Visibility.Collapsed : Visibility.Visible;
            PhraseList.ItemsSource = _phrases;
            SoundList.ItemsSource = _sounds;
            VideoList.ItemsSource = _videos;
            OrderRb.IsChecked = inOrder;
            RandomRb.IsChecked = !inOrder;
            ShowRoom();
        }

        private static List<string> Texts(IEnumerable<Item> items) => RedeemMedia.All(null, items.Select(i => i.Text));

        private ObservableCollection<Item> ListOf(Item i) =>
            _phrases.Contains(i) ? _phrases : _sounds.Contains(i) ? _sounds : _videos;

        // Five of a kind: its Add button greys out.
        private void ShowRoom()
        {
            AddPhraseBtn.IsEnabled = _phrases.Count < Max;
            AddSoundBtn.IsEnabled = _sounds.Count < Max;
            AddVideoBtn.IsEnabled = _videos.Count < Max;
            AddPhraseBtn.Opacity = AddPhraseBtn.IsEnabled ? 1 : 0.4;
            AddSoundBtn.Opacity = AddSoundBtn.IsEnabled ? 1 : 0.4;
            AddVideoBtn.Opacity = AddVideoBtn.IsEnabled ? 1 : 0.4;
        }

        private void AddPhrase_Click(object sender, RoutedEventArgs e)
        {
            if (_phrases.Count < Max) _phrases.Add(new Item { Text = "!" });
            ShowRoom();
        }

        private void AddSound_Click(object sender, RoutedEventArgs e) => AddFiles(_sounds, false, "Choose sounds",
            "Audio files|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.alac;*.ogg;*.aif;*.aiff;*.mp2;*.mpa;*.adts;*.ac3;*.amr;*.3gp;*.opus|All files (*.*)|*.*");

        private void AddVideo_Click(object sender, RoutedEventArgs e) => AddFiles(_videos, true, "Choose videos",
            "Video files|*.mp4;*.m4v;*.webm;*.ogv;*.mov;*.mkv;*.avi|All files (*.*)|*.*");

        private void AddFiles(ObservableCollection<Item> into, bool video, string title, string filter)
        {
            var dlg = new OpenFileDialog { Title = title + $" (up to {Max - into.Count} more)", Filter = filter, Multiselect = true };
            if (dlg.ShowDialog(this) != true) return;
            var fresh = dlg.FileNames.Where(f => !into.Any(i => string.Equals(i.Text, f, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var f in fresh.Take(Max - into.Count)) into.Add(new Item { Text = f, Video = video });
            Status.Text = into.Count >= Max && !fresh.All(f => into.Any(i => i.Text == f)) ? $"{Max} is the most, so not all of them were added." : string.Empty;
            ShowRoom();
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: Item i }) ListOf(i).Remove(i);
            ShowRoom();
        }

        private void Up_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: Item i }) return;
            var list = ListOf(i);
            int at = list.IndexOf(i);
            if (at > 0) list.Move(at, at - 1);
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: Item i }) return;
            if (!File.Exists(i.Text)) { Status.Text = i.FileName + " isn't there any more."; return; }
            if (i.Video)
            {
                if (!OverlayServer.IsRunning) { Status.Text = "The overlay isn't running, so the video can't show."; return; }
                OverlayServer.PlayVideo(OverlayServer.PickedVideoUrl(i.Text), (int)(_volume * 100));
                Status.Text = "Playing " + i.FileName + " on the overlay.";
                return;
            }
            _player ??= new SoundService { OutputDevice = SettingsService.LoadSoundAlertsOutputDevice() };
            _player.StopAll();
            Status.Text = "Playing " + i.FileName;
            _player.Play(i.Text, _volume, msg => Dispatcher.Invoke(() => Status.Text = msg));
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (Phrases.Count == 0) { Status.Text = "Keep at least one phrase."; return; }
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        protected override void OnClosed(EventArgs e)
        {
            _player?.Dispose();
            base.OnClosed(e);
        }

        public sealed class Item : INotifyPropertyChanged
        {
            private string _text = string.Empty;
            /// <summary>The phrase, or the file's full path.</summary>
            public string Text { get => _text; set { _text = value ?? string.Empty; PropertyChanged?.Invoke(this, new(nameof(Text))); } }
            public bool Video { get; init; }
            public string FileName => Path.GetFileName(_text);
            public event PropertyChangedEventHandler? PropertyChanged;
        }
    }
}
