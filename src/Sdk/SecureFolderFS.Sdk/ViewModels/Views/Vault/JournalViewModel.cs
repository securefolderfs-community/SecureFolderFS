using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.Messages;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Journal;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Enums;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Storage.Pickers;

namespace SecureFolderFS.Sdk.ViewModels.Views.Vault
{
    /// <summary>
    /// Represents the journal of a vault: its entries, and the editor for the one that is open.
    /// </summary>
    /// <remarks>
    /// Edits are saved automatically shortly after typing stops, and whenever another entry is opened or the
    /// window closes, so there is no explicit save. The view stays usable across openings of its window.
    /// </remarks>
    [Inject<IFileExplorerService>, Inject<ILocalizationService>, Inject<IMediaService>, Inject<ISystemService>]
    [Bindable(true)]
    public sealed partial class JournalViewModel : ObservableObject, IViewable, IAsyncInitialize, IRecipient<VaultLockedMessage>, IDisposable
    {
        private static readonly string[] ImageExtensions = [ ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" ];

        private readonly JournalModel _journalModel;
        private readonly IVaultModel _vaultModel;
        private readonly SemaphoreSlim _saveSemaphore;
        private readonly Dictionary<string, IImage> _imageCache;
        private CancellationTokenSource? _autosaveCts;
        private JournalEntry? _currentEntry;
        private string? _draftFolder;
        private int _editVersion;
        private int _savedVersion;
        private bool _isLoadingEditor;
        private bool _isSelectingProgrammatically;
        private bool _isDisposed;

        [ObservableProperty] private string? _Title;
        [ObservableProperty] private JournalFolderViewModel? _SelectedFolder;
        [ObservableProperty] private JournalEntryViewModel? _SelectedEntry;
        [ObservableProperty] private string _EntryTitle = string.Empty;
        [ObservableProperty] private string _EntryBody = string.Empty;

        /// <summary>
        /// Gets or sets the long date of the open entry, shown at the top of its page.
        /// </summary>
        [ObservableProperty] private string? _EntryDateText;

        [ObservableProperty] private string? _SaveStatus;
        [ObservableProperty] private string? _WordCountText;

        /// <summary>
        /// Gets or sets the message describing why the last operation could not be performed, if any.
        /// </summary>
        [ObservableProperty] private string? _ErrorMessage;

        /// <summary>
        /// Gets or sets whether an entry, or a draft of a new one, is open in the editor.
        /// </summary>
        [ObservableProperty] private bool _IsEntryOpen;

        /// <summary>
        /// Gets or sets whether the open entry is shown formatted rather than as editable Markdown.
        /// </summary>
        [ObservableProperty] private bool _IsPreviewing;

        /// <summary>
        /// Gets or sets whether the journal has at least one folder to keep entries in.
        /// </summary>
        [ObservableProperty] private bool _IsConfigured;

        [ObservableProperty] private bool _HasEntries;

        /// <summary>
        /// Gets whether the vault forbids modifications, in which case entries can be read but not written.
        /// </summary>
        public bool IsReadOnly => _journalModel.IsReadOnly;

        /// <summary>
        /// Gets the journal folders to filter by, preceded by an item for all of them when there is more than one.
        /// </summary>
        public ObservableCollection<JournalFolderViewModel> Folders { get; }

        /// <summary>
        /// Gets the journal folders as they can be managed, i.e. without the item that stands for all of them.
        /// </summary>
        public ObservableCollection<JournalFolderViewModel> ManagedFolders { get; }

        public ObservableCollection<JournalEntryViewModel> Entries { get; }

        /// <summary>
        /// Occurs when the view should be closed, e.g. because the vault was locked.
        /// </summary>
        public event EventHandler? CloseRequested;

        /// <summary>
        /// Occurs when a new entry is started, so the view can move focus to it.
        /// </summary>
        public event EventHandler? NewEntryStarted;

        public JournalViewModel(JournalModel journalModel, IVaultModel vaultModel, string? vaultName)
        {
            ServiceProvider = DI.Default;
            _journalModel = journalModel;
            _vaultModel = vaultModel;
            _saveSemaphore = new(1, 1);
            _imageCache = new(StringComparer.OrdinalIgnoreCase);
            Folders = new();
            ManagedFolders = new();
            Entries = new();
            Title = "JournalWindowTitle".ToLocalized(vaultName);

            WeakReferenceMessenger.Default.Register(this);
        }

        /// <inheritdoc/>
        public async Task InitAsync(CancellationToken cancellationToken = default)
        {
            await RefreshAsync(cancellationToken);
        }

        /// <summary>
        /// Reloads the journal folders and entries, keeping the open entry.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshFolders();
            await LoadEntriesAsync(cancellationToken);
        }

