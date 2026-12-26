using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// The picture that goes to Discord with a stream recap: the stream's numbers, each graphed
    /// against the streams before it, in the colours of the streamer's theme.
    /// </summary>
    public static class RecapPicture
    {
        private const int Shown = 25;      // streams on the graphs
        private const double Wide = 700;   // drawn at twice this, so it stays sharp when opened

        /// <summary>A PNG for an earlier stream, or for the one going on now (null).</summary>
        public static byte[] Png(StreamStatsService.Snapshot? past)
        {
            var before = (StreamHistory.SampleMode ? StreamHistory.Sample() : StreamStatsService.Past()).OrderBy(s => s.Started);
            var s = past ?? StreamStatsService.Get();
            var streams = before.Where(b => b.Started < s.Started).Select(b => (b, false)).TakeLast(Shown - 1).ToList();
            streams.Add((s, past == null));
            return Render(Build(s, streams));
        }

        private static FrameworkElement Build(StreamStatsService.Snapshot s, List<(StreamStatsService.Snapshot, bool)> streams)
        {
            var page = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
            var head = new StackPanel { Margin = new Thickness(6, 0, 6, 8) };
            head.Children.Add(StreamChart.Txt("Stream recap", 26, "ThemeAccent", FontWeights.Bold));
            head.Children.Add(StreamChart.Txt($"{s.Started:dddd, MMMM d}  ·  live for {(int)s.Uptime.TotalHours}h {s.Uptime.Minutes}m", 14, "ThemeTextDim"));
            page.Children.Add(head);

            var graphs = new UniformGrid { Columns = 3 };
            foreach (var m in StreamHistory.Metrics)
            {
                var card = StreamChart.Card(m, streams, spotlight: true);
                card.Height = 176;
                graphs.Children.Add(card);
            }
            page.Children.Add(graphs);

            var lists = new List<Border>();
            void Add(string title, IEnumerable<(string Name, string Value)> rows)
            {
                var all = rows.ToList();
                if (all.Count > 0) lists.Add(List(title, all));
            }
            Add("Top chatters", s.TopChatters.Take(5).Select(t => (t.user, StreamHistory.Short(t.count))));
            if (s.GiftCoins > 0) Add("Top gifters", s.TopGifters.Take(5).Select(t => (t.user, StreamHistory.Short(t.coins))));
            Add("Chat came from", s.ByPlatform.Count > 1 ? s.ByPlatform.Take(5).Select(t => (Named(t.platform), StreamHistory.Short(t.count))) : Array.Empty<(string, string)>());
            Add("Also", new (string Name, int Value)[]
            {
                ("Clips", s.Clips), ("Game requests", s.Requests), ("Challenges rolled", s.Challenges),
                ("Voice morphs", s.Morphs), ("Points handed out", s.PointsGiven),
            }.Where(x => x.Value > 0).Select(x => (x.Name, StreamHistory.Short(x.Value))));
            if (lists.Count > 0)
            {
                var row = new UniformGrid { Rows = 1 };
                foreach (var l in lists) row.Children.Add(l);
                page.Children.Add(row);
            }
            if (s.Games.Count > 0)
            {
                var played = StreamChart.Txt("Played: " + string.Join(", ", s.Games), 13, "ThemeText");
                played.TextWrapping = TextWrapping.Wrap;
                played.TextTrimming = TextTrimming.CharacterEllipsis;
                played.MaxHeight = 40;
                page.Children.Add(StreamChart.Box(played));
            }
            return new Border { Width = Wide, Background = StreamChart.Res("ThemeBg"), Child = page };
        }

        private static string Named(string platform) => platform.ToLowerInvariant() switch
        {
            "tiktok" => "TikTok",
            "youtube" => "YouTube",
            "" => "Other",
            var p => char.ToUpperInvariant(p[0]) + p[1..],
        };

        private static Border List(string title, List<(string Name, string Value)> rows)
        {
            var list = new StackPanel();
            var head = StreamChart.Txt(title, 13, "ThemeText", FontWeights.SemiBold);
            head.Margin = new Thickness(0, 0, 0, 4);
            list.Children.Add(head);
            foreach (var (name, value) in rows)
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var v = StreamChart.Txt(value, 12, "ThemeText", FontWeights.SemiBold);
                v.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(v, Dock.Right);
                row.Children.Add(v);
                var n = StreamChart.Txt(name, 12, "ThemeTextDim");
                n.TextTrimming = TextTrimming.CharacterEllipsis;
                row.Children.Add(n);
                list.Children.Add(row);
            }
            return StreamChart.Box(list);
        }

        private static byte[] Render(FrameworkElement page)
        {
            page.Measure(new Size(Wide, double.PositiveInfinity));
            page.Arrange(new Rect(page.DesiredSize));
            page.UpdateLayout();   // the graphs draw once they know their size
            page.UpdateLayout();
            const double scale = 2;
            var bmp = new RenderTargetBitmap((int)(page.ActualWidth * scale), (int)(page.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(page);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            png.Save(ms);
            return ms.ToArray();
        }
    }
}
