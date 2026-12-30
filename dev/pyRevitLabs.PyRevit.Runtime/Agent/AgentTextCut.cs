using System;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Cuts a long script output to a size budget by dropping its middle, because a script
    /// reports first errors at the start and its verdict at the end.
    /// </summary>
    internal static class AgentTextCut {
        /// <summary>Takes the place of the dropped middle.</summary>
        public const string Marker = "\n[... middle of the output cut ...]\n";

        /// <summary>
        /// <paramref name="text"/> itself when it holds at most <paramref name="maxChars"/>
        /// UTF-16 characters, otherwise its start and end around <see cref="Marker"/>.
        /// </summary>
        public static string KeepEndsOfChars(string text, int maxChars) {
            return KeepEnds(text, maxChars, inUtf8Bytes: false);
        }

        /// <summary>
        /// Like <see cref="KeepEndsOfChars"/> for a text that already lacks some of its middle
        /// at <paramref name="gapAt"/>: the result holds one <see cref="Marker"/> even when
        /// <paramref name="text"/> fits in <paramref name="maxChars"/>.
        /// </summary>
        public static string MarkGapAndKeepEnds(string text, int? gapAt, int maxChars) {
            if (!gapAt.HasValue)
                return KeepEndsOfChars(text, maxChars);
            var before = text.Substring(0, gapAt.Value);
            var after = text.Substring(gapAt.Value);
            var budget = maxChars - Marker.Length;
            var head = LengthFromStart(before, Math.Max(budget / 2, budget - after.Length), inUtf8Bytes: false);
            var tail = LengthFromEnd(after, budget - head, inUtf8Bytes: false);
            return before.Substring(0, head) + Marker + after.Substring(after.Length - tail);
        }

        /// <summary>
        /// <paramref name="text"/> itself when its UTF-8 encoding holds at most
        /// <paramref name="maxBytes"/>, otherwise its start and end around <see cref="Marker"/>.
        /// </summary>
        public static string KeepEndsOfUtf8(string text, int maxBytes) {
            return KeepEnds(text, maxBytes, inUtf8Bytes: true);
        }

        /// <remarks>
        /// Invariant: the returned text, marker included, fits in <paramref name="budget"/>,
        /// and neither end is cut inside a surrogate pair or a <see cref="Marker"/> the text
        /// already holds.
        /// </remarks>
        private static string KeepEnds(string text, int budget, bool inUtf8Bytes) {
            if (LengthFromStart(text, budget, inUtf8Bytes) == text.Length)
                return text;
            var headBudget = (budget - Marker.Length) / 2;
            var headEnd = LengthFromStart(text, headBudget, inUtf8Bytes);
            var tailStart = text.Length - LengthFromEnd(text, budget - Marker.Length - headBudget, inUtf8Bytes);
            var markerAtHeadEnd = StartOfMarkerAround(text, headEnd);
            if (markerAtHeadEnd >= 0)
                headEnd = markerAtHeadEnd;
            var markerAtTailStart = StartOfMarkerAround(text, tailStart);
            if (markerAtTailStart >= 0)
                tailStart = markerAtTailStart + Marker.Length;
            return text.Substring(0, headEnd) + Marker + text.Substring(tailStart);
        }

        private static int StartOfMarkerAround(string text, int cut) {
            var start = text.IndexOf(Marker, Math.Max(0, cut - Marker.Length + 1), StringComparison.Ordinal);
            return start >= 0 && start < cut ? start : -1;
        }

        private static int LengthFromStart(string text, int budget, bool inUtf8Bytes) {
            var used = 0;
            var index = 0;
            while (index < text.Length) {
                var pair = IsPairAt(text, index);
                var size = Size(text[index], pair, inUtf8Bytes);
                if (used + size > budget)
                    break;
                used += size;
                index += pair ? 2 : 1;
            }
            return index;
        }

        private static int LengthFromEnd(string text, int budget, bool inUtf8Bytes) {
            var used = 0;
            var index = text.Length;
            while (index > 0) {
                var pair = IsPairAt(text, index - 2);
                var size = Size(text[index - 1], pair, inUtf8Bytes);
                if (used + size > budget)
                    break;
                used += size;
                index -= pair ? 2 : 1;
            }
            return text.Length - index;
        }

        private static bool IsPairAt(string text, int index) {
            return index >= 0 && index + 1 < text.Length
                && char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[index + 1]);
        }

        private static int Size(char character, bool pair, bool inUtf8Bytes) {
            if (pair)
                return inUtf8Bytes ? 4 : 2;
            if (!inUtf8Bytes)
                return 1;
            return character < 0x80 ? 1 : character < 0x800 ? 2 : 3;
        }
    }
}
