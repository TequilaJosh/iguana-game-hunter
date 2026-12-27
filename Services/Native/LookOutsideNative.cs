using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Look Outside. It's an RPG Maker MZ game, so its effects live in a plugin inside the game
    /// (lookoutside/TavernControl.js) and nothing of its memory is touched from here. The plugin
    /// opens a named pipe while the game runs; commands go in as lines of JSON and the plugin
    /// answers each one, and says four times a second what is running.
    /// </summary>
    public sealed class LookOutsideNative : INativeGame
    {
        private const string PipeName = "TavernControl.LookOutside";
        private const int AnswerMs = 1000;

        public static readonly NativeGameKind Kind = new()
        {
            Title = "Look Outside",
            // Listing the pipes, not opening it: opening would use up the plugin's one connection.
            IsRunning = () => Directory.EnumerateFiles(@"\\.\pipe\", PipeName).Any(),
            Attach = Attach,
            AttachHint = "Close and start the game again and it's picked up by itself.",
        };

        private static (INativeGame? game, string why) Attach()
        {
            var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { pipe.Connect(500); }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return (null, "its Tavern Control plugin didn't answer");
            }
            return (new LookOutsideNative(pipe), string.Empty);
        }

        private readonly NamedPipeClientStream _pipe;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _asked = new();
        private volatile int[] _active = Array.Empty<int>();
        private volatile bool _playing, _gone;
        private bool _wasPlaying, _justLeft;
        private int _seq;

        private LookOutsideNative(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _ = Task.Run(Listen);
        }

        public string Title => "Look Outside";
        public string RomId => "lookoutside";
        public bool HasExited => _gone;

        public (bool playing, string status, string hint) Look()
        {
            bool playing = _playing && !_gone;
            _justLeft = _wasPlaying && !playing;
            _wasPlaying = playing;
            return playing
                ? (true, Title + ": in the game", "Effects are live.")
                : (false, Title + ": in a menu", "Effects go live while you're walking around or in a battle.");
        }

        public void Upkeep(bool playing) { }

        public IEnumerable<int> ActiveIds => _active;

        public void Start(int id, double secs, string args)
        {
            var no = Send("start", id, (int)(secs * 1000), args);
            if (no != null) throw new InvalidOperationException(no);
        }

        public void Stop(int id) => Send("stop", id, 0, string.Empty);

        /// <summary>
        /// The host calls this the moment play stops, which here is often just the inventory being
        /// opened. What's running stays put, so what chat paid for carries on when the menu closes
        /// if it has time left, and the plugin clears everything itself at the title screen.
        /// </summary>
        public void StopAll()
        {
            if (_justLeft) { _justLeft = false; return; }
            Send("stopall", 0, 0, string.Empty);
        }

        /// <summary>One command to the plugin, waiting for its answer. Null when it worked, else the reason why not.</summary>
        private string? Send(string op, int id, int ms, string args)
        {
            if (_gone) return "the game was closed";
            int seq = Interlocked.Increment(ref _seq);
            var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _asked[seq] = answer;
            try
            {
                Write(new { seq, op, id, ms, args });
                if (answer.Task.Wait(AnswerMs)) return answer.Task.Result;
                if (op == "start") Write(new { seq = 0, op = "stop", id, ms = 0, args = string.Empty });   // don't let it go off later
                return "the game didn't answer";
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                _gone = true;
                return "the game was closed";
            }
            finally { _asked.TryRemove(seq, out _); }
        }

        private void Write(object message)
        {
            var line = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message) + "\n");
            _pipe.Write(line, 0, line.Length);
            _pipe.Flush();
        }

        private async Task Listen()
        {
            try
            {
                using var lines = new StreamReader(_pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
                while (await lines.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    JObject said;
                    try { said = JObject.Parse(line); } catch (JsonException) { continue; }

                    // Before the answer is passed on: the next poll must already list what just started.
                    _active = said["active"]?.ToObject<int[]>() ?? Array.Empty<int>();
                    if (said.Value<int?>("ack") is { } seq)
                    {
                        if (_asked.TryGetValue(seq, out var answer))
                            answer.TrySetResult(said.Value<bool?>("ok") == true ? null
                                : said.Value<string>("why") is { Length: > 0 } why ? why : "the game turned it down");
                        continue;
                    }
                    _playing = said.Value<bool?>("playing") == true;
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
            _gone = true;
            foreach (var a in _asked.Values) a.TrySetResult("the game was closed");
        }

        /// <summary>Closing the pipe ends everything: the plugin stops its effects when the app goes away.</summary>
        public void Dispose()
        {
            _gone = true;
            _pipe.Dispose();
        }
    }
}
