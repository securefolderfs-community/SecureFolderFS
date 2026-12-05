using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Data;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.DropZone;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Health;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Journal;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;

namespace SecureFolderFS.Sdk.ViewModels.Controls.Widgets
{
    [Bindable(true)]
    public sealed partial class WidgetsListViewModel : ObservableObject, IAsyncInitialize, IDisposable
    {
        /// <summary>
        /// Every widget the dashboard offers, in the order the widget gallery lists them.
        /// </summary>
        private static readonly string[] WidgetCatalog =
        [
            Constants.Widgets.HEALTH_WIDGET_ID,
            Constants.Widgets.GRAPHS_WIDGET_ID,
            Constants.Widgets.AGGREGATED_DATA_WIDGET_ID,
            Constants.Widgets.DROP_ZONE_WIDGET_ID,
            Constants.Widgets.JOURNAL_WIDGET_ID
        ];

        private readonly INavigator _dashboardNavigator;
        private readonly UnlockedVaultViewModel _unlockedVaultViewModel;
        private readonly SynchronizationContext? _synchronizationContext;

        /// <summary>
        /// Gets or sets whether the dashboard is being customized.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsGalleryVisible))]
        [NotifyPropertyChangedFor(nameof(IsEmptyWhileEditing))]
        private bool _IsEditing;

        /// <summary>
        /// Gets whether the gallery of widgets that can still be added should be shown.
        /// </summary>
        public bool IsGalleryVisible => IsEditing && AvailableWidgets.Count > 0;

        /// <summary>
        /// Gets whether the dashboard is being customized while holding no widgets, in which case an
        /// empty drop area has to stand in for the widget list.
        /// </summary>
        public bool IsEmptyWhileEditing => IsEditing && Widgets.Count == 0;

        public IWidgetsCollectionModel WidgetsCollectionModel { get; }

        public ObservableCollection<BaseWidgetViewModel> Widgets { get; }

        public ObservableCollection<AvailableWidgetViewModel> AvailableWidgets { get; }

        public WidgetsListViewModel(UnlockedVaultViewModel unlockedVaultViewModel, INavigator dashboardNavigator, IWidgetsCollectionModel widgetsCollectionModel)
        {
            _dashboardNavigator = dashboardNavigator;
            _unlockedVaultViewModel = unlockedVaultViewModel;
            _synchronizationContext = SynchronizationContext.Current;
            WidgetsCollectionModel = widgetsCollectionModel;
            AvailableWidgets = new();
            Widgets = new();

            Widgets.CollectionChanged += Collections_CollectionChanged;
            AvailableWidgets.CollectionChanged += Collections_CollectionChanged;
        }

        /// <inheritdoc/>
        public async Task InitAsync(CancellationToken cancellationToken = default)
        {
            await _synchronizationContext.PostOrExecuteAsync(async () =>
            {
                // Load widgets for vault
                if (!await WidgetsCollectionModel.TryInitAsync(cancellationToken))
                    return;

                // Add widgets
                foreach (var item in WidgetsCollectionModel.GetWidgets())
                {
                    var widgetViewModel = GetWidgetForModel(item);
                    if (widgetViewModel is null)
                        continue;

                    _ = widgetViewModel.InitAsync(cancellationToken);
                    Widgets.Add(widgetViewModel);
                }

                // Offer the rest in the gallery
                foreach (var widgetId in WidgetCatalog.Where(id => Widgets.All(x => x.WidgetModel.WidgetId != id)))
                    AvailableWidgets.Add(CreateAvailableWidget(widgetId));
            });
        }

        /// <summary>
        /// Adds the widget identified by <paramref name="widgetId"/> to the dashboard at <paramref name="index"/>.
        /// </summary>
        /// <param name="widgetId">The ID of a widget that is available to be added.</param>
        /// <param name="index">The position to insert the widget at.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the widget was added, returns true; otherwise false.</returns>
        public async Task<bool> InsertWidgetAsync(string widgetId, int index)
        {
            var availableWidget = AvailableWidgets.FirstOrDefault(x => x.WidgetId == widgetId);
            if (availableWidget is null)
                return false;

            var widgetModel = new WidgetModel(widgetId, WidgetsCollectionModel.VaultWidgets, new WidgetDataModel(widgetId));
            var widgetViewModel = GetWidgetForModel(widgetModel);
            if (widgetViewModel is null)
                return false;

            widgetViewModel.IsEditing = IsEditing;
            Widgets.Insert(Math.Clamp(index, 0, Widgets.Count), widgetViewModel.WithInitAsync());
            AvailableWidgets.Remove(availableWidget);

            await PersistWidgetOrderAsync();
            return true;
        }

        /// <summary>
        /// Moves an added widget so that it lands at <paramref name="insertionIndex"/>.
        /// </summary>
        /// <param name="widgetId">The ID of a widget that is already on the dashboard.</param>
        /// <param name="insertionIndex">
        /// The gap to move the widget into, counted over the list as it is now: 0 is above the first
        /// widget, and <see cref="Collection{T}.Count"/> is below the last one.
        /// </param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the widget was moved, returns true; otherwise false.</returns>
        public async Task<bool> MoveWidgetAsync(string widgetId, int insertionIndex)
        {
            var widget = Widgets.FirstOrDefault(x => x.WidgetModel.WidgetId == widgetId);
            if (widget is null)
                return false;

            // The widget's own slot is vacated by the move, so every gap below it shifts up by one
            var oldIndex = Widgets.IndexOf(widget);
            var newIndex = Math.Clamp(insertionIndex > oldIndex ? insertionIndex - 1 : insertionIndex, 0, Widgets.Count - 1);

            return await MoveToAsync(oldIndex, newIndex);
        }

