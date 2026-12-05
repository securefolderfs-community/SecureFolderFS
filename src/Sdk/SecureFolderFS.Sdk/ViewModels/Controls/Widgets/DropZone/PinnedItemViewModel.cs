using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OwlCore.Storage;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Enums;
using SecureFolderFS.Shared.Helpers;

namespace SecureFolderFS.Sdk.ViewModels.Controls.Widgets.DropZone
{
    /// <summary>
    /// Represents an item pinned in the DropZone widget.
    /// </summary>
    [Inject<IFileExplorerService>, Inject<IMediaService>, Inject<ISettingsService>, Inject<ISystemService>]
    [Bindable(true)]
    public sealed partial class PinnedItemViewModel : ObservableObject, IViewable, IAsyncInitialize, IDisposable
    {
        private readonly IFolder _vaultRoot;
        private bool _hasThumbnail;
        private bool _thumbnailFailed;

        [ObservableProperty] private string? _Title;
        [ObservableProperty] private IImage? _Icon;

        /// <summary>
        /// Gets or sets whether the pinned item no longer resolves to an existing storable.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsRemoveVisible))]
        private bool _IsMissing;

        /// <summary>
        /// Gets or sets whether the pointer is currently over this item.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsRemoveVisible))]
        private bool _IsPointerOver;

        /// <summary>
        /// Gets whether the remove option should be shown. Missing items keep it visible, since
        /// removing them is the only action left for them.
        /// </summary>
        public bool IsRemoveVisible => IsMissing || IsPointerOver;

        /// <summary>
        /// Gets the location of this item relative to the vault root.
        /// </summary>
        public string RelativePath { get; private set; }

        /// <summary>
        /// Gets whether this item points to a folder.
        /// </summary>
        public bool IsFolder { get; }

        /// <summary>
        /// Gets the resolved storable, or null when the item is missing.
        /// </summary>
        public IStorable? Storable { get; private set; }

        /// <summary>
        /// Gets the command invoked to remove this item from the widget.
        /// </summary>
        public ICommand? UnpinCommand { get; init; }

        public PinnedItemViewModel(PinnedItemDataModel dataModel, IFolder vaultRoot)
        {
            ServiceProvider = DI.Default;
            _vaultRoot = vaultRoot;
            RelativePath = dataModel.Path;
            IsFolder = dataModel.IsFolder;
            Title = Path.GetFileName(RelativePath.TrimEnd('/'));
        }

        /// <inheritdoc/>
        public async Task InitAsync(CancellationToken cancellationToken = default)
        {
            await RefreshAsync(cancellationToken);
        }

        /// <summary>
        /// Re-resolves the pinned item and updates <see cref="IsMissing"/> accordingly.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the item exists, returns true; otherwise false.</returns>
        public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        {
            var storable = await VaultPathHelpers.TryResolveAsync(_vaultRoot, RelativePath, cancellationToken);

            // A pin recorded as a folder must not silently start resolving to a file of the same name
            Storable = (IsFolder, storable) switch
            {
                (true, IFolder folder) => folder,
                (false, IFile file) => file,
                _ => null
            };

            IsMissing = Storable is null;
            await LoadIconAsync(cancellationToken);

            return !IsMissing;
        }

        /// <summary>
        /// Repoints this item at a new location within the vault, e.g. after it has been moved.
        /// </summary>
        /// <param name="relativePath">The new location, relative to the vault root.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        public async Task RelocateAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            RelativePath = relativePath;
            Title = Path.GetFileName(relativePath.TrimEnd('/'));

            await RefreshAsync(cancellationToken);
        }

        /// <summary>
        /// Loads the tile image, preferring a real thumbnail over the icon of the item's kind.
        /// </summary>
        /// <remarks>
        /// A thumbnail is only rendered for images that are present and only while the user has
        /// thumbnails enabled, because producing one means decrypting the file's contents.
        /// </remarks>
        private async Task LoadIconAsync(CancellationToken cancellationToken)
        {
            if (!_hasThumbnail && !_thumbnailFailed && !IsMissing && Storable is IFile file &&
                SettingsService.UserSettings.AreThumbnailsEnabled &&
                FileTypeHelper.GetTypeHint(file) is TypeHint.Image)
            {
                var thumbnail = await MediaService.TryGenerateThumbnailAsync(file, TypeHint.Image, cancellationToken);
                if (thumbnail is not null)
                {
                    Icon?.Dispose();
                    Icon = thumbnail;
                    _hasThumbnail = true;

                    return;
                }

                _thumbnailFailed = true;
            }

            Icon ??= await MediaService.TryGetSystemIconAsync(Title ?? string.Empty, IsFolder, Constants.Widgets.DropZone.ICON_SIZE, cancellationToken);
        }

        [RelayCommand]
        private async Task OpenAsync(CancellationToken cancellationToken)
        {
            // Re-check before acting - the item may have been removed outside of the app
            if (!await RefreshAsync(cancellationToken))
                return;

            switch (Storable)
            {
                case IFolder folder:
                    await FileExplorerService.TryOpenInFileExplorerAsync(folder, cancellationToken);
                    break;

                case IFile file:
                    await SystemService.OpenFileWithAsync(file, cancellationToken);
                    break;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Icon?.Dispose();
            Icon = null;
        }
    }
}
