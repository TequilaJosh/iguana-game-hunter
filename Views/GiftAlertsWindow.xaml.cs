using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using GameTracker.Models;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// The sound, video and effect for everything viewers do: follows, subs, gift subs, bits, raids,
    /// shares, YouTube support, and gifts by coin value. Persisted on Save.
    /// </summary>
    public partial class GiftAlertsWindow : Window
    {
        private readonly ObservableCollection<TierItem> _items = new();
        private readonly List<TierItem> _events = new();
        private readonly List<TierItem> _youtube = new();
        private readonly SoundService _tester = new() { OutputDevice = SettingsService.LoadSoundAlertsOutputDevice() };
        private readonly ChatFeatureSettings _features;

        public GiftAlertsWindow()
        {
            InitializeComponent();
            Closed += (_, _) => _tester.Dispose();   // a test sound still playing stops with the window
            _features = SettingsService.LoadChatFeatures();
            EnabledChk.IsChecked = _features.GiftAlertsEnabled;
            FeedChk.IsChecked = _features.EventFeedEnabled;

            var f = _features;
            _events.Add(Event(f.FollowAlert ??= new() { Name = "Follow" }, "\U0001F49A Follow", "", "follow", "followed \U0001F49A",
                "Someone follows. In a rush of follows only a few play; the rest still show in the feed."));
            _events.Add(Event(f.SubAlert ??= new() { Name = "Sub" }, "\u2B50 New sub or resub", "", "sub", "subscribed \u2B50",
                "Twitch, Kick and TikTok subs, new and renewed."));
            _events.Add(Event(f.GiftSubAlert ??= new() { Name = "Gift subs" }, "\U0001F381 Gift subs", "same as a new sub", "sub", "gifted 5 subs \u2B50",
                "Someone gifts subs. A pack plays it once. With nothing picked it uses the new sub's.", fallback: () => Row(f.SubAlert)));
            _events.Add(Event(f.BitsAlert ??= new() { Name = "Bits" }, "\U0001F48E Twitch bits", "same as the tiers", "gift", "cheered 100 bits",
                "With nothing picked it uses the gift tier the bits reach (100 bits count as 100 coins).", coins: 100, fallback: () => TierFor(100)));
            _events.Add(Event(f.RaidAlert ??= new() { Name = "Raid" }, "\u2694\uFE0F Raid", "", "raid", "raided with 25 viewers \u2694\uFE0F",
                "Another streamer sends their viewers over."));
            _events.Add(Event(f.ShareAlert ??= new() { Name = "Share" }, "\U0001F517 Share", "", "share", "shared the stream \U0001F517",
                "Someone shares your TikTok live. In a rush of shares only a few play."));

            _youtube.Add(Event(f.SuperChatAlert ??= new() { Name = "Super Chat" }, "Super Chat", "same as the tiers", "gift", "sent a $5.00 Super Chat",
                "With nothing picked it uses the gift tier its dollars reach.", coins: 5, fallback: () => TierFor(5), platform: "youtube", superChat: true));
            _youtube.Add(Event(f.MemberAlert ??= new() { Name = "New or gifted member" }, "New or gifted member", "", "sub", "became a member \u2B50",
                "Someone becomes a paid member, renews, or gifts memberships.", platform: "youtube"));

            foreach (var t in _features.CoinTiers.OrderBy(t => t.MinCoins))
                _items.Add(new TierItem
                {
                    Name = t.Name, MinCoins = t.MinCoins, SoundPath = t.SoundPath ?? string.Empty, VideoPath = t.VideoPath ?? string.Empty,
                    Volume = t.Volume, Effect = t.Effect ?? string.Empty,
                });
            EventList.ItemsSource = _events;
            TierList.ItemsSource = _items;
            YouTubeList.ItemsSource = _youtube;
        }

        /// <summary>A fixed row, kept in <paramref name="saved"/>.</summary>
        /// <param name="blank">What no effect picked means, when that isn't "none".</param>
        private static TierItem Event(CoinAlertTier saved, string name, string blank, string feed, string did, string tip,
            int coins = 0, Func<TierItem?>? fallback = null, string platform = "twitch", bool superChat = false) => new()
        {
            Saved = saved, Name = name, Tip = tip, Feed = feed, Did = did, TestCoins = coins, Fallback = fallback,
            Platform = platform, IsSuperChat = superChat, Effects = EffectList(blank),
            SoundPath = saved.SoundPath ?? string.Empty, VideoPath = saved.VideoPath ?? string.Empty,
            Volume = saved.Volume, Effect = saved.Effect ?? string.Empty,
        };

        private static List<KeyValuePair<string, string>> EffectList(string blank)
        {
            var list = new List<KeyValuePair<string, string>> { new(string.Empty, blank.Length > 0 ? blank : "none") };
            if (blank.Length > 0) list.Add(new(EventAlerts.NoEffect, "none"));
            list.AddRange(new[] { "confetti", "fireworks", "shake" }.Select(e => new KeyValuePair<string, string>(e, e)));
            return list;
        }

        private TierItem? Row(CoinAlertTier saved) => _events.FirstOrDefault(e => e.Saved == saved);

        private TierItem? TierFor(int coins) =>
            _items.Where(i => i.MinCoins <= coins).OrderByDescending(i => i.MinCoins).FirstOrDefault();

        private void Add_Click(object sender, RoutedEventArgs e) =>
            _items.Add(new TierItem { Name = "New tier", MinCoins = 1, Volume = 1.0 });

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item) _items.Remove(item);
        }

        private static TierItem? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as TierItem;

        private void Sound_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item && PickFile("Choose a sound file",
                    "Audio files|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.alac;*.aif;*.aiff;*.mp2;*.mpa;*.adts;*.ac3;*.amr;*.3gp;*.opus;*.ogg") is { } path)
                item.SoundPath = path;
        }

        private void Video_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item && PickFile("Choose a video file",
                    "Video files|*.mp4;*.m4v;*.webm;*.ogv;*.mov;*.mkv;*.avi") is { } path)
                item.VideoPath = path;
        }

        private string? PickFile(string title, string filter)
        {
            var dlg = new OpenFileDialog { Title = title, Filter = filter + "|All files (*.*)|*.*" };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        private void ClearSound_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item) item.SoundPath = string.Empty;
        }

        private void ClearVideo_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item) item.VideoPath = string.Empty;
        }

        // ── Try it: what a real one would do, with what's in the window now ──
        private void Test_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item) return;
            if (item.Saved == null) { TryGift(item, Math.Max(1, item.MinCoins)); return; }
            var (own, other) = (item.ToAlert(), item.Fallback?.Invoke()?.ToAlert());
            Try(item.IsSuperChat ? EventAlerts.SuperChat(own, other) : EventAlerts.Mix(own, other),
                item.Feed, $"TestFan {item.Did}", item.Platform, item.TestCoins, item.Name, item);
        }

        private void TestGift_Click(object sender, RoutedEventArgs e)
        {
            int coins = int.TryParse((TestCoins.Text ?? "").Trim(), out var c) ? Math.Max(1, c) : 1;
            TryGift(TierFor(coins), coins);
        }

        private void TryGift(TierItem? tier, int coins) =>
            Try(EventAlerts.Mix(tier?.ToAlert(), null), "gift", $"TestGifter sent a Rose ({coins} \U0001FA99)", "tiktok", coins,
                $"gift of {coins}, tier \"{tier?.Name ?? "none"}\"", tier);

        private void Try(EventAlerts.Alert a, string feed, string text, string platform, int coins, string what, TierItem? item)
        {
            if (EnabledChk.IsChecked != true)
            {
                TestStatus.Text = "\"Play these alerts\" is off, so nothing plays.";
                return;
            }
            _tester.StopAll();
            OverlayServer.PushActivity(feed, text.Split(' ')[0], text, platform, coins);
            OverlayServer.Toast(text, coins >= 100);
            if (a.Effect.Length > 0) OverlayServer.TriggerEffect(a.Effect);
            if (a.Video.Length > 0) OverlayServer.PlayVideo(OverlayServer.PickedVideoUrl(a.Video), (int)(a.Volume * 100));

            var gone = new[] { item?.SoundPath, item?.VideoPath }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && !File.Exists(p));
            TestStatus.Text =
                gone != null ? Path.GetFileName(gone) + " isn't there any more. Pick it again."
                : a.Video.Length > 0 && !OverlayServer.IsRunning ? "The overlay isn't running, so the video can't show."
                : a.Video.Length > 0 && OverlayServer.ActiveClients == 0 ? "Open the overlay in OBS or a browser to see the video."
                : a.IsEmpty ? $"Sent a test {what}. It has no sound, video or effect yet."
                : $"\u25B6 {what}" + (OverlayServer.ActiveClients > 0 ? ": check your overlay" : "");
            if (a.Sound.Length > 0) _tester.Play(a.Sound, a.Volume, msg => Dispatcher.Invoke(() => TestStatus.Text = msg));
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            _features.GiftAlertsEnabled = EnabledChk.IsChecked == true;
            _features.EventFeedEnabled = FeedChk.IsChecked == true;
            _features.CoinTiers = _items
                .Where(i => !string.IsNullOrWhiteSpace(i.Name))
                .Select(i => i.ToAlert())
                .OrderBy(t => t.MinCoins)
                .ToList();
            foreach (var row in _events.Concat(_youtube))
            {
                var a = row.ToAlert();
                (row.Saved!.SoundPath, row.Saved.VideoPath, row.Saved.Volume, row.Saved.Effect) = (a.SoundPath, a.VideoPath, a.Volume, a.Effect);
            }
            SettingsService.SaveChatFeatures(_features);
            ChatWindow.Current?.ReloadFeatures();
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        public class TierItem : INotifyPropertyChanged
        {
            private string _name = string.Empty;
            private int _minCoins = 1;
            private string _soundPath = string.Empty;
            private string _videoPath = string.Empty;
            private double _volume = 1.0;
            private string _effect = string.Empty;

            /// <summary>Where a fixed row is kept. Null for a gift tier.</summary>
            public CoinAlertTier? Saved { get; init; }
            public string Tip { get; init; } = string.Empty;
            public string Feed { get; init; } = string.Empty;
            public string Did { get; init; } = string.Empty;
            public string Platform { get; init; } = string.Empty;
            public int TestCoins { get; init; }
            public bool IsSuperChat { get; init; }
            /// <summary>The row it takes after when nothing is picked here.</summary>
            public Func<TierItem?>? Fallback { get; init; }
            public List<KeyValuePair<string, string>> Effects { get; init; } = EffectList(string.Empty);

            public Visibility TierVisibility => Saved == null ? Visibility.Visible : Visibility.Collapsed;
            public Visibility EventVisibility => Saved != null ? Visibility.Visible : Visibility.Collapsed;

            public string Name { get => _name; set { _name = value; OnChanged(nameof(Name)); } }
            public int MinCoins { get => _minCoins; set { _minCoins = value; OnChanged(nameof(MinCoins)); } }
            public double Volume { get => _volume; set { _volume = value; OnChanged(nameof(Volume)); } }
            public string Effect { get => _effect; set { _effect = value ?? string.Empty; OnChanged(nameof(Effect)); } }

            public string SoundPath
            {
                get => _soundPath;
                set { _soundPath = value; OnChanged(nameof(SoundPath)); OnChanged(nameof(SoundLabel)); OnChanged(nameof(SoundTip)); OnChanged(nameof(SoundSet)); }
            }
            public string SoundLabel => Label(_soundPath, "Pick a sound\u2026");
            public string SoundTip => _soundPath.Length > 0 ? _soundPath : "Pick a sound file";
            public Visibility SoundSet => _soundPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            public string VideoPath
            {
                get => _videoPath;
                set { _videoPath = value; OnChanged(nameof(VideoPath)); OnChanged(nameof(VideoLabel)); OnChanged(nameof(VideoTip)); OnChanged(nameof(VideoSet)); }
            }
            public string VideoLabel => Label(_videoPath, "Pick a video\u2026");
            public string VideoTip => _videoPath.Length > 0 ? _videoPath : "Pick a video to show on the overlay. MP4 and WebM work in OBS";
            public Visibility VideoSet => _videoPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            private static string Label(string path, string none) => path.Length > 0 ? Path.GetFileName(path) : none;

            public CoinAlertTier ToAlert() => new()
            {
                Name = (Name ?? string.Empty).Trim(), MinCoins = Math.Max(1, MinCoins),
                SoundPath = SoundPath.Trim(), VideoPath = VideoPath.Trim(), Volume = Volume, Effect = Effect.Trim(),
            };

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
}
