using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using GameTracker.Models;
using GameTracker.Services;

namespace GameTracker.Views
{
    /// <summary>Set up chat-command → sound-file alerts. Persisted on Save.</summary>
    public partial class SoundAlertsWindow : Window
    {
        private const string DefaultOutputLabel = "Default (system output)";
        private readonly ObservableCollection<AlertItem> _items = new();
        private readonly SoundService _tester = new();

        /// <summary>The chosen alert output device ("" = system default).</summary>
        private string SelectedOutput()
        {
            var s = AlertOutput.SelectedItem as string;
            return string.IsNullOrEmpty(s) || s == DefaultOutputLabel ? string.Empty : s;
        }

        public SoundAlertsWindow()
        {
            InitializeComponent();
            Closed += (_, _) => _tester.Dispose();   // a test sound still playing stops with the window
            foreach (var a in SettingsService.LoadSoundAlerts())
                _items.Add(new AlertItem
                {
                    Command = a.Command,
                    FilePath = a.FilePath,
                    Volume = a.Volume,
                    MatchAnywhere = a.MatchAnywhere,
                    MorePhrases = a.MorePhrases.ToList(), MoreSounds = a.MoreSounds.ToList(), MediaInOrder = a.MediaInOrder,
                });
            AlertList.ItemsSource = _items;
            AlertSearch.Attach(_items, i => (RedeemMedia.All(i.Command, i.MorePhrases),
                RedeemMedia.All(i.FilePath, i.MoreSounds).Select(p => System.IO.Path.GetFileName(p))));
            GlobalAnywhereCb.IsChecked = SettingsService.LoadSoundAlertsMatchAnywhere();

            var device = SettingsService.LoadSoundAlertsOutputDevice();
            AlertOutput.Items.Add(DefaultOutputLabel);
            foreach (var d in SoundService.OutputDevices()) AlertOutput.Items.Add(d);
            AlertOutput.SelectedItem = !string.IsNullOrEmpty(device) && AlertOutput.Items.Contains(device)
                ? device : DefaultOutputLabel;
            _tester.OutputDevice = SelectedOutput();
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            AlertSearch.Clear();
            _items.Add(new AlertItem { Command = "!" });
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is AlertItem item)
                _items.Remove(item);
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not AlertItem item) return;
            var dlg = new OpenFileDialog
            {
                Title = "Choose a sound file",
                Filter =
                    "Audio files|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.alac;*.aif;*.aiff;*.mp2;*.mpa;*.adts;*.ac3;*.amr;*.3gp;*.opus;*.ogg" +
                    "|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) == true)
                item.FilePath = dlg.FileName;
        }

        /// <summary>Up to five phrases and sounds for this alert, and how to pick between the sounds.</summary>
        private void Media_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AlertItem item }) return;
            var dlg = new RedeemMediaWindow(item.Command,
                "Any of these plays it (up to 5). Several in one message still play it once. With ANY ticked they work anywhere in a message, no ! needed.",
                RedeemMedia.All(item.Command, item.MorePhrases), RedeemMedia.All(item.FilePath, item.MoreSounds),
                null, item.MediaInOrder, item.Volume) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            item.Command = dlg.Phrases[0];
            item.MorePhrases = dlg.Phrases.Skip(1).ToList();
            item.MoreSounds = dlg.Sounds.Skip(1).ToList();
            item.FilePath = dlg.Sounds.FirstOrDefault() ?? string.Empty;
            item.MediaInOrder = dlg.InOrder;
        }

        private void Test_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not AlertItem item) return;
            if (string.IsNullOrWhiteSpace(item.FilePath))
            {
                TestStatus.Text = "Pick a sound file first (Browse).";
                return;
            }
            var file = RedeemMedia.Pick("try:sound:" + item.Command, item.FilePath, item.MoreSounds, item.MediaInOrder);
            TestStatus.Text = "▶ Playing " + System.IO.Path.GetFileName(file);
            _tester.OutputDevice = SelectedOutput();   // test where the alert will actually play
            _tester.Play(file, item.Volume, msg => Dispatcher.Invoke(() => TestStatus.Text = msg));
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var list = _items
                .Where(i => !string.IsNullOrWhiteSpace(i.Command) && !string.IsNullOrWhiteSpace(i.FilePath))
                .Select(i => new SoundAlert
                {
                    Command = i.Command.Trim(),
                    FilePath = i.FilePath.Trim(),
                    Volume = i.Volume,
                    MatchAnywhere = i.MatchAnywhere,
                    MorePhrases = RedeemMedia.More(i.Command, i.MorePhrases),
                    MoreSounds = RedeemMedia.More(i.FilePath, i.MoreSounds),
                    MediaInOrder = i.MediaInOrder,
                })
                .ToList();
            SettingsService.SaveSoundAlerts(list);
            SettingsService.SaveSoundAlertsMatchAnywhere(GlobalAnywhereCb.IsChecked == true);
            SettingsService.SaveSoundAlertsOutputDevice(SelectedOutput());
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        public class AlertItem : INotifyPropertyChanged
        {
            private string _command = string.Empty;
            private string _filePath = string.Empty;
            private double _volume = 1.0;
            private bool _matchAnywhere;

            public string Command
            {
                get => _command;
                set { _command = value; OnChanged(nameof(Command)); OnChanged(nameof(CommandTip)); }
            }
            public string FilePath
            {
                get => _filePath;
                set { _filePath = value; OnChanged(nameof(FilePath)); OnChanged(nameof(FileText)); OnChanged(nameof(FileTip)); }
            }

            private System.Collections.Generic.List<string> _morePhrases = new(), _moreSounds = new();
            public System.Collections.Generic.List<string> MorePhrases { get => _morePhrases; set { _morePhrases = value; OnChanged(nameof(CommandTip)); } }
            public System.Collections.Generic.List<string> MoreSounds { get => _moreSounds; set { _moreSounds = value; OnChanged(nameof(FileText)); OnChanged(nameof(FileTip)); } }
            public bool MediaInOrder { get; set; }
            public string CommandTip => MorePhrases.Count > 0 ? "Also: " + string.Join(", ", MorePhrases) : "The chat command, e.g. !airhorn";
            public string FileText => MoreSounds.Count > 0 ? $"{System.IO.Path.GetFileName(_filePath)}  +{MoreSounds.Count} more" : _filePath;
            public string FileTip => string.Join("\n", RedeemMedia.All(_filePath, MoreSounds));
            public double Volume
            {
                get => _volume;
                set { _volume = value; OnChanged(nameof(Volume)); }
            }
            public bool MatchAnywhere
            {
                get => _matchAnywhere;
                set { _matchAnywhere = value; OnChanged(nameof(MatchAnywhere)); }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
}
