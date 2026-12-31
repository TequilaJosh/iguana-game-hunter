using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Twitch sign-in with a code (OAuth Device Code Flow: no secret, no redirect). The app shows
    /// a code, the streamer approves it on twitch.tv, and we get a token that can make clips, read
    /// and send chat, and see who follows. An older sign-in can do less: see CanChat and CanSeeFollows. It's kept
    /// encrypted for this Windows user in its own file, which backups (*.json) leave out.
    /// </summary>
    public static class TwitchAuthService
    {
        public const string ClientId = "whplynisyf55oo3cup0zxvlaiowdf0";   // public, not a secret
        public const string ClipScope = "clips:edit";
        private const string FollowScope = "moderator:read:followers";
        private const string AllScopes = ClipScope + " chat:read chat:edit " + FollowScope;
        private const string DeviceUrl = "https://id.twitch.tv/oauth2/device";
        private const string TokenUrl = "https://id.twitch.tv/oauth2/token";
        private const string ValidateUrl = "https://id.twitch.tv/oauth2/validate";
        private const string RevokeUrl = "https://id.twitch.tv/oauth2/revoke";

        internal static HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };   // replaced in tests
        internal static string SignInFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LazerGuanas Game Hunter", "twitch-signin.dat");

        public sealed class SignIn
        {
            public string Login = "";
            public string UserId = "";
            public string AccessToken = "";
            public string RefreshToken = "";
            public List<string> Scopes = new();
            public DateTime ExpiresUtc;
            public bool Lapsed;          // Twitch no longer accepts it: sign in again
            [JsonIgnore] public bool CanClip => Scopes.Contains(ClipScope);
            [JsonIgnore] public bool CanChat => Scopes.Contains("chat:read") && Scopes.Contains("chat:edit");
            [JsonIgnore] public bool CanSeeFollows => Scopes.Contains(FollowScope);
        }

        public sealed class DeviceCode
        {
            public string DeviceCodeValue = "";
            public string UserCode = "";
            public string VerificationUri = "";
            public int Interval = 5;
            public int ExpiresIn = 1800;
        }

        /// <summary>The page to approve the code on. Only ever a Twitch page, whatever came back.</summary>
        public static string PageFor(DeviceCode? dc) =>
            Uri.TryCreate(dc?.VerificationUri, UriKind.Absolute, out var u) && u.Scheme == "https"
            && (u.Host == "twitch.tv" || u.Host.EndsWith(".twitch.tv", StringComparison.Ordinal)) ? u.AbsoluteUri : "https://www.twitch.tv/activate";

        /// <summary>Raised (on any thread) when the sign-in is added, removed or lapses.</summary>
        public static event Action? Changed;

        private static readonly SemaphoreSlim OneAtATime = new(1, 1);   // a refresh token only works once
        private static readonly object Gate = new();
        private static SignIn? _current;
        private static bool _loaded;

        /// <summary>Who's signed in, or null.</summary>
        public static SignIn? Current
        {
            get
            {
                lock (Gate)
                {
                    if (!_loaded) { _current = Load(); _loaded = true; }
                    return _current;
                }
            }
        }

        /// <summary>Someone logged in before, but it can't see follows (an older log in, or one that ran out).</summary>
        public static bool NeedsNewLogin => Current is { } s && (s.Lapsed || !s.CanSeeFollows);

        /// <summary>Start signing in. The code and page to show the streamer, or null if Twitch can't be reached.</summary>
        public static async Task<DeviceCode?> BeginAsync()
        {
            try
            {
                using var resp = await Http.PostAsync(DeviceUrl, Form(("client_id", ClientId), ("scopes", AllScopes))).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var json = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var dc = new DeviceCode
                {
                    DeviceCodeValue = (string?)json["device_code"] ?? "",
                    UserCode = (string?)json["user_code"] ?? "",
                    VerificationUri = (string?)json["verification_uri"] ?? "https://www.twitch.tv/activate",
                    Interval = (int?)json["interval"] ?? 5,
                    ExpiresIn = (int?)json["expires_in"] ?? 1800,
                };
                return dc.DeviceCodeValue.Length > 0 && dc.UserCode.Length > 0 ? dc : null;
            }
            catch { return null; }
        }

        /// <summary>Wait until the streamer approves the code. Success saves the sign-in; otherwise says why not.</summary>
        public static async Task<(bool ok, string message)> CompleteAsync(DeviceCode dc, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(dc.ExpiresIn);
            int interval = Math.Max(1, dc.Interval);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
                    using var resp = await Http.PostAsync(TokenUrl, Form(
                        ("client_id", ClientId), ("scopes", AllScopes), ("device_code", dc.DeviceCodeValue),
                        ("grant_type", "urn:ietf:params:oauth:grant-type:device_code")), ct).ConfigureAwait(false);
                    var json = JObject.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    if (resp.IsSuccessStatusCode)
                    {
                        var token = (string?)json["access_token"] ?? "";
                        var who = await ValidateAsync(token, ct).ConfigureAwait(false);
                        if (who == null) return (false, "Twitch approved it, but the sign-in couldn't be checked. Try again.");
                        ct.ThrowIfCancellationRequested();
                        Store(new SignIn
                        {
                            Login = who.Value.login, UserId = who.Value.userId, Scopes = who.Value.scopes,
                            AccessToken = token, RefreshToken = (string?)json["refresh_token"] ?? "",
                            ExpiresUtc = Expiry(json),
                        });
                        return (true, who.Value.login);
                    }
                    var msg = ((string?)json["message"] ?? "").ToLowerInvariant();
                    if (msg.Contains("slow_down")) interval += 3;
                    else if (msg.Contains("denied")) return (false, "Twitch says the request was turned down.");
                    else if (msg.Contains("expired") || msg.Contains("invalid device code"))
                        return (false, "That code ran out. Try again for a new one.");
                    // anything else (authorization_pending): keep waiting
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (false, "Cancelled."); }
                catch { /* a network hiccup: keep waiting */ }
            }
            return (false, "That code ran out. Try again for a new one.");
        }

        public enum TokenState { Ok, NotSignedIn, Lapsed, Unreachable }

        /// <summary>
        /// A token to use now, renewed first if it's about to run out (or <paramref name="rejected"/>:
        /// the one Twitch just turned down).
        /// </summary>
        public static async Task<(TokenState state, SignIn? signIn)> GetTokenAsync(string? rejected = null)
        {
            await OneAtATime.WaitAsync().ConfigureAwait(false);
            try
            {
                var s = Current;
                if (s == null) return (TokenState.NotSignedIn, null);
                if (s.Lapsed) return (TokenState.Lapsed, s);
                if (s.AccessToken != rejected && DateTime.UtcNow < s.ExpiresUtc - TimeSpan.FromMinutes(5)) return (TokenState.Ok, s);
                if (s.RefreshToken.Length == 0) return (Lapse(s), s);

                try
                {
                    using var resp = await Http.PostAsync(TokenUrl, Form(
                        ("client_id", ClientId), ("grant_type", "refresh_token"), ("refresh_token", s.RefreshToken))).ConfigureAwait(false);
                    if ((int)resp.StatusCode is 400 or 401) return (Lapse(s), s);
                    if (!resp.IsSuccessStatusCode) return (TokenState.Unreachable, s);
                    var json = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    var fresh = new SignIn
                    {
                        Login = s.Login, UserId = s.UserId,
                        AccessToken = (string?)json["access_token"] ?? "",
                        RefreshToken = (string?)json["refresh_token"] ?? s.RefreshToken,
                        Scopes = (json["scope"] as JArray)?.Select(x => (string?)x ?? "").ToList() ?? s.Scopes,
                        ExpiresUtc = Expiry(json),
                    };
                    if (fresh.AccessToken.Length == 0) return (TokenState.Unreachable, s);
                    // Signed out, or in as someone else, while we waited: that stands.
                    lock (Gate) if (!ReferenceEquals(_current, s)) return _current == null ? (TokenState.NotSignedIn, null) : (TokenState.Ok, _current);
                    Store(fresh, announce: false);
                    return (TokenState.Ok, fresh);
                }
                catch { return (TokenState.Unreachable, s); }
            }
            finally { OneAtATime.Release(); }
        }

        /// <summary>
        /// Check the sign-in with Twitch (it asks apps to, at start and hourly), so one that has
        /// died is noticed before the streamer needs a clip.
        /// </summary>
        public static async Task CheckAsync()
        {
            var (state, s) = await GetTokenAsync().ConfigureAwait(false);
            if (state != TokenState.Ok || s == null) return;
            try
            {
                if (await ValidateStatusAsync(s.AccessToken).ConfigureAwait(false) == 401)
                    await GetTokenAsync(rejected: s.AccessToken).ConfigureAwait(false);
            }
            catch { /* offline: nothing learned */ }
        }

        public static async Task SignOutAsync()
        {
            var s = Current;
            Store(null);
            if (s == null || s.AccessToken.Length == 0) return;
            try { using var _ = await Http.PostAsync(RevokeUrl, Form(("client_id", ClientId), ("token", s.AccessToken))).ConfigureAwait(false); }
            catch { /* already forgotten here; it runs out on its own */ }
        }

        private static async Task<int> ValidateStatusAsync(string token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ValidateUrl);
            req.Headers.TryAddWithoutValidation("Authorization", "OAuth " + token);
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            return (int)resp.StatusCode;
        }

        private static async Task<(string login, string userId, List<string> scopes)?> ValidateAsync(string token, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ValidateUrl);
            req.Headers.TryAddWithoutValidation("Authorization", "OAuth " + token);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = JObject.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var login = (string?)json["login"] ?? ""; var id = (string?)json["user_id"] ?? "";
            var scopes = (json["scopes"] as JArray)?.Select(x => (string?)x ?? "").ToList() ?? new List<string>();
            return login.Length > 0 && id.Length > 0 ? (login, id, scopes) : null;
        }

        private static DateTime Expiry(JObject json) => DateTime.UtcNow.AddSeconds((int?)json["expires_in"] ?? 3600);

        private static FormUrlEncodedContent Form(params (string k, string v)[] fields) =>
            new(fields.Select(f => new KeyValuePair<string, string>(f.k, f.v)));

        private static TokenState Lapse(SignIn s)
        {
            lock (Gate) if (!ReferenceEquals(_current, s)) return _current == null ? TokenState.NotSignedIn : TokenState.Unreachable;
            Store(new SignIn { Login = s.Login, UserId = s.UserId, Lapsed = true });
            return TokenState.Lapsed;
        }

        // ---- on disk ----

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GameHunter.Twitch");

        private static SignIn? Load()
        {
            try
            {
                if (!File.Exists(SignInFile)) return null;
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(SignInFile), Entropy, DataProtectionScope.CurrentUser);
                var s = JsonConvert.DeserializeObject<SignIn>(Encoding.UTF8.GetString(plain));
                return s != null && s.Login.Length > 0 ? s : null;
            }
            catch { return null; }   // damaged, or copied from another PC: just sign in again
        }

        private static void Store(SignIn? s, bool announce = true)
        {
            lock (Gate)
            {
                _current = s;
                _loaded = true;
                try
                {
                    if (s == null) File.Delete(SignInFile);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(SignInFile)!);
                        File.WriteAllBytes(SignInFile, ProtectedData.Protect(
                            Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(s)), Entropy, DataProtectionScope.CurrentUser));
                    }
                }
                catch { /* works until the app closes */ }
            }
            if (announce) Changed?.Invoke();
        }

        internal static void ForgetForTests() { lock (Gate) { _current = null; _loaded = false; } }
    }
}
