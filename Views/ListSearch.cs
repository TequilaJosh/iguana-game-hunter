using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>
    /// A search box for a list: it narrows what's on screen as you type, best matches first. It
    /// only changes how the list is shown. The list behind it keeps every row in its own order,
    /// so saving a window with something typed here never loses the rows that are hidden.
    /// </summary>
    public sealed class ListSearch : DockPanel
    {
        private sealed class Source
        {
            public ListCollectionView View = null!;
            public Func<object, (IEnumerable<string?> Phrases, IEnumerable<string?> Others)> Fields = null!;
            public readonly Dictionary<object, int> Ranks = new(ReferenceEqualityComparer.Instance);
        }

        private readonly List<Source> _sources = new();
        private readonly TextBox _box = new() { FontSize = 12, Padding = new Thickness(6, 4, 24, 4), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _hint = new() { FontSize = 12, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 24, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _count = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _clear = new() { Text = "✕", FontSize = 12, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
                                                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                                                    Padding = new Thickness(6, 2, 8, 2), ToolTip = "Show everything again (Esc)" };

        /// <summary>What was typed changed, or the list was searched again.</summary>
        public event Action? Searched;

        public ListSearch()
        {
            _box.SetResourceReference(Control.BackgroundProperty, "ThemeSurface");
            _box.SetResourceReference(Control.ForegroundProperty, "ThemeText");
            _box.SetResourceReference(Control.BorderBrushProperty, "ThemeBorder");
            _box.SetResourceReference(TextBoxBase.CaretBrushProperty, "ThemeAccent");
            _hint.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextFaint");
            _count.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextFaint");
            _clear.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccent");
            _clear.MouseLeftButtonUp += (_, _) => { Clear(); _box.Focus(); };
            _box.TextChanged += (_, _) => Refresh();
            _box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || _box.Text.Length == 0) return;
                Clear();
                e.Handled = true;   // the first Esc only empties the box
            };
            Hint = "Search phrases…";
            SetDock(_count, Dock.Right);
            Children.Add(_count);
            Children.Add(new Grid { Children = { _box, _hint, _clear } });
        }

        /// <summary>The grey text in the empty box.</summary>
        public string Hint { get => _hint.Text; set { _hint.Text = "🔍  " + value; _box.ToolTip = value; } }

        /// <summary>What's typed.</summary>
        public string Text { get => _box.Text; set => _box.Text = value ?? string.Empty; }

        public bool Active => !SearchMatch.IsEmpty(_box.Text);

        public void Clear() => _box.Clear();

        /// <summary>
        /// Search this list too. <paramref name="fields"/> gives a row's phrases (they count first)
        /// and everything else worth finding it by.
        /// </summary>
        public void Attach<T>(ObservableCollection<T> list, Func<T, (IEnumerable<string?>, IEnumerable<string?>)> fields) where T : class
        {
            _sources.Add(new Source
            {
                View = (ListCollectionView)CollectionViewSource.GetDefaultView(list),
                Fields = o => fields((T)o),
            });
            Refresh();
        }

        /// <summary>The rows on screen, best match first (all of them while nothing is typed).</summary>
        public IEnumerable<T> Shown<T>() => _sources.SelectMany(s => s.View.Cast<object>()).OfType<T>();

        /// <summary>Search again: after typing, or once the list has been filled with something else.</summary>
        public void Refresh()
        {
            bool on = Active;
            _hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _clear.Visibility = _box.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            int shown = 0, all = 0;
            foreach (var s in _sources)
            {
                // Ranked once here, not as rows are edited: a row doesn't jump away while its phrase
                // is being changed. A row added since then has no rank yet, and shows.
                s.Ranks.Clear();
                if (on)
                    foreach (var row in s.View.SourceCollection)
                    {
                        var (phrases, others) = s.Fields(row);
                        s.Ranks[row] = SearchMatch.Rank(_box.Text, phrases, others);
                    }
                using (s.View.DeferRefresh())
                {
                    s.View.Filter = on ? o => !s.Ranks.TryGetValue(o, out var r) || r != SearchMatch.None : null;
                    s.View.CustomSort = on ? new ByRank(s) : null;
                }
                shown += s.View.Count;
                all += ((ICollection)s.View.SourceCollection).Count;
            }
            _count.Text = !on ? string.Empty : shown == 0 ? "nothing matches" : $"showing {shown} of {all}";
            Searched?.Invoke();
        }

        // Best match first; rows that match equally well stay in the list's own order.
        private sealed class ByRank : IComparer
        {
            private readonly Source _s;
            private readonly Dictionary<object, int> _at = new(ReferenceEqualityComparer.Instance);
            public ByRank(Source s)
            {
                _s = s;
                foreach (var row in s.View.SourceCollection) _at[row] = _at.Count;
            }
            private (int, int) Key(object? o) =>
                (o != null && _s.Ranks.TryGetValue(o, out var r) ? r : int.MaxValue, o != null && _at.TryGetValue(o, out var i) ? i : int.MaxValue);
            public int Compare(object? x, object? y) => Key(x).CompareTo(Key(y));
        }
    }
}
