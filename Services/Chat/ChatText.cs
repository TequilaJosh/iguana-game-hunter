using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using GameTracker.Models;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Aggregators (Social Stream Ninja, Restream) deliver chat bodies as HTML — emotes
    /// arrive as &lt;img&gt; tags. Parse that into segments: emote images keep their URL
    /// (for real rendering) and alt/name; other tags are dropped; entities decoded.
    /// Plain text (e.g. Twitch IRC) becomes a single text segment.
    /// </summary>
    internal static class ChatText
    {
        private static readonly Regex Tag = new("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex UrlRx = new(@"https?://[^\s<>""]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // Giphy share/embed/media links (Twitch's GIF picker sends these). Captures the GIF id.
        private static readonly Regex GiphyId = new(
            @"(?:giphy\.com/(?:gifs|clips|embed)/(?:[a-z0-9]+-)*|giphy\.com/media/|i\.giphy\.com/(?:media/)?)([A-Za-z0-9]{6,})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Return a direct animated-image URL for a link, or null if it isn't a GIF.
        private static string? GifUrlFor(string url)
        {
            var m = GiphyId.Match(url);
            if (m.Success) return $"https://media.giphy.com/media/{m.Groups[1].Value}/giphy.gif";
            var bare = url.Split('?')[0];
            if (bare.EndsWith(".gif", System.StringComparison.OrdinalIgnoreCase)) return url;   // any direct .gif
            return null;
        }

        /// <summary>
        /// Which GIF a picture is, for telling two copies of one chat line apart from two GIFs. The
        /// same GIF comes with a different address from Twitch than from Social Stream Ninja.
        /// </summary>
        public static string ImageKey(string? url)
        {
            var bare = (url ?? string.Empty).Split('?')[0];
            if (GiphyId.Match(bare) is { Success: true } m) return "giphy:" + m.Groups[1].Value;
            m = GiphyMedia.Match(bare);
            return m.Success ? "giphy:" + m.Groups[1].Value : bare;
        }

        // media1.giphy.com/media/<id>/giphy.webp, or with a tracking part first: /media/v1.<...>/<id>/200.gif
        private static readonly Regex GiphyMedia = new(@"giphy\.com/media/(?:v\d+\.[^/]+/)?([A-Za-z0-9]+)/",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Social Stream Ninja puts a message's picture (a chat GIF, an enlarged emote) in a field of
        /// its own, often with no text at all. Added to the end, unless the message already shows it.
        /// </summary>
        public static List<ChatSegment> WithImage(List<ChatSegment> segs, string? url)
        {
            url = WebUtility.HtmlDecode((url ?? string.Empty).Trim());
            if (!url.StartsWith("http", System.StringComparison.OrdinalIgnoreCase)) return segs;
            var bare = url.Split('?')[0];
            if (bare.EndsWith(".mp4", System.StringComparison.OrdinalIgnoreCase) ||
                bare.EndsWith(".webm", System.StringComparison.OrdinalIgnoreCase)) return segs;
            var key = ImageKey(url);
            if (segs.Any(s => s.Url.Length > 0 && ImageKey(s.Url) == key)) return segs;
            segs.Add(ChatSegment.Gif(url));
            return segs;
        }

        // Pull GIF links out of text segments into their own Gif segments so they render
        // as images. Non-GIF links stay as text (normal clickable/plain links).
        public static List<ChatSegment> ExtractGifs(List<ChatSegment> segs)
        {
            var outSegs = new List<ChatSegment>();
            void addPlain(string t)
            {
                if (string.IsNullOrEmpty(t)) return;
                if (outSegs.Count > 0 && outSegs[^1].Kind == ChatSegmentKind.Text) outSegs[^1].Text += t;
                else outSegs.Add(ChatSegment.PlainText(t));
            }
            foreach (var seg in segs)
            {
                if (seg.Kind != ChatSegmentKind.Text || seg.Text.IndexOf("http", System.StringComparison.OrdinalIgnoreCase) < 0)
                { outSegs.Add(seg); continue; }
                var text = seg.Text; int last = 0; bool any = false;
                foreach (Match m in UrlRx.Matches(text))
                {
                    var gif = GifUrlFor(m.Value);
                    if (gif == null) continue;
                    any = true;
                    if (m.Index > last) addPlain(text.Substring(last, m.Index - last));
                    outSegs.Add(ChatSegment.Gif(gif));
                    last = m.Index + m.Length;
                }
                if (!any) { outSegs.Add(seg); continue; }
                if (last < text.Length) addPlain(text.Substring(last));
            }
            return outSegs;
        }

        public static List<ChatSegment> Parse(string? s)
        {
            var segs = new List<ChatSegment>();
            if (string.IsNullOrEmpty(s)) return segs;

            if (s.IndexOf('<') < 0) { AddText(segs, s); return ExtractGifs(segs); }

            int last = 0;
            foreach (Match m in Tag.Matches(s))
            {
                if (m.Index > last) AddText(segs, s.Substring(last, m.Index - last));

                var tag = m.Value;
                if (tag.StartsWith("<img", System.StringComparison.OrdinalIgnoreCase))
                {
                    var src = Attr(tag, "src");
                    var alt = Attr(tag, "alt");
                    if (string.IsNullOrEmpty(alt)) alt = Attr(tag, "title");
                    if (!string.IsNullOrEmpty(src))
                        segs.Add(ChatSegment.Emote(src, WebUtility.HtmlDecode(alt)));
                    else if (!string.IsNullOrEmpty(alt))
                        AddText(segs, alt);
                }
                // any other tag is dropped
                last = m.Index + m.Length;
            }
            if (last < s.Length) AddText(segs, s.Substring(last));
            return ExtractGifs(segs);
        }

        /// <summary>Flatten to plain text (emotes become their alt/name).</summary>
        public static string Plain(string? s) =>
            Whitespace.Replace(string.Concat(Parse(s).Select(x => x.Text)), " ").Trim();

        private static void AddText(List<ChatSegment> segs, string raw)
        {
            var t = WebUtility.HtmlDecode(raw);
            if (string.IsNullOrEmpty(t)) return;
            if (segs.Count > 0 && segs[^1].Kind == ChatSegmentKind.Text)
                segs[^1].Text += t;                 // merge adjacent text
            else
                segs.Add(ChatSegment.PlainText(t));
        }

        private static string Attr(string tag, string name)
        {
            var m = Regex.Match(tag, name + @"\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : string.Empty;
        }

        /// <summary>
        /// Build segments for a Twitch IRC message using its "emotes" tag
        /// (id:start-end,.../id2:... with code-point offsets) so emotes render as images, and its
        /// "gifs" tag (start-end|id|url,...) for GIFs from Twitch's own picker. A GIF's place in the
        /// text holds a caption, "[Yes GIF by Somebody]", which the picture replaces. Twitch asks
        /// for its address to be used exactly as sent.
        /// </summary>
        public static List<ChatSegment> ParseTwitch(string? message, string? emotesTag, string? gifsTag = null)
        {
            var msg = message ?? string.Empty;
            if (string.IsNullOrEmpty(emotesTag) && string.IsNullOrEmpty(gifsTag)) return Parse(msg);

            var ranges = new List<(int start, int end, string id, string gif)>();
            // The address can hold commas of its own: a new GIF starts at ",<number>-<number>|".
            foreach (var one in Regex.Split(gifsTag ?? string.Empty, @",(?=\d+-\d+\|)"))
            {
                var p = one.Split('|', 3);
                int dash = p[0].IndexOf('-');
                if (p.Length < 3 || dash <= 0 || !p[2].StartsWith("https://", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(p[0].Substring(0, dash), out int s) && int.TryParse(p[0].Substring(dash + 1), out int e))
                    ranges.Add((s, e, string.Empty, p[2]));
            }
            foreach (var block in (emotesTag ?? string.Empty).Split('/'))
            {
                int colon = block.IndexOf(':');
                if (colon <= 0) continue;
                var id = block.Substring(0, colon);
                foreach (var r in block.Substring(colon + 1).Split(','))
                {
                    int dash = r.IndexOf('-');
                    if (dash <= 0) continue;
                    if (int.TryParse(r.Substring(0, dash), out int s) &&
                        int.TryParse(r.Substring(dash + 1), out int e))
                        ranges.Add((s, e, id, string.Empty));
                }
            }
            if (ranges.Count == 0) return Parse(msg);
            ranges.Sort((a, b) => a.start.CompareTo(b.start));

            var cps = CodePoints(msg);                 // Twitch offsets are code-point based
            var segs = new List<ChatSegment>();
            int pos = 0;
            foreach (var (start, end, id, gif) in ranges)
            {
                if (start < pos || start < 0 || end >= cps.Count || end < start) continue;
                if (start > pos) AddText(segs, Join(cps, pos, start - pos));
                segs.Add(gif.Length > 0 ? ChatSegment.Gif(gif) : ChatSegment.Emote(
                    $"https://static-cdn.jtvnw.net/emoticons/v2/{id}/default/dark/2.0",
                    Join(cps, start, end - start + 1)));
                pos = end + 1;
            }
            if (pos < cps.Count) AddText(segs, Join(cps, pos, cps.Count - pos));
            return ExtractGifs(segs);
        }

        private static List<string> CodePoints(string s)
        {
            var list = new List<string>(s.Length);
            for (int i = 0; i < s.Length;)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                { list.Add(s.Substring(i, 2)); i += 2; }
                else { list.Add(s[i].ToString()); i++; }
            }
            return list;
        }

        private static string Join(List<string> cps, int start, int count) =>
            string.Concat(cps.GetRange(start, count));
    }
}
