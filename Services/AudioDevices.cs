using System.Collections.Generic;
using NAudio.CoreAudioApi;

namespace GameTracker.Services
{
    /// <summary>
    /// Finding a microphone or speaker by name. Windows hands out an object for every device it
    /// lists, so the ones that weren't wanted are let go of here straight away.
    /// </summary>
    internal static class AudioDevices
    {
        /// <summary>The connected device with this name, or null. The caller disposes it.</summary>
        public static MMDevice? Named(MMDeviceEnumerator e, DataFlow flow, string name)
        {
            MMDevice? match = null;
            foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                if (match == null && NameOf(d) == name) match = d;
                else d.Dispose();
            }
            return match;
        }

        public static MMDevice? Named(DataFlow flow, string name)
        {
            using var e = new MMDeviceEnumerator();
            return Named(e, flow, name);
        }

        /// <summary>The names of every connected device.</summary>
        public static List<string> Names(DataFlow flow)
        {
            using var e = new MMDeviceEnumerator();
            var names = new List<string>();
            foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
                using (d)
                    if (NameOf(d) is { } n) names.Add(n);
            return names;
        }

        // One device with a broken driver shouldn't hide the others.
        private static string? NameOf(MMDevice d)
        {
            try { return d.FriendlyName; } catch { return null; }
        }
    }
}
