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
using OwlCore.Storage;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.Storage.Extensions;

namespace SecureFolderFS.Sdk.ViewModels.Controls.Widgets.DropZone
{
    /// <summary>
    /// Represents a widget that pins vault items for quick access.
    /// </summary>
    [Inject<IFileExplorerService>]
    [Bindable(true)]
    public sealed partial class DropZoneWidgetViewModel : BaseWidgetViewModel
    {
        private readonly UnlockedVaultViewModel _unlockedVaultViewModel;
        private readonly SemaphoreSlim _persistenceSemaphore;
        private bool _isDisposed;

        [ObservableProperty] private bool _IsEmpty = true;

        /// <summary>
        /// Gets or sets the message describing why the last operation could not be performed, if any.
        /// </summary>
        [ObservableProperty] private string? _WarningMessage;

        /// <summary>
        /// Gets the root of the unlocked vault that pinned items are resolved against.
        /// </summary>
        public IFolder VaultRoot => _unlockedVaultViewModel.StorageRoot.VirtualizedRoot;

        /// <summary>
        /// Gets whether the vault forbids modifications, in which case items can be pinned but not moved.
        /// </summary>
        public bool IsReadOnly => _unlockedVaultViewModel.Options.IsReadOnly;

        public ObservableCollection<PinnedItemViewModel> PinnedItems { get; }

        public DropZoneWidgetViewModel(UnlockedVaultViewModel unlockedVaultViewModel, IWidgetModel widgetModel)
            : base(widgetModel)
        {
            ServiceProvider = DI.Default;
            _unlockedVaultViewModel = unlockedVaultViewModel;
            _persistenceSemaphore = new(1, 1);
            PinnedItems = new();
            Title = "DropZoneWidget".ToLocalized();
        }

        /// <inheritdoc/>
        public override async Task InitAsync(CancellationToken cancellationToken = default)
        {
            var serialized = await WidgetModel.GetWidgetDataAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(serialized))
                return;

            var dataModel = await StreamSerializer.Instance.TryDeserializeFromStringAsync<DropZoneDataModel>(serialized, cancellationToken);
            if (dataModel?.PinnedItems is null)
                return;

            foreach (var item in dataModel.PinnedItems.Take(Constants.Widgets.DropZone.MAX_PINNED_ITEMS))
            {
                if (string.IsNullOrWhiteSpace(item.Path))
                    continue;

                PinnedItems.Add(new PinnedItemViewModel(item, VaultRoot) { UnpinCommand = UnpinCommand });
            }

            IsEmpty = PinnedItems.IsEmpty();

            // Resolve every pin so that stale ones are flagged as missing right away
            foreach (var item in PinnedItems)
                await item.InitAsync(cancellationToken);
        }

        /// <summary>
        /// Pins the item at <paramref name="systemPath"/>, which must reside inside the unlocked vault.
        /// </summary>
        /// <param name="systemPath">The absolute path of the item to pin.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If pinned, returns true; otherwise false.</returns>
        public async Task<bool> PinAsync(string systemPath, CancellationToken cancellationToken = default)
        {
            WarningMessage = null;
            if (PinnedItems.Count >= Constants.Widgets.DropZone.MAX_PINNED_ITEMS)
            {
                WarningMessage = "DropZoneFull".ToLocalized(Constants.Widgets.DropZone.MAX_PINNED_ITEMS);
                return false;
            }

            var relativePath = VaultPathHelpers.GetRelativePath(VaultRoot, systemPath);
            if (relativePath is null)
            {
                WarningMessage = "DropZoneItemOutsideVault".ToLocalized();
                return false;
            }

            if (PinnedItems.Any(x => x.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase)))
                return false;

            var storable = await VaultPathHelpers.TryResolveAsync(VaultRoot, relativePath, cancellationToken);
            if (storable is null)
            {
                WarningMessage = "DropZoneItemUnavailable".ToLocalized();
                return false;
            }

            var itemViewModel = new PinnedItemViewModel(new PinnedItemDataModel(relativePath, storable is IFolder), VaultRoot)
            {
                UnpinCommand = UnpinCommand
            };

            PinnedItems.Add(itemViewModel);
            IsEmpty = false;

            await itemViewModel.InitAsync(cancellationToken);
            await SaveAsync();

