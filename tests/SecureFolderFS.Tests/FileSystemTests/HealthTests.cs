using FluentAssertions;
using NUnit.Framework;
using OwlCore.Storage;
using SecureFolderFS.Core.FileSystem;
using SecureFolderFS.Core.FileSystem.Helpers.Health;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Health;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.UI.ServiceImplementation;
using SecureFolderFS.UI.ViewModels.Health;

namespace SecureFolderFS.Tests.FileSystemTests
{
    [TestFixture]
    public class HealthTests : BaseReadWriteTests
    {
        [SetUp]
        public async Task Initialize()
        {
            await SetupAsync(null);
        }

        [Test]
        public async Task RepairFileChunks_OnlyZeroesChunksThatAreStillCorrupted()
        {
            // Arrange
            var specifics = ((IWrapper<FileSystemSpecifics>)StorageRoot!).Inner;
            var security = specifics.Security;
            var chunkSize = security.ContentCrypt.ChunkPlaintextSize;
            var data = new byte[chunkSize * 3];
            Random.Shared.NextBytes(data);

            var plaintextFolder = (IModifiableFolder)StorageRoot!.PlaintextRoot;
            var plaintextFile = await plaintextFolder.CreateFileAsync("FILE");
            await using (var stream = await plaintextFile.OpenWriteAsync())
                await stream.WriteAsync(data);

            var ciphertextFile = await GetSingleCiphertextFileAsync();
            await CorruptChunkAsync(ciphertextFile, security.HeaderCrypt.HeaderCiphertextSize + security.ContentCrypt.ChunkCiphertextSize + 100);

            var scanResult = await HealthHelpers.ValidateFileContentsAsync(ciphertextFile, security);

            // Act: chunk 0 is valid (e.g. it was rewritten after the scan), chunk 1 is corrupted
            var repairResult = await HealthHelpers.RepairFileChunksAsync(ciphertextFile, security, [0L, 1L]);
            var afterRepair = await HealthHelpers.ValidateFileContentsAsync(ciphertextFile, security);

            // Assert
            scanResult.CorruptedChunks.Should().Equal(1L);
            repairResult.Successful.Should().BeTrue();
            afterRepair.IsValid.Should().BeTrue();

            var readBack = new byte[data.Length];
            await using (var stream = await plaintextFile.OpenReadAsync())
                await stream.ReadExactlyAsync(readBack);

            readBack.AsSpan(0, chunkSize).SequenceEqual(data.AsSpan(0, chunkSize)).Should().BeTrue("the valid chunk must not be zeroed");
            readBack.AsSpan(chunkSize, chunkSize).ToArray().Should().OnlyContain(x => x == 0);
            readBack.AsSpan(chunkSize * 2).SequenceEqual(data.AsSpan(chunkSize * 2)).Should().BeTrue();
        }

        [Test]
        public async Task GetIssueViewModel_UnreadableItem_IsSkipped_NotCorrupted()
        {
            // Arrange
            var service = new VaultHealthService();
            var ciphertextFile = await CreateCiphertextFileAsync();

            // Act
            var inUse = await service.GetIssueViewModelAsync(Result<IStorable>.Failure(ciphertextFile, new IOException("The file is in use.")), ciphertextFile, default);
            var accessDenied = await service.GetIssueViewModelAsync(Result<IStorable>.Failure(ciphertextFile, new UnauthorizedAccessException()), ciphertextFile, default);
            var folderInUse = await service.GetIssueViewModelAsync(Result<IStorable>.Failure(ciphertextFile, new AggregateException(new IOException())), ciphertextFile, default);
            var missingDirectoryId = await service.GetIssueViewModelAsync(Result<IStorable>.Failure(ciphertextFile, new AggregateException(new FileNotFoundException())), ciphertextFile, default);

            // Assert
            foreach (var issue in new[] { inUse, accessDenied, folderInUse })
            {
                issue.Should().NotBeNull();
                issue!.GetType().Should().Be(typeof(HealthIssueViewModel), "skipped items must not be repaired");
                issue.Title.Should().Contain("HealthItemSkipped");
            }

            missingDirectoryId.Should().BeOfType<HealthDirectoryIssueViewModel>();
        }

        [Test]
        public async Task StructureScan_SkipsSystemMetadataFiles()
        {
            // Arrange
            var contentFolder = (IModifiableFolder)CiphertextContentFolder!;
            await contentFolder.CreateFileAsync(".DS_Store");
            await contentFolder.CreateFileAsync("._FILE");
            var validator = StorageRoot!.Options.HealthStatistics.StructureContentsValidator!;
            var results = new List<IResult>();

            // Act
            await validator.ValidateResultAsync((CiphertextContentFolder!, new SynchronousProgress<IResult>(results.Add)));

            // Assert
            results.Should().OnlyContain(x => x.Successful);
        }

        private sealed class SynchronousProgress<T>(Action<T> action) : IProgress<T>
        {
            public void Report(T value) => action(value);
        }

        private async Task<IChildFile> CreateCiphertextFileAsync()
        {
            var plaintextFolder = (IModifiableFolder)StorageRoot!.PlaintextRoot;
            var plaintextFile = await plaintextFolder.CreateFileAsync("FILE");
            await using (var stream = await plaintextFile.OpenWriteAsync())
                await stream.WriteAsync(new byte[] { 1, 2, 3 });

            return await GetSingleCiphertextFileAsync();
        }

        private async Task<IChildFile> GetSingleCiphertextFileAsync()
        {
            var files = new List<IChildFile>();
            await foreach (var item in CiphertextContentFolder!.GetFilesAsync())
            {
                // Skip the Directory ID file
                if (item.Name.Contains("dirid", StringComparison.OrdinalIgnoreCase))
                    continue;

                files.Add(item);
            }

            return files.Should().ContainSingle().Subject;
        }

        private static async Task CorruptChunkAsync(IFile file, long position)
        {
            await using var stream = await file.OpenStreamAsync(FileAccess.ReadWrite);
            stream.Position = position;
            var value = stream.ReadByte();
            stream.Position = position;
            stream.WriteByte((byte)(value ^ 0xFF));
        }
    }
}
