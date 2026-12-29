using System;

namespace GameTracker.Services
{
    /// <summary>
    /// Evens out mic sound for the recognizer: turns quiet mics up, and turns the room down between
    /// words, so a fan or hiss isn't taken for the start of a sentence. Only what the voice command
    /// hears is changed. Expects 16 kHz, 16-bit, mono.
    /// </summary>
    internal sealed class SpeechLeveler
    {
        private const int Frame = 160;          // 10 ms
        private const int HoldFrames = 25;      // stay open a quarter second after a word
        private const double Target = 0.12, Closed = 0.03, OpenAbove = 2.5;

        private readonly float[] _frame = new float[Frame];
        private int _filled, _hold;
        private double _floor = 1e-3, _loud = 0.05, _gain;
        private byte[] _out = new byte[Frame * 2 * 16];

        /// <summary>Returns the levelled sound and its byte count. The buffer is reused by the next call.</summary>
        public (byte[] pcm, int count) Process(byte[] pcm, int count)
        {
            int need = (_filled + count / 2) / Frame * Frame * 2, at = 0;
            if (_out.Length < need) _out = new byte[need];
            for (int i = 0; i + 1 < count; i += 2)
            {
                _frame[_filled++] = (short)(pcm[i] | pcm[i + 1] << 8) / 32768f;
                if (_filled < Frame) continue;
                _filled = 0;

                double e = 0;
                foreach (var x in _frame) e += x * x;
                e = Math.Sqrt(e / Frame);
                // The floor drops quickly to a quieter room, and creeps up in a louder one.
                _floor = e < _floor ? _floor * 0.9 + e * 0.1 : _floor * 1.002 + 1e-7;
                if (e > _floor * OpenAbove) { _hold = HoldFrames; _loud = Math.Max(_loud * 0.999, e); }
                else if (_hold > 0) _hold--;
                double want = (_hold > 0 ? 1 : Closed) * Math.Clamp(Target / _loud, 0.5, 6);
                foreach (var x in _frame)
                {
                    _gain += (want - _gain) * 0.01;
                    short s = (short)(Math.Clamp(x * _gain, -1, 1) * short.MaxValue);
                    _out[at++] = (byte)s;
                    _out[at++] = (byte)(s >> 8);
                }
            }
            return (_out, at);
        }
    }
}
