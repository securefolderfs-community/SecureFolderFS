using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Storage.VirtualFileSystem;
using SecureFolderFS.Uno.Helpers;

namespace SecureFolderFS.Uno.Platforms.Windows.ServiceImplementation
{
    /// <inheritdoc cref="IPrivacyService"/>
    internal sealed class WindowsPrivacyService : IPrivacyService
    {
        /// <inheritdoc/>
        public async Task<bool> ClearTracesAsync(CancellationToken cancellationToken = default)
        {
            var success = true;
            try
            {
                // Clear Windows Recent Items (Jump Lists and Recent folder)
                ClearRecentDocuments();
            }
            catch (Exception)
            {
                success = false;
            }

            // Wipe the WebDAV redirector file cache, which may hold plaintext copies of vault files.
            // Skip it while a WebDAV vault is mounted - the redirector may still be using its cached files
            // and the cache can be wiped once all WebDAV vaults are locked
            if (IsWebDavVaultMounted())
                return false;

            success &= await WebDavRedirectorHelpers.TryClearFileCacheAsync();
            return success;
        }

        private static bool IsWebDavVaultMounted()
        {
            return FileSystemManager.Instance.FileSystems.Any(x => x.FileSystemName == Core.WebDav.Constants.FileSystem.FS_NAME);
        }

        /// <summary>
        /// Clears the Windows Recent Documents list using Shell32 API.
        /// </summary>
        private static void ClearRecentDocuments()
        {
#if WINDOWS
        // Use SHAddToRecentDocs with null to clear the recent documents list
        // SHARD_PIDL = 0x00000001
        SecureFolderFS.Uno.PInvoke.UnsafeNative.SHAddToRecentDocs(0x00000001, IntPtr.Zero);
#endif
        }
    }
}

