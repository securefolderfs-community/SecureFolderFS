using System.Reflection;
using System.Runtime.InteropServices;
using FluentAssertions;
using NUnit.Framework;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.SecureStore;

namespace SecureFolderFS.Tests.HelperTests
{
    [TestFixture]
    [NonParallelizable]
    public class SecureKeyTests
    {
        [Test]
        public void UseKey_AfterProtectionSettingChanged_ReturnsOriginalKey()
        {
            // Arrange
            var original = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
            var previous = SharedConfiguration.UseCoreMemoryProtection;
            SharedConfiguration.UseCoreMemoryProtection = true;
            using var key = SecureKey.FromCopy(original);

            try
            {
                // Act
                SharedConfiguration.UseCoreMemoryProtection = false;
                var read = key.UseKey(span => span.ToArray());

                // Assert
                read.Should().Equal(original);
            }
            finally
            {
                SharedConfiguration.UseCoreMemoryProtection = previous;
            }
        }

        [Test]
        public void Dispose_KeysSharingPages_KeepsOtherKeysLocked()
        {
            // Arrange: small keys are allocated close together and share pages
            var previous = SharedConfiguration.UseCoreMemoryProtection;
            SharedConfiguration.UseCoreMemoryProtection = true;

            try
            {
                var baseline = GetLockedPages().Count;
                var keys = Enumerable.Range(0, 64).Select(_ => SecureKey.CreateSecureRandom(32)).ToArray();
                if (GetLockedPages().Count == baseline)
                    Assert.Ignore("Memory locking is not available in this environment.");

                // Act: dispose all but the last key
                foreach (var key in keys[..^1])
                    key.Dispose();

                // Assert: the page of the remaining key is still locked, and nothing leaks once it is disposed
                GetLockedPages().Should().Contain(GetPageOf(keys[^1]));

                keys[^1].Dispose();
                GetLockedPages().Count.Should().Be(baseline);
            }
            finally
            {
                SharedConfiguration.UseCoreMemoryProtection = previous;
            }
        }

        private static nint GetPageOf(SecureKey key)
        {
            // The buffer is pinned, so its address is stable
            var buffer = (byte[])typeof(SecureKey).GetField("_obfuscatedKey", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(key)!;
            var address = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
            return address - (address % Environment.SystemPageSize);
        }

        private static List<nint> GetLockedPages()
        {
            var field = typeof(SecureKey).GetField("LockedPages", BindingFlags.NonPublic | BindingFlags.Static)!;
            var pages = (Dictionary<nint, int>)field.GetValue(null)!;
            lock (pages)
                return pages.Keys.ToList();
        }
    }
}
