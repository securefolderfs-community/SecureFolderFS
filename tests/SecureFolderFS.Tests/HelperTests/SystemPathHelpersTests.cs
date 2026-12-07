using FluentAssertions;
using NUnit.Framework;
using OwlCore.Storage;
using OwlCore.Storage.Memory;
using SecureFolderFS.Shared.Helpers;

namespace SecureFolderFS.Tests.HelperTests
{
    [TestFixture]
    public class SystemPathHelpersTests
    {
        private static readonly char S = Path.DirectorySeparatorChar;

        [Test]
        public void TryGetRelativePath_ChildFolder_ReturnsRelativePath()
        {
            SystemPathHelpers.TryGetRelativePath($"{S}vault{S}content", $"{S}vault{S}content{S}a{S}b", out var relative).Should().BeTrue();
            relative.Should().Be($"a{S}b");
        }

        [Test]
        public void TryGetRelativePath_SameFolder_ReturnsDot()
        {
            SystemPathHelpers.TryGetRelativePath($"{S}vault{S}content{S}", $"{S}vault{S}content", out var relative).Should().BeTrue();
            relative.Should().Be(".");
        }

        [Test]
        public void TryGetRelativePath_SiblingWithSamePrefix_ReturnsFalse()
        {
            SystemPathHelpers.TryGetRelativePath($"{S}vault{S}content", $"{S}vault{S}content_backup{S}a", out _).Should().BeFalse();
            SystemPathHelpers.TryGetRelativePath($"{S}vault", $"{S}vault2", out _).Should().BeFalse();
        }

        [Test]
        public void TryGetRelativePath_Parent_ReturnsFalse()
        {
            SystemPathHelpers.TryGetRelativePath($"{S}vault{S}content", $"{S}vault", out _).Should().BeFalse();
        }

        [Test]
        public void TryGetRelativePath_FolderNameStartingWithDots_IsInside()
        {
            SystemPathHelpers.TryGetRelativePath($"{S}vault", $"{S}vault{S}..hidden", out var relative).Should().BeTrue();
            relative.Should().Be("..hidden");
        }

        [Test]
        public async Task RelativePath_ResolvesWithGetItemByRelativePathAsync()
        {
            var root = new MemoryFolder($"{S}root", "root");
            var a = (IModifiableFolder)await root.CreateFolderAsync("a");
            var file = await a.CreateFileAsync("b.txt");

            SystemPathHelpers.TryGetRelativePath($"{S}mnt", $"{S}mnt{S}a{S}b.txt", out var relative).Should().BeTrue();
            var resolved = await root.GetItemByRelativePathAsync(relative);

            resolved.Id.Should().Be(file.Id);
        }
    }
}
