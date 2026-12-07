using System;
using System.IO;

namespace SecureFolderFS.Shared.Helpers
{
    public static class SystemPathHelpers
    {
        /// <summary>
        /// Gets the path of <paramref name="childPath"/> relative to <paramref name="parentPath"/>, if it is the same folder or inside it.
        /// </summary>
        /// <param name="parentPath">The path of the parent folder.</param>
        /// <param name="childPath">The path to check.</param>
        /// <param name="relativePath">The relative path, or "." when both paths point to the same folder.</param>
        /// <returns>True if <paramref name="childPath"/> is <paramref name="parentPath"/> or inside it; otherwise false.</returns>
        public static bool TryGetRelativePath(string? parentPath, string? childPath, out string relativePath)
        {
            relativePath = string.Empty;
            if (string.IsNullOrEmpty(parentPath) || string.IsNullOrEmpty(childPath))
                return false;

            string path;
            try
            {
                path = Path.GetRelativePath(parentPath, childPath);
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (Path.IsPathRooted(path))
                return false;

            if (path == ".."
                || path.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
                return false;

            relativePath = path;
            return true;
        }
    }
}