        /// <summary>
        /// Moves an added widget by <paramref name="offset"/> positions, e.g. -1 to swap it with the widget above.
        /// </summary>
        /// <param name="widget">The widget to move.</param>
        /// <param name="offset">The number of positions to move by; negative values move the widget up.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. If the widget was moved, returns true; otherwise false.</returns>
        public async Task<bool> MoveWidgetByAsync(BaseWidgetViewModel widget, int offset)
        {
            var oldIndex = Widgets.IndexOf(widget);
            if (oldIndex < 0)
                return false;

            return await MoveToAsync(oldIndex, oldIndex + offset);
        }

        private async Task<bool> MoveToAsync(int oldIndex, int newIndex)
        {
            if (newIndex < 0 || newIndex >= Widgets.Count || newIndex == oldIndex)
                return false;

            Widgets.Move(oldIndex, newIndex);
            await PersistWidgetOrderAsync();

            return true;
        }

        [RelayCommand]
        private void ToggleEditing()
        {
            IsEditing = !IsEditing;
        }

        [RelayCommand]
        private async Task AddWidgetAsync(AvailableWidgetViewModel? widget, CancellationToken cancellationToken)
        {
            if (widget is null)
                return;

            // Selecting a widget rather than dragging it gives no position, so it goes to the end
            await InsertWidgetAsync(widget.WidgetId, Widgets.Count);
        }

        [RelayCommand]
        private async Task RemoveWidgetAsync(BaseWidgetViewModel? widget, CancellationToken cancellationToken)
        {
            if (widget is null)
                return;

            if (!Widgets.Remove(widget))
                return;

            widget.Dispose();
            await PersistWidgetOrderAsync();

            // Return the widget to its fixed spot in the gallery
            var widgetId = widget.WidgetModel.WidgetId;
            var catalogIndex = Array.IndexOf(WidgetCatalog, widgetId);
            var galleryIndex = AvailableWidgets.Count(x => Array.IndexOf(WidgetCatalog, x.WidgetId) < catalogIndex);

            AvailableWidgets.Insert(galleryIndex, CreateAvailableWidget(widgetId));
        }

        partial void OnIsEditingChanged(bool value)
        {
            foreach (var widget in Widgets)
                widget.IsEditing = value;
        }

        private void Collections_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(IsGalleryVisible));
            OnPropertyChanged(nameof(IsEmptyWhileEditing));

            // Only the first and last widgets lose a direction, but any change can alter which ones those are
            for (var i = 0; i < Widgets.Count; i++)
            {
                Widgets[i].CanMoveUp = i > 0;
                Widgets[i].CanMoveDown = i < Widgets.Count - 1;
            }
        }

        private async Task PersistWidgetOrderAsync()
        {
            try
            {
                // Get the current order from the ObservableCollection
                var orderedWidgets = Widgets.Select(w => w.WidgetModel).ToArray();

                // Update the underlying collection model
                WidgetsCollectionModel.UpdateOrder(orderedWidgets);

                // Persist the changes
                await WidgetsCollectionModel.SaveAsync();
            }
            catch (Exception)
            {
            }
        }

        private AvailableWidgetViewModel CreateAvailableWidget(string widgetId)
        {
            var titleKey = widgetId switch
            {
                Constants.Widgets.HEALTH_WIDGET_ID => "HealthWidget",
                Constants.Widgets.GRAPHS_WIDGET_ID => "GraphsWidget",
                Constants.Widgets.AGGREGATED_DATA_WIDGET_ID => "AggregatedDataWidget",
                Constants.Widgets.DROP_ZONE_WIDGET_ID => "DropZoneWidget",
                Constants.Widgets.JOURNAL_WIDGET_ID => "JournalWidget",
                _ => widgetId
            };

            return new(widgetId, AddWidgetCommand) { Title = titleKey.ToLocalized() };
        }

        private BaseWidgetViewModel? GetWidgetForModel(IWidgetModel widgetModel)
        {
            return widgetModel.WidgetId switch
            {
                Constants.Widgets.HEALTH_WIDGET_ID => new HealthWidgetViewModel(_unlockedVaultViewModel, _dashboardNavigator, widgetModel) { RemoveWidgetCommand = RemoveWidgetCommand },
                Constants.Widgets.GRAPHS_WIDGET_ID => new GraphsWidgetViewModel(_unlockedVaultViewModel, widgetModel) { RemoveWidgetCommand = RemoveWidgetCommand },
                Constants.Widgets.AGGREGATED_DATA_WIDGET_ID => new AggregatedDataWidgetViewModel(_unlockedVaultViewModel, widgetModel) { RemoveWidgetCommand = RemoveWidgetCommand },

                // Pins belong to the vault rather than to this device, so the data is redirected into the vault itself
                Constants.Widgets.DROP_ZONE_WIDGET_ID => new DropZoneWidgetViewModel(
                    _unlockedVaultViewModel,
                    new VaultWidgetModel(widgetModel, _unlockedVaultViewModel.StorageRoot, Constants.Widgets.DropZone.DATA_FILENAME))
                {
                    RemoveWidgetCommand = RemoveWidgetCommand
                },

                // The journal folders are part of the vault too, for the same reason
                Constants.Widgets.JOURNAL_WIDGET_ID => new JournalWidgetViewModel(
                    _unlockedVaultViewModel,
                    new VaultWidgetModel(widgetModel, _unlockedVaultViewModel.StorageRoot, Constants.Widgets.Journal.DATA_FILENAME))
                {
                    RemoveWidgetCommand = RemoveWidgetCommand
                },

                _ => null
            };
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Widgets.CollectionChanged -= Collections_CollectionChanged;
            AvailableWidgets.CollectionChanged -= Collections_CollectionChanged;
            Widgets.DisposeAll();
        }
    }
}
