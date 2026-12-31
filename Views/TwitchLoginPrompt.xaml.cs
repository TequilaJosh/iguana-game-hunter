using System;
using System.Windows;
using GameTracker.Services;
using GameTracker.Services.Chat;

namespace GameTracker.Views
{
    /// <summary>
    /// Asks a streamer whose Twitch log in is from before follow alerts to log in once more.
    /// It never names the account: this can come up while they're live.
    /// </summary>
    public partial class TwitchLoginPrompt : Window
    {
        public static bool IsNeeded => TwitchAuthService.NeedsNewLogin && !SettingsService.LoadChat().TwitchLoginPromptOff;

        /// <summary>"Log in now" was pressed.</summary>
        public event Action? LogIn;

        public TwitchLoginPrompt()
        {
            InitializeComponent();
            Why.Text = TwitchAuthService.Current is { Lapsed: true }
                ? "Your Twitch log in ran out, so Game Hunter can't send to your chat, make clips or see new follows. Logging in again brings all of it back."
                : "Game Hunter can now play your own sound or video when someone follows you on Twitch. Twitch asks for one more permission first, so you need to log in once more. Everything else keeps working until you do.";
            // Done from the Chat window or Voice Clips instead: nothing left to ask.
            TwitchAuthService.Changed += OnChanged;
            Closed += (_, _) => TwitchAuthService.Changed -= OnChanged;
        }

        private void OnChanged() => Dispatcher.BeginInvoke(() => { if (!TwitchAuthService.NeedsNewLogin) Close(); });

        private void LogIn_Click(object sender, RoutedEventArgs e)
        {
            Close();
            LogIn?.Invoke();
        }

        private void Later_Click(object sender, RoutedEventArgs e) => Close();

        private void Never_Click(object sender, RoutedEventArgs e)
        {
            var chat = SettingsService.LoadChat();
            chat.TwitchLoginPromptOff = true;
            SettingsService.SaveChat(chat);
            Close();
        }
    }
}
