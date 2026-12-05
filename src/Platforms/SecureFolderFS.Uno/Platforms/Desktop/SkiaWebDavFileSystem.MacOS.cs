using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NWebDav.Server.Dispatching;
using SecureFolderFS.Core.FileSystem;
using SecureFolderFS.Core.FileSystem.Storage;
using SecureFolderFS.Core.WebDav;
using SecureFolderFS.Core.WebDav.AppModels;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Storage.SystemStorageEx;
using SecureFolderFS.Storage.VirtualFileSystem;
using SecureFolderFS.Uno.Helpers;

namespace SecureFolderFS.Uno.Platforms.Desktop
{
    /// <inheritdoc cref="IFileSystemInfo"/>
    internal sealed partial class SkiaWebDavFileSystem : WebDavFileSystem
    {
#if __UNO_SKIA_MACOS__
        private static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Gets the directory volumes are mounted in.
        /// </summary>
        /// <remarks>
        /// Volumes are mounted here directly, rather than by Finder into '/Volumes': Finder's 'mount volume' takes
        /// about 90 seconds before the volume becomes usable, and picks a different mount point when the default
        /// one is taken.
        /// </remarks>
        private static string MountDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), nameof(SecureFolderFS), "mount");

        /// <inheritdoc/>
        public override Task<string> GetVolumeNameAsync(string candidateName, CancellationToken cancellationToken = default)
        {
            try
            {
                // Names only: anything more would stat each entry, which blocks for minutes on an unreachable mount
                var taken = Directory.Exists(MountDirectory) ? Directory.EnumerateFileSystemEntries(MountDirectory).Select(Path.GetFileName) : [];
                return Task.FromResult(CollisionHelpers.GetAvailableName(candidateName, taken!, "{0}_{1}{2}"));
            }
            catch (Exception)
            {
                return Task.FromResult(candidateName);
            }
        }

        /// <inheritdoc/>
        protected override async Task<IVfsRoot> MountAsync(
            FileSystemSpecifics specifics,
            HttpListener listener,
            WebDavOptions options,
            IRequestDispatcher requestDispatcher,
            CancellationToken cancellationToken)
        {
            var remotePath = DriveMappingHelpers.GetRemotePath(options.Protocol, options.Domain, options.Port, options.VolumeName);
            var mountPath = Path.Combine(MountDirectory, options.VolumeName);

            // The system mounts the volume by talking to this server, so it has to be serving first
            var webDavWrapper = new WebDavWrapper(listener, requestDispatcher, mountPath);
            webDavWrapper.StartFileSystem();

            try
            {
                await MountVolumeAsync(remotePath, mountPath, options.VolumeName, cancellationToken);

                var virtualizedRoot = new SystemFolderEx(mountPath);
                var plaintextRoot = new CryptoFolder(Path.DirectorySeparatorChar.ToString(), specifics.ContentFolder, specifics);
                return new WebDavVfsRoot(webDavWrapper, virtualizedRoot, plaintextRoot, specifics);
            }
            catch (Exception)
            {
                // Unmounts the volume too, should it have been mounted after all
                await webDavWrapper.CloseFileSystemAsync();
                throw;
            }
        }

        /// <summary>
        /// Mounts a WebDAV share at the given directory, and waits until the volume is available.
        /// </summary>
        /// <param name="remotePath">The address of the share.</param>
        /// <param name="mountPath">The directory to mount the volume at, which is created if needed.</param>
        /// <param name="volumeName">The name of the volume, as shown in Finder.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        private static async Task MountVolumeAsync(string remotePath, string mountPath, string volumeName, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(mountPath);

            // -S: no authentication or "server not responding" dialogs. It also unmounts the volume as soon as the
            // server stops responding (e.g. when the app quits unexpectedly) instead of leaving it behind unreachable
            var startInfo = new ProcessStartInfo("/sbin/mount_webdav")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-S");
            startInfo.ArgumentList.Add("-v");
            startInfo.ArgumentList.Add(volumeName);
            startInfo.ArgumentList.Add(new Uri(remotePath).AbsoluteUri);
            startInfo.ArgumentList.Add(mountPath);

            using var process = Process.Start(startInfo) ?? throw new IOException("The WebDAV volume could not be mounted.");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(MountTimeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                SafetyHelpers.NoFailure(() => process.Kill());
                if (cancellationToken.IsCancellationRequested)
                    throw;

                throw new TimeoutException("The WebDAV volume was not mounted in time.");
            }

            if (process.ExitCode != 0)
            {
                var error = (await process.StandardError.ReadToEndAsync(CancellationToken.None)).Trim();
                SafetyHelpers.NoFailure(() => Directory.Delete(mountPath));
                throw new IOException($"The WebDAV volume could not be mounted. {error}".TrimEnd());
            }
        }
#endif
    }
}
