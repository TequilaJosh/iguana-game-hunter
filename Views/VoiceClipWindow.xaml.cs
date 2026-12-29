using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GameTracker.Models;
using GameTracker.Services;
using GameTracker.Services.Chat;

namespace GameTracker.Views
{
    /// <summary>Set up the spoken "clip that" command: Twitch sign-in, phrase, mic, and a safe test.</summary>
    public partial class VoiceClipWindow : Window
    {
        private const string DefaultMic = "Windows default microphone";
        private const string Missing = " (not connected)";
        private const int HeardLines = 5;

        private readonly VoiceClipSettings _s = SettingsService.LoadVoiceClips();
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private readonly DispatcherTimer _strictSave = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private bool _ready, _testing, _closed;
        private CancellationTokenSource? _signingIn;
        private TwitchAuthService.DeviceCode? _code;

        public VoiceClipWindow()
        {
            InitializeComponent();
            EnabledCb.IsChecked = _s.Enabled;
            PhraseBox.Text = _s.Phrase;
            StrictSlider.Value = _s.Strictness;
            StrictText.Text = _s.Strictness + "%";
            CooldownBox.Text = _s.CooldownSeconds.ToString();
            SoundsCb.IsChecked = _s.Sounds;
            FillMics();
            ShowPhraseNote();
            ShowSignIn();
            ShowListening();
            ShowHeardHint();
            _ready = true;

            VoiceClipService.StateChanged += OnServiceNews;
            VoiceClipService.Said += OnSaid;
            VoiceClipService.TestHeard += OnTestHeard;
            TwitchAuthService.Changed += OnSignInChanged;
            _tick.Tick += (_, _) => Level.Value = _testing ? Math.Max(Math.Sqrt(VoiceClipService.TakePeak()), Level.Value * 0.8) : 0;
            _tick.Start();
            _strictSave.Tick += (_, _) => { _strictSave.Stop(); Save(); };
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            _tick.Stop();
            if (_strictSave.IsEnabled) { _strictSave.Stop(); Save(); }
            SavePhrase();
            SaveCooldown();
            _signingIn?.Cancel();
            VoiceClipService.StateChanged -= OnServiceNews;
            VoiceClipService.Said -= OnSaid;
            VoiceClipService.TestHeard -= OnTestHeard;
            TwitchAuthService.Changed -= OnSignInChanged;
            if (_testing) VoiceClipService.SetTesting(false);
            base.OnClosed(e);
        }

        private void Save()
        {
            SettingsService.SaveVoiceClips(_s);
            VoiceClipService.Apply(_s.Copy());
            ShowListening();
        }

        private void OnServiceNews() => Dispatcher.BeginInvoke(ShowListening);
        private void OnSaid(string news) => Dispatcher.BeginInvoke(ShowListening);
        private void OnSignInChanged() => Dispatcher.BeginInvoke(() => { ShowSignIn(); ShowListening(); });

        // ---- Twitch ----

        private void ShowSignIn()
        {
            var who = TwitchAuthService.Current;
            bool good = who is { Lapsed: false, CanClip: true };
            SignInText.Text = who == null ? "Not signed in."
                : good ? $"✔ Signed in as {who.Login}. Clips will be of this channel."
                : who.Lapsed ? $"⚠ Your sign-in as {who.Login} ran out. Sign in again."
                : $"⚠ Signed in as {who.Login}, but without permission to make clips. Sign in again.";
            SignInText.SetResourceReference(TextBlock.ForegroundProperty, good || who == null ? "ThemeText" : "ThemeAccent2");
            SignInBtn.Content = good ? "Sign out" : "Sign in";
            SignInBtn.IsEnabled = _signingIn == null;
        }

        private async void SignIn_Click(object sender, RoutedEventArgs e)
        {
            if (_signingIn != null) return;
            if (TwitchAuthService.Current is { Lapsed: false, CanClip: true }) { await TwitchAuthService.SignOutAsync(); return; }

            var cts = _signingIn = new CancellationTokenSource();
            SignInBtn.IsEnabled = false;
            SignInText.Text = "Asking Twitch for a code…";
            string? problem = null;
            _code = await TwitchAuthService.BeginAsync();
            if (_code == null) problem = "Couldn't reach Twitch. Check your internet connection and try again.";
            else if (!_closed)
            {
                CodeText.Text = _code.UserCode;
                CodePanel.Visibility = Visibility.Visible;
                SignInText.Text = "Waiting for you to approve it on Twitch…";
                var (ok, message) = await TwitchAuthService.CompleteAsync(_code, cts.Token);
                if (!ok && !cts.IsCancellationRequested) problem = message;
            }
            _signingIn = null;
            _code = null;
            cts.Dispose();
            if (_closed) return;
            CodePanel.Visibility = Visibility.Collapsed;
            ShowSignIn();
            ShowListening();
            if (problem != null) SignInText.Text = "⚠ " + problem;
        }

        private void OpenTwitch_Click(object sender, RoutedEventArgs e)
        {
            // Only ever a Twitch page, whatever came back.
            var url = Uri.TryCreate(_code?.VerificationUri, UriKind.Absolute, out var u) && u.Scheme == "https"
                      && (u.Host == "twitch.tv" || u.Host.EndsWith(".twitch.tv")) ? u.AbsoluteUri : "https://www.twitch.tv/activate";
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(CodeText.Text); } catch { /* clipboard busy: the code is on screen */ }
        }

