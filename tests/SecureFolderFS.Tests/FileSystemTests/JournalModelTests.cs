using NUnit.Framework;
using OwlCore.Storage;
using OwlCore.Storage.Memory;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Shared;
using SecureFolderFS.Storage.Extensions;
using SecureFolderFS.Storage.VirtualFileSystem;

namespace SecureFolderFS.Tests.FileSystemTests
{
    [TestFixture]
    public class JournalModelTests : BaseFileSystemTests
    {
        private IVfsRoot? _storageRoot;
        private JournalModel? _journalModel;
        private InMemoryWidgetModel? _widgetModel;

        [SetUp]
        public async Task Initialize()
        {
            var vaultFileSystemService = DI.Service<IVaultFileSystemService>();
            var localFileSystem = await vaultFileSystemService.GetLocalFileSystemAsync(default);

            _storageRoot = await MountVault(localFileSystem, null);
            _widgetModel = new InMemoryWidgetModel();
            _journalModel = new JournalModel(_storageRoot.VirtualizedRoot, _widgetModel, false);
            await _journalModel.InitAsync();
        }

        [TearDown]
        public void Cleanup()
        {
            _journalModel?.Dispose();
        }

        [Test]
        public async Task CreateDefaultFolder_ShouldCreateAndRemember()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);
            ArgumentNullException.ThrowIfNull(_storageRoot);

            var path = await _journalModel.CreateDefaultFolderAsync();

            Assert.That(path, Is.EqualTo("Journal"));
            Assert.That(await _storageRoot.VirtualizedRoot.TryGetFirstByNameAsync("Journal"), Is.InstanceOf<IFolder>());

