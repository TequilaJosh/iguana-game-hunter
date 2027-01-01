using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GameTracker.Services
{
    public enum ConnectionResult { Attempt, Success, Failure, Info }

    /// <summary>One line of the connection log.</summary>
    public sealed class ConnectionEntry
    {
        public DateTime At { get; init; } = DateTime.Now;
        public bool Incoming { get; init; }
        public string Source { get; init; } = "";
        public string Operation { get; init; } = "";
        public ConnectionResult Result { get; init; }
        public string Detail { get; init; } = "";
        /// <summary>The whole exception, inner ones included. Empty when there wasn't one.</summary>
        public string Error { get; init; } = "";

        public bool IsError => Result == ConnectionResult.Failure;

        public string Line => $"{At:yyyy-MM-dd HH:mm:ss.fff}  {(Incoming ? "IN " : "OUT")}  {Result.ToString().ToUpperInvariant(),-7}  " +
                              $"{Source} | {Operation}" + (Detail.Length > 0 ? " | " + Detail : "");

        public override string ToString() => Error.Length > 0 ? Line + Environment.NewLine + Error : Line;
    }

    /// <summary>
    /// Every connection this app makes to a cloud service or database, and everything that comes in
    /// over one: when, who asked, what for, and how it went. Kept in memory only (the last
    /// <see cref="Most"/> lines). Log ins and keys are blanked out before a line is kept.
    /// </summary>
    public static class ConnectionLog
    {
        public const int Most = 3000;

        private static readonly object Gate = new();
        private static readonly Queue<ConnectionEntry> Entries = new();

        /// <summary>Raised on whichever thread logged the line.</summary>
        public static event Action<ConnectionEntry>? Added;

        public static List<ConnectionEntry> All() { lock (Gate) return Entries.ToList(); }
        public static void Clear() { lock (Gate) Entries.Clear(); }

        public static void Add(string source, string operation, ConnectionResult result, string detail = "",
                               Exception? ex = null, bool incoming = false)
        {
            var e = new ConnectionEntry
            {
                Source = source, Operation = operation, Result = result, Incoming = incoming,
                Detail = Scrub(detail), Error = ex == null ? "" : Scrub(Describe(ex)),
            };
            lock (Gate)
            {
                Entries.Enqueue(e);
                while (Entries.Count > Most) Entries.Dequeue();
            }
            try { Added?.Invoke(e); } catch { /* a viewer that's closing can't stop the connection */ }
        }

        /// <summary>Makes a web call and logs the attempt and how it went. Failures are thrown on, as without it.</summary>
        public static async Task<HttpResponseMessage> CallAsync(string source, string operation, string target, Func<Task<HttpResponseMessage>> call)
        {
            Add(source, operation, ConnectionResult.Attempt, target);
            var began = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var resp = await call().ConfigureAwait(false);
                var how = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} in {began.ElapsedMilliseconds} ms";
                if (resp.IsSuccessStatusCode) Add(source, operation, ConnectionResult.Success, how);
                else
                {
                    var said = "";
                    try { await resp.Content.LoadIntoBufferAsync().ConfigureAwait(false); said = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
                    Add(source, operation, ConnectionResult.Failure, how + (said.Length > 0 ? ": " + (said.Length > 500 ? said[..500] + "…" : said) : ""));
                }
                return resp;
            }
            catch (Exception ex)
            {
                Add(source, operation, ConnectionResult.Failure, $"after {began.ElapsedMilliseconds} ms", ex);
                throw;
            }
        }

        private static string Describe(Exception ex)
        {
            var sb = new StringBuilder();
            int depth = 0;
            for (Exception? e = ex; e != null && depth < 10; e = e.InnerException, depth++)
            {
                sb.Append(depth == 0 ? "    " : "    Inner: ").Append(e.GetType().FullName).Append(": ").AppendLine(e.Message);
                if (!string.IsNullOrEmpty(e.StackTrace)) sb.AppendLine(e.StackTrace);
            }
            return sb.ToString().TrimEnd();
        }

        private static readonly Regex Secrets = new(
            @"(?<k>\b(?:access_token|refresh_token|client_secret|code_verifier|password|pwd|code|key|token)""?\s*[=:]\s*""?)(?<v>[^&\s"";,}]+)|(?<k>\bBearer\s+)(?<v>\S+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static string Scrub(string text) => Secrets.Replace(text ?? "", "${k}***");
    }
}
