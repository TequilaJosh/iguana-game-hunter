using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// YouTube sign-in through the browser (OAuth for desktop apps: loopback + PKCE), to find the
    /// streamer's own live chat and post to it. What's kept is encrypted for this Windows user in
    /// its own file, which backups (*.json) leave out. Reading chat doesn't use up any of
    /// YouTube's daily API allowance; sending does (it's shared by everyone using the app).
    /// </summary>
    public static class YouTubeAuthService
    {
        public const string ClientId = "551715649269-nnl5f4p4s5opatri2eh1jk9119f0m8h5.apps.googleusercontent.com";   // public, not a secret
        private const string Scope = "https://www.googleapis.com/auth/youtube.force-ssl";
        private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
        private const string TokenUrl = "https://oauth2.googleapis.com/token";
        private const string ApiBase = "https://www.googleapis.com/youtube/v3";

        internal static HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };   // replaced in tests
        internal static Func<string, bool> OpenBrowser = url =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); return true; }
            catch { return false; }
        };
        internal static string SignInFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LazerGuanas Game Hunter", "youtube-signin.dat");

        public sealed class SignIn
        {
            public string ChannelId = "";
            public string Title = "";
            public string RefreshToken = "";
            public bool Lapsed;          // Google no longer accepts it: sign in again
        }

        /// <summary>Raised (on any thread) when the sign-in is added, removed or lapses.</summary>
        public static event Action? Changed;

        /// <summary>False in a build made without the key file.</summary>
        public static bool Available => ChatKeys.YouTubeClientSecret.Length > 0;

        private static readonly object Gate = new();
        private static SignIn? _current;
        private static bool _loaded;
        private static string _accessToken = "";
        private static DateTime _accessExpiry = DateTime.MinValue;
        private static string _liveChatId = "";
        private static DateTime _liveChatIdAt = DateTime.MinValue;

        /// <summary>Who's signed in, or null.</summary>
        public static SignIn? Current
        {
            get { lock (Gate) { if (!_loaded) { _current = Load(); _loaded = true; } return _current; } }
        }

        public static bool CanSend => Current is { Lapsed: false };

        /// <summary>Sign in through the browser. Success saves the sign-in; otherwise says why not.</summary>
        public static async Task<(bool ok, string message)> LoginAsync(CancellationToken ct)
        {
            if (!Available) return (false, "This build doesn't have YouTube sign-in.");
            TcpListener? listener = null;
            try
            {
                // Google sends the browser back to a free port on this PC.
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
                string verifier = RandomUrl(64), state = RandomUrl(32);

                var authUrl = AuthUrl +
                    "?client_id=" + Uri.EscapeDataString(ClientId) +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                    "&response_type=code" +
                    "&scope=" + Uri.EscapeDataString(Scope) +
                    "&state=" + Uri.EscapeDataString(state) +
                    "&code_challenge=" + B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) +
                    "&code_challenge_method=S256" +
                    "&access_type=offline&prompt=" + Uri.EscapeDataString("select_account consent");
                if (!OpenBrowser(authUrl)) return (false, "Couldn't open the browser.");

                var (code, problem) = await WaitForCodeAsync(listener, state, ct).ConfigureAwait(false);
                if (code == null) return (false, problem);

                using var resp = await Http.PostAsync(TokenUrl, Form(
                    ("client_id", ClientId), ("client_secret", ChatKeys.YouTubeClientSecret), ("code", code),
                    ("code_verifier", verifier), ("grant_type", "authorization_code"), ("redirect_uri", redirect)), ct).ConfigureAwait(false);
                var json = JObject.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (!resp.IsSuccessStatusCode) return (false, "Google turned it down: " + ((string?)json["error_description"] ?? (string?)json["error"]));

                var access = (string?)json["access_token"] ?? "";
                var refresh = (string?)json["refresh_token"] ?? "";
                if (access.Length == 0 || refresh.Length == 0) return (false, "Google didn't send a sign-in back. Try again.");
                // Google lets people untick a permission on its page.
                if ((string?)json["scope"] is { } got && !got.Contains(Scope, StringComparison.Ordinal))
                    return (false, "The YouTube permission wasn't ticked. Try again and tick it.");

                using var req = new HttpRequestMessage(HttpMethod.Get, ApiBase + "/channels?part=id,snippet&mine=true");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + access);
                using var chan = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (!chan.IsSuccessStatusCode) return (false, Refusal((int)chan.StatusCode, await chan.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
                var item = (JObject.Parse(await chan.Content.ReadAsStringAsync(ct).ConfigureAwait(false))["items"] as JArray)?.First;
                var id = (string?)item?["id"] ?? "";
                if (id.Length == 0) return (false, "That Google account has no YouTube channel. Pick the one you stream on.");

                ct.ThrowIfCancellationRequested();
                lock (Gate) { CacheAccess(access, (int?)json["expires_in"] ?? 3600); _liveChatId = ""; }
                Store(new SignIn { ChannelId = id, Title = (string?)item?["snippet"]?["title"] ?? id, RefreshToken = refresh });
                return (true, "");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (false, "Cancelled."); }
            catch (Exception ex) { return (false, "Couldn't sign in: " + ex.Message); }
            finally { try { listener?.Stop(); } catch { } }
        }

        // Browsers open spare connections and ask for icons too: only a request that carries our own
        // state value is Google's answer.
        private static async Task<(string? code, string problem)> WaitForCodeAsync(TcpListener listener, string state, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var answer = new TaskCompletionSource<(string?, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var onTimeout = timeout.Token.Register(() => answer.TrySetResult((null, ct.IsCancellationRequested ? "Cancelled." : "Nobody finished signing in. Try again.")));
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!answer.Task.IsCompleted)
                    {
                        var client = await listener.AcceptTcpClientAsync(timeout.Token).ConfigureAwait(false);
                        _ = Task.Run(async () =>
                        {
                            try { using (client) if (await AnswerAsync(client, state, timeout.Token).ConfigureAwait(false) is { } a) answer.TrySetResult(a); }
                            catch { /* a connection that said nothing */ }
                        });
                    }
                }
                catch { /* stopped */ }
            });
            return await answer.Task.ConfigureAwait(false);
        }

        private static async Task<(string?, string)?> AnswerAsync(TcpClient client, string state, CancellationToken ct)
        {
            using var stream = client.GetStream();
            var buf = new byte[8192];
            int n = 0;
            while (n < buf.Length)
            {
                int got = await stream.ReadAsync(buf.AsMemory(n), ct).ConfigureAwait(false);
                if (got == 0) break;
                n += got;
                if (Array.IndexOf(buf, (byte)'\n', 0, n) >= 0) break;   // the first line has it all
            }
            var parts = Encoding.ASCII.GetString(buf, 0, n).Split('\n')[0].Split(' ');
            var q = new Dictionary<string, string>();
            if (parts.Length > 1 && parts[1].IndexOf('?') is var at and >= 0)
                foreach (var kv in parts[1][(at + 1)..].Split('&'))
                {
                    int eq = kv.IndexOf('=');
                    if (eq > 0) q[kv[..eq]] = Uri.UnescapeDataString(kv[(eq + 1)..].Replace('+', ' '));
                }
            bool ours = q.TryGetValue("state", out var s) && s == state;
            q.TryGetValue("code", out var code);

            string body = !ours ? "" :
                "<html><head><title>Game Hunter</title></head><body style='font-family:sans-serif;background:#0d140b;color:#dfe8d6;text-align:center;padding-top:60px'>" +
                (code != null ? "<h2>&#10003; Game Hunter has your answer.</h2><p>You can close this tab.</p>"
                              : "<h2>Not signed in.</h2><p>You can close this tab and try again.</p>") + "</body></html>";
            var bytes = Encoding.UTF8.GetBytes((ours ? "HTTP/1.1 200 OK" : "HTTP/1.1 404 Not Found") +
                "\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            if (!ours) return null;
            return code != null ? (code, "") : (null, "Google says it wasn't approved.");
        }

        /// <summary>A valid access token (renewed as needed), or null: not signed in, or Google can't be reached.</summary>
        private static async Task<string?> GetTokenAsync()
        {
            var s = Current;
            if (s == null || s.Lapsed) return null;
            lock (Gate) if (_accessToken.Length > 0 && DateTime.UtcNow < _accessExpiry) return _accessToken;
            try
            {
                using var resp = await Http.PostAsync(TokenUrl, Form(
                    ("client_id", ClientId), ("client_secret", ChatKeys.YouTubeClientSecret),
                    ("refresh_token", s.RefreshToken), ("grant_type", "refresh_token"))).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    // Only this means the sign-in itself is dead; anything else may pass.
                    if (text.Contains("invalid_grant", StringComparison.Ordinal) && ReferenceEquals(Current, s))
                        Store(new SignIn { ChannelId = s.ChannelId, Title = s.Title, Lapsed = true });
                    return null;
                }
                var json = JObject.Parse(text);
                lock (Gate)
                {
                    if (!ReferenceEquals(_current, s)) return null;   // signed out while we waited
                    CacheAccess((string?)json["access_token"] ?? "", (int?)json["expires_in"] ?? 3600);
                    return _accessToken.Length > 0 ? _accessToken : null;
                }
            }
            catch { return null; }
        }

        /// <summary>Post to the streamer's live chat. When it can't, says why.</summary>
        public static async Task<(bool ok, string message)> SendAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return (false, "nothing to send");
            if (text.Length > 200) return (false, "YouTube takes 200 characters at most");
            var token = await GetTokenAsync().ConfigureAwait(false);
            if (token == null) return (false, Current is { Lapsed: false } ? "couldn't reach Google" : "sign in again");
            try
            {
                var (chat, problem) = await GetLiveChatIdAsync(token).ConfigureAwait(false);
                if (chat.Length == 0) return (false, problem);
                using var req = new HttpRequestMessage(HttpMethod.Post, ApiBase + "/liveChat/messages?part=snippet");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Content = new StringContent(new JObject
                {
                    ["snippet"] = new JObject
                    {
                        ["liveChatId"] = chat,
                        ["type"] = "textMessageEvent",
                        ["textMessageDetails"] = new JObject { ["messageText"] = text },
                    },
                }.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode) return (true, "");
                lock (Gate) _liveChatId = "";   // it may have been the last stream's
                return (false, Refusal((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false)));
            }
            catch { return (false, "couldn't reach YouTube"); }
        }

        private static async Task<(string id, string problem)> GetLiveChatIdAsync(string token)
        {
            lock (Gate) if (_liveChatId.Length > 0 && DateTime.UtcNow - _liveChatIdAt < TimeSpan.FromMinutes(30)) return (_liveChatId, "");
            using var req = new HttpRequestMessage(HttpMethod.Get,
                ApiBase + "/liveBroadcasts?part=snippet&broadcastStatus=active&broadcastType=all");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return ("", Refusal((int)resp.StatusCode, text));
            var id = (string?)(JObject.Parse(text)["items"] as JArray)?.First?["snippet"]?["liveChatId"] ?? "";
            lock (Gate) { _liveChatId = id; _liveChatIdAt = DateTime.UtcNow; }
            return (id, id.Length > 0 ? "" : "you're not live on YouTube");
        }

        private static string Refusal(int code, string body) =>
            body.Contains("quota", StringComparison.OrdinalIgnoreCase) ? "the app's YouTube allowance for today is used up"
            : body.Contains("liveStreamingNotEnabled", StringComparison.Ordinal) ? "live streaming isn't switched on for that channel"
            : $"YouTube refused ({code})";

        /// <summary>
        /// Forget the sign-in on this PC. It isn't revoked at Google: that would sign the account out
        /// of every app sharing this client, Tequilas' Tavern included.
        /// </summary>
        public static void SignOut() => Store(null);

        private static void CacheAccess(string token, int expiresIn)
        {
            _accessToken = token;
            _accessExpiry = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn - 60));
        }

        private static FormUrlEncodedContent Form(params (string k, string v)[] fields) =>
            new(Array.ConvertAll(fields, f => new KeyValuePair<string, string>(f.k, f.v)));

        private static string RandomUrl(int len) => B64Url(RandomNumberGenerator.GetBytes(len));

        private static string B64Url(byte[] b) =>
            Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---- on disk ----

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GameHunter.YouTube");

        private static SignIn? Load()
        {
            try
            {
                if (!File.Exists(SignInFile)) return null;
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(SignInFile), Entropy, DataProtectionScope.CurrentUser);
                var s = JsonConvert.DeserializeObject<SignIn>(Encoding.UTF8.GetString(plain));
                return s != null && s.ChannelId.Length > 0 ? s : null;
            }
            catch { return null; }   // damaged, or copied from another PC: just sign in again
        }

        private static void Store(SignIn? s)
        {
            lock (Gate)
            {
                _current = s;
                _loaded = true;
                if (s == null || s.Lapsed) { _accessToken = ""; _liveChatId = ""; }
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
            Changed?.Invoke();
        }

        internal static void ForgetForTests() { lock (Gate) { _current = null; _loaded = false; _accessToken = ""; _liveChatId = ""; } }
    }
}
