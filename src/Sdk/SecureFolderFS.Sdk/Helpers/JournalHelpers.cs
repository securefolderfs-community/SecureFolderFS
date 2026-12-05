using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SecureFolderFS.Sdk.Helpers
{
    /// <summary>
    /// Maps journal entries to and from the Markdown files they are stored as.
    /// </summary>
    /// <remarks>
    /// An entry is an ordinary Markdown file whose title, when it has one, is its leading level-one heading.
    /// This keeps the files readable and editable in any Markdown tool, not just in the journal.
    /// </remarks>
    public static partial class JournalHelpers
    {
        private const string DATE_FORMAT = "yyyy-MM-dd";

        /// <summary>
        /// Splits a document into its title and body.
        /// </summary>
        /// <param name="document">The full text of the entry.</param>
        /// <returns>The title, or an empty string when the document does not open with a heading, and the body.</returns>
        public static (string Title, string Body) Split(string document)
        {
            var text = document.Replace("\r\n", "\n");
            var firstLineEnd = text.IndexOf('\n');
            var firstLine = firstLineEnd < 0 ? text : text[..firstLineEnd];

            var match = TitleLineRegex().Match(firstLine);
            if (!match.Success)
                return (string.Empty, text);

            var body = firstLineEnd < 0 ? string.Empty : text[(firstLineEnd + 1)..].TrimStart('\n');
            return (match.Groups[1].Value.Trim(), body);
        }

        /// <summary>
        /// Composes the document stored for an entry.
        /// </summary>
        /// <param name="title">The title of the entry; may be empty.</param>
        /// <param name="body">The Markdown body of the entry.</param>
        /// <returns>The document text.</returns>
        public static string Compose(string title, string body)
        {
            var normalizedBody = body.Replace("\r\n", "\n").Replace('\r', '\n');
            if (string.IsNullOrWhiteSpace(title))
                return normalizedBody;

            return $"# {title.Trim()}\n\n{normalizedBody.TrimStart('\n')}";
        }

        /// <summary>
        /// Gets a short plain-text excerpt of a body, for lists of entries.
        /// </summary>
        /// <param name="body">The Markdown body of the entry.</param>
        /// <param name="maxLength">The longest excerpt to return.</param>
        /// <returns>The excerpt, with Markdown syntax removed.</returns>
        public static string GetSnippet(string body, int maxLength)
        {
            var builder = new StringBuilder();
            var isInCodeBlock = false;

            foreach (var rawLine in body.Replace("\r\n", "\n").Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    isInCodeBlock = !isInCodeBlock;
                    continue;
                }

                if (isInCodeBlock || line.Length == 0 || DividerRegex().IsMatch(line))
                    continue;

                var plainText = StripInlineMarkdown(BlockPrefixRegex().Replace(line, string.Empty));
                if (plainText.Length == 0)
                    continue;

                if (builder.Length > 0)
                    builder.Append(' ');

                builder.Append(plainText);
                if (builder.Length >= maxLength)
                    break;
            }

            var snippet = builder.ToString();
            return snippet.Length <= maxLength ? snippet : $"{snippet[..maxLength].TrimEnd()}…";
        }

        /// <summary>
        /// Gets the name to store a new entry under: its date, followed by its title if it has one.
        /// </summary>
        /// <param name="date">The date the entry belongs to.</param>
        /// <param name="title">The title of the entry; may be empty.</param>
        /// <param name="extension">The file extension, including the leading dot.</param>
        /// <param name="maxTitleLength">The longest title to carry over into the name.</param>
        /// <returns>The file name.</returns>
        public static string GetFileName(DateTime date, string title, string extension, int maxTitleLength)
        {
            return GetFileName(date.ToString(DATE_FORMAT, CultureInfo.InvariantCulture), title, extension, maxTitleLength);
        }

        /// <summary>
        /// Gets the name to store an entry under, keeping the date prefix it was created with.
        /// </summary>
        /// <param name="datePrefix">The date part of the name.</param>
        /// <param name="title">The title of the entry; may be empty.</param>
        /// <param name="extension">The file extension, including the leading dot.</param>
        /// <param name="maxTitleLength">The longest title to carry over into the name.</param>
        /// <returns>The file name.</returns>
        public static string GetFileName(string datePrefix, string title, string extension, int maxTitleLength)
        {
            // Not FormattingHelpers.SanitizeItemName: a title made only of invalid characters must leave the
            // name bare rather than fall back to a volume name
            var titlePart = InvalidFileNameCharsRegex().Replace(title, string.Empty);
            titlePart = WhitespaceRegex().Replace(titlePart, " ").Trim();

            if (titlePart.Length > maxTitleLength)
                titlePart = titlePart[..maxTitleLength];

            // Trailing dots and spaces are dropped by Windows, which would make the name unstable
            titlePart = titlePart.TrimEnd('.', ' ');
            return titlePart.Length == 0 ? $"{datePrefix}{extension}" : $"{datePrefix} {titlePart}{extension}";
        }

        /// <summary>
        /// Gets the date prefix of a file name created by the journal.
        /// </summary>
        /// <param name="fileName">The file name to inspect.</param>
        /// <returns>The date prefix, or null when the file was not named by the journal.</returns>
        /// <remarks>Files without the prefix were named by the user, and the journal never renames those.</remarks>
        public static string? GetDatePrefix(string fileName)
        {
            var match = DatePrefixRegex().Match(fileName);
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>
        /// Gets a title for a file whose document has none, derived from the file name.
        /// </summary>
        /// <param name="fileName">The file name of the entry.</param>
        /// <returns>The title, or an empty string when the name holds nothing beyond a date.</returns>
        public static string GetTitleFromFileName(string fileName)
        {
            var name = Path.GetFileNameWithoutExtension(fileName);
            var datePrefix = GetDatePrefix(fileName);
            if (datePrefix is not null)
                name = name[datePrefix.Length..];

            return name.Trim();
        }

        /// <summary>
        /// Gets the date an entry belongs to, taken from its file name when the journal created it.
        /// </summary>
        /// <param name="fileName">The file name of the entry.</param>
        /// <returns>The date, or null when the name carries none.</returns>
        public static DateTime? GetDateFromFileName(string fileName)
        {
            var datePrefix = GetDatePrefix(fileName);
            return datePrefix is not null && DateTime.TryParseExact(datePrefix, DATE_FORMAT, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;
        }

        /// <summary>
        /// Counts the words of a body.
        /// </summary>
        /// <param name="body">The text to count.</param>
        /// <returns>The number of words.</returns>
        public static int CountWords(string body)
        {
            // Images are not words of the entry, and their addresses would add a few each
            return ImageRegex().Replace(body, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(x => x.Any(char.IsLetterOrDigit));
        }

        private static string StripInlineMarkdown(string text)
        {
            // An image's description names a picture rather than reading as part of the text
            text = ImageRegex().Replace(text, string.Empty);
            text = LinkRegex().Replace(text, "$1");
            text = EmphasisRegex().Replace(text, string.Empty);
            return text.Trim();
        }

        // A level-one heading. Deeper headings are part of the body
        [GeneratedRegex(@"^#[ \t]+(.+?)[ \t]*#*[ \t]*$")]
        private static partial Regex TitleLineRegex();

        [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})(?=[ .]|$)")]
        private static partial Regex DatePrefixRegex();

        [GeneratedRegex(@"^([-*_])\s*(\1\s*){2,}$")]
        private static partial Regex DividerRegex();

        // Headings, quotes, bullets, numbered items and task boxes
        [GeneratedRegex(@"^(\s*(#{1,6}|>|[-*+]|\d+[.)])\s+)+(\[[ xX]\]\s+)?")]
        private static partial Regex BlockPrefixRegex();

        // The address may be in angle brackets, which lets it contain spaces and parentheses
        [GeneratedRegex(@"!\[([^\]]*)\]\((<[^>]*>|[^)]*)\)")]
        private static partial Regex ImageRegex();

        [GeneratedRegex(@"\[([^\]]*)\]\((<[^>]*>|[^)]*)\)")]
        private static partial Regex LinkRegex();

        [GeneratedRegex(@"(\*\*|__|~~|`|\*|_)")]
        private static partial Regex EmphasisRegex();

        // Characters that are invalid in a file name on any platform the vault may be opened on
        [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]")]
        private static partial Regex InvalidFileNameCharsRegex();

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespaceRegex();
    }
}
