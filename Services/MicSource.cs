using System;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace GameTracker.Services
{
    /// <summary>Where the voice command gets its sound: 16 kHz, 16-bit, mono.</summary>
    internal interface IMicSource : IDisposable
    {
        event Action<byte[], int>? Data;
        /// <summary>False once the mic has gone away (unplugged, driver restarted) or stopped delivering.</summary>
        bool Alive { get; }
        void Start();
    }

    /// <summary>
    /// A microphone, opened in shared mode, so OBS, Discord and the voice morph can all use the
    /// same one at the same time.
    /// </summary>
    internal sealed class MicSource : IMicSource
    {
        public const int Rate = 16000;
        private static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(5);

        public event Action<byte[], int>? Data;

        private readonly bool _followDefault;
        private readonly string _deviceId;
        private readonly WasapiCapture _capture;
        private readonly MMDevice _device;
        private readonly WdlResampler _resampler = new();
        private readonly int _channels, _bits;
        private readonly bool _float;
        private float[] _out = new float[4096];
        private byte[] _pcm = new byte[4096];
        private volatile bool _stopped;
        private long _lastData = Environment.TickCount64;

        private MicSource(MMDevice mic, bool followDefault)
        {
            _followDefault = followDefault;
            _deviceId = mic.ID;
            _device = mic;
            _capture = new WasapiCapture(mic, true, 50);
            var f = _capture.WaveFormat;
            _channels = Math.Max(1, f.Channels);
            _bits = f.BitsPerSample;
            _float = f.Encoding == WaveFormatEncoding.IeeeFloat;
            _resampler.SetMode(true, 2, false);
            _resampler.SetFilterParms();
            _resampler.SetFeedMode(true);
            _resampler.SetRates(f.SampleRate, Rate);
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, _) => _stopped = true;
        }

        /// <summary>
        /// Open the named mic, or the Windows default for "". Null when it isn't there: a mic the
        /// streamer picked is waited for, never swapped for another one behind their back.
        /// </summary>
        public static IMicSource? Open(string name)
        {
            using var e = new MMDeviceEnumerator();
            var mic = string.IsNullOrEmpty(name)
                ? Default(e)
                : AudioDevices.Named(e, DataFlow.Capture, name);
            if (mic == null) return null;
            try { return new MicSource(mic, string.IsNullOrEmpty(name)); }
            catch { mic.Dispose(); throw; }   // tried again every couple of seconds
        }

        private static MMDevice? Default(MMDeviceEnumerator e) =>
            e.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                ? e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) : null;

        public void Start() { _lastData = Environment.TickCount64; _capture.StartRecording(); }

        public bool Alive
        {
            get
            {
                if (_stopped || Environment.TickCount64 - _lastData > StallAfter.TotalMilliseconds) return false;
                if (!_followDefault) return true;
                // Following the Windows default: pick up a change of default mic too.
                try { using var e = new MMDeviceEnumerator(); using var d = Default(e); return d == null || d.ID == _deviceId; }
                catch { return true; }
            }
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            _lastData = Environment.TickCount64;
            try
            {
                int bytesPer = Math.Max(1, _bits / 8);
                int frames = e.BytesRecorded / (bytesPer * _channels);
                if (frames == 0) return;
                int want = _resampler.ResamplePrepare(frames, 1, out var input, out int at);
                int take = Math.Min(want, frames);
                for (int f = 0; f < take; f++)
                {
                    float sum = 0;
                    for (int c = 0; c < _channels; c++) sum += Sample(e.Buffer, (f * _channels + c) * bytesPer);
                    input[at + f] = sum / _channels;
                }
                int room = (int)((long)frames * Rate / _capture.WaveFormat.SampleRate) + 64;
                if (_out.Length < room) { _out = new float[room]; }
                if (_pcm.Length < room * 2) { _pcm = new byte[room * 2]; }
                int n = _resampler.ResampleOut(_out, 0, take, room, 1);
                for (int i = 0; i < n; i++)
                {
                    short s = (short)(Math.Clamp(_out[i], -1f, 1f) * short.MaxValue);
                    _pcm[i * 2] = (byte)s;
                    _pcm[i * 2 + 1] = (byte)(s >> 8);
                }
                if (n > 0) Data?.Invoke(_pcm, n * 2);
            }
            catch { /* one bad buffer: keep listening */ }
        }

        private float Sample(byte[] b, int i) => _float ? BitConverter.ToSingle(b, i) : _bits switch
        {
            16 => BitConverter.ToInt16(b, i) / 32768f,
            24 => ((b[i] << 8 | b[i + 1] << 16 | b[i + 2] << 24) >> 8) / 8388608f,
            32 => BitConverter.ToInt32(b, i) / 2147483648f,
            _ => 0f,
        };

        public void Dispose()
        {
            _capture.DataAvailable -= OnData;
            try { _capture.StopRecording(); } catch { }
            try { _capture.Dispose(); } catch { }
            try { _device.Dispose(); } catch { }
        }
    }
}
