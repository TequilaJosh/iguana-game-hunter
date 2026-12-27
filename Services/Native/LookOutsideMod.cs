using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Puts the Tavern Control plugin into Look Outside. An RPG Maker game loads what its
    /// js\plugins.js lists, so installing is one new file (js\plugins\TavernControl.js) and one
    /// entry in that list. The list is copied to plugins.js.before-tavern-control first, and
    /// removing takes out just our file and our entry, leaving other mods' changes alone.
    /// </summary>
    public static class LookOutsideMod
    {
        public enum State { NoFolder, Missing, Different, Installed }

        private const string PluginName = "TavernControl";
        private const string Entry =
            "{\"name\":\"" + PluginName + "\",\"status\":true,\"description\":\"Lets chat change the game through Tavern Control.\",\"parameters\":{}}";

        // One of our entries, however it's laid out, with the comma that joins it to the one before.
        private static readonly Regex OurEntry = new(
            @"(?<before>,\s*)?\{\s*""name""\s*:\s*""" + PluginName + @"""[^{}]*(\{[^{}]*\}[^{}]*)?\}(?<after>\s*,)?", RegexOptions.Compiled);

        private static string ListPath(string folder) => Path.Combine(folder, "js", "plugins.js");
        private static string PluginPath(string folder) => Path.Combine(folder, "js", "plugins", PluginName + ".js");

        /// <summary>The folder really is Look Outside, and not some other RPG Maker game.</summary>
        public static bool IsGameFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !File.Exists(ListPath(folder))) return false;
            try
            {
                var name = JObject.Parse(File.ReadAllText(Path.Combine(folder, "package.json"))).Value<string>("name");
                return string.Equals(name, "lookOutside", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
        }

        public static State Check(string? folder)
        {
            if (!IsGameFolder(folder)) return State.NoFolder;
            try
            {
                bool file = File.Exists(PluginPath(folder!));
                var ours = Plugins(File.ReadAllText(ListPath(folder!))).Where(p => p.Value<string>("name") == PluginName).ToList();
                if (!file && ours.Count == 0) return State.Missing;
                bool on = ours.Count == 1 && ours[0].Value<bool?>("status") == true;
                return file && on && SameText(File.ReadAllText(PluginPath(folder!)), Bundled()) ? State.Installed : State.Different;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return State.Different;
            }
        }

        /// <summary>Installs the plugin, or replaces another version of it. Null when it worked, else why not.</summary>
        public static string? Install(string folder) => Change(folder, () =>
        {
            var list = File.ReadAllText(ListPath(folder));
            var clean = Without(list);
            var names = Names(clean);
            var changed = With(clean);
            if (!Names(changed).SequenceEqual(names.Append(PluginName)))
                return "The game's plugin list isn't laid out the way it should be, so nothing was changed.";

            WriteWhole(PluginPath(folder), Bundled());
            var backup = ListPath(folder) + ".before-tavern-control";
            if (!File.Exists(backup)) File.Copy(ListPath(folder), backup);
            WriteWhole(ListPath(folder), changed);
            return Check(folder) == State.Installed ? null
                : "The files were copied but don't read back right. Your antivirus may have stopped them.";
        });

        /// <summary>Takes the plugin out again. The entry goes first, so the game never lists a file that isn't there.</summary>
        public static string? Remove(string folder) => Change(folder, () =>
        {
            var list = File.ReadAllText(ListPath(folder));
            var changed = Without(list);
            if (!Names(changed).SequenceEqual(Names(list).Where(n => n != PluginName)))
                return "The game's plugin list isn't laid out the way it should be, so nothing was changed.";
            if (changed != list) WriteWhole(ListPath(folder), changed);
            File.Delete(PluginPath(folder));
            return null;
        });

        private static string? Change(string folder, Func<string?> work)
        {
            if (!IsGameFolder(folder)) return "That isn't Look Outside's folder.";
            if (GameRunning(folder)) return "Close Look Outside first, then try again.";
            try { return work(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return "That didn't work: " + e.Message;
            }
        }

        // Every RPG Maker game's program is called Game.exe, so it's this one only if it's in this folder.
        private static bool GameRunning(string folder)
        {
            var exe = Path.GetFullPath(Path.Combine(folder, "Game.exe"));
            bool running = false;
            foreach (var p in Process.GetProcessesByName("Game"))
                using (p)
                {
                    try { running |= string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }
            return running;
        }

        // ---- the list: "var $plugins = [ {...}, {...} ];" with comment lines above it ----

        private static (int open, int close) Brackets(string list)
        {
            int at = list.IndexOf("$plugins", StringComparison.Ordinal);
            int open = at < 0 ? -1 : list.IndexOf('[', at), close = list.LastIndexOf(']');
            if (open < 0 || close < open) throw new InvalidOperationException("the game's plugin list can't be read");
            return (open, close);
        }

        private static List<JObject> Plugins(string list)
        {
            var (open, close) = Brackets(list);
            return JArray.Parse(list.Substring(open, close - open + 1)).OfType<JObject>().ToList();
        }

        private static List<string> Names(string list) => Plugins(list).Select(p => p.Value<string>("name") ?? string.Empty).ToList();

        private static string Without(string list) =>
            OurEntry.Replace(list, m => m.Groups["before"].Success && m.Groups["after"].Success ? "," : string.Empty);

        private static string With(string list)
        {
            var (open, close) = Brackets(list);
            var newline = list.Contains("\r\n") ? "\r\n" : "\n";
            var inside = list.Substring(open + 1, close - open - 1).TrimEnd();
            return list[..(open + 1)] + inside + (inside.Length == 0 ? "" : ",") + newline + "    " + Entry + newline + list[close..];
        }

        private static string Bundled()
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LookOutsideMod.TavernControl.js")
                          ?? throw new InvalidOperationException("the plugin is missing from the app");
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }

        // Git may have changed the line endings of either copy; that doesn't make it another version.
        private static bool SameText(string a, string b) => a.Replace("\r", "") == b.Replace("\r", "");

        /// <summary>Written beside it and moved over, so the game never finds half a file.</summary>
        private static void WriteWhole(string path, string text)
        {
            var part = path + ".new";
            try
            {
                File.WriteAllText(part, text, new UTF8Encoding(false));
                File.Move(part, path, overwrite: true);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
    }
}