            return true;
        }

        /// <summary>
        /// Moves the item at <paramref name="systemPath"/> into the pinned folder <paramref name="destination"/>.
        /// </summary>
        /// <param name="systemPath">The absolute path of the item to move.</param>
        /// <param name="destination">The pinned folder to move the item into.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If moved, returns true; otherwise false.</returns>
        public async Task<bool> MoveIntoAsync(string systemPath, PinnedItemViewModel destination, CancellationToken cancellationToken = default)
        {
            WarningMessage = null;
            if (IsReadOnly)
            {
                WarningMessage = "VaultReadOnlyMode".ToLocalized();
                return false;
            }

            if (!destination.IsFolder || !await destination.RefreshAsync(cancellationToken))
                return false;

            var sourcePath = VaultPathHelpers.GetRelativePath(VaultRoot, systemPath);
            if (sourcePath is null)
            {
                WarningMessage = "DropZoneItemOutsideVault".ToLocalized();
                return false;
            }

            // Moving a folder into itself or into its own subtree would destroy the tree
            if (VaultPathHelpers.IsSelfOrDescendantOf(destination.RelativePath, sourcePath))
                return false;

            if (destination.Storable is not IModifiableFolder destinationFolder)
                return false;

            var source = await VaultPathHelpers.TryResolveAsync(VaultRoot, sourcePath, cancellationToken);
            if (source is not IStorableChild sourceChild)
            {
                WarningMessage = "DropZoneItemUnavailable".ToLocalized();
                return false;
            }

            var sourceParentPath = GetParentPath(sourcePath);
            var sourceParent = sourceParentPath is null
                ? VaultRoot
                : await VaultPathHelpers.TryResolveAsync(VaultRoot, sourceParentPath, cancellationToken) as IFolder;

            if (sourceParent is not IModifiableFolder modifiableParent)
                return false;

            // The destination may already hold an item of the same name - keep both instead of overwriting.
            // The folder is only enumerated when there actually is a collision, which is the rare case
            var availableName = sourceChild.Name;
            if (await destinationFolder.TryGetFirstByNameAsync(availableName, cancellationToken) is not null)
            {
                var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await foreach (var item in destinationFolder.GetItemsAsync(StorableType.All, cancellationToken))
                    existingNames.Add(item.Name);

                availableName = CollisionHelpers.GetAvailableName(sourceChild.Name, existingNames);
            }

            try
            {
                await destinationFolder.MoveStorableFromAsync(sourceChild, modifiableParent, false, availableName, null, cancellationToken);
            }
            catch (Exception ex)
            {
                WarningMessage = $"{"OperationFailed".ToLocalized()} ({ex.Message})";
                return false;
            }

            // Only items dragged in from outside reach this point, so a pin that happens to point at the
            // moved item - or at something inside it - follows the move rather than turning stale
            var movedPath = VaultPathHelpers.Combine(destination.RelativePath, availableName);
            foreach (var item in PinnedItems.Where(x => VaultPathHelpers.IsSelfOrDescendantOf(x.RelativePath, sourcePath)).ToArray())
            {
                var suffix = item.RelativePath[sourcePath.Length..].TrimStart('/');
                await item.RelocateAsync(VaultPathHelpers.Combine(movedPath, suffix).TrimEnd('/'), cancellationToken);
            }

            await RefreshAsync(cancellationToken);
            await SaveAsync();

            return true;
        }

        /// <summary>
        /// Moves an already pinned item to a new position within the widget.
        /// </summary>
        /// <param name="systemPath">The absolute path of the pinned item being moved.</param>
        /// <param name="destination">The item to take the position of, or null to move to the end.</param>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If reordered, returns true; otherwise false.</returns>
        public async Task<bool> ReorderAsync(string systemPath, PinnedItemViewModel? destination, CancellationToken cancellationToken = default)
        {
            WarningMessage = null;

            var relativePath = VaultPathHelpers.GetRelativePath(VaultRoot, systemPath);
            if (relativePath is null)
                return false;

            var source = PinnedItems.FirstOrDefault(x => x.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
            if (source is null)
                return false;

            var oldIndex = PinnedItems.IndexOf(source);
            var newIndex = destination is null ? PinnedItems.Count - 1 : PinnedItems.IndexOf(destination);
            if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
                return false;

            PinnedItems.Move(oldIndex, newIndex);
            await SaveAsync();

            return true;
        }

        /// <summary>
        /// Gets the absolute path of a pinned item, for use as a drag source.
        /// </summary>
        /// <param name="item">The pinned item to resolve.</param>
        /// <returns>The absolute path of the item.</returns>
        public string GetSystemPath(PinnedItemViewModel item)
        {
            if (item.Storable is not null)
                return item.Storable.Id;

            // Fall back to a composed path so that a missing item can still be reasoned about
            return Path.Combine(VaultRoot.Id, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        [RelayCommand]
        private async Task PickAndPinAsync(string? kind, CancellationToken cancellationToken)
        {
            WarningMessage = null;
            var picked = kind == "folder"
                ? await FileExplorerService.PickFolderAsync(null, false, cancellationToken) as IStorable
                : await FileExplorerService.PickFileAsync(null, false, cancellationToken);

            if (picked is null)
                return;

            await PinAsync(picked.Id, cancellationToken);
        }

        [RelayCommand]
        private async Task UnpinAsync(PinnedItemViewModel? item, CancellationToken cancellationToken)
        {
            if (item is null)
                return;

            if (!PinnedItems.Remove(item))
                return;

            item.Dispose();
            IsEmpty = PinnedItems.IsEmpty();
            WarningMessage = null;

            await SaveAsync();
        }

        [RelayCommand]
        private async Task RefreshAsync(CancellationToken cancellationToken)
        {
            foreach (var item in PinnedItems)
                await item.RefreshAsync(cancellationToken);
        }

        /// <remarks>
        /// Deliberately not cancellable: the collection has already changed in the UI by the time this runs,
        /// and a command token cancelled by a following drop would leave the store out of sync with it.
        /// </remarks>
        private async Task SaveAsync()
        {
            // Serialize writes - drops and picks can complete while a previous save is still in flight
            await _persistenceSemaphore.WaitAsync();
            try
            {
                var dataModel = new DropZoneDataModel(PinnedItems.Select(x => new PinnedItemDataModel(x.RelativePath, x.IsFolder)).ToList());
                var serialized = await StreamSerializer.Instance.TrySerializeToStringAsync(dataModel);
                if (!string.IsNullOrEmpty(serialized))
                    await WidgetModel.SetWidgetDataAsync(serialized);
            }
            catch (ObjectDisposedException)
            {
                // The widget was removed while a save was pending
            }
            finally
            {
                if (!_isDisposed)
                    _ = _persistenceSemaphore.Release();
            }
        }

        private static string? GetParentPath(string relativePath)
        {
            var index = relativePath.TrimEnd('/').LastIndexOf('/');
            return index <= 0 ? null : relativePath[..index];
        }

        /// <inheritdoc/>
        public override void Dispose()
        {
            _isDisposed = true;
            PinnedItems.DisposeAll();
            _persistenceSemaphore.Dispose();
            base.Dispose();
        }
    }
}
