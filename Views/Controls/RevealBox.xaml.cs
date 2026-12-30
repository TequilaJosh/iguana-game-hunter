using System.Windows;
using System.Windows.Controls;

namespace GameTracker.Views.Controls
{
    /// <summary>
    /// A masked text field for a secret (session ID, token, API key): shows dots by default,
    /// with an 👁 toggle to reveal it. Bind or read <see cref="Password"/>.
    /// </summary>
    public partial class RevealBox : UserControl
    {
        private bool _sync;

        public RevealBox() => InitializeComponent();

        public static readonly DependencyProperty PasswordProperty =
            DependencyProperty.Register(nameof(Password), typeof(string), typeof(RevealBox),
                new FrameworkPropertyMetadata(string.Empty,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

        /// <summary>The field's value (the secret). Two-way bindable.</summary>
        public string Password
        {
            get => (string)GetValue(PasswordProperty);
            set => SetValue(PasswordProperty, value);
        }

        private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (RevealBox)d;
            if (c._sync) return;
            c._sync = true;
            var v = (string)(e.NewValue ?? string.Empty);
            if (c.Pwd.Password != v) c.Pwd.Password = v;
            if (c.Txt.Text != v) c.Txt.Text = v;
            c._sync = false;
        }

        private void Pwd_Changed(object sender, RoutedEventArgs e)
        {
            if (_sync) return;
            _sync = true;
            Txt.Text = Pwd.Password;
            Password = Pwd.Password;
            _sync = false;
        }

        private void Txt_Changed(object sender, TextChangedEventArgs e)
        {
            if (_sync) return;
            _sync = true;
            Pwd.Password = Txt.Text;
            Password = Txt.Text;
            _sync = false;
        }

        private void Eye_Toggled(object sender, RoutedEventArgs e)
        {
            bool show = EyeBtn.IsChecked == true;
            Txt.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Pwd.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            EyeBtn.ToolTip = show ? "Hide" : "Show";
        }
    }
}
