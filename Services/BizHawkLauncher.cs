using System;
using System.Diagnostics;
using System.IO;

namespace GameTracker.Services
{
    /// <summary>
    /// Starting BizHawk the way the script needs it. BizHawk only switches its web client on
    /// when EmuHawk is started with a --url_post (or --url_get) flag; without one, every
    /// comm.httpPost quietly returns nothing and the script can never reach Game Hunter.
    /// Launching from here passes the flag and loads the script in the same go.
    /// </summary>
    public static class BizHawkLauncher
    {
        /// <summary>Where the script posts to, on whatever port the overlay is on.</summary>
        public static string PollUrl => "http://127.0.0.1:" + OverlayServer.Port + "/game/poll";

        /// <summary>The flag a streamer adds to their own BizHawk shortcut, if they'd rather.</summary>
        public static string UrlFlag => "--url_post=" + PollUrl;

        /// <summary>The script as shipped, pointed at this app's port. Null if the build lacks it.</summary>
        public static string? ScriptText()
        {
            var text = OverlayServer.ReadEmbeddedText("gamehunter.lua");
            // The script talks to whatever port the overlay is on, which the streamer may have moved.
            return text?.Replace("http://127.0.0.1:3620", "http://127.0.0.1:" + OverlayServer.Port);
        }

        /// <summary>
        /// Write a fresh copy of the script into the app's own folder (so it always matches
        /// this version of Game Hunter) and return its path.
        /// </summary>
        public static string WriteScript()
        {
            var text = ScriptText() ?? throw new InvalidOperationException(
                "Couldn't find the script inside this build — reinstall Game Hunter.");
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LazerGuanas Game Hunter", "bizhawk");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "gamehunter.lua");
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>EmuHawk's command line: the web flag, then the script to open.</summary>
        public static string Arguments(string scriptPath) => $"{UrlFlag} --lua=\"{scriptPath}\"";

        /// <summary>Start EmuHawk with the flag and the script. Throws with a readable message.</summary>
        public static void Start(string emuHawkPath)
        {
            if (string.IsNullOrWhiteSpace(emuHawkPath) || !File.Exists(emuHawkPath))
                throw new FileNotFoundException("Couldn't find EmuHawk.exe at " + emuHawkPath);
            var script = WriteScript();
            var psi = new ProcessStartInfo(emuHawkPath, Arguments(script))
            {
                // BizHawk looks for its dll folder and config next to itself.
                WorkingDirectory = Path.GetDirectoryName(emuHawkPath)!,
                UseShellExecute = false,
            };
            Process.Start(psi);
        }
    }
}
