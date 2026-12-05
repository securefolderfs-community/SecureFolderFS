using NUnit.Framework;
using OwlCore.Storage;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Shared;
using SecureFolderFS.Storage.Extensions;
using SecureFolderFS.Storage.VirtualFileSystem;

namespace SecureFolderFS.Tests.FileSystemTests
{
    /// <summary>
    /// Covers the app-owned data store that widgets (currently the DropZone) keep inside a vault.
    /// </summary>
    [TestFixture]
    public class VaultDataFileTests : BaseFileSystemTests
    {
        private const string DATA_FILENAME = "dropzone.sffsw";

        private IVfsRoot? _storageRoot;
        private IVaultService? _vaultService;

        [SetUp]
        public async Task Initialize()
        {
            var vaultFileSystemService = DI.Service<IVaultFileSystemService>();
            var localFileSystem = await vaultFileSystemService.GetLocalFileSystemAsync(default);

            _vaultService = DI.Service<IVaultService>();
            _storageRoot = await MountVault(localFileSystem, null);
        }

        [Test]
        public async Task WrittenContents_ShouldRoundTrip()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);
            ArgumentNullException.ThrowIfNull(_vaultService);

            // Arrange
            const string CONTENTS = """{"PinnedItems":[{"Path":"Documents/report.pdf","IsFolder":false}]}""";

            // Act
            var dataFile = await _vaultService.GetVaultDataFileAsync(_storageRoot, DATA_FILENAME, true);
            ArgumentNullException.ThrowIfNull(dataFile);
            await dataFile.WriteAllTextAsync(CONTENTS);

            var reopened = await _vaultService.GetVaultDataFileAsync(_storageRoot, DATA_FILENAME, false);
            ArgumentNullException.ThrowIfNull(reopened);

            // Assert
            Assert.That(await reopened.ReadAllTextAsync(), Is.EqualTo(CONTENTS));
        }

        [Test]
        public async Task ShrinkingContents_ShouldNotLeaveStaleBytes()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);
            ArgumentNullException.ThrowIfNull(_vaultService);

            // Arrange
            var dataFile = await _vaultService.GetVaultDataFileAsync(_storageRoot, DATA_FILENAME, true);
            ArgumentNullException.ThrowIfNull(dataFile);
            await dataFile.WriteAllTextAsync(new string('a', 8192));

            // Act - unpinning shrinks the payload, which must truncate rather than overwrite in place
            await dataFile.WriteAllTextAsync("b");

            // Assert
            Assert.That(await dataFile.ReadAllTextAsync(), Is.EqualTo("b"));
        }

        [Test]
        public async Task StoredContents_ShouldBeEncryptedOnDisk()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);
            ArgumentNullException.ThrowIfNull(_vaultService);
            ArgumentNullException.ThrowIfNull(CiphertextContentFolder);

            // Arrange
            const string CONTENTS = "PINNED_ITEM_MARKER";

            // Act
            var dataFile = await _vaultService.GetVaultDataFileAsync(_storageRoot, DATA_FILENAME, true);
            ArgumentNullException.ThrowIfNull(dataFile);
            await dataFile.WriteAllTextAsync(CONTENTS);

            // The name is stored verbatim, so the store can be found without the name cipher
            var ciphertextFile = await CiphertextContentFolder.TryGetFileByNameAsync(DATA_FILENAME);
            ArgumentNullException.ThrowIfNull(ciphertextFile);

            var rawContents = await ciphertextFile.ReadAllTextAsync();

            // Assert
            Assert.That(rawContents, Does.Not.Contain(CONTENTS));
        }

        [Test]
        public async Task DataFile_ShouldBeHiddenFromVaultContents()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);
            ArgumentNullException.ThrowIfNull(_vaultService);

            // Arrange
            var dataFile = await _vaultService.GetVaultDataFileAsync(_storageRoot, DATA_FILENAME, true);
            ArgumentNullException.ThrowIfNull(dataFile);
            await dataFile.WriteAllTextAsync("{}");

            // Act
            var names = new List<string>();
            await foreach (var item in _storageRoot.PlaintextRoot.GetItemsAsync())
                names.Add(item.Name);

            // Assert
            Assert.That(names, Does.Not.Contain(DATA_FILENAME));
        }

        [Test]
        public void UnreservedName_ShouldThrow()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);
            ArgumentNullException.ThrowIfNull(_vaultService);

            Assert.ThrowsAsync<ArgumentException>(async () =>
                await _vaultService.GetVaultDataFileAsync(_storageRoot, "dropzone.json", true));
        }
    }
}
