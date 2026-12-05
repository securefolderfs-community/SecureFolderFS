using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.DropZone;
using SecureFolderFS.Shared.Extensions;
using Windows.ApplicationModel.DataTransfer;

namespace SecureFolderFS.Uno.UserControls.Widgets
{
    public sealed partial class DropZoneWidget : UserControl
    {
        /// <summary>
        /// Key under which a drag started from a tile carries the source path, so that a drop can tell
        /// items dragged out of the widget apart from items dragged in from the file explorer.
        /// </summary>
        private const string INTERNAL_DRAG_KEY = "SecureFolderFS.DropZone.SourcePath";

        public DropZoneWidget()
        {
            InitializeComponent();
        }

        public DropZoneWidgetViewModel? ViewModel
        {
            get => (DropZoneWidgetViewModel?)GetValue(ViewModelProperty);
            set => SetValue(ViewModelProperty, value);
        }
        public static readonly DependencyProperty ViewModelProperty =
            DependencyProperty.Register(nameof(ViewModel), typeof(DropZoneWidgetViewModel), typeof(DropZoneWidget), new PropertyMetadata(null));

        private void DropSurface_Loaded(object sender, RoutedEventArgs e)
        {
            // Items can come and go while the dashboard is not in view - re-check them on every return to it
            if (ViewModel?.RefreshCommand.CanExecute(null) ?? false)
                ViewModel.RefreshCommand.Execute(null);
        }

        private void DropSurface_DragOver(object sender, DragEventArgs e)
        {
            if (ViewModel is null || !ContainsDraggableItem(e.DataView))
                return;

            // An item dragged out of the widget onto empty space is a reorder, not a new pin
            var isReorder = GetInternalPath(e.DataView) is not null;
            e.AcceptedOperation = isReorder ? DataPackageOperation.Move : DataPackageOperation.Link;
            SetCaption(e, isReorder ? "ReorderPinnedItem".ToLocalized() : "PinItem".ToLocalized());

            e.Handled = true;
        }

        private void DropSurface_DragLeave(object sender, DragEventArgs e)
        {
            e.Handled = true;
        }

        private async void DropSurface_Drop(object sender, DragEventArgs e)
        {
            if (ViewModel is null)
                return;

            // Marked handled before the first await, because the event finishes routing synchronously
            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                if (GetInternalPath(e.DataView) is { } internalPath)
                {
                    await ViewModel.ReorderAsync(internalPath, null, CancellationToken.None);
                    return;
                }

                foreach (var path in await GetDraggedPathsAsync(e.DataView))
                    await ViewModel.PinAsync(path, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _ = ex;
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (GetItem(sender) is { } item)
                item.IsPointerOver = true;
        }

        private void Tile_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            // PointerExited bubbles, so a child losing the pointer - moving from the tile onto the remove
            // button, for instance - must not clear the hover state and pull that button out from under it
            if (sender is not FrameworkElement container || GetItem(container) is not { } item)
                return;

            var position = e.GetCurrentPoint(container).Position;
            item.IsPointerOver = position.X >= 0d && position.Y >= 0d
                                 && position.X < container.ActualWidth && position.Y < container.ActualHeight;
        }

        private void Tile_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            if (GetItem(sender) is { } item)
                item.IsPointerOver = false;
        }

        private void Tile_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            if (ViewModel is null || GetItem(sender) is not { } item)
                return;

            args.Data.Properties[INTERNAL_DRAG_KEY] = ViewModel.GetSystemPath(item);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        }

        private void Tile_DragOver(object sender, DragEventArgs e)
        {
            if (ViewModel is null || GetItem(sender) is not { } item)
                return;

            if (IsMoveTarget(item, e.DataView))
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                SetCaption(e, "MoveInto".ToLocalized(item.Title));
                SetTileHighlight(sender, true);
                e.Handled = true;

                return;
            }

            // Dragging one pinned tile onto another rearranges them. Anything coming from outside the
            // widget is left unhandled so that the surface pins it instead
            if (IsReorderTarget(item, e.DataView))
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                SetCaption(e, "ReorderPinnedItem".ToLocalized());
                SetTileHighlight(sender, true);
                e.Handled = true;
            }
        }

        private void Tile_DragLeave(object sender, DragEventArgs e)
        {
            SetTileHighlight(sender, false);
        }

        private async void Tile_Drop(object sender, DragEventArgs e)
        {
            SetTileHighlight(sender, false);
            if (ViewModel is null || GetItem(sender) is not { } item)
                return;

            var isMoveTarget = IsMoveTarget(item, e.DataView);
            if (!isMoveTarget && !IsReorderTarget(item, e.DataView))
                return;

            // Marked handled before the first await: the event finishes routing synchronously, and an
            // unhandled drop would go on to reach the surface and try to pin the item being moved
            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                if (isMoveTarget)
                {
                    foreach (var path in await GetDraggedPathsAsync(e.DataView))
                        await ViewModel.MoveIntoAsync(path, item, CancellationToken.None);
                }
                else if (GetInternalPath(e.DataView) is { } internalPath)
                {
                    await ViewModel.ReorderAsync(internalPath, item, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _ = ex;
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>
        /// Determines whether dropping the payload on <paramref name="item"/> should file it away there.
        /// </summary>
        /// <remarks>
        /// Only items dragged in from outside are filed away. A pinned tile dragged onto a pinned folder
        /// rearranges the widget instead: pins are shortcuts, and dragging one is not a request to move
        /// the item it points at.
        /// </remarks>
        private bool IsMoveTarget(PinnedItemViewModel item, DataPackageView dataView)
        {
            return ViewModel is { IsReadOnly: false }
                   && item is { IsFolder: true, IsMissing: false }
                   && GetInternalPath(dataView) is null
                   && dataView.Contains(StandardDataFormats.StorageItems);
        }

        /// <summary>
        /// Determines whether dropping the payload on <paramref name="item"/> should rearrange the widget.
        /// </summary>
        private bool IsReorderTarget(PinnedItemViewModel item, DataPackageView dataView)
        {
            return ViewModel is not null
                   && GetInternalPath(dataView) is { } internalPath
                   && internalPath != ViewModel.GetSystemPath(item);
        }

        private static void SetCaption(DragEventArgs e, string caption)
        {
            if (e.DragUIOverride is not { } uiOverride)
                return;

            uiOverride.Caption = caption;
            uiOverride.IsCaptionVisible = true;
        }

        private static PinnedItemViewModel? GetItem(object sender)
        {
            return (sender as FrameworkElement)?.DataContext as PinnedItemViewModel;
        }

        private static bool ContainsDraggableItem(DataPackageView dataView)
        {
            return dataView.Properties.ContainsKey(INTERNAL_DRAG_KEY) || dataView.Contains(StandardDataFormats.StorageItems);
        }

        private static string? GetInternalPath(DataPackageView dataView)
        {
            return dataView.Properties.TryGetValue(INTERNAL_DRAG_KEY, out var value) ? value as string : null;
        }

        private static async Task<string[]> GetDraggedPathsAsync(DataPackageView dataView)
        {
            if (GetInternalPath(dataView) is { } internalPath)
                return [ internalPath ];

            if (!dataView.Contains(StandardDataFormats.StorageItems))
                return [];

            var items = await dataView.GetStorageItemsAsync();
            return items.Select(x => x.Path).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        }

        private static void SetTileHighlight(object sender, bool isHighlighted)
        {
            if (sender is not Control control)
                return;

            control.BorderBrush = isHighlighted
                ? Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush
                : null;
        }
    }
}