        /// <summary>
        /// Opens <paramref name="entry"/> in the editor.
        /// </summary>
        /// <param name="entry">The entry to open.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task OpenEntryAsync(JournalEntry entry)
        {
            // The entry may belong to a folder the list is currently filtered away from
            var item = Entries.FirstOrDefault(x => x.Entry.File.Id == entry.File.Id);
            if (item is null && SelectedFolder?.RelativePath is not null)
            {
                SelectedFolder = Folders.FirstOrDefault(x => x.RelativePath is null) ?? SelectedFolder;
                await LoadEntriesAsync();
                item = Entries.FirstOrDefault(x => x.Entry.File.Id == entry.File.Id);
            }

            if (item is not null)
                SelectedEntry = item;
        }

        /// <summary>
        /// Saves any pending edit right away.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task FlushAsync()
        {
            _autosaveCts?.Cancel();
            await SaveAsync();
        }

        /// <summary>
        /// Lets the user pick an image, and makes it available to the open entry.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If an image was added, returns its description and the link to it; otherwise null.</returns>
        public async Task<(string Description, string Link)?> PickImageAsync(CancellationToken cancellationToken = default)
        {
            if (IsReadOnly || !IsEntryOpen || GetOpenEntryFolder() is not { } folderPath)
                return null;

            var file = await FileExplorerService.PickFileAsync(new NameFilter(ImageExtensions), false, cancellationToken);
            if (file is null)
                return null;

            try
            {
                var link = await _journalModel.AddImageAsync(folderPath, file, cancellationToken);
                return (Path.GetFileNameWithoutExtension(file.Name), link);
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalImageFailed".ToLocalized(ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Loads an image the open entry links to.
        /// </summary>
        /// <param name="link">The link as written in the entry.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the link leads to an image in the vault, returns it; otherwise null.</returns>
        public async Task<IImage?> LoadImageAsync(string link, CancellationToken cancellationToken = default)
        {
            if (GetOpenEntryFolder() is not { } folderPath)
                return null;

            // Decrypted once per open entry, rather than every time the preview is drawn
            var cacheKey = $"{folderPath}|{link}";
            if (_imageCache.TryGetValue(cacheKey, out var cached))
                return cached;

            var file = await _journalModel.ResolveImageAsync(folderPath, link, cancellationToken);
            if (file is null || FileTypeHelper.GetTypeHint(file) != TypeHint.Image)
                return null;

            var image = await SafetyHelpers.NoFailureAsync(async () => await MediaService.ReadImageFileAsync(file, cancellationToken));
            if (image is not null)
                _imageCache[cacheKey] = image;

            return image;
        }

        /// <inheritdoc/>
        public void Receive(VaultLockedMessage message)
        {
            // The entries are plaintext on screen - they must not outlive the unlocked vault
            if (message.VaultModel.Equals(_vaultModel))
                CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task NewEntryAsync()
        {
            if (IsReadOnly || !IsConfigured)
                return;

            await FlushAsync();

            _currentEntry = null;
            _draftFolder = SelectedFolder?.RelativePath ?? _journalModel.Folders.FirstOrDefault();
            SelectEntryProgrammatically(null);

            LoadEditor(string.Empty, string.Empty, DateTime.Now);
            IsPreviewing = false;
            NewEntryStarted?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task OpenEntryExternallyAsync(JournalEntryViewModel? item, CancellationToken cancellationToken)
        {
            if (item is null)
                return;

            // The other app has to see what was just typed, not the last autosave
            if (item.Entry.File.Id == _currentEntry?.File.Id)
                await FlushAsync();

            try
            {
                await SystemService.OpenFileWithAsync(item.Entry.File, cancellationToken);
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalOpenFailed".ToLocalized(ex.Message);
            }
        }

        [RelayCommand]
        private async Task RevealEntryAsync(JournalEntryViewModel? item, CancellationToken cancellationToken)
        {
            if (item is null)
                return;

            if (await _journalModel.GetFolderAsync(item.Entry.FolderPath, cancellationToken) is { } folder)
                await FileExplorerService.TryOpenInFileExplorerAsync(folder, cancellationToken);
        }

        [RelayCommand]
        private async Task DeleteEntryItemAsync(JournalEntryViewModel? item)
        {
            if (item is null || IsReadOnly)
                return;

            // Deleting the open entry also closes the editor
            if (item.Entry.File.Id == _currentEntry?.File.Id)
            {
                await DeleteEntryAsync();
                return;
            }

            try
            {
                await _journalModel.DeleteEntryAsync(item.Entry);
                Entries.Remove(item);
                HasEntries = Entries.Count > 0;
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalDeleteFailed".ToLocalized(ex.Message);
            }
        }

        [RelayCommand]
        private async Task DeleteEntryAsync()
        {
            if (IsReadOnly)
                return;

            _autosaveCts?.Cancel();
            try
            {
                // A draft has no file yet - discarding it is all there is to do
                if (_currentEntry is { } entry)
                {
                    await _journalModel.DeleteEntryAsync(entry);
                    var item = Entries.FirstOrDefault(x => x.Entry.File.Id == entry.File.Id);
                    if (item is not null)
                        Entries.Remove(item);
                }

                CloseEditor();
                HasEntries = Entries.Count > 0;
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalDeleteFailed".ToLocalized(ex.Message);
            }
        }

        [RelayCommand]
        private async Task CreateDefaultFolderAsync(CancellationToken cancellationToken)
        {
            ErrorMessage = null;
            try
            {
                if (await _journalModel.CreateDefaultFolderAsync(cancellationToken) is null)
                    return;

                await RefreshAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalFolderFailed".ToLocalized(ex.Message);
            }
        }

        [RelayCommand]
        private async Task AddFolderAsync(CancellationToken cancellationToken)
        {
            ErrorMessage = null;
            var picked = await FileExplorerService.PickFolderAsync(null, false, cancellationToken);
            if (picked is null)
                return;

            // Entries have to be encrypted, so only folders inside this vault qualify
            var relativePath = VaultPathHelpers.GetRelativePath(_journalModel.VaultRoot, picked.Id);
            if (relativePath is null)
            {
                ErrorMessage = "JournalFolderOutsideVault".ToLocalized();
                return;
            }

            if (await _journalModel.AddFolderAsync(relativePath))
                await RefreshAsync(cancellationToken);
        }

        [RelayCommand]
        private async Task RemoveFolderAsync(JournalFolderViewModel? folder)
        {
            if (folder?.RelativePath is not { } relativePath)
                return;

            // The open entry is saved before its folder stops being part of the journal
            await FlushAsync();
            await _journalModel.RemoveFolderAsync(relativePath);

            if (_currentEntry?.FolderPath.Equals(relativePath, StringComparison.OrdinalIgnoreCase) ?? relativePath.Equals(_draftFolder, StringComparison.OrdinalIgnoreCase))
                CloseEditor();

            await RefreshAsync();
        }

        partial void OnSelectedFolderChanged(JournalFolderViewModel? value)
        {
            if (!_isSelectingProgrammatically)
                _ = LoadEntriesAsync();
        }

        partial void OnSelectedEntryChanged(JournalEntryViewModel? oldValue, JournalEntryViewModel? newValue)
        {
            oldValue?.IsSelected = false;
            newValue?.IsSelected = true;

            // Rebuilding the list clears the selection, which must not close the entry being written
            if (_isSelectingProgrammatically || newValue is null)
                return;

            _ = SwitchToEntryAsync(newValue);
        }

        partial void OnEntryTitleChanged(string value)
        {
            MarkEdited();
        }

        partial void OnEntryBodyChanged(string? oldValue, string newValue)
        {
            WordCountText = "WordCountPlural".ToLocalized(JournalHelpers.CountWords(newValue));

            // Text boxes report line breaks as '\r' while files use '\n'. Loading an entry therefore comes
            // straight back as a change - one that must not count as an edit, or opening an entry would save it
            if (NormalizeLineBreaks(oldValue) == NormalizeLineBreaks(newValue))
                return;

            MarkEdited();
        }

        private async Task SwitchToEntryAsync(JournalEntryViewModel item)
        {
            if (item.Entry.File.Id == _currentEntry?.File.Id && IsEntryOpen)
                return;

            await FlushAsync();
            try
            {
                var (title, body) = await _journalModel.ReadEntryAsync(item.Entry);
                _currentEntry = item.Entry;
                _draftFolder = null;

                LoadEditor(title, body, item.Entry.Date);

                // Nothing can be changed in a read-only vault, so the formatted view is the more useful one
                IsPreviewing = IsReadOnly;
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalOpenFailed".ToLocalized(ex.Message);
            }
        }

        private void MarkEdited()
        {
            if (_isLoadingEditor || IsReadOnly)
                return;

            _editVersion++;
            SaveStatus = "UnsavedChanges".ToLocalized();

            // Restarted on every keystroke, so a save happens once typing pauses
            _autosaveCts?.Cancel();
            _autosaveCts = new();
            _ = AutosaveAsync(_autosaveCts.Token);
        }

        private async Task AutosaveAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Constants.Widgets.Journal.AUTOSAVE_DELAY_MS, cancellationToken);
                await SaveAsync();
            }
            catch (OperationCanceledException)
            {
                // Superseded by further typing, or by an explicit flush
            }
        }

        private async Task SaveAsync()
        {
            if (IsReadOnly || _isDisposed)
                return;

            await _saveSemaphore.WaitAsync();
            try
            {
                var version = _editVersion;
                if (version == _savedVersion)
                    return;

                var title = EntryTitle;
                var body = EntryBody;

                // A draft nobody has written anything in is not worth a file
                if (_currentEntry is null && string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                {
                    _savedVersion = version;
                    SaveStatus = null;
                    return;
                }

                var folderPath = _currentEntry?.FolderPath ?? _draftFolder ?? _journalModel.Folders.FirstOrDefault();
                if (folderPath is null)
                    return;

                SaveStatus = "Saving".ToLocalized();
                var previousFileId = _currentEntry?.File.Id;
                var savedEntry = await _journalModel.SaveEntryAsync(_currentEntry, folderPath, title, body);

                _currentEntry = savedEntry;
                _savedVersion = version;
                ErrorMessage = null;
                ShowSavedEntry(savedEntry, previousFileId);

                SaveStatus = _editVersion == _savedVersion ? "Saved".ToLocalized() : "UnsavedChanges".ToLocalized();
            }
            catch (Exception ex)
            {
                SaveStatus = "UnsavedChanges".ToLocalized();
                ErrorMessage = "JournalSaveFailed".ToLocalized(ex.Message);
            }
            finally
            {
                _ = _saveSemaphore.Release();
            }
        }

        private void ShowSavedEntry(JournalEntry savedEntry, string? previousFileId)
        {
            // Saving can rename the file, so the entry is found by the name it had before
            var item = previousFileId is null ? null : Entries.FirstOrDefault(x => x.Entry.File.Id == previousFileId);
            if (item is null)
            {
                // A new entry only appears when it belongs to the folder being shown
                if (SelectedFolder?.RelativePath is { } filter && !filter.Equals(savedEntry.FolderPath, StringComparison.OrdinalIgnoreCase))
                    return;

                item = new JournalEntryViewModel(savedEntry);
                Entries.Insert(0, item);
            }
            else
            {
                item.Update(savedEntry);

                // The list is ordered by when entries were last saved
                var index = Entries.IndexOf(item);
                if (index > 0)
                    Entries.Move(index, 0);
            }

            HasEntries = true;
            SelectEntryProgrammatically(item);
        }

        private async Task LoadEntriesAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var entries = await _journalModel.GetEntriesAsync(SelectedFolder?.RelativePath, null, cancellationToken);
                var openFileId = _currentEntry?.File.Id;

                Entries.Clear();
                foreach (var entry in entries)
                    Entries.Add(new JournalEntryViewModel(entry));

                HasEntries = Entries.Count > 0;
                SelectEntryProgrammatically(Entries.FirstOrDefault(x => x.Entry.File.Id == openFileId));
            }
            catch (Exception ex)
            {
                ErrorMessage = "JournalLoadFailed".ToLocalized(ex.Message);
            }
        }

