using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OwlCore.Storage;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.Storage.Extensions;
using SecureFolderFS.Storage.Renamable;

namespace SecureFolderFS.Sdk.AppModels
{
    /// <summary>
    /// Represents a journal entry stored in the vault.
    /// </summary>
    /// <param name="File">The Markdown file holding the entry.</param>
    /// <param name="FolderPath">The journal folder the entry is in, relative to the vault root.</param>
    /// <param name="Title">The title of the entry; empty when it has none.</param>
    /// <param name="Snippet">A plain-text excerpt of the body.</param>
    /// <param name="Date">The day the entry belongs to.</param>
    /// <param name="Modified">When the entry was last saved.</param>
    public sealed record JournalEntry(IChildFile File, string FolderPath, string Title, string Snippet, DateTime Date, DateTime Modified);

    /// <summary>
    /// Keeps a journal inside a vault: a set of folders whose Markdown files are the entries.
    /// </summary>
    /// <remarks>
    /// Entries are ordinary files in the vault, so they remain available in the file browser. Only the list of
    /// journal folders is kept in the widget's own store.
    /// </remarks>
    public sealed class JournalModel : IDisposable
    {
        private static readonly string[] EntryExtensions = [ Constants.Widgets.Journal.ENTRY_EXTENSION, ".markdown", ".txt" ];

        private readonly IFolder _vaultRoot;
        private readonly IWidgetModel _widgetModel;
        private readonly List<string> _folders;
        private readonly SemaphoreSlim _writeSemaphore;

        /// <summary>
        /// Occurs when entries are saved or deleted, or journal folders are added or removed.
        /// </summary>
        public event EventHandler? Changed;

        /// <summary>
        /// Gets the journal folders, relative to the vault root.
        /// </summary>
        public IReadOnlyList<string> Folders => _folders;

        /// <summary>
        /// Gets whether the vault forbids modifications, in which case entries can be read but not written.
        /// </summary>
        public bool IsReadOnly { get; }

        /// <summary>
        /// Gets the root of the unlocked vault the journal lives in.
        /// </summary>
        public IFolder VaultRoot => _vaultRoot;

        public JournalModel(IFolder vaultRoot, IWidgetModel widgetModel, bool isReadOnly)
        {
            _vaultRoot = vaultRoot;
            _widgetModel = widgetModel;
            _folders = new();
            _writeSemaphore = new(1, 1);
            IsReadOnly = isReadOnly;
        }

        /// <summary>
        /// Loads the journal folders.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task InitAsync(CancellationToken cancellationToken = default)
        {
            _folders.Clear();

            var serialized = await _widgetModel.GetWidgetDataAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(serialized))
                return;

            var dataModel = await StreamSerializer.Instance.TryDeserializeFromStringAsync<JournalDataModel>(serialized, cancellationToken);
            foreach (var folder in dataModel?.Folders ?? [])
            {
                if (!string.IsNullOrWhiteSpace(folder) && !ContainsFolder(folder))
                    _folders.Add(folder);
            }
        }

        /// <summary>
        /// Adds a folder to keep entries in.
        /// </summary>
        /// <param name="relativePath">The folder, relative to the vault root.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the folder was added, returns true; otherwise false.</returns>
        public async Task<bool> AddFolderAsync(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || ContainsFolder(relativePath))
                return false;

            _folders.Add(relativePath);
            await SaveFoldersAsync();
            Changed?.Invoke(this, EventArgs.Empty);

