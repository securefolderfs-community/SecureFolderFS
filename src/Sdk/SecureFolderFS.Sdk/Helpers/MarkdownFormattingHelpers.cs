using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SecureFolderFS.Sdk.Helpers
{
    /// <summary>
    /// Represents a text together with the selection that should follow an edit.
    /// </summary>
    /// <param name="Text">The edited text.</param>
    /// <param name="SelectionStart">The start of the selection.</param>
    /// <param name="SelectionLength">The length of the selection.</param>
    public readonly record struct TextEdit(string Text, int SelectionStart, int SelectionLength);

    /// <summary>
    /// Applies Markdown formatting to a plain-text selection, as a Markdown editor's toolbar does.
    /// </summary>
    /// <remarks>
    /// Every operation toggles: applying a format to text that already has it removes the format instead.
    /// Text is expected to use '\n' line breaks.
    /// </remarks>
    public static partial class MarkdownFormattingHelpers
    {
        /// <summary>
        /// Line prefixes that replace one another, rather than stack, when applied to the same line.
        /// </summary>
        public static IReadOnlyList<string> HeadingPrefixes { get; } = [ "### ", "## ", "# " ];

        /// <inheritdoc cref="HeadingPrefixes"/>
        public static IReadOnlyList<string> ListPrefixes { get; } = [ "- [ ] ", "- [x] ", "- ", "1. " ];

        /// <inheritdoc cref="HeadingPrefixes"/>
        public static IReadOnlyList<string> QuotePrefixes { get; } = [ "> " ];

        /// <summary>
        /// Wraps the selection in <paramref name="marker"/>, such as "**" for bold, or unwraps it when it is wrapped already.
        /// </summary>
        public static TextEdit ToggleInline(string text, int start, int length, string marker)
        {
            (start, length) = Clamp(text, start, length);
            var end = start + length;

            // Markers just outside the selection
            if (start >= marker.Length && end + marker.Length <= text.Length
                && string.CompareOrdinal(text, start - marker.Length, marker, 0, marker.Length) == 0
                && string.CompareOrdinal(text, end, marker, 0, marker.Length) == 0)
            {
                var unwrapped = text.Remove(end, marker.Length).Remove(start - marker.Length, marker.Length);
                return new(unwrapped, start - marker.Length, length);
            }

            // Markers just inside the selection
            var selected = text.Substring(start, length);
            if (selected.Length >= marker.Length * 2 && selected.StartsWith(marker, StringComparison.Ordinal) && selected.EndsWith(marker, StringComparison.Ordinal))
            {
                var inner = selected[marker.Length..^marker.Length];
                return new(text.Remove(start, length).Insert(start, inner), start, inner.Length);
            }

            // Wrapping nothing leaves the caret between the markers, ready to type into
            var wrapped = text.Insert(end, marker).Insert(start, marker);
            return new(wrapped, start + marker.Length, length);
        }

        /// <summary>
        /// Prefixes every line the selection touches with <paramref name="prefix"/>, or removes it when all of them have it.
        /// </summary>
        /// <param name="text">The text to edit.</param>
        /// <param name="start">The start of the selection.</param>
        /// <param name="length">The length of the selection.</param>
        /// <param name="prefix">The prefix to toggle, such as "# " or "- ".</param>
        /// <param name="exclusiveGroup">Prefixes that <paramref name="prefix"/> replaces instead of stacking onto.</param>
        public static TextEdit ToggleLinePrefix(string text, int start, int length, string prefix, IReadOnlyList<string> exclusiveGroup)
        {
            (start, length) = Clamp(text, start, length);
            var (blockStart, blockEnd) = GetLineRange(text, start, start + length);
            var lines = text[blockStart..blockEnd].Split('\n');

            // Blank lines inside a selection are left alone either way
            var contentLines = lines.Where(x => x.Trim().Length > 0).ToArray();
            var isRemoving = contentLines.Length > 0 && contentLines.All(x => x.StartsWith(prefix, StringComparison.Ordinal));

            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0 && lines.Length > 1)
                    continue;

                var line = StripPrefix(lines[i], exclusiveGroup);
                lines[i] = isRemoving ? line : prefix + line;
            }

            var block = string.Join('\n', lines);
            var edited = text[..blockStart] + block + text[blockEnd..];

            // A caret stays where it was, shifted by what was added or removed in front of it
            if (length == 0 && lines.Length == 1)
                return new(edited, Math.Max(blockStart, start + block.Length - (blockEnd - blockStart)), 0);

            return new(edited, blockStart, block.Length);
        }

        /// <summary>
        /// Turns the selection into a link, selecting the part that still needs filling in.
        /// </summary>
        public static TextEdit InsertLink(string text, int start, int length)
        {
            (start, length) = Clamp(text, start, length);
            var selected = text.Substring(start, length);

            // A selected address becomes the target, leaving the caret in the empty label
            if (UrlRegex().IsMatch(selected))
            {
                var linkFromUrl = $"[]({selected})";
                return new(text.Remove(start, length).Insert(start, linkFromUrl), start + 1, 0);
            }

            const string PLACEHOLDER_URL = "https://";
            var label = selected;
            var link = $"[{label}]({PLACEHOLDER_URL})";
            var edited = text.Remove(start, length).Insert(start, link);

            return label.Length == 0
                ? new(edited, start + 1, 0)
                : new(edited, start + label.Length + 3, PLACEHOLDER_URL.Length);
        }

        /// <summary>
        /// Inserts an image at the selection, in a paragraph of its own.
        /// </summary>
        /// <param name="text">The text to edit.</param>
        /// <param name="start">The start of the selection.</param>
        /// <param name="length">The length of the selection, which the image replaces.</param>
        /// <param name="description">The description of the image, shown where it cannot be displayed.</param>
        /// <param name="url">Where the image is, relative to the document.</param>
        public static TextEdit InsertImage(string text, int start, int length, string description, string url)
        {
            (start, length) = Clamp(text, start, length);
            var end = start + length;

            // Angle brackets keep spaces and parentheses in a file name from ending the address early
            var destination = url.IndexOfAny([' ', '(', ')']) >= 0 ? $"<{url}>" : url;
            var image = $"![{description.Replace("[", string.Empty).Replace("]", string.Empty)}]({destination})";

            // Images are shown as blocks, so one gets a paragraph of its own rather than joining the text around it
            var before = start == 0 || text[..start].EndsWith("\n\n", StringComparison.Ordinal) ? string.Empty
                : text[..start].EndsWith('\n') ? "\n" : "\n\n";
            var after = end < text.Length && text[end] == '\n' ? "\n" : "\n\n";

            var inserted = $"{before}{image}{after}";
            return new(text.Remove(start, length).Insert(start, inserted), start + inserted.Length, 0);
        }

        /// <summary>
        /// Formats the selection as code: inline within a line, or as a fenced block across lines.
        /// </summary>
        public static TextEdit ToggleCode(string text, int start, int length)
        {
            (start, length) = Clamp(text, start, length);
            var selected = text.Substring(start, length);
            if (!selected.Contains('\n'))
                return ToggleInline(text, start, length, "`");

            var (blockStart, blockEnd) = GetLineRange(text, start, start + length);
            var block = text[blockStart..blockEnd];

            // Already fenced - unfence
            if (block.StartsWith("```", StringComparison.Ordinal) && block.TrimEnd().EndsWith("```", StringComparison.Ordinal))
            {
                var lines = block.Split('\n').ToList();
                lines.RemoveAt(0);
                var lastFence = lines.FindLastIndex(x => x.TrimEnd() == "```");
                if (lastFence >= 0)
                    lines.RemoveAt(lastFence);

                var inner = string.Join('\n', lines);
                return new(text[..blockStart] + inner + text[blockEnd..], blockStart, inner.Length);
            }

            var fenced = $"```\n{block}\n```";
            return new(text[..blockStart] + fenced + text[blockEnd..], blockStart, fenced.Length);
        }

        /// <summary>
        /// Inserts a horizontal divider on a line of its own at the caret.
        /// </summary>
        public static TextEdit InsertDivider(string text, int start, int length)
        {
            (start, length) = Clamp(text, start, length);
            var end = start + length;

            // A divider directly below a line of text would turn that line into a heading
            var before = start == 0 || text[..start].EndsWith("\n\n", StringComparison.Ordinal) ? string.Empty
                : text[..start].EndsWith('\n') ? "\n" : "\n\n";
            var after = end < text.Length && text[end] == '\n' ? "\n" : "\n\n";

            var divider = $"{before}---{after}";
            var edited = text.Remove(start, length).Insert(start, divider);

            return new(edited, start + divider.Length, 0);
        }

        /// <summary>
        /// Continues the list the caret is in when a new line is started, as Markdown editors do.
        /// </summary>
        /// <param name="text">The text being edited.</param>
        /// <param name="caret">The position of the caret.</param>
        /// <returns>
        /// The edit that starts the next item, or ends the list when the current item is still empty. Null when
        /// the caret is not in a list item, in which case a plain line break applies.
        /// </returns>
        public static TextEdit? ContinueList(string text, int caret)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var (lineStart, _) = GetLineRange(text, caret, caret);
            var linePrefix = text[lineStart..caret];

            var match = ListItemRegex().Match(linePrefix);
            if (!match.Success)
                return null;

            // An empty item ends the list: the dangling marker is removed instead of repeated
            if (match.Length == linePrefix.Length)
                return new(text.Remove(lineStart, linePrefix.Length), lineStart, 0);

            var indent = match.Groups["indent"].Value;
            var marker = match.Groups["marker"].Value;
            var nextMarker = int.TryParse(marker.TrimEnd('.', ')'), out var number)
                ? $"{number + 1}{marker[^1]}"
                : marker;

            // A ticked box starts the next item unticked
            var task = match.Groups["task"].Success ? "[ ] " : string.Empty;
            var continuation = $"\n{indent}{nextMarker} {task}";

            return new(text.Insert(caret, continuation), caret + continuation.Length, 0);
        }

        private static string StripPrefix(string line, IReadOnlyList<string> group)
        {
            foreach (var candidate in group.OrderByDescending(x => x.Length))
            {
                if (line.StartsWith(candidate, StringComparison.Ordinal))
                    return line[candidate.Length..];
            }

            return line;
        }

        private static (int Start, int End) GetLineRange(string text, int start, int end)
        {
            var lineStart = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
            var lineEnd = text.IndexOf('\n', end);

            return (lineStart, lineEnd < 0 ? text.Length : lineEnd);
        }

        private static (int Start, int Length) Clamp(string text, int start, int length)
        {
            start = Math.Clamp(start, 0, text.Length);
            return (start, Math.Clamp(length, 0, text.Length - start));
        }

        [GeneratedRegex(@"^(?<indent>[ \t]*)(?<marker>[-*+]|\d+[.)])[ \t]+(?<task>\[[ xX]\][ \t]+)?")]
        private static partial Regex ListItemRegex();

        [GeneratedRegex(@"^(https?://|www\.)\S+$", RegexOptions.IgnoreCase)]
        private static partial Regex UrlRegex();
    }
}
