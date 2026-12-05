using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OwlCore.Storage;
using SecureFolderFS.Core.FileSystem;
using SecureFolderFS.Core.FileSystem.Helpers.Paths.Abstract;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets;
using SecureFolderFS.Sdk.ViewModels.Views.Overlays;
using SecureFolderFS.Sdk.ViewModels.Views.Vault;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Storage.SystemStorageEx;
using SecureFolderFS.UI.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace SecureFolderFS.Uno.Views.Vault
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    [INotifyPropertyChanged]
    public sealed partial class VaultOverviewPage : Page, IEmbeddedControlContent
    {
        /// <summary>
        /// Key under which a drag carries the ID of the widget being moved or added.
        /// </summary>
        private const string WIDGET_DRAG_KEY = "SecureFolderFS.Widgets.WidgetId";

        public VaultOverviewViewModel? ViewModel
        {
            get => DataContext.TryCast<VaultOverviewViewModel>();
            set { DataContext = value; OnPropertyChanged(); }
        }

        /// <inheritdoc/>
        public object? EmbeddedContent { get => field ??= CreateEmbeddedContent(); }

        public VaultOverviewPage()
        {
            InitializeComponent();
        }

        /// <inheritdoc/>
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.Parameter is VaultOverviewViewModel viewModel)
            {
                ViewModel = viewModel;
                viewModel.WidgetsViewModel.PropertyChanging += WidgetsViewModel_PropertyChanging;
            }

            base.OnNavigatedTo(e);
        }

        /// <inheritdoc/>
        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            // Edit mode is a transient state of this page, not something to come back to. Unsubscribed
            // first, since there is nothing to animate on a page that is going away
            if (ViewModel is not null)
            {
                ViewModel.WidgetsViewModel.PropertyChanging -= WidgetsViewModel_PropertyChanging;
                ViewModel.WidgetsViewModel.IsEditing = false;
            }

            base.OnNavigatedFrom(e);
        }

        private DependencyObject? CreateEmbeddedContent()
        {
            if (Resources.TryGetValue("WidgetEditButtonTemplate", out var resource) && resource is DataTemplate template)
            {
                var content = template.LoadContent();
                if (content is FrameworkElement element)
                    element.DataContext = ViewModel;

                return content;
            }

            return null;
        }

        private void Widget_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            if ((sender as FrameworkElement)?.DataContext is not BaseWidgetViewModel { IsEditing: true } widget)
            {
                args.Cancel = true;
                return;
            }

            args.Data.Properties[WIDGET_DRAG_KEY] = widget.WidgetModel.WidgetId;
            args.Data.RequestedOperation = DataPackageOperation.Move;
        }

        private void GalleryCard_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            if ((sender as FrameworkElement)?.DataContext is not AvailableWidgetViewModel widget)
            {
                args.Cancel = true;
                return;
            }

            args.Data.Properties[WIDGET_DRAG_KEY] = widget.WidgetId;
            args.Data.RequestedOperation = DataPackageOperation.Move;
        }

        private async void MoveWidget_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is null || sender is not Button { DataContext: BaseWidgetViewModel widget, Tag: string tag } button)
                return;

            if (!int.TryParse(tag, out var offset))
                return;

            // Only keyboard users need focus handed back - it is where they continue from
            var restoreFocus = button.FocusState == FocusState.Keyboard;

            CaptureWidgetLayout();
            if (!await ViewModel.WidgetsViewModel.MoveWidgetByAsync(widget, offset) || !restoreFocus)
                return;

            // The repeater may recreate a moved widget's element, which takes keyboard focus with it. Focus
            // goes back to the same direction, or to the other one once the widget has reached the end
            var index = ViewModel.WidgetsViewModel.Widgets.IndexOf(widget);
            WidgetsList.UpdateLayout();
            if (WidgetsList.TryGetElement(index) is not FrameworkElement element)
                return;

            var useMoveUp = offset < 0 ? widget.CanMoveUp : !widget.CanMoveDown;
            (element.FindName(useMoveUp ? "MoveUpButton" : "MoveDownButton") as Control)?.Focus(FocusState.Keyboard);
        }

        private void CaptureLayout_Click(object sender, RoutedEventArgs e)
        {
            // Raised ahead of the button's command, so the layout is recorded before the command changes it
            CaptureWidgetLayout();
        }

        private void Widget_DropCompleted(UIElement sender, DropCompletedEventArgs args)
        {
            // Covers drags that end outside the widget list, where no DragLeave follows the last DragOver
            InsertionIndicator.Visibility = Visibility.Collapsed;
        }

        private void WidgetsHost_DragOver(object sender, DragEventArgs e)
        {
            if (ViewModel?.WidgetsViewModel is not { IsEditing: true } || GetDraggedWidgetId(e.DataView) is null)
                return;

            e.AcceptedOperation = DataPackageOperation.Move;
            if (e.DragUIOverride is { } uiOverride)
            {
                // The insertion line says where the widget will go - a caption would only cover it up
                uiOverride.IsCaptionVisible = false;
                uiOverride.IsGlyphVisible = false;
            }

            ShowInsertionIndicator(GetInsertionIndex(e));
            e.Handled = true;
        }

        private void WidgetsHost_DragLeave(object sender, DragEventArgs e)
        {
            InsertionIndicator.Visibility = Visibility.Collapsed;
        }

        private async void WidgetsHost_Drop(object sender, DragEventArgs e)
        {
            InsertionIndicator.Visibility = Visibility.Collapsed;
            if (ViewModel?.WidgetsViewModel is not { IsEditing: true } widgetsViewModel || GetDraggedWidgetId(e.DataView) is not { } widgetId)
                return;

            // Resolved before the first await, while the pointer position still belongs to this drop
            var insertionIndex = GetInsertionIndex(e);
            CaptureWidgetLayout();

            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                if (widgetsViewModel.Widgets.Any(x => x.WidgetModel.WidgetId == widgetId))
                    await widgetsViewModel.MoveWidgetAsync(widgetId, insertionIndex);
                else
                    await widgetsViewModel.InsertWidgetAsync(widgetId, insertionIndex);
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
        /// Gets the gap between widgets that the pointer is closest to: 0 is above the first widget, and
        /// the widget count is below the last one.
        /// </summary>
        private int GetInsertionIndex(DragEventArgs e)
        {
            var count = ViewModel?.WidgetsViewModel.Widgets.Count ?? 0;
            var pointerY = e.GetPosition(WidgetsHost).Y;

            // A widget is dropped above whichever widget the pointer sits in the upper half of
            for (var i = 0; i < count; i++)
            {
                if (WidgetsList.TryGetElement(i) is not FrameworkElement element)
                    continue;

                var top = element.TransformToVisual(WidgetsHost).TransformPoint(default).Y;
                if (pointerY < top + element.ActualHeight / 2d)
                    return i;
            }

            return count;
        }

        private void ShowInsertionIndicator(int insertionIndex)
        {
            var count = ViewModel?.WidgetsViewModel.Widgets.Count ?? 0;
            if (count == 0)
            {
                // The empty drop area already shows where the widget goes
                InsertionIndicator.Visibility = Visibility.Collapsed;
                return;
            }

            // The line is centred in the gap between frames, which is the trailing gap of the frame above.
            // It spans the frames rather than the widgets, since the frames overhang them on both sides
            const double GAP_CENTER_OFFSET = 4d;
            const double FRAME_OVERHANG = 10d;

            var anchor = WidgetsList.TryGetElement(Math.Min(insertionIndex, count - 1)) as FrameworkElement;
            if (anchor is null)
            {
                InsertionIndicator.Visibility = Visibility.Collapsed;
                return;
            }

            var top = anchor.TransformToVisual(WidgetsHost).TransformPoint(default).Y;
            var y = insertionIndex < count
                ? top - GAP_CENTER_OFFSET
                : top + anchor.ActualHeight - GAP_CENTER_OFFSET;

            Canvas.SetLeft(InsertionIndicator, -FRAME_OVERHANG);
            Canvas.SetTop(InsertionIndicator, y - InsertionIndicator.Height / 2d);
            InsertionIndicator.Width = WidgetsHost.ActualWidth + FRAME_OVERHANG * 2d;
            InsertionIndicator.Visibility = Visibility.Visible;
        }

        private static string? GetDraggedWidgetId(DataPackageView dataView)
        {
            return dataView.Properties.TryGetValue(WIDGET_DRAG_KEY, out var value) ? value as string : null;
        }

        private void VaultOptions_DragOver(object sender, DragEventArgs e)
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
                e.AcceptedOperation = DataPackageOperation.Link;

            e.Handled = true;
        }

        private async void VaultOptions_Drop(object sender, DragEventArgs e)
        {
            if (ViewModel?.VaultViewModel.VaultModel.VaultFolder is null)
                return;

            var storageRoot = ViewModel.UnlockedVaultViewModel.StorageRoot;
            if (storageRoot is not IWrapper<FileSystemSpecifics> { Inner: var specifics })
                return;

            var deferral = e.GetDeferral();
            try
            {
                // We only want to get the first item
                var droppedItems = await e.DataView.GetStorageItemsAsync().AsTask();
                var item = droppedItems.FirstOrDefault();
                if (item is null)
                    return;

                var itemPath = item.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var vaultFolderId = ViewModel.VaultViewModel.VaultModel.VaultFolder.Id.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var virtualizedRootId = storageRoot.VirtualizedRoot.Id.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                IStorable? ciphertextItem = null;
                if (itemPath.Contains(vaultFolderId))
                {
                    // Ciphertext path
                    ciphertextItem = item switch
                    {
                        IStorageFile => new SystemFileEx(itemPath),
                        IStorageFolder => new SystemFolderEx(itemPath),
                        _ => null
                    };
                }
                else if (itemPath.Contains(virtualizedRootId))
                {
                    var pathRoot = Path.GetPathRoot(itemPath) ?? string.Empty;
                    var relativePath = $"{Path.DirectorySeparatorChar}{itemPath.Replace(pathRoot, string.Empty)}";
                    ciphertextItem = await storageRoot.PlaintextRoot.GetItemByRelativePathAsync(relativePath) switch
                    {
                        IWrapper<IFile> fileWrapper => fileWrapper.Inner,
                        IWrapper<IFolder> folderWrapper => folderWrapper.Inner,
                        _ => null
                    };
                }

                if (ciphertextItem is not IStorableChild ciphertextChild)
                    return;

                var plaintextPath = await AbstractPathHelpers.GetPlaintextPathAsync(ciphertextChild, specifics, CancellationToken.None);
                if (string.IsNullOrEmpty(plaintextPath))
                    return;

                var plaintextItem = await storageRoot.PlaintextRoot.GetItemByRelativePathAsync(plaintextPath);
                _ = ShowItemDialogAsync();

                async Task ShowItemDialogAsync()
                {
                    var viewModel = new VaultItemInfoOverlayViewModel(ciphertextItem, plaintextItem);
                    await viewModel.InitAsync();

                    var overlayService = DI.Service<IOverlayService>();
                    _ = overlayService.ShowAsync(viewModel);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                e.Handled = true;
                deferral.Complete();
            }
        }
    }
}
