using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Miscreant;

namespace SecureFolderFS.Core.Cryptography.Cipher
{
    public sealed class AesSiv256 : IDisposable
    {
        private readonly Aead _aesCmacSiv;

        /// <summary>
        /// Holds the concatenated DEK and MAC key.
        /// </summary>
        private readonly byte[] _longKey;

        private AesSiv256(Aead aesCmacSiv, byte[] longKey)
        {
            _aesCmacSiv = aesCmacSiv;
            _longKey = longKey;
        }

        public static AesSiv256 CreateInstance(ReadOnlySpan<byte> dekKey, ReadOnlySpan<byte> macKey)
        {
            // The longKey will be split into two keys - one for S2V and the other one for CTR
            var longKey = GC.AllocateArray<byte>(dekKey.Length + macKey.Length, pinned: true);
            try
            {
                var longKeySpan = longKey.AsSpan();

                // Copy keys
                dekKey.CopyTo(longKeySpan);
                macKey.CopyTo(longKeySpan.Slice(dekKey.Length));

                var aesCmacSiv = Aead.CreateAesCmacSiv(longKey);
                return new AesSiv256(aesCmacSiv, longKey);
            }
            catch (Exception)
            {
                CryptographicOperations.ZeroMemory(longKey);
                throw;
            }
        }

        [MethodImpl(MethodImplOptions.Synchronized)]
        public byte[] Encrypt(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> associatedData)
        {
            return _aesCmacSiv.Seal(bytes.ToArray(), data: associatedData.ToArray());
        }

        [MethodImpl(MethodImplOptions.Synchronized)]
        public byte[] Decrypt(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> associatedData)
        {
            return _aesCmacSiv.Open(bytes.ToArray(), data: associatedData.ToArray());
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            try
            {
                _aesCmacSiv.Dispose();
            }
            catch (Exception ex)
            {
                // TODO: Investigate. Sometimes an exception is thrown when disposing the Aead instance
                _ = ex;
            }
            finally
            {
                // Zero the master key material last, so the AEAD is torn down before its key disappears
                CryptographicOperations.ZeroMemory(_longKey);
            }
        }
    }
}
