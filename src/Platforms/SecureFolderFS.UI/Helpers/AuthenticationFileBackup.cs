using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OwlCore.Storage;
using SecureFolderFS.Storage.Extensions;

namespace SecureFolderFS.UI.Helpers
{
    /// <summary>
    /// Keeps the original contents of an authentication configuration file, so that an aborted re-enrollment can restore it.
    /// </summary>
    public sealed class AuthenticationFileBackup
    {
        private readonly IFolder _vaultFolder;
        private readonly string _fileName;
        private byte[]? _originalContents;
        private bool _isCaptured;

        public AuthenticationFileBackup(IFolder vaultFolder, string fileName)
        {
            _vaultFolder = vaultFolder;
            _fileName = fileName;
        }

        /// <summary>
        /// Captures the current contents of the file. Only the first call has an effect.
        /// </summary>
        public async Task CaptureAsync(CancellationToken cancellationToken = default)
        {
            if (_isCaptured)
                return;

            var file = await _vaultFolder.TryGetFileByNameAsync(_fileName, cancellationToken);
            if (file is not null)
            {
                await using var stream = await file.OpenStreamAsync(FileAccess.Read, cancellationToken);
                using var memoryStream = new MemoryStream();
                await stream.CopyToAsync(memoryStream, cancellationToken);
                _originalContents = memoryStream.ToArray();
            }

            _isCaptured = true;
        }

        /// <summary>
        /// Writes the captured contents back to the file.
        /// </summary>
        /// <returns>True if the original file was restored; false if there was no original file to restore.</returns>
        public async Task<bool> TryRestoreAsync(CancellationToken cancellationToken = default)
        {
            if (_originalContents is null || _vaultFolder is not IModifiableFolder modifiableFolder)
                return false;

            var file = await modifiableFolder.CreateFileAsync(_fileName, true, cancellationToken);
            await using var stream = await file.OpenStreamAsync(FileAccess.Write, cancellationToken);
            stream.SetLength(0L);
            await stream.WriteAsync(_originalContents, cancellationToken);
            await stream.FlushAsync(cancellationToken);

            return true;
        }
    }
}
