using OwlCore.Storage;
using SecureFolderFS.Core.Cryptography;
using SecureFolderFS.Core.FileSystem.Buffers;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.Storage.Extensions;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SecureFolderFS.Core.FileSystem.Helpers.Health
{
    public static partial class HealthHelpers
    {
        /// <summary>
        /// Represents the result of a file content validation.
        /// </summary>
        public sealed class FileContentValidationResult
        {
            /// <summary>
            /// Gets whether the file header is valid and readable.
            /// </summary>
            public bool IsHeaderValid { get; init; }

            /// <summary>
            /// Gets the list of chunk numbers that failed validation.
            /// </summary>
            public IReadOnlyList<long> CorruptedChunks { get; init; } = Array.Empty<long>();

            /// <summary>
            /// Gets whether the file is recoverable (header is valid but some chunks are corrupted).
            /// </summary>
            public bool IsRecoverable => IsHeaderValid && CorruptedChunks.Count > 0;

            /// <summary>
            /// Gets whether the file is irrecoverable (header is invalid).
            /// </summary>
            public bool IsIrrecoverable => !IsHeaderValid;

            /// <summary>
            /// Gets whether the file is completely valid.
            /// </summary>
            public bool IsValid => IsHeaderValid && CorruptedChunks.Count == 0;
        }

        /// <summary>
        /// Validates the contents of an encrypted file, checking both header and chunk integrity.
        /// </summary>
        /// <param name="file">The encrypted file to validate.</param>
        /// <param name="security">The security object for decryption.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="FileContentValidationResult"/> containing the validation results.</returns>
        public static async Task<FileContentValidationResult> ValidateFileContentsAsync(IFile file, Security security, CancellationToken cancellationToken = default)
        {
            await using var stream = await file.OpenStreamAsync(FileAccess.Read, FileShare.Read, cancellationToken);

            // Check if file is empty or too small to have a header
            if (stream.Length < security.HeaderCrypt.HeaderCiphertextSize)
            {
                return new FileContentValidationResult
                {
                    IsHeaderValid = stream.Length == 0, // Empty files are considered valid
                    CorruptedChunks = Array.Empty<long>()
                };
            }

            // Try to read and decrypt the header
            var headerBuffer = new HeaderBuffer(security.HeaderCrypt.HeaderPlaintextSize);
            try
            {
                var ciphertextHeader = new byte[security.HeaderCrypt.HeaderCiphertextSize];
                var read = await stream.ReadAtLeastAsync(ciphertextHeader, ciphertextHeader.Length, false, cancellationToken);

                if (read < ciphertextHeader.Length)
                {
                    return new FileContentValidationResult
                    {
                        IsHeaderValid = false,
                        CorruptedChunks = Array.Empty<long>()
                    };
                }

                var headerDecrypted = security.HeaderCrypt.DecryptHeader(ciphertextHeader, headerBuffer);
                if (!headerDecrypted)
                {
                    return new FileContentValidationResult
                    {
                        IsHeaderValid = false,
                        CorruptedChunks = Array.Empty<long>()
                    };
                }
            }
            catch (ArgumentException)
            {
                return new FileContentValidationResult
                {
                    IsHeaderValid = false,
                    CorruptedChunks = Array.Empty<long>()
                };
            }
            catch (CryptographicException)
            {
                return new FileContentValidationResult
                {
                    IsHeaderValid = false,
                    CorruptedChunks = Array.Empty<long>()
                };
            }

            // Header is valid, now check chunks
            var corruptedChunks = new List<long>();
            var ciphertextChunkSize = security.ContentCrypt.ChunkCiphertextSize;
            var plaintextChunkSize = security.ContentCrypt.ChunkPlaintextSize;
            var ciphertextChunk = ArrayPool<byte>.Shared.Rent(ciphertextChunkSize);
            var plaintextChunk = ArrayPool<byte>.Shared.Rent(plaintextChunkSize);

            try
            {
                long chunkNumber = 0;

                while (stream.Position < stream.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var read = await stream.ReadAtLeastAsync(ciphertextChunk.AsMemory(0, ciphertextChunkSize), ciphertextChunkSize, false, cancellationToken);
                    if (read == 0)
                        break;

                    // Only a fully zero-filled chunk is a legitimate sparse/repaired hole (see ChunkReader).
                    // Checking just the reserved nonce would let a tampered chunk - nonce zeroed but
                    // ciphertext left intact - pass as a valid hole and be reported as clean; requiring the
                    // whole chunk to be zero sends any partial tamper through decryption below, where a failed tag marks the chunk corrupted.
                    var isAllZeros = SpanExtensions.IsAllZeros(ciphertextChunk.AsSpan(0, read));

                    if (!isAllZeros)
                    {
                        // Try to decrypt the chunk
                        var decryptResult = security.ContentCrypt.DecryptChunk(
                            ciphertextChunk.AsSpan(0, read),
                            chunkNumber,
                            headerBuffer,
                            plaintextChunk);

                        if (!decryptResult)
                        {
                            corruptedChunks.Add(chunkNumber);
                        }
                    }

                    chunkNumber++;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(headerBuffer.Buffer);
                CryptographicOperations.ZeroMemory(ciphertextChunk.AsSpan(0, ciphertextChunkSize));
                CryptographicOperations.ZeroMemory(plaintextChunk.AsSpan(0, plaintextChunkSize));
                ArrayPool<byte>.Shared.Return(ciphertextChunk);
                ArrayPool<byte>.Shared.Return(plaintextChunk);
            }

            return new FileContentValidationResult
            {
                IsHeaderValid = true,
                CorruptedChunks = corruptedChunks
            };
        }

        /// <summary>
        /// Repairs corrupted chunks in a file by zeroing them out.
        /// </summary>
        /// <param name="file">The file to repair.</param>
        /// <param name="security">The security object for encryption.</param>
        /// <param name="corruptedChunks">The list of chunk numbers that are corrupted.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public static async Task<IResult> RepairFileChunksAsync(IFile file, Security security, IReadOnlyList<long> corruptedChunks, CancellationToken cancellationToken = default)
        {
            if (corruptedChunks.Count == 0)
                return Result.Success;

            var headerBuffer = new HeaderBuffer(security.HeaderCrypt.HeaderPlaintextSize);
            var ciphertextChunkSize = security.ContentCrypt.ChunkCiphertextSize;
            var ciphertextChunk = ArrayPool<byte>.Shared.Rent(ciphertextChunkSize);
            var plaintextChunk = ArrayPool<byte>.Shared.Rent(security.ContentCrypt.ChunkPlaintextSize);

            try
            {
                await using var stream = await file.OpenStreamAsync(FileAccess.ReadWrite, FileShare.None, cancellationToken);

                var headerSize = security.HeaderCrypt.HeaderCiphertextSize;
                var ciphertextHeader = new byte[headerSize];
                var headerRead = await stream.ReadAtLeastAsync(ciphertextHeader, headerSize, false, cancellationToken);
                if (headerRead < headerSize || !security.HeaderCrypt.DecryptHeader(ciphertextHeader, headerBuffer))
                    return Result.Failure(new CryptographicException("The file header can no longer be read. The file was changed after it was scanned."));

                // Zero buffer for writing
                var zeroBuffer = new byte[ciphertextChunkSize];

                foreach (var chunkNumber in corruptedChunks)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var chunkPosition = headerSize + (chunkNumber * ciphertextChunkSize);

                    // Check if position is within file bounds
                    if (chunkPosition >= stream.Length)
                        continue;

                    // Skip chunks that are no longer corrupted
                    stream.Position = chunkPosition;
                    var read = await stream.ReadAtLeastAsync(ciphertextChunk.AsMemory(0, ciphertextChunkSize), ciphertextChunkSize, false, cancellationToken);
                    if (read == 0 || SpanExtensions.IsAllZeros(ciphertextChunk.AsSpan(0, read)))
                        continue;

                    if (security.ContentCrypt.DecryptChunk(ciphertextChunk.AsSpan(0, read), chunkNumber, headerBuffer, plaintextChunk))
                        continue;

                    // Seek to chunk position and zero it out
                    stream.Position = chunkPosition;
                    await stream.WriteAsync(zeroBuffer.AsMemory(0, read), cancellationToken);
                }

                await stream.FlushAsync(cancellationToken);
                return Result.Success;
            }
            catch (Exception ex)
            {
                return Result.Failure(ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(headerBuffer.Buffer);
                CryptographicOperations.ZeroMemory(ciphertextChunk.AsSpan(0, ciphertextChunkSize));
                CryptographicOperations.ZeroMemory(plaintextChunk.AsSpan(0, security.ContentCrypt.ChunkPlaintextSize));
                ArrayPool<byte>.Shared.Return(ciphertextChunk);
                ArrayPool<byte>.Shared.Return(plaintextChunk);
            }
        }

        /// <summary>
        /// Deletes a file that has an irrecoverable header.
        /// </summary>
        /// <param name="file">The file to delete.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public static async Task<IResult> DeleteIrrecoverableFileAsync(IFile file, CancellationToken cancellationToken = default)
        {
            try
            {
                if (file is not IChildFile childFile)
                    return Result.Failure(new InvalidOperationException("File is not a child file."));

                var parent = await childFile.GetParentAsync(cancellationToken);
                if (parent is not IModifiableFolder modifiableFolder)
                    return Result.Failure(new InvalidOperationException("Parent folder does not support deletion."));

                await modifiableFolder.DeleteAsync(childFile, cancellationToken);
                return Result.Success;
            }
            catch (Exception ex)
            {
                return Result.Failure(ex);
            }
        }
    }
}

