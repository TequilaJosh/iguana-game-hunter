using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// One number from stream to stream as a small bar chart on a card, in the colours of the
    /// streamer's theme. Used by the Graphs window and by the picture posted to Discord.
    /// </summary>
    public static class StreamChart
    {
        public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        public static TextBlock Txt(string text, double size, string brush, FontWeight? weight = null) => new()
        {
            Text = text, FontSize = size, Foreground = Res(brush), FontWeight = weight ?? FontWeights.Normal,
        };

        public static Border Box(UIElement child) => new()
        {
            Background = Res("ThemeSurface"), BorderBrush = Res("ThemeBorder"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 9, 12, 8), Margin = new Thickness(4), Child = child,
        };

        /// <param name="spotlight">The picture of one stream: the last bar is the stream it is about,
        /// so the ones before it step back.</param>
        public static Border Card(StreamHistory.Metric m, List<(StreamStatsService.Snapshot Stats, bool Live)> streams, bool spotlight = false)
        {
            var values = streams.Select(s => m.Value(s.Stats)).ToList();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var latest = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(latest, Dock.Right);
            var number = Txt(StreamHistory.Short(values[^1]), 20, "ThemeText", FontWeights.SemiBold);
            number.HorizontalAlignment = HorizontalAlignment.Right;
            latest.Children.Add(number);
            latest.Children.Add(Txt(spotlight ? "this stream" : streams[^1].Live ? "this stream so far" : "latest stream", 10, "ThemeTextFaint"));
            head.Children.Add(latest);
            var title = new StackPanel();
            title.Children.Add(Txt(m.Label, 13, "ThemeText", FontWeights.SemiBold));
            if (values.Count > 1) title.Children.Add(Txt($"average {StreamHistory.Short(Math.Round(values.Average()))}", 11, "ThemeTextDim"));
            head.Children.Add(title);

            var plot = new Canvas { MinHeight = 60, ClipToBounds = false };
            plot.SizeChanged += (_, _) => Draw(plot, m, streams, values, spotlight);
            var body = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(plot);
            return Box(body);
        }

        private static void Draw(Canvas c, StreamHistory.Metric m, List<(StreamStatsService.Snapshot Stats, bool Live)> streams, List<int> values, bool spotlight)
        {
            c.Children.Clear();
            const double left = 34, foot = 17;
            double w = c.ActualWidth - left, h = c.ActualHeight - foot;
            if (w < 20 || h < 20) return;
            int top = StreamHistory.NiceTop(values.Max());

            void Put(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e); }
            foreach (var tick in new[] { 0, top / 2, top })
            {
                double y = Math.Round(h - h * tick / top) + 0.5;
                c.Children.Add(new Line { X1 = left, X2 = left + w, Y1 = y, Y2 = y, Stroke = Res("ThemeBorder"), StrokeThickness = 1 });
                var t = Txt(StreamHistory.Short(tick), 10, "ThemeTextFaint");
                t.Width = left - 6; t.TextAlignment = TextAlignment.Right;
                Put(t, 0, y - 7);
            }

            double slot = w / values.Count, bar = Math.Max(1, Math.Min(24, slot - Math.Max(2, slot * 0.25)));
            for (int i = 0; i < values.Count; i++)
            {
                double x = left + slot * i + (slot - bar) / 2, bh = values[i] == 0 ? 0 : Math.Max(2, h * values[i] / top);
                Rectangle? mark = null;
                var fill = Res(spotlight && i < values.Count - 1 ? "ThemeAccentEdge" : "ThemeAccent");
                if (bh > 0)
                {
                    double r = Math.Min(4, Math.Min(bar / 2, bh));
                    // Rounded at the top only: the round bottom is cut off at the baseline.
                    mark = new Rectangle
                    {
                        Width = bar, Height = bh + r, RadiusX = r, RadiusY = r, Fill = fill,
                        Clip = new RectangleGeometry(new Rect(0, 0, bar, bh)), IsHitTestVisible = false,
                    };
                    Put(mark, x, h - bh);
                }
                // The whole column answers to the mouse, not just the bar.
                var (s, live) = streams[i];
                var hit = new Rectangle
                {
                    Width = slot, Height = h, Fill = Brushes.Transparent,
                    ToolTip = $"{(live ? "This stream so far" : s.Started.ToString("ddd, MMM d · h:mm tt"))}\n{m.Label}: {values[i]:#,0}\nLive for {(int)s.Uptime.TotalHours}h {s.Uptime.Minutes}m",
                };
                ToolTipService.SetInitialShowDelay(hit, 0);
                ToolTipService.SetBetweenShowDelay(hit, 0);
                if (mark != null)
                {
                    hit.MouseEnter += (_, _) => mark.Fill = Res("ThemeText");
                    hit.MouseLeave += (_, _) => mark.Fill = fill;
                }
                Put(hit, left + slot * i, 0);
            }

            var last = Txt(streams[^1].Live && !spotlight ? "now" : streams[^1].Stats.Started.ToString("MMM d"), 10, "ThemeTextFaint");
            last.Width = 60; last.TextAlignment = TextAlignment.Right;
            Put(last, left + w - 60, h + 3);
            if (values.Count > 1) Put(Txt(streams[0].Stats.Started.ToString("MMM d"), 10, "ThemeTextFaint"), left, h + 3);
        }
    }
}
