namespace GameTracker.Models
{
    /// <summary>The spoken "clip that" command: say the phrase, and Twitch makes a clip.</summary>
    public class VoiceClipSettings
    {
        public const string DefaultPhrase = "clip that";

        public bool Enabled { get; set; } = false;                 // off until the streamer turns it on: it opens the mic
        public string Phrase { get; set; } = DefaultPhrase;
        public string InputDevice { get; set; } = string.Empty;    // "" = the Windows default mic
        public int Strictness { get; set; } = 75;                  // how sure (percent) it has to be, 60–97
        public int CooldownSeconds { get; set; } = 20;             // quiet time after a clip, 5–300
        public bool Sounds { get; set; } = true;                   // a chime when it works, a low tone when it doesn't

        public VoiceClipSettings Copy() => (VoiceClipSettings)MemberwiseClone();
    }
}
