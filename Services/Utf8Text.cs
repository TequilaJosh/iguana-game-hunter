using System;
using System.Text;

namespace GameTracker.Services
{
    /// <summary>
    /// Text arriving over a socket in pieces. A piece can end in the middle of a character (an
    /// emoji is four bytes), so the leftover bytes are kept for the next one instead of both
    /// halves turning into a black question mark.
    /// </summary>
    internal sealed class Utf8Text
    {
        private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
        private readonly StringBuilder _text = new();
        private char[] _chars = Array.Empty<char>();

        /// <summary>Add a piece; <paramref name="last"/> when it's the end of the message.</summary>
        public void Add(byte[] bytes, int count, bool last)
        {
            int room = Encoding.UTF8.GetMaxCharCount(count);
            if (_chars.Length < room) _chars = new char[room];
            int n = _decoder.GetChars(bytes, 0, count, _chars, 0, flush: last);
            _text.Append(_chars, 0, n);
        }

        /// <summary>Everything so far, starting empty again.</summary>
        public string Take()
        {
            var s = _text.ToString();
            _text.Clear();
            return s;
        }
    }
}
