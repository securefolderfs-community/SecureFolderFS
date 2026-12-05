using SecureFolderFS.Core.WebDav.UnsafeNative;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SecureFolderFS.Core.WebDav.Helpers
{
    internal static class DriveMappingHelpers
    {
        private static readonly TimeSpan UnmountTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Attempts to disconnect a mapped network drive.
        /// </summary>
        /// <param name="mountPath">The path to the mapped network drive.</param>
        /// <param name="force">If true, the unmount is forced.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is true if the unmount was successful; otherwise, false.</returns>
        public static async Task DisconnectNetworkDriveAsync(string mountPath, bool force)
        {
            if (OperatingSystem.IsWindows())
            {
                _ = UnsafeNativeApis.WNetCancelConnection2(mountPath, 0, force);
            }
            else if (OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS())
            {
                // Invoke diskutil directly with an argument list so the mount path is passed as a single
                // argv element and never handed to a shell. Building a "sh -c \"...\"" command string here
                // lets shell metacharacters in the mount path (which derives from the attacker-influenceable
                // vault name) be parsed and executed as commands.
                var startInfo = new ProcessStartInfo
                {
                    FileName = "/usr/sbin/diskutil",
                    UseShellExecute = false
                };
                startInfo.ArgumentList.Add("unmount");
                if (force)
                    startInfo.ArgumentList.Add("force");
                startInfo.ArgumentList.Add(mountPath);

                try
                {
                    // Waited for, so the server is not stopped while the volume is still unmounting
                    using var timeoutCts = new CancellationTokenSource(UnmountTimeout);
                    using var process = Process.Start(startInfo);
                    if (process is null)
                        return;

                    await process.WaitForExitAsync(timeoutCts.Token);

                    // A volume mounted at a directory of the app's own leaves that directory behind, now empty.
                    // Deleting is non-recursive, so it never touches a directory that still has anything in it
                    if (process.ExitCode == 0 && Path.IsPathRooted(mountPath) && Directory.Exists(mountPath))
                        Directory.Delete(mountPath);
                }
                catch (Exception)
                {
                    // Best effort
                }
            }
        }
    }
}
