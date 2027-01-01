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
    /// Kick log in through the browser (OAuth with PKCE), to read the streamer's own chat and
    /// events and to post to it. Kick asks for a client secret, which can't be kept in a program
    /// people download, so the log in code is traded for tokens by the relay (server/KickRelay),
    /// which also passes on what Kick sends. What's kept here is encrypted for this Windows user.
    /// </summary>
    public static class KickAuthService
    {
        /// <summary>The deployed relay, ending in /api/kick. Empty: this build has no Kick log in, and its row stays hidden.</summary>
        public const string RelayUrl = "https://tt-kick-relay-tequilajosh-gacph5hdb6fqc6ch.westus2-01.azurewebsites.net/api/kick";
        internal static string Relay = RelayUrl;      // replaced in tests

        private const string Source = "Kick";
        private const string Scopes = "user:read channel:read chat:write events:subscribe kicks:read";
        internal static string AuthUrl = "https://id.kick.com/oauth/authorize";
        internal static string ApiBase = "https://api.kick.com/public/v1";

        internal static HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        internal static Func<string, bool> OpenBrowser = url =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); return true; }
            catch { return false; }
        };
        internal static string SignInFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LazerGuanas Game Hunter", "kick-signin.dat");

        public sealed class SignIn
        {
            public string UserId = "";
            public string Name = "";
            public string RefreshToken = "";
            public bool Lapsed;          // Kick no longer accepts it: log in again
        }

        /// <summary>Raised (on any thread) when the log in is added, removed or lapses.</summary>
        public static event Action? Changed;

        public static bool Available => Relay.StartsWith("http", StringComparison.OrdinalIgnoreCase);

        private static readonly object Gate = new();
        private static readonly SemaphoreSlim Renewing = new(1, 1);
        private static SignIn? _current;
        private static bool _loaded;
        private static string _access = "";
        private static DateTime _accessUntil = DateTime.MinValue;

        /// <summary>Who's logged in, or null.</summary>
        public static SignIn? Current
        {
            get { lock (Gate) { if (!_loaded) { _current = Load(); _loaded = true; } return _current; } }
        }

        public static bool CanSend => Available && Current is { Lapsed: false };

        /// <summary>Log in through the browser. Success saves it; otherwise says why not.</summary>
        public static async Task<(bool ok, string message)> LoginAsync(CancellationToken ct)
        {
            if (!Available) return (false, "This build doesn't have Kick log in.");
            TcpListener? listener = null;
            try
            {
                using var cfgResp = await ConnectionLog.CallAsync(Source, "Log in: ask the relay", Relay + "/config",
                    () => Http.GetAsync(Relay + "/config", ct)).ConfigureAwait(false);
                var cfg = Parse(await cfgResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (!cfgResp.IsSuccessStatusCode) return (false, (string?)cfg?["error"] ?? "The Kick relay isn't answering.");
                string clientId = (string?)cfg?["clientId"] ?? "", redirect = (string?)cfg?["redirect"] ?? "";
                // Only ever sent back to this PC, whatever the relay says.
                if (clientId.Length == 0 || !Uri.TryCreate(redirect, UriKind.Absolute, out var back) || back.Host != "localhost")
                    return (false, "The Kick relay isn't set up right.");

                // Kick only sends the browser back to the exact address its app was set up with.
                listener = new TcpListener(IPAddress.Loopback, back.Port);
                try { listener.Start(); }
                catch (SocketException ex)
                {
                    ConnectionLog.Add(Source, "Log in: wait for the browser", ConnectionResult.Failure, "port " + back.Port, ex);
                    return (false, $"Another program is using port {back.Port}. If you're logging in to Kick in another app, finish that first.");
                }
                string verifier = RandomUrl(48), state = RandomUrl(32);
                var url = AuthUrl +
                    "?response_type=code" +
                    "&client_id=" + Uri.EscapeDataString(clientId) +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                    "&scope=" + Uri.EscapeDataString(Scopes) +
                    "&code_challenge=" + B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) +
                    "&code_challenge_method=S256" +
                    "&state=" + Uri.EscapeDataString(state);
                if (!OpenBrowser(url)) return (false, "Couldn't open the browser.");
                ConnectionLog.Add(Source, "Log in: wait for the browser", ConnectionResult.Attempt, redirect);

                var (code, problem) = await WaitForCodeAsync(listener, state, ct).ConfigureAwait(false);
                if (code == null)
                {
                    ConnectionLog.Add(Source, "Log in: wait for the browser", ConnectionResult.Failure, problem);
                    return (false, problem);
                }
                ConnectionLog.Add(Source, "Log in: the browser came back", ConnectionResult.Success, incoming: true);

                var (tokens, _, why) = await TradeAsync("Log in: trade the code", new JObject { ["code"] = code, ["verifier"] = verifier }, ct).ConfigureAwait(false);
                if (tokens == null) return (false, why);
                string access = (string?)tokens["access_token"] ?? "", refresh = (string?)tokens["refresh_token"] ?? "";
                if (refresh.Length == 0) return (false, "Kick didn't send a log in back. Try again.");
                var got = " " + ((string?)tokens["scope"] ?? Scopes).Replace(',', ' ') + " ";
                if (!got.Contains(" events:subscribe ", StringComparison.Ordinal))
                    return (false, "Kick didn't give permission to read your chat. Try again and allow everything.");

                using var req = new HttpRequestMessage(HttpMethod.Get, ApiBase + "/users");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + access);
                using var meResp = await ConnectionLog.CallAsync(Source, "Log in: whose it is", ApiBase + "/users", () => Http.SendAsync(req, ct)).ConfigureAwait(false);
                var me = (Parse(await meResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false))?["data"] as JArray)?.First;
                var id = (string?)me?["user_id"] ?? "";
                if (id.Length == 0) return (false, "Kick didn't say whose log in that is. Try again.");

                ct.ThrowIfCancellationRequested();
                lock (Gate) CacheAccess(access, tokens);
                Store(new SignIn { UserId = id, Name = (string?)me?["name"] ?? id, RefreshToken = refresh });
                return (true, "");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (false, "Cancelled."); }
            catch (Exception ex) { return (false, "Couldn't log in: " + ex.Message); }
            finally { try { listener?.Stop(); } catch { } }
        }

        private static async Task<(JObject? tokens, int status, string why)> TradeAsync(string what, JObject body, CancellationToken ct)
        {
            using var resp = await ConnectionLog.CallAsync(Source, what, Relay + "/token", () => Http.PostAsync(Relay + "/token",
                new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"), ct)).ConfigureAwait(false);
            var json = Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (resp.IsSuccessStatusCode && ((string?)json?["access_token"] ?? "").Length > 0) return (json, 200, "");
            return (null, (int)resp.StatusCode, (string?)json?["error"] ?? $"The Kick relay had a problem ({(int)resp.StatusCode}).");
        }

        // Browsers open spare connections and ask for icons too: only a request that carries our own
        // state value is Kick's answer.
        private static async Task<(string? code, string problem)> WaitForCodeAsync(TcpListener listener, string state, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var answer = new TaskCompletionSource<(string?, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var onTimeout = timeout.Token.Register(() => answer.TrySetResult((null, ct.IsCancellationRequested ? "Cancelled." : "Nobody finished logging in. Try again.")));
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
                              : "<h2>Not logged in.</h2><p>You can close this tab and try again.</p>") + "</body></html>";
            var bytes = Encoding.UTF8.GetBytes((ours ? "HTTP/1.1 200 OK" : "HTTP/1.1 404 Not Found") +
                "\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            if (!ours) return null;
            return code != null ? (code, "") : (null, "Kick says it wasn't approved.");
        }

        /// <summary>A valid access token (renewed as needed), or null: not logged in, or the relay can't be reached.</summary>
        /// <param name="refused">One Kick just turned down, so it isn't handed out again.</param>
        internal static async Task<string?> GetTokenAsync(string? refused = null)
        {
            if (!Available) return null;
            // Kick hands out a new refresh token each time and drops the old one: never two at once.
            await Renewing.WaitAsync().ConfigureAwait(false);
            try
            {
                var s = Current;
                if (s == null || s.Lapsed) return null;
                lock (Gate) if (_access.Length > 0 && _access != refused && DateTime.UtcNow < _accessUntil) return _access;
                var (tokens, status, _) = await TradeAsync("Renew the log in", new JObject { ["refresh"] = s.RefreshToken }, CancellationToken.None).ConfigureAwait(false);
                if (tokens == null)
                {
                    // Only this means the log in itself is dead; anything else may pass.
                    if (status == 401 && ReferenceEquals(Current, s))
                        Store(new SignIn { UserId = s.UserId, Name = s.Name, Lapsed = true });
                    return null;
                }
                lock (Gate)
                {
                    if (!ReferenceEquals(_current, s)) return null;   // logged out while we waited
                    CacheAccess((string?)tokens["access_token"] ?? "", tokens);
                    var next = (string?)tokens["refresh_token"] ?? "";
                    if (next.Length > 0 && next != s.RefreshToken) { s.RefreshToken = next; Save(s); }
                    return _access;
                }
            }
            catch { return null; }      // in the connection log
            finally { Renewing.Release(); }
        }

        /// <summary>The access token already in hand, without asking anyone. Null: none that's still good.</summary>
        internal static string? TokenInHand { get { lock (Gate) return _access.Length > 0 && DateTime.UtcNow < _accessUntil ? _access : null; } }

        /// <summary>Post to the streamer's own chat, as them. When it can't, says why.</summary>
        public static async Task<(bool ok, string message)> SendAsync(string text)
        {
            text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length == 0) return (false, "nothing to send");
            if (text.Length > 500) return (false, "Kick takes 500 characters at most");
            string? refused = null;
            for (int go = 0; go < 2; go++)
            {
                var token = await GetTokenAsync(refused).ConfigureAwait(false);
                if (token == null || Current is not { Lapsed: false } who) return (false, Current is { Lapsed: false } ? "couldn't reach the Kick relay" : "log in again");
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, ApiBase + "/chat");
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    req.Content = new StringContent(new JObject
                    {
                        ["type"] = "user", ["broadcaster_user_id"] = long.Parse(who.UserId), ["content"] = text,
                    }.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await ConnectionLog.CallAsync(Source, "Send a chat message", ApiBase + "/chat", () => Http.SendAsync(req)).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                        return (bool?)Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false))?["data"]?["is_sent"] == false
                            ? (false, "Kick didn't post it") : (true, "");
                    if (resp.StatusCode != HttpStatusCode.Unauthorized)
                        return (false, (int)resp.StatusCode == 429 ? "Kick says that's too many messages, wait a bit" : $"Kick refused ({(int)resp.StatusCode})");
                    refused = token;
                }
                catch { return (false, "couldn't reach Kick"); }
            }
            return (false, "log in again");
        }

        /// <summary>Forget the log in on this PC.</summary>
        public static void SignOut() => Store(null);

        private static void CacheAccess(string token, JObject tokens)
        {
            int secs = int.TryParse((string?)tokens["expires_in"], out var n) ? n : 3600;
            _access = token;
            _accessUntil = DateTime.UtcNow.AddSeconds(Math.Max(60, secs - 120));
        }

        internal static JObject? Parse(string text) { try { return JObject.Parse(text); } catch (JsonException) { return null; } }
        private static string RandomUrl(int len) => B64Url(RandomNumberGenerator.GetBytes(len));
        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---- on disk ----

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GameHunter.Kick");

        private static SignIn? Load()
        {
            try
            {
                if (!File.Exists(SignInFile)) return null;
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(SignInFile), Entropy, DataProtectionScope.CurrentUser);
                var s = JsonConvert.DeserializeObject<SignIn>(Encoding.UTF8.GetString(plain));
                return s != null && s.UserId.Length > 0 ? s : null;
            }
            catch { return null; }   // damaged, or copied from another PC: just log in again
        }

        private static void Save(SignIn? s)
        {
            try
            {
                if (s == null) { File.Delete(SignInFile); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(SignInFile)!);
                File.WriteAllBytes(SignInFile, ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(s)), Entropy, DataProtectionScope.CurrentUser));
            }
            catch { /* works until the app closes */ }
        }

        private static void Store(SignIn? s)
        {
            lock (Gate)
            {
                _current = s;
                _loaded = true;
                if (s == null || s.Lapsed) _access = "";
                Save(s);
            }
            Changed?.Invoke();
        }
    }
}
