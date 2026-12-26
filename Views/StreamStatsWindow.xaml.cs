using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>Live stats for this stream, or an earlier one's, with a Discord-ready copyable recap.</summary>
    public partial class StreamStatsWindow : Window
    {
        public StreamStatsWindow()
        {
            InitializeComponent();
            StreamHistory.SampleModeChanged += SampleModeChanged;
            Closed += (_, _) => StreamHistory.SampleModeChanged -= SampleModeChanged;
            FillStreams();
            Render();
        }

        // The graphs were switched to or from the sample streams: this window shows the same ones.
        private void SampleModeChanged()
        {
            FillStreams();
            if (StreamHistory.SampleMode && StreamBox.Items.Count > 1) StreamBox.SelectedIndex = 1;
            ShareStatus.Text = StreamHistory.SampleMode ? "Sample data: sharing is off" : string.Empty;
            ShareBtn.IsEnabled = !StreamHistory.SampleMode;
            Render();
        }

        private static StreamHistoryWindow? _graphs;

        private void Graphs_Click(object sender, RoutedEventArgs e)
        {
            if (_graphs != null) { _graphs.Activate(); return; }
            _graphs = new StreamHistoryWindow { Owner = Owner };   // stays open when Stats is closed
            _graphs.Closed += (_, _) => _graphs = null;
            _graphs.Show();
        }

        /// <summary>One line of the stream list. No stats: the stream going on now.</summary>
        private sealed record StreamPick(string Label, StreamStatsService.Snapshot? Stats)
        {
            public override string ToString() => Label;
        }

        private StreamStatsService.Snapshot? Picked => (StreamBox.SelectedItem as StreamPick)?.Stats;
        private bool _filling;

        private void FillStreams()
        {
            var keep = Picked?.Started;
            var picks = new List<StreamPick> { new("This stream (live)", null) };
            foreach (var s in StreamHistory.SampleMode
                         ? StreamHistory.Sample().OrderByDescending(x => x.Started).ToList() : StreamStatsService.Past())
                picks.Add(new($"{s.Started:ddd, MMM d · h:mm tt} · {(int)s.Uptime.TotalHours}h {s.Uptime.Minutes}m · 💬 {s.TotalMessages}", s));
            _filling = true;
            StreamBox.ItemsSource = picks;
            StreamBox.SelectedItem = picks.Find(p => p.Stats?.Started == keep) ?? picks[0];
            _filling = false;
        }

        private void Stream_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_filling) return;
            if (!StreamHistory.SampleMode) ShareStatus.Text = string.Empty;   // "posted" was about the one shown before
            Render();
        }

        private void Render()
        {
            StatsContent.Children.Clear();
            var s = Picked ?? StreamStatsService.Get();

            void Head(string t) => StatsContent.Children.Add(new TextBlock
            {
                Text = t, Foreground = (Brush)FindResource("ThemeAccent"),
                FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 3),
            });
            void Line(string t, string? accent = null) => StatsContent.Children.Add(new TextBlock
            {
                Text = t, Foreground = Brush2(accent ?? "#e8e0c4"), FontSize = 13,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1),
            });

            Line($"⏱ Uptime: {(int)s.Uptime.TotalHours}h {s.Uptime.Minutes}m", "#c4d4a8");
            Head("CHAT");
            Line($"{s.TotalMessages} messages · {s.UniqueChatters} unique chatters");
            foreach (var (platform, count) in s.ByPlatform)
                Line($"  {OverlayService.ChatSymbol(platform)} {platform}: {count}", "#a8c488");
            if (s.TopChatters.Count > 0)
            {
                Head("TOP CHATTERS");
                int rank = 1;
                foreach (var (user, count) in s.TopChatters)
                    Line($"{rank++}. {user} — {count}");
            }
            if (s.Games.Count > 0)
            {
                Head("GAMES PLAYED");
                foreach (var g in s.Games) Line("🎮 " + g);
            }
            if (s.GiftCount > 0 || s.Follows > 0 || s.Subs > 0)
            {
                Head("COMMUNITY");
                if (s.GiftCount > 0) Line($"🎁 Gifts: {s.GiftCount}" + (s.GiftCoins > 0 ? $" · {s.GiftCoins} coins" : ""), "#f0c86a");
                if (s.Follows > 0) Line($"➕ New followers: {s.Follows}", "#a8c488");
                if (s.Subs > 0) Line($"⭐ New subs/members: {s.Subs}", "#c4a8e8");
                if (s.TopGifters.Count > 0 && s.GiftCoins > 0)
                {
                    int rank = 1;
                    foreach (var (user, coins) in s.TopGifters)
                        Line($"  💝 {rank++}. {user} — {coins}", "#d8b060");
                }
            }

            Head("ACTIVITY");
            Line($"✨ Redeems: {s.Redeems}   📥 Requests: {s.Requests}");
            if (s.Morphs > 0 || s.Videos > 0)
                Line($"🎙 Voice morphs: {s.Morphs}   🎬 Videos: {s.Videos}");
            Line($"🪙 Points handed out: {s.PointsGiven}");
        }

        private async void Share_Click(object sender, RoutedEventArgs e)
        {
            if (StreamHistory.SampleMode) return;
            var recap = StreamStatsService.AsText(Picked);
            var f = SettingsService.LoadChatFeatures();
            ShareBtn.IsEnabled = StreamBox.IsEnabled = false;
            ShareStatus.Text = "Posting to Discord…";
            try
            {
                bool ok = false;
                // As a picture in the streamer's colours; as text if it can't be drawn or isn't taken.
                byte[]? picture = null;
                try { picture = RecapPicture.Png(Picked); } catch { }
                var accent = ThemeService.Current.Accent;
                // Prefer the companion bot (posts in the configured channel).
                if (!string.IsNullOrWhiteSpace(f.BotIngestUrl) && !string.IsNullOrWhiteSpace(f.BotIngestToken))
                    ok = await DiscordService.PostRecapToBotAsync(f.BotIngestUrl, f.BotIngestToken, recap, picture, accent);
                // Fall back to a plain webhook if configured.
                if (!ok && DiscordService.LooksLikeWebhook(f.DiscordWebhook))
                    ok = await DiscordService.PostRecapToWebhookAsync(f.DiscordWebhook, recap, picture, accent);

                ShareStatus.Text = ok
                    ? "✅ Recap posted to Discord."
                    : "Couldn't post — set the bot ingest (Settings → Discord) or a webhook first.";
            }
            catch { ShareStatus.Text = "Couldn't post the recap."; }
            finally { StreamBox.IsEnabled = true; ShareBtn.IsEnabled = !StreamHistory.SampleMode; }
        }

        private static SolidColorBrush Brush2(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return new SolidColorBrush(Colors.White); }
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            FillStreams();
            Render();
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(StreamStatsService.AsText(Picked)); } catch { }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