        private void CancelSignIn_Click(object sender, RoutedEventArgs e) => _signingIn?.Cancel();

        // ---- the command ----

        private void ShowListening()
        {
            if (_closed) return;
            bool on = _s.Enabled || _testing;
            string text = !on ? "⚪ Off. The mic isn't being used."
                : VoiceClipService.State switch
                {
                    ListenState.Listening => $"🟢 Listening for \"{VoicePhrase.Clean(_s.Phrase)}\".",
                    ListenState.Off or ListenState.Starting => "Starting…",
                    _ => "⚠ " + VoiceClipService.StateDetail,
                };
            if (_s.Enabled && TwitchAuthService.Current is not { Lapsed: false, CanClip: true })
                text += " Sign in to Twitch above, or no clips can be made.";
            if (on && !_testing && VoiceClipService.LastNews.Length > 0) text += "\nLast: " + VoiceClipService.LastNews;
            ListenText.Text = text;
        }

        private void Enabled_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            _s.Enabled = EnabledCb.IsChecked == true;
            Save();
        }

        private void Phrase_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SavePhrase(); }
        private void Phrase_Done(object sender, RoutedEventArgs e) => SavePhrase();

        private void SavePhrase()
        {
            var phrase = VoicePhrase.Clean(PhraseBox.Text);
            if (phrase.Length == 0) phrase = VoiceClipSettings.DefaultPhrase;
            PhraseBox.Text = phrase;
            if (phrase == _s.Phrase) return;
            _s.Phrase = phrase;
            ShowPhraseNote();
            Save();
        }

        private void ShowPhraseNote() =>
            PhraseNote.Text = VoicePhrase.Words(_s.Phrase).Length < 2
                ? "⚠ One word is easy to say by accident. Two or three work much better."
                : "Say it on its own, or at the end of a sentence.";

        private void FillMics()
        {
            var names = VoiceMorphService.InputDevices();
            MicBox.Items.Clear();
            MicBox.Items.Add(DefaultMic);
            foreach (var n in names) MicBox.Items.Add(n);
            if (_s.InputDevice.Length > 0 && !names.Contains(_s.InputDevice)) MicBox.Items.Add(_s.InputDevice + Missing);
            MicBox.SelectedItem = _s.InputDevice.Length == 0 ? DefaultMic
                : names.Contains(_s.InputDevice) ? _s.InputDevice : _s.InputDevice + Missing;
        }

        // Opening the list looks again, so a mic plugged in just now is there.
        private void Mic_Opened(object? sender, EventArgs e) { _ready = false; FillMics(); _ready = true; }

        private void Mic_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || MicBox.SelectedItem is not string pick) return;
            var device = pick == DefaultMic ? string.Empty : pick.EndsWith(Missing) ? pick[..^Missing.Length] : pick;
            if (device == _s.InputDevice) return;
            _s.InputDevice = device;
            Save();
        }

        private void Strict_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready) return;
            _s.Strictness = (int)StrictSlider.Value;
            StrictText.Text = _s.Strictness + "%";
            _strictSave.Stop();
            _strictSave.Start();
        }

        private void Cooldown_Done(object sender, RoutedEventArgs e) => SaveCooldown();

        private void SaveCooldown()
        {
            int secs = int.TryParse(CooldownBox.Text.Trim(), out var n) ? Math.Clamp(n, 5, 300) : _s.CooldownSeconds;
            CooldownBox.Text = secs.ToString();
            if (secs == _s.CooldownSeconds) return;
            _s.CooldownSeconds = secs;
            Save();
        }

        private void Sounds_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            _s.Sounds = SoundsCb.IsChecked == true;
            Save();
        }

        // ---- the test ----

        private void Test_Click(object sender, RoutedEventArgs e)
        {
            SavePhrase();
            _testing = !_testing;
            TestBtn.Content = _testing ? "Stop test" : "Start test";
            VoiceClipService.SetTesting(_testing);
            if (_testing) ShowHeardHint();
            ShowListening();
        }

        private void ShowHeardHint()
        {
            HeardList.Children.Clear();
            AddHeard(_testing ? $"Say \"{_s.Phrase}\"…" : "What it hears shows up here.", "ThemeTextFaint");
        }

        private void OnTestHeard(string text, double confidence, bool match) => Dispatcher.BeginInvoke(() =>
        {
            if (!_testing) return;
            if (HeardList.Children.Count == 1 && (HeardList.Children[0] as FrameworkElement)?.Tag as string == "ThemeTextFaint")
                HeardList.Children.Clear();
            AddHeard($"{(match ? "✔ Would clip" : "✖ Ignored")}: \"{text}\" ({confidence:P0} sure)", match ? "ThemeAccent" : "ThemeTextDim");
            while (HeardList.Children.Count > HeardLines) HeardList.Children.RemoveAt(HeardLines);
        });

        private void AddHeard(string text, string brush)
        {
            var line = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2), Tag = brush };
            line.SetResourceReference(TextBlock.ForegroundProperty, brush);
            HeardList.Children.Insert(0, line);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
