using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using OwlCore.Storage;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Health;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Storage.Scanners;

namespace SecureFolderFS.Sdk.ViewModels.Views.Vault
{
    [Bindable(true)]
    [Inject<IVaultHealthService>, Inject<IVaultService>, Inject<IFileExplorerService>, Inject<IOverlayService>]
    public sealed partial class VaultHealthViewModel : ObservableObject, IProgress<double>, IProgress<TotalProgress>, INotifyStateChanged, IViewable, IAsyncInitialize, IDisposable
    {
        private CancellationTokenSource? _cts;
        private IHealthModel? _healthModel;
        private IFolder? _contentFolder;
        private string? _lastScanMode;
        private readonly SynchronizationContext? _context;
        private readonly List<HealthIssueViewModel> _savedState;
        private readonly UnlockedVaultViewModel _unlockedVaultViewModel;

        [ObservableProperty] private string? _Title;
        [ObservableProperty] private string? _Subtitle;
        [ObservableProperty] private string? _StatusTitle;
        [ObservableProperty] private bool _IsProgressing;
        [ObservableProperty] private double _CurrentProgress;
        [ObservableProperty] private Severity _Severity;
        [ObservableProperty] private ObservableCollection<HealthIssueViewModel> _FoundIssues;

        /// <inheritdoc/>
        public event EventHandler<EventArgs>? StateChanged;

        public VaultHealthViewModel(UnlockedVaultViewModel unlockedVaultViewModel)
        {
            ServiceProvider = DI.Default;
            _cts = new();
            _context = SynchronizationContext.Current;
            _savedState = new();
            _unlockedVaultViewModel = unlockedVaultViewModel;
            Title = "HealthNoProblems".ToLocalized();
            Subtitle = null;
            StatusTitle = "PerformIntegrityCheck".ToLocalized();
            FoundIssues = new();
            FoundIssues.CollectionChanged += FoundIssues_CollectionChanged;
        }

        /// <inheritdoc/>
        public async Task InitAsync(CancellationToken cancellationToken = default)
        {
            _contentFolder = await VaultHelpers.GetOrCreateContentFolderAsync(_unlockedVaultViewModel.VaultFolder, cancellationToken);
            var folderScanner = new DeepFolderScanner(_contentFolder, predicate: x => !VaultService.IsNameReserved(x.Name));
            var structureValidator = _unlockedVaultViewModel.StorageRoot.Options.HealthStatistics.StructureValidator;
            var structureContentsValidator = _unlockedVaultViewModel.StorageRoot.Options.HealthStatistics.StructureContentsValidator;

            var thisProgress = new ProgressModel<TotalProgress>(this, this);
            _healthModel = new HealthModel(folderScanner, thisProgress, structureValidator, structureContentsValidator);
            _healthModel.IssueFound += HealthModel_IssueFound;
        }

        internal IHealthModel CreateHealthModel(IFolder folder)
        {
            var folderScanner = new DeepFolderScanner(folder, predicate: x => !VaultService.IsNameReserved(x.Name));
            var structureValidator = _unlockedVaultViewModel.StorageRoot.Options.HealthStatistics.StructureValidator;
            var structureContentsValidator = _unlockedVaultViewModel.StorageRoot.Options.HealthStatistics.StructureContentsValidator;

            var thisProgress = new ProgressModel<TotalProgress>(this, this);
            var healthModel = new HealthModel(folderScanner, thisProgress, structureValidator, structureContentsValidator);
            healthModel.IssueFound += HealthModel_IssueFound;
            return healthModel;
        }

        /// <inheritdoc/>
        public void Report(double value)
        {
            if (!IsProgressing)
                return;

            _context.PostOrExecute(_ => CurrentProgress = Math.Round(value));
        }

        /// <inheritdoc/>
        public void Report(TotalProgress value)
        {
            if (!IsProgressing)
                return;

            _context.PostOrExecute(_ =>
            {
                if (value.Total == 0)
                {
                    Title = value.Achieved == 0
                        ? "CollectingItems".ToLocalized()
                        : "CollectingItemsCount".ToLocalized(value.Achieved);

                    StatusTitle = "CollectingItems".ToLocalized();
                    Subtitle = value.Achieved == 0
                        ? "CollectingItemsInProgress".ToLocalized()
                        : "CollectedItemsPlural".ToLocalized(value.Achieved);
                }
                else
                {
                    Title = value.Achieved == value.Total
                        ? "ScanCompleted".ToLocalized()
                        : "ScanningItemsCount".ToLocalized(value.Achieved, value.Total);

                    StatusTitle = value.Achieved == value.Total
                        ? "ScanCompleted".ToLocalized()
                        : "ScanningItems".ToLocalized();

                    Subtitle = "ScannedCount".ToLocalized(value.Achieved, value.Total);
                }
            });
        }

        partial void OnIsProgressingChanged(bool value)
        {
            _ = value;
            UpdateSeverity(FoundIssues);
        }

        private void UpdateSeverity(IEnumerable enumerable)
        {
#pragma warning disable MVVMTK0034
            var severity = Severity;
            if (severity != Severity.Success && FoundIssues.IsEmpty())
            {
                _Severity = Severity.Success;
                _context.PostOrExecute(_ => OnPropertyChanged(nameof(Severity)));
                return;
            }

            foreach (HealthIssueViewModel item in enumerable)
            {
                if (severity < item.Severity)
                    severity = item.Severity;
            }

            if (Severity != severity)
            {
                _Severity = severity;
                _context.PostOrExecute(_ => OnPropertyChanged(nameof(Severity)));
            }
#pragma warning restore MVVMTK0034
        }

        private void FoundIssues_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (IsProgressing)
                return;

            UpdateSeverity(e is
            {
                Action:
                NotifyCollectionChangedAction.Add or
                NotifyCollectionChangedAction.Replace or
                NotifyCollectionChangedAction.Move,
                NewItems: not null
            } ? e.NewItems : FoundIssues);
        }

        private async void HealthModel_IssueFound(object? sender, HealthIssueEventArgs e)
        {
            if (e.Result.Successful || e.Storable is null)
                return;

            if (e.Result.Exception is TaskCanceledException or OperationCanceledException)
                return;

            if (e.Result is IResult<(IResult, IResult)> aggregateResult)
            {
                var result1 = aggregateResult.Value.Item1;
                var result2 = aggregateResult.Value.Item2;

                var issueViewModel1 = await VaultHealthService.GetIssueViewModelAsync(result1, e.Storable).ConfigureAwait(false);
                var issueViewModel2 = await VaultHealthService.GetIssueViewModelAsync(result2, e.Storable).ConfigureAwait(false);

                _context.PostOrExecute(_ => FoundIssues.AddMultiple(issueViewModel1 ?? new(e.Storable, result1), issueViewModel2 ?? new(e.Storable, result2)));
            }
            else
            {
                var issueViewModel = await VaultHealthService.GetIssueViewModelAsync(e.Result, e.Storable).ConfigureAwait(false);
                _context.PostOrExecute(_ => FoundIssues.Add(issueViewModel ?? new(e.Storable, e.Result)));
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _cts?.TryCancel();
            _cts?.Dispose();
            FoundIssues.CollectionChanged -= FoundIssues_CollectionChanged;

            if (_healthModel is not null)
            {
                _healthModel.IssueFound -= HealthModel_IssueFound;
                _healthModel.Dispose();
            }
        }
    }
}
