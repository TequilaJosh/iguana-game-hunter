using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GameTracker.Services;
using Microsoft.Win32;

namespace GameTracker.Views
{
    /// <summary>The connection log, updating as it's watched. Opened from Settings, Backup.</summary>
    public sealed class ConnectionLogWindow : Window
    {
        private static ConnectionLogWindow? _open;

        private readonly ObservableCollection<ConnectionEntry> _rows = new();
        private readonly ListBox _list = new();
        private readonly TextBox _detail = new();
        private readonly TextBlock _status = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ComboBox _filter = new() { Width = 110, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _follow = new() { Content = "Auto-scroll", IsChecked = true, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };

        private bool ErrorsOnly => _filter.SelectedIndex == 1;

        /// <summary>Opens it, or brings the open one forward.</summary>
        public static void Open(Window? owner)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new ConnectionLogWindow { Owner = owner };
            _open.Show();
        }

        private ConnectionLogWindow()
        {
            Title = "Connection log";
            Width = 860; Height = 520; MinWidth = 520; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "ThemeBg");
            SetResourceReference(ForegroundProperty, "ThemeText");

            var top = new WrapPanel { Margin = new Thickness(12, 10, 12, 8) };
            _filter.Items.Add("All"); _filter.Items.Add("Errors only");
            _filter.SelectedIndex = 0;
            _filter.SelectionChanged += (_, _) => Fill();
            _follow.SetResourceReference(ForegroundProperty, "ThemeText");
            _follow.Click += (_, _) => ToEnd();
            top.Children.Add(_filter);
            top.Children.Add(_follow);
            top.Children.Add(Button("Clear", () => { ConnectionLog.Clear(); Fill(); }));
            top.Children.Add(Button("Save to file…", Save));

            _list.ItemsSource = _rows;
            _list.BorderThickness = new Thickness(0);
            _list.FontFamily = new FontFamily("Consolas"); _list.FontSize = 12;
            _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _list.SetResourceReference(BackgroundProperty, "ThemeSurface");
            _list.SetResourceReference(ForegroundProperty, "ThemeText");
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.ItemTemplate = Row();
            _list.SelectionChanged += (_, _) => _detail.Text = (_list.SelectedItem as ConnectionEntry)?.ToString() ?? "";

            _detail.IsReadOnly = true;
            _detail.TextWrapping = TextWrapping.Wrap;
            _detail.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _detail.FontFamily = new FontFamily("Consolas"); _detail.FontSize = 12;
            _detail.BorderThickness = new Thickness(0); _detail.Padding = new Thickness(8);
            _detail.SetResourceReference(BackgroundProperty, "ThemeSurface");
            _detail.SetResourceReference(ForegroundProperty, "ThemeText");
            _status.SetResourceReference(ForegroundProperty, "ThemeTextFaint");
            _status.Margin = new Thickness(12, 6, 12, 8);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var split = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            int i = 0;
            foreach (UIElement e in new UIElement[] { top, _list, split, _detail, _status }) { Grid.SetRow(e, i++); grid.Children.Add(e); }
            Content = grid;

            Fill();
            ConnectionLog.Added += OnAdded;
            Closed += (_, _) => { ConnectionLog.Added -= OnAdded; _open = null; };
        }

        private static DataTemplate Row()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock), "line");
            text.SetBinding(TextBlock.TextProperty, new Binding(nameof(ConnectionEntry.Line)));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            var t = new DataTemplate(typeof(ConnectionEntry)) { VisualTree = text };
            void Paint(ConnectionResult r, string color)
            {
                var trig = new DataTrigger { Binding = new Binding(nameof(ConnectionEntry.Result)), Value = r };
                trig.Setters.Add(new Setter(TextBlock.ForegroundProperty, new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), "line"));
                t.Triggers.Add(trig);
            }
            Paint(ConnectionResult.Failure, "#E5534B");
            Paint(ConnectionResult.Success, "#4CAF50");
            return t;
        }

        private static Button Button(string text, Action go)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            b.SetResourceReference(BackgroundProperty, "ThemeAccentDeep");
            b.SetResourceReference(ForegroundProperty, "ThemeBg");
            b.Click += (_, _) => go();
            return b;
        }

        private void OnAdded(ConnectionEntry e) => Dispatcher.BeginInvoke(() =>
        {
            if (_open != this || (ErrorsOnly && !e.IsError)) return;
            _rows.Add(e);
            while (_rows.Count > ConnectionLog.Most) _rows.RemoveAt(0);
            Count();
            ToEnd();
        });

        private void Fill()
        {
            _rows.Clear();
            foreach (var e in ConnectionLog.All()) if (!ErrorsOnly || e.IsError) _rows.Add(e);
            _detail.Text = "";
            Count();
            ToEnd();
        }

        private void Count() => _status.Text = _rows.Count == 0
            ? (ErrorsOnly ? "No errors." : "Nothing yet. Connections show here as they happen.")
            : $"{_rows.Count} line(s). Click one for everything about it.";

        private void ToEnd()
        {
            if (_follow.IsChecked == true && _rows.Count > 0) _list.ScrollIntoView(_rows[^1]);
        }

        private void Save()
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save the connection log", Filter = "Text file|*.txt",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                FileName = $"connection-log-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, string.Join(Environment.NewLine, _rows.Select(r => r.ToString())) + Environment.NewLine, Encoding.UTF8);
                _status.Text = "Saved: " + dlg.FileName;
            }
            catch (Exception ex) { _status.Text = "Couldn't save: " + ex.Message; }
        }
    }
}
