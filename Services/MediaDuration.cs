using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;

namespace GameTracker.Services
{
    /// <summary>
    /// How long a sound or video file runs. The alert queue needs it to know when one redeem
    /// is finished and the next may start, and reading it off the file beats guessing: a
    /// two-second airhorn shouldn't hold the stage as long as a twenty-second clip.
    ///
    /// Answers are cached per file (and re-read when the file changes), because probing opens
    /// a decoder and redeems fire from the chat thread.
    /// </summary>
    public static class MediaDuration
    {
        private static readonly Dictionary<string, TimeSpan?> Cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The file's playing time, or null when it can't be read (missing, or a
        /// container Windows can't read).</summary>
        public static TimeSpan? Of(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var file = path!.Trim();

            string key;
            try { key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks; }
            catch { return null; }

            lock (Cache) if (Cache.TryGetValue(key, out var hit)) return hit;

            TimeSpan? len = null;
            try { using var r = new MediaFoundationReader(file); len = r.TotalTime; }
            catch
            {
                // Media Foundation couldn't open it; AudioFileReader covers plain wav/mp3.
                try { using var a = new AudioFileReader(file); len = a.TotalTime; } catch { }
            }
            if (len is { } t && t <= TimeSpan.Zero) len = null;
            len ??= VideoLength(file);

            lock (Cache) Cache[key] = len;
            return len;
        }

        /// <summary>A video with no sound track can't be opened as audio: ask Windows for its length.</summary>
        private static TimeSpan? VideoLength(string file)
        {
            try
            {
                var ask = System.Threading.Tasks.Task.Run(async () =>
                {
                    var f = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
                    return (await f.Properties.GetVideoPropertiesAsync()).Duration;
                });
                return ask.Wait(TimeSpan.FromSeconds(2)) && ask.Result > TimeSpan.Zero ? ask.Result : null;
            }
            catch { return null; }
        }
    }
}
