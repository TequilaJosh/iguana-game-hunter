using System;
using System.IO;
using System.Text;
using System.Threading;

namespace GameTracker.Services
{
    /// <summary>
    /// Reading and writing the app's own data files so that nothing can leave one half written:
    /// the new contents go into a file beside it and are swapped in, and a moment's lock by a
    /// virus scanner or a backup program is waited out rather than losing the save.
    /// </summary>
    public static class SafeFile
    {
        private static readonly object Gate = new();
        private const int Tries = 6;

        /// <summary>
        /// A backup was just restored and the app is about to restart: nothing may be written any
        /// more, or the points, games and settings still in memory would replace the restored ones.
        /// </summary>
        public static bool Frozen { get => _frozen; set => _frozen = value; }
        private static volatile bool _frozen;

        /// <summary>The file's text. Throws if it still can't be read after a few tries.</summary>
        public static string Read(string path)
        {
            for (int i = 1; ; i++)
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var r = new StreamReader(fs, Encoding.UTF8);
                    return r.ReadToEnd();
                }
                catch (Exception e) when (i < Tries && e is (IOException or UnauthorizedAccessException)
                                          && e is not (FileNotFoundException or DirectoryNotFoundException))
                {
                    Thread.Sleep(25 * i);
                }
            }
        }

        /// <summary>
        /// Replace the file's text, all or nothing. With <paramref name="backup"/> the version before
        /// it is kept there. False if writing is switched off (<see cref="Frozen"/>); throws if it can't be written.
        /// </summary>
        public static bool Write(string path, string text, string? backup = null)
        {
            lock (Gate)
            {
                if (Frozen) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);   // on the disk before the swap, so a power cut can't leave it empty
                }
                for (int i = 1; ; i++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(tmp, path, backup);
                        else File.Move(tmp, path);
                        return true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        if (i < Tries) { Thread.Sleep(25 * i); continue; }
                        // Some folders (synced ones, say) don't allow a swap: write over it instead.
                        File.Copy(tmp, path, overwrite: true);
                        try { File.Delete(tmp); } catch { }
                        return true;
                    }
                }
            }
        }

        /// <summary>A file that can't be made sense of: keep a copy, since the next save replaces it.</summary>
        public static void SetAside(string path)
        {
            try { if (File.Exists(path)) File.Copy(path, path + ".unreadable", overwrite: true); } catch { }
        }
    }
}