            // The folder list survives a reload from the widget store
            var reloaded = new JournalModel(_storageRoot.VirtualizedRoot, _widgetModel!, false);
            await reloaded.InitAsync();
            Assert.That(reloaded.Folders, Is.EqualTo(new[] { "Journal" }));
        }

        [Test]
        public async Task SaveNewEntry_ShouldWriteDatedMarkdownFile()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var entry = await _journalModel.SaveEntryAsync(null, folder, "Morning pages", "A quiet start.");

            Assert.That(entry.File.Name, Is.EqualTo($"{DateTime.Now:yyyy-MM-dd} Morning pages.md"));
            Assert.That(await entry.File.ReadAllTextAsync(), Is.EqualTo("# Morning pages\n\nA quiet start."));
            Assert.That(entry.Title, Is.EqualTo("Morning pages"));
            Assert.That(entry.Snippet, Is.EqualTo("A quiet start."));
        }

        [Test]
        public async Task SaveEntry_WithNewTitle_ShouldRenameJournalNamedFile()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var entry = await _journalModel.SaveEntryAsync(null, folder, "Draft", "Text");
            var renamed = await _journalModel.SaveEntryAsync(entry, folder, "Final", "Text");

            Assert.That(renamed.File.Name, Is.EqualTo($"{DateTime.Now:yyyy-MM-dd} Final.md"));
            Assert.That((await _journalModel.GetEntriesAsync(null, null)).Select(x => x.File.Name), Is.EqualTo(new[] { renamed.File.Name }));
        }

        [Test]
        public async Task SaveEntry_OfUserNamedFile_ShouldKeepItsName()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);
            ArgumentNullException.ThrowIfNull(_storageRoot);

            var folderPath = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var folder = (IModifiableFolder)await _storageRoot.VirtualizedRoot.GetFirstByNameAsync(folderPath);
            var file = await folder.CreateFileAsync("Groceries.md");
            await file.WriteAllTextAsync("milk");

            var entry = (await _journalModel.GetEntriesAsync(null, null)).Single();
            var saved = await _journalModel.SaveEntryAsync(entry, folderPath, "Shopping list", "milk");

            Assert.That(entry.Title, Is.EqualTo("Groceries"));
            Assert.That(saved.File.Name, Is.EqualTo("Groceries.md"));
        }

        [Test]
        public async Task GetEntries_ShouldListMostRecentlySavedFirst()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var first = await _journalModel.SaveEntryAsync(null, folder, "First", "1");
            await Task.Delay(50);
            await _journalModel.SaveEntryAsync(null, folder, "Second", "2");
            await Task.Delay(50);
            await _journalModel.SaveEntryAsync(first, folder, "First", "1, edited");

            var entries = await _journalModel.GetEntriesAsync(null, null);
            var recent = await _journalModel.GetEntriesAsync(null, 1);

            Assert.That(entries.Select(x => x.Title), Is.EqualTo(new[] { "First", "Second" }));
            Assert.That(recent.Select(x => x.Title), Is.EqualTo(new[] { "First" }));
        }

        [Test]
        public async Task DeleteEntry_ShouldRemoveFile()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var entry = await _journalModel.SaveEntryAsync(null, folder, "Gone", "soon");
            await _journalModel.DeleteEntryAsync(entry);

            Assert.That(await _journalModel.GetEntriesAsync(null, null), Is.Empty);
        }

        [Test]
        public async Task ReadOnlyJournal_ShouldRefuseWrites()
        {
            ArgumentNullException.ThrowIfNull(_storageRoot);

            var readOnly = new JournalModel(_storageRoot.VirtualizedRoot, new InMemoryWidgetModel(), true);

            Assert.That(await readOnly.CreateDefaultFolderAsync(), Is.Null);
            Assert.ThrowsAsync<InvalidOperationException>(async () => await readOnly.SaveEntryAsync(null, "Journal", "a", "b"));
        }

        [Test]
        public async Task AddImage_FromOutsideVault_ShouldCopyIntoAttachments()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var outside = new MemoryFolder("/outside", "outside");
            var image = await outside.CreateFileAsync("photo (1).png");
            await image.WriteBytesAsync([ 1, 2, 3 ]);

            var first = await _journalModel.AddImageAsync(folder, image);
            var second = await _journalModel.AddImageAsync(folder, image);

            Assert.That(first, Is.EqualTo("Attachments/photo (1).png"));
            Assert.That(second, Is.Not.EqualTo(first), "A second copy must not overwrite the first");

            var resolved = await _journalModel.ResolveImageAsync(folder, first);
            Assert.That(resolved, Is.Not.Null);
            await using var stream = await resolved!.OpenReadAsync();
            using var content = new MemoryStream();
            await stream.CopyToAsync(content);
            Assert.That(content.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        [Test]
        public async Task AddImage_FromInsideVault_ShouldLinkWithoutCopying()
        {
            ArgumentNullException.ThrowIfNull(_journalModel);
            ArgumentNullException.ThrowIfNull(_storageRoot);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();
            var root = (IModifiableFolder)_storageRoot.VirtualizedRoot;
            var image = await root.CreateFileAsync("cover.png");
            await image.WriteBytesAsync([ 4, 5 ]);

            var link = await _journalModel.AddImageAsync(folder, image);

            Assert.That(link, Is.EqualTo("../cover.png"));
            Assert.That((await _journalModel.ResolveImageAsync(folder, link))?.Name, Is.EqualTo("cover.png"));
            Assert.That(await ((IFolder)(await root.GetFirstByNameAsync(folder))).TryGetFirstByNameAsync("Attachments"), Is.Null);
        }

        [TestCase("../../outside.png")]
        [TestCase("/etc/passwd")]
        [TestCase("https://example.com/a.png")]
        public async Task ResolveImage_OutsideVault_ShouldReturnNull(string link)
        {
            ArgumentNullException.ThrowIfNull(_journalModel);

            var folder = await _journalModel.CreateDefaultFolderAsync() ?? throw new InvalidOperationException();

            Assert.That(await _journalModel.ResolveImageAsync(folder, link), Is.Null);
        }

        private sealed class InMemoryWidgetModel : IWidgetModel
        {
            public string WidgetId => "journal_widget";

            public WidgetDataModel DataModel { get; } = new("journal_widget");

            public Task<string?> GetWidgetDataAsync(CancellationToken cancellationToken = default)
            {
                return Task.FromResult(DataModel.WidgetsData);
            }

            public Task<bool> SetWidgetDataAsync(string? value, CancellationToken cancellationToken = default)
            {
                DataModel.WidgetsData = value;
                return Task.FromResult(true);
            }
        }
    }
}
