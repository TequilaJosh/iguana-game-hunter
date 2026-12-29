using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Puts the Tavern Control mod for Command &amp; Conquer Remastered where the game looks for mods
    /// (Documents\CnCRemastered\Mods). The mod's files travel inside the app; the game's own folder is
    /// never touched. Only this mod's own files are ever written or deleted.
    /// The files come from package.sh in the mod's source folder.
    /// </summary>
    public static class CncMod
    {
        public enum State { Missing, Different, Installed }

        private sealed record Part(string Folder, string Dll, string GameType);
        private static readonly Part[] Parts = { new("Red_Alert", "RedAlert.dll", "RA"), new("Tiberian_Dawn", "TiberianDawn.dll", "TD") };
        private const string ModName = "TavernControl";

        public static string ModsFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CnCRemastered", "Mods");

        public static bool GameRunning =>
            new[] { "ClientG", "InstanceServerG", "ClientLauncherG" }.Any(n =>
            {
                var found = Process.GetProcessesByName(n);
                foreach (var p in found) p.Dispose();
                return found.Length > 0;
            });

        private static string Home(Part p) => Path.Combine(ModsFolder, p.Folder, ModName);

        /// <summary>Everything one game's half of the mod is made of: where it goes, and what's in it.</summary>
        private static IEnumerable<(string path, byte[] bytes)> Files(Part p)
        {
            yield return (Path.Combine(Home(p), "Data", p.Dll), Bundled(p.Dll));
            yield return (Path.Combine(Home(p), "ccmod.json"), System.Text.Encoding.UTF8.GetBytes(
                "{\n  \"name\": \"Tavern Control\",\n" +
                "  \"description\": \"Lets your chat change the game through Tavern Control. Does nothing unless the app is running, and never in multiplayer.\",\n" +
                "  \"author\": \"TequilaJosh\",\n  \"load_order\": 1,\n  \"version_low\": 0,\n  \"version_high\": 1,\n" +
                $"  \"game_type\": \"{p.GameType}\"\n}}\n"));
        }

        private static byte[] Bundled(string name)
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CncMod." + name)
                          ?? throw new InvalidOperationException($"{name} is missing from the app");
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }

        private static readonly Dictionary<string, byte[]> BundledHash = new();
        private static readonly Dictionary<string, (DateTime when, long size, bool same)> Seen = new();

        /// <summary>Cheap enough to ask every second: a file is only read again when it has changed.</summary>
        public static State Check()
        {
            lock (Seen)
            {
                int same = 0, there = 0;
                foreach (var p in Parts)
                {
                    var f = new FileInfo(Path.Combine(Home(p), "Data", p.Dll));
                    if (!f.Exists) continue;
                    there++;
                    if (!File.Exists(Path.Combine(Home(p), "ccmod.json"))) continue;
                    if (!Seen.TryGetValue(f.FullName, out var was) || was.when != f.LastWriteTimeUtc || was.size != f.Length)
                    {
                        if (!BundledHash.TryGetValue(p.Dll, out var mine)) BundledHash[p.Dll] = mine = SHA256.HashData(Bundled(p.Dll));
                        try
                        {
                            using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            was = (f.LastWriteTimeUtc, f.Length, SHA256.HashData(s).SequenceEqual(mine));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // look again next time
                        Seen[f.FullName] = was;
                    }
                    if (was.same) same++;
                }
                return there == 0 ? State.Missing : same == Parts.Length ? State.Installed : State.Different;
            }
        }

        /// <summary>Installs the mod, or replaces another version of it. Null when it worked, else why not.</summary>
        public static string? Install()
        {
            if (GameRunning) return "Close Command & Conquer first, then try again.";
            return Try(() =>
            {
                foreach (var (path, bytes) in Parts.SelectMany(Files))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var part = path + ".new";       // never leave half a file where the game would load it
                    try
                    {
                        File.WriteAllBytes(part, bytes);
                        File.Move(part, path, overwrite: true);
                    }
                    finally { if (File.Exists(part)) File.Delete(part); }
                }
                return Check() == State.Installed ? null : "The files were copied but don't read back right. Your antivirus may have stopped them.";
            });
        }

        /// <summary>Takes the mod out again, leaving anything else in those folders alone.</summary>
        public static string? Remove()
        {
            if (GameRunning) return "Close Command & Conquer first, then try again.";
            return Try(() =>
            {
                foreach (var p in Parts)
                {
                    foreach (var path in new[] { Path.Combine(Home(p), "Data", p.Dll), Path.Combine(Home(p), "ccmod.json") })
                        if (File.Exists(path)) File.Delete(path);
                    foreach (var dir in new[] { Path.Combine(Home(p), "Data"), Home(p) })
                        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
                return null;
            });
        }

        /// <summary>The mod's source code and licence, which the GPL says go wherever the mod goes.</summary>
        public static string? SaveSource(string path) => Try(() => { File.WriteAllBytes(path, Bundled("source.zip")); return null; });

        private static string? Try(Func<string?> work)
        {
            try { return work(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return "That didn't work: " + e.Message;
            }
        }
    }
}
