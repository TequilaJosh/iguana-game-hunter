using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// The stats from stream to stream: one small bar chart per number, a bar per stream. Each has
    /// a scale of its own (messages run to the hundreds where subs run to the tens).
    /// </summary>
    public partial class StreamHistoryWindow : Window
    {
        private static readonly int[] Ranges = { 10, 25, 50, StreamStatsService.Kept };
        private List<(StreamStatsService.Snapshot Stats, bool Live)> _streams = new();

        public StreamHistoryWindow()
        {
            InitializeComponent();
            RangeBox.ItemsSource = Ranges.Select(r => r == StreamStatsService.Kept ? "All streams" : $"Last {r} streams").ToList();
            RangeBox.SelectedIndex = 1;
            SampleChk.IsChecked = StreamHistory.SampleMode;
            RangeBox.SelectionChanged += (_, _) => Reload();
            SampleChk.Click += (_, _) => { StreamHistory.SampleMode = SampleChk.IsChecked == true; Reload(); };
            // The sample streams are only for looking at: closing the graphs puts the real ones back.
            Closed += (_, _) => StreamHistory.SampleMode = false;
            Reload();
        }

        private void Reload()
        {
            _streams = StreamHistory.Streams(Ranges[Math.Max(0, RangeBox.SelectedIndex)], StreamHistory.SampleMode);
            bool any = _streams.Count > 0;
            EmptyNote.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            Charts.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            Charts.Children.Clear();
            if (!any) return;
            foreach (var m in StreamHistory.Metrics) Charts.Children.Add(StreamChart.Card(m, _streams));
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

        private void CopyUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = $"http://localhost:{OverlayServer.Port}/history" + (StreamHistory.SampleMode ? "?sample=1" : "");
            try { Clipboard.SetText(url); HistoryStatus.Text = "Copied " + url; }
            catch { HistoryStatus.Text = "Couldn't reach the clipboard, try again."; }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