        private void RefreshFolders()
        {
            var selectedPath = SelectedFolder?.RelativePath;
            _isSelectingProgrammatically = true;
            try
            {
                Folders.Clear();
                ManagedFolders.Clear();

                if (_journalModel.Folders.Count > 1)
                    Folders.Add(new JournalFolderViewModel(null));

                foreach (var path in _journalModel.Folders)
                {
                    var folder = new JournalFolderViewModel(path) { RemoveCommand = RemoveFolderCommand };
                    Folders.Add(folder);
                    ManagedFolders.Add(folder);
                }

                SelectedFolder = Folders.FirstOrDefault(x => x.RelativePath == selectedPath) ?? Folders.FirstOrDefault();
                IsConfigured = _journalModel.Folders.Count > 0;
            }
            finally
            {
                _isSelectingProgrammatically = false;
            }
        }

        private string? GetOpenEntryFolder()
        {
            return _currentEntry?.FolderPath ?? _draftFolder;
        }

        private void LoadEditor(string title, string body, DateTime date)
        {
            ClearImageCache();
            _isLoadingEditor = true;
            try
            {
                EntryTitle = title;
                EntryBody = body;
                EntryDateText = date.ToString("D", LocalizationService.CurrentCulture);
                WordCountText = "WordCountPlural".ToLocalized(JournalHelpers.CountWords(body));
                SaveStatus = null;
                ErrorMessage = null;
                _editVersion = 0;
                _savedVersion = 0;
                IsEntryOpen = true;
            }
            finally
            {
                _isLoadingEditor = false;
            }
        }

        private void CloseEditor()
        {
            _currentEntry = null;
            _draftFolder = null;
            SelectEntryProgrammatically(null);
            LoadEditor(string.Empty, string.Empty, DateTime.Now);
            IsEntryOpen = false;
        }

        private void ClearImageCache()
        {
            foreach (var image in _imageCache.Values)
                image.Dispose();

            _imageCache.Clear();
        }

        private static string? NormalizeLineBreaks(string? text)
        {
            return text?.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private void SelectEntryProgrammatically(JournalEntryViewModel? item)
        {
            _isSelectingProgrammatically = true;
            try
            {
                SelectedEntry = item;
            }
            finally
            {
                _isSelectingProgrammatically = false;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            _autosaveCts?.Cancel();
            ClearImageCache();
            WeakReferenceMessenger.Default.UnregisterAll(this);

            // Whatever hosts the view goes away with it
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