            return true;
        }

        /// <summary>
        /// Stops keeping entries in a folder. The folder and its files are left untouched.
        /// </summary>
        /// <param name="relativePath">The folder, relative to the vault root.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task RemoveFolderAsync(string relativePath)
        {
            if (_folders.RemoveAll(x => x.Equals(relativePath, StringComparison.OrdinalIgnoreCase)) == 0)
                return;

            await SaveFoldersAsync();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Creates a journal folder at the root of the vault and starts keeping entries in it.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If available, returns the path of the folder; otherwise null.</returns>
        public async Task<string?> CreateDefaultFolderAsync(CancellationToken cancellationToken = default)
        {
            if (IsReadOnly || _vaultRoot is not IModifiableFolder modifiableRoot)
                return null;

            // An existing folder of that name is adopted rather than duplicated
            var name = Constants.Widgets.Journal.DEFAULT_FOLDER_NAME;
            var existing = await modifiableRoot.TryGetFirstByNameAsync(name, cancellationToken);
            if (existing is not IFolder)
            {
                if (existing is not null)
                    name = CollisionHelpers.GetAvailableName(name, await GetNamesAsync(modifiableRoot, cancellationToken));

                await modifiableRoot.CreateFolderAsync(name, false, cancellationToken);
            }

            await AddFolderAsync(name);
            return name;
        }

        /// <summary>
        /// Gets the entries of the journal, most recently saved first.
        /// </summary>
        /// <param name="folderPath">The journal folder to list, or null to list all of them.</param>
        /// <param name="take">The most entries to return, or null to return all of them.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is the entries.</returns>
        public async Task<IReadOnlyList<JournalEntry>> GetEntriesAsync(string? folderPath, int? take, CancellationToken cancellationToken = default)
        {
            var candidates = new List<(IChildFile File, string FolderPath, DateTime Modified)>();
            foreach (var path in folderPath is null ? _folders.ToArray() : [ folderPath ])
            {
                // A journal folder may have been moved or deleted in the file browser since
                if (await VaultPathHelpers.TryResolveAsync(_vaultRoot, path, cancellationToken) is not IFolder folder)
                    continue;

                await foreach (var item in folder.GetItemsAsync(StorableType.File, cancellationToken))
                {
                    if (item is not IChildFile file || !IsEntryFile(file.Name))
                        continue;

                    var modified = await SafetyHelpers.NoFailureAsync(async () => await file.GetDateModifiedAsync(cancellationToken));
                    candidates.Add((file, path, modified ?? DateTime.MinValue));
                }
            }

            // Only the entries that are returned are opened, which is what keeps the recent list cheap
            var selected = candidates.OrderByDescending(x => x.Modified).Take(take ?? int.MaxValue);
            var entries = new List<JournalEntry>();
            foreach (var (file, path, modified) in selected)
            {
                var preview = await SafetyHelpers.NoFailureAsync(async () => await ReadPreviewAsync(file, cancellationToken)) ?? string.Empty;
                entries.Add(CreateEntry(file, path, preview, modified));
            }

            return entries;
        }

        /// <summary>
        /// Reads the title and body of an entry.
        /// </summary>
        /// <param name="entry">The entry to read.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is the title and body.</returns>
        public async Task<(string Title, string Body)> ReadEntryAsync(JournalEntry entry, CancellationToken cancellationToken = default)
        {
            var document = await entry.File.ReadAllTextAsync(cancellationToken: cancellationToken);
            return JournalHelpers.Split(document);
        }

        /// <summary>
        /// Saves an entry, creating its file when it is new.
        /// </summary>
        /// <param name="entry">The entry to overwrite, or null to create a new one.</param>
        /// <param name="folderPath">The journal folder a new entry is created in.</param>
        /// <param name="title">The title of the entry; may be empty.</param>
        /// <param name="body">The Markdown body of the entry.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is the saved entry.</returns>
        /// <remarks>
        /// A file the journal named is renamed to follow its title. Files named by the user keep their name.
        /// </remarks>
        public async Task<JournalEntry> SaveEntryAsync(JournalEntry? entry, string folderPath, string title, string body, CancellationToken cancellationToken = default)
        {
            if (IsReadOnly)
                throw new InvalidOperationException("The vault is read-only.");

            JournalEntry savedEntry;
            await _writeSemaphore.WaitAsync(cancellationToken);
            try
            {
                var document = JournalHelpers.Compose(title, body);
                var file = entry is null
                    ? await CreateEntryFileAsync(folderPath, title, cancellationToken)
                    : await RenameToTitleAsync(entry, title, cancellationToken);

                await file.WriteAllTextAsync(document, cancellationToken: cancellationToken);
                savedEntry = CreateEntry(file, entry?.FolderPath ?? folderPath, document, DateTime.Now);
            }
            finally
            {
                _ = _writeSemaphore.Release();
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return savedEntry;
        }

        /// <summary>
        /// Deletes an entry.
        /// </summary>
        /// <param name="entry">The entry to delete.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        /// <remarks>The deletion goes through the mounted vault, so it lands in the recycle bin when one is enabled.</remarks>
        public async Task DeleteEntryAsync(JournalEntry entry, CancellationToken cancellationToken = default)
        {
            if (IsReadOnly)
                throw new InvalidOperationException("The vault is read-only.");

            if (await VaultPathHelpers.TryResolveAsync(_vaultRoot, entry.FolderPath, cancellationToken) is not IModifiableFolder folder)
                throw new DirectoryNotFoundException("The journal folder could not be found.");

            await _writeSemaphore.WaitAsync(cancellationToken);
            try
            {
                await folder.DeleteAsync(entry.File, cancellationToken);
            }
            finally
            {
                _ = _writeSemaphore.Release();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Makes an image available to entries in a journal folder, and gets the link to use in them.
        /// </summary>
        /// <param name="folderPath">The journal folder of the entry the image is added to.</param>
        /// <param name="image">The image file.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is the link to the image, relative to the entry.</returns>
        /// <remarks>
        /// An image already inside the vault is linked where it is. One from outside is copied into the
        /// attachments folder beside the entries, so that it is encrypted along with them.
        /// </remarks>
        public async Task<string> AddImageAsync(string folderPath, IFile image, CancellationToken cancellationToken = default)
        {
            if (VaultPathHelpers.GetRelativePath(_vaultRoot, image.Id) is { } imagePath)
                return VaultPathHelpers.GetRelativeLink(folderPath, imagePath);

            if (IsReadOnly)
                throw new InvalidOperationException("The vault is read-only.");

            if (await VaultPathHelpers.TryResolveAsync(_vaultRoot, folderPath, cancellationToken) is not IModifiableFolder folder)
                throw new DirectoryNotFoundException("The journal folder could not be found.");

            var attachmentsName = Constants.Widgets.Journal.ATTACHMENTS_FOLDER_NAME;
            var attachments = await folder.TryGetFirstByNameAsync(attachmentsName, cancellationToken) as IModifiableFolder
                              ?? (IModifiableFolder)await folder.CreateFolderAsync(attachmentsName, false, cancellationToken);

            var name = CollisionHelpers.GetAvailableName(image.Name, await GetNamesAsync(attachments, cancellationToken));
            var copy = await attachments.CreateFileAsync(name, false, cancellationToken);

            await using (var source = await image.OpenStreamAsync(FileAccess.Read, FileShare.Read, cancellationToken))
            await using (var destination = await copy.OpenStreamAsync(FileAccess.ReadWrite, cancellationToken))
                await source.CopyToAsync(destination, cancellationToken);

            return $"{attachmentsName}/{name}";
        }

        /// <summary>
        /// Finds a journal folder in the vault.
        /// </summary>
        /// <param name="folderPath">The folder, relative to the vault root.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If found, returns the folder; otherwise null.</returns>
        public async Task<IFolder?> GetFolderAsync(string folderPath, CancellationToken cancellationToken = default)
        {
            return await VaultPathHelpers.TryResolveAsync(_vaultRoot, folderPath, cancellationToken) as IFolder;
        }

        /// <summary>
        /// Finds the image an entry links to.
        /// </summary>
        /// <param name="folderPath">The journal folder of the entry.</param>
        /// <param name="link">The link as written in the entry.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the link leads to a file in the vault, returns it; otherwise null.</returns>
        public async Task<IFile?> ResolveImageAsync(string folderPath, string link, CancellationToken cancellationToken = default)
        {
            // Links that would leave the vault resolve to nothing
            if (VaultPathHelpers.ResolveLink(folderPath, link) is not { } path)
                return null;

            return await VaultPathHelpers.TryResolveAsync(_vaultRoot, path, cancellationToken) as IFile;
        }

        private async Task<IChildFile> CreateEntryFileAsync(string folderPath, string title, CancellationToken cancellationToken)
        {
            if (await VaultPathHelpers.TryResolveAsync(_vaultRoot, folderPath, cancellationToken) is not IModifiableFolder folder)
                throw new DirectoryNotFoundException("The journal folder could not be found.");

            var desiredName = JournalHelpers.GetFileName(DateTime.Now, title, Constants.Widgets.Journal.ENTRY_EXTENSION, Constants.Widgets.Journal.MAX_TITLE_FILENAME_LENGTH);
            var name = CollisionHelpers.GetAvailableName(desiredName, await GetNamesAsync(folder, cancellationToken));

            return await folder.CreateFileAsync(name, false, cancellationToken);
        }

        private async Task<IChildFile> RenameToTitleAsync(JournalEntry entry, string title, CancellationToken cancellationToken)
        {
            var datePrefix = JournalHelpers.GetDatePrefix(entry.File.Name);
            if (datePrefix is null)
                return entry.File;

            var desiredName = JournalHelpers.GetFileName(datePrefix, title, Path.GetExtension(entry.File.Name), Constants.Widgets.Journal.MAX_TITLE_FILENAME_LENGTH);
            if (desiredName.Equals(entry.File.Name, StringComparison.Ordinal))
                return entry.File;

            if (await VaultPathHelpers.TryResolveAsync(_vaultRoot, entry.FolderPath, cancellationToken) is not IRenamableFolder folder)
                return entry.File;

            // The entry's own name is no collision - this also lets a rename change only letter case
            var names = await GetNamesAsync(folder, cancellationToken);
            names.Remove(entry.File.Name);

            var renamed = await folder.RenameAsync(entry.File, CollisionHelpers.GetAvailableName(desiredName, names), cancellationToken);
            return renamed as IChildFile ?? entry.File;
        }

        private async Task SaveFoldersAsync()
        {
            var serialized = await StreamSerializer.Instance.TrySerializeToStringAsync(new JournalDataModel(_folders.ToList()));
            if (!string.IsNullOrEmpty(serialized))
                await _widgetModel.SetWidgetDataAsync(serialized);
        }

        private bool ContainsFolder(string relativePath)
        {
            return _folders.Any(x => x.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        }

        private static JournalEntry CreateEntry(IChildFile file, string folderPath, string document, DateTime modified)
        {
            var (title, body) = JournalHelpers.Split(document);
            if (title.Length == 0)
                title = JournalHelpers.GetTitleFromFileName(file.Name);

            var snippet = JournalHelpers.GetSnippet(body, Constants.Widgets.Journal.SNIPPET_LENGTH);
            var date = JournalHelpers.GetDateFromFileName(file.Name) ?? modified;

            return new(file, folderPath, title, snippet, date, modified);
        }

        private static bool IsEntryFile(string name)
        {
            var extension = Path.GetExtension(name);
            return EntryExtensions.Any(x => x.Equals(extension, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<string> ReadPreviewAsync(IFile file, CancellationToken cancellationToken)
        {
            // Titles and snippets come from the start of a file, so there is no need to decrypt all of it
            await using var stream = await file.OpenStreamAsync(FileAccess.Read, FileShare.Read, cancellationToken);
            using var reader = new StreamReader(stream);

            var buffer = new char[Constants.Widgets.Journal.PREVIEW_LENGTH];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken);

            return new string(buffer, 0, read);
        }

        private static async Task<HashSet<string>> GetNamesAsync(IFolder folder, CancellationToken cancellationToken)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await foreach (var item in folder.GetItemsAsync(StorableType.All, cancellationToken))
                names.Add(item.Name);

            return names;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _writeSemaphore.Dispose();
        }
    }
}
