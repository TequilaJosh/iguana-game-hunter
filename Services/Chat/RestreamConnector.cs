using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using GameTracker.Models;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads Restream's unified chat over its WebSocket. Needs an OAuth access token
    /// (from a registered Restream app). Read-only.
    /// </summary>
    public sealed class RestreamConnector : IChatConnector
    {
        public string Name => "Restream";
        public bool IsConnected { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private CancellationTokenSource? _cts;
        private string _token = string.Empty;
        private volatile bool _want;

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();
            _token = (input ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(_token)) { StatusChanged?.Invoke("Paste your access token"); return; }
            _want = true;
            _cts = new CancellationTokenSource();
            _ = RunLoop(_cts.Token);
        }

        private async Task RunLoop(CancellationToken ct)
        {
            while (_want && !ct.IsCancellationRequested)
            {
                ClientWebSocket? ws = null;
                try
                {
                    ws = new ClientWebSocket();
                    Say(ct, "Connecting…");
                    await ws.ConnectAsync(
                        new Uri($"wss://chat.api.restream.io/ws?accessToken={Uri.EscapeDataString(_token)}"), ct);

                    if (ct.IsCancellationRequested) break;
                    IsConnected = true;
                    Say(ct, "Connected");

                    var buffer = new byte[16384];
                    var text = new Utf8Text();
                    while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        var result = await ws.ReceiveAsync(buffer, ct);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        text.Add(buffer, result.Count, result.EndOfMessage);
                        if (result.EndOfMessage) Handle(text.Take());
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Say(ct, "Error: " + ex.Message); }
                finally
                {
                    if (Current(ct)) IsConnected = false;
                    try { ws?.Dispose(); } catch { }
                }

                if (_want && !ct.IsCancellationRequested)
                {
                    Say(ct, "Reconnecting…");
                    try { await Task.Delay(2000, ct); } catch { }
                }
            }
            Say(ct, "Disconnected");
        }

        // Connecting again starts a new loop while the old one is still winding down. Only the
        // newest may say what state the connection is in, or the old one's goodbye shows a live
        // connection as "Disconnected".
        private bool Current(CancellationToken ct) => _cts is { } c && c.Token == ct;
        private void Say(CancellationToken ct, string status) { if (Current(ct)) StatusChanged?.Invoke(status); }

        private void Handle(string text)
        {
            try
            {
                var o = JObject.Parse(text);
                if ((string?)o["action"] != "event") return; // skip heartbeats/connection info

                var ep = o["payload"]?["eventPayload"];
                var author = ep?["author"];
                string user = ChatText.Plain((string?)author?["displayName"]
                              ?? (string?)author?["name"]);
                var segments = ChatText.Parse((string?)ep?["text"]);
                if (segments.Count == 0) return;

                int sourceId = (int?)o["payload"]?["eventSourceId"] ?? 0;
                MessageReceived?.Invoke(new ChatMessage
                {
                    Platform = MapSource(sourceId),
                    User = user,
                    Segments = segments,
                    AvatarUrl = (string?)author?["avatar"] ?? (string?)author?["profileImageUrl"]
                                ?? (string?)author?["photoUrl"] ?? string.Empty,
                });
            }
            catch { }
        }

        // Best-effort Restream event-source IDs → platform name (falls back to "restream").
        private static string MapSource(int id) => id switch
        {
            2 => "twitch",
            5 => "facebook",
            13 => "youtube",
            28 => "tiktok",
            _ => "restream",
        };

        public Task DisconnectAsync()
        {
            _want = false;
            try { _cts?.Cancel(); } catch { }
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
