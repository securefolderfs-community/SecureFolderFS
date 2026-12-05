using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OwlCore.Storage;
using SecureFolderFS.Sdk.ViewModels.Controls.Storage.Browser;
using SecureFolderFS.Storage.Extensions;

namespace SecureFolderFS.Sdk.Helpers
{
    /// <summary>
    /// Translates between system paths and the vault-relative paths that widgets persist.
    /// </summary>
    /// <remarks>
    /// Paths are persisted relative to the vault root and always with '/' separators: the mount point of a
    /// vault changes between sessions and platforms, so an absolute path would not survive a remount.
    /// </remarks>
    public static class VaultPathHelpers
    {
        /// <summary>
        /// Gets the location of <paramref name="systemPath"/> relative to <paramref name="root"/>.
        /// </summary>
        /// <param name="root">The vault root that <paramref name="systemPath"/> must reside in.</param>
        /// <param name="systemPath">The absolute path of the item.</param>
        /// <returns>The relative path, or null when the item is the root itself or lies outside of it.</returns>
        public static string? GetRelativePath(IFolder root, string systemPath)
        {
            var rootId = TrimTrailingSeparators(root.Id);
            var itemPath = TrimTrailingSeparators(systemPath);

            if (rootId.Equals(itemPath, StringComparison.OrdinalIgnoreCase))
                return null;

            // Shares the segment-boundary check with the browser instead of a plain prefix comparison,
            // which would accept siblings such as '/vault-backup' for a '/vault' root
            if (!BrowserItemViewModel.IsAncestorOrSelf(itemPath, rootId))
                return null;

            var relativePath = itemPath[rootId.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.IsNullOrEmpty(relativePath) ? null : Normalize(relativePath);
        }

        /// <summary>
        /// Resolves a relative path produced by <see cref="GetRelativePath"/> back into a storable.
        /// </summary>
        /// <param name="root">The vault root to traverse from.</param>
        /// <param name="relativePath">The relative path to resolve.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If found, returns the item; otherwise null.</returns>
        /// <remarks>
        /// Walks the segments explicitly rather than delegating to a path parser: the path comes from a file
        /// that is writable while the vault is mounted, and traversing out of the vault must not be possible.
        /// </remarks>
        public static async Task<IStorable?> TryResolveAsync(IFolder root, string relativePath, CancellationToken cancellationToken = default)
        {
            var segments = Normalize(relativePath).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return null;

            IStorable? current = root;
            foreach (var segment in segments)
            {
                if (segment is "." or "..")
                    return null;

                if (current is not IFolder folder)
                    return null;

                current = await folder.TryGetFirstByNameAsync(segment, cancellationToken);
                if (current is null)
                    return null;
            }

            return current;
        }

        /// <summary>
        /// Resolves a relative link, as written in a document, against the folder that document is in.
        /// </summary>
        /// <param name="folderPath">The folder of the document, relative to the vault root.</param>
        /// <param name="link">The link to resolve; may be percent-encoded and contain '.' and '..' segments.</param>
        /// <returns>
        /// The target relative to the vault root, or null when the link is absolute, or would lead outside
        /// the vault - a document must never be able to reach files beyond it.
        /// </returns>
        public static string? ResolveLink(string folderPath, string link)
        {
            if (string.IsNullOrWhiteSpace(link) || link.StartsWith('/') || link.StartsWith('\\') || link.Contains(':'))
                return null;

            var segments = new List<string>(Normalize(folderPath).Split('/', StringSplitOptions.RemoveEmptyEntries));
            // Both separators count on every platform, so a link behaves the same wherever the vault is opened
            foreach (var segment in Uri.UnescapeDataString(link).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                switch (segment)
                {
                    case ".":
                        continue;

                    case "..":
                        if (segments.Count == 0)
                            return null;

                        segments.RemoveAt(segments.Count - 1);
                        continue;

                    default:
                        segments.Add(segment);
                        continue;
                }
            }

            return segments.Count == 0 ? null : string.Join('/', segments);
        }

        /// <summary>
        /// Gets the relative link that leads from a document in <paramref name="fromFolder"/> to <paramref name="target"/>.
        /// </summary>
        /// <param name="fromFolder">The folder of the document, relative to the vault root.</param>
        /// <param name="target">The item to link to, relative to the vault root.</param>
        /// <returns>The link, using '..' to climb out of <paramref name="fromFolder"/> where needed.</returns>
        public static string GetRelativeLink(string fromFolder, string target)
        {
            var from = Normalize(fromFolder).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var to = Normalize(target).Split('/', StringSplitOptions.RemoveEmptyEntries);

            var common = 0;
            while (common < from.Length && common < to.Length - 1 && from[common].Equals(to[common], StringComparison.OrdinalIgnoreCase))
                common++;

            return string.Join('/', Enumerable.Repeat("..", from.Length - common).Concat(to.Skip(common)));
        }

        /// <summary>
        /// Combines a relative folder path with an item name.
        /// </summary>
        public static string Combine(string? relativeFolderPath, string itemName)
        {
            return string.IsNullOrEmpty(relativeFolderPath) ? itemName : $"{Normalize(relativeFolderPath).TrimEnd('/')}/{itemName}";
        }

        /// <summary>
        /// Determines whether <paramref name="relativePath"/> points to <paramref name="other"/> or to one of its descendants.
        /// </summary>
        public static bool IsSelfOrDescendantOf(string relativePath, string other)
        {
            var path = Normalize(relativePath).TrimEnd('/');
            var ancestor = Normalize(other).TrimEnd('/');

            return path.Equals(ancestor, StringComparison.OrdinalIgnoreCase)
                   || path.StartsWith($"{ancestor}/", StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path)
        {
            return path.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        }

        private static string TrimTrailingSeparators(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
