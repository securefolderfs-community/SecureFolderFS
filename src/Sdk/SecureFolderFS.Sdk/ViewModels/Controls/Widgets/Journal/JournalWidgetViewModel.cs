using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Sdk.ViewModels.Views.Vault;
using SecureFolderFS.Shared;

namespace SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Journal
{
    /// <summary>
    /// Represents a widget that lists the most recently saved journal entries and opens the journal.
    /// </summary>
    [Inject<IApplicationService>]
    [Bindable(true)]
    public sealed partial class JournalWidgetViewModel : BaseWidgetViewModel
    {
        private const int REFRESH_DELAY_MS = 1000;

        private readonly UnlockedVaultViewModel _unlockedVaultViewModel;
        private readonly JournalModel _journalModel;
        private JournalViewModel? _journalViewModel;
        private CancellationTokenSource? _refreshCts;

        /// <summary>
        /// Gets or sets whether the journal has at least one folder to keep entries in.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsSetupVisible))]
        private bool _IsConfigured;

        /// <summary>
        /// Gets or sets whether the journal has been loaded at least once.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsSetupVisible))]
        private bool _IsLoaded;

        /// <summary>
        /// Gets whether to offer setting up the journal. Held back until loading completes, so that a journal
        /// that is set up never briefly shows the prompt.
        /// </summary>
        public bool IsSetupVisible => IsLoaded && !IsConfigured;

        /// <summary>
        /// Gets or sets whether the journal is set up but has no entries yet.
        /// </summary>
        [ObservableProperty] private bool _IsEmpty;

        public ObservableCollection<JournalEntryViewModel> RecentEntries { get; }

        /// <summary>
        /// Gets whether the vault forbids modifications, in which case entries can be read but not written.
        /// </summary>
        public bool IsReadOnly => _journalModel.IsReadOnly;

        public JournalWidgetViewModel(UnlockedVaultViewModel unlockedVaultViewModel, IWidgetModel widgetModel)
            : base(widgetModel)
        {
            ServiceProvider = DI.Default;
            _unlockedVaultViewModel = unlockedVaultViewModel;
            _journalModel = new(unlockedVaultViewModel.StorageRoot.VirtualizedRoot, widgetModel, unlockedVaultViewModel.Options.IsReadOnly);
            _journalModel.Changed += JournalModel_Changed;
            RecentEntries = new();
            Title = "JournalWidget".ToLocalized();
        }

        /// <inheritdoc/>
        public override async Task InitAsync(CancellationToken cancellationToken = default)
        {
            await _journalModel.InitAsync(cancellationToken);
            await RefreshAsync(cancellationToken);
            IsLoaded = true;
        }

        [RelayCommand]
        private async Task OpenJournalAsync(CancellationToken cancellationToken)
        {
            await OpenJournalWindowAsync(cancellationToken);
        }

        [RelayCommand]
        private async Task NewEntryAsync(CancellationToken cancellationToken)
        {
            if (await OpenJournalWindowAsync(cancellationToken) is { } journalViewModel)
                await journalViewModel.NewEntryCommand.ExecuteAsync(null);
        }

        [RelayCommand]
        private async Task OpenEntryAsync(JournalEntryViewModel? entry, CancellationToken cancellationToken)
        {
            if (entry is not null && await OpenJournalWindowAsync(cancellationToken) is { } journalViewModel)
                await journalViewModel.OpenEntryAsync(entry.Entry);
        }

        private async Task<JournalViewModel?> OpenJournalWindowAsync(CancellationToken cancellationToken)
        {
            // Kept for the lifetime of the widget, so the journal reopens where it was left
            if (_journalViewModel is null)
            {
                _journalViewModel = new(_journalModel, _unlockedVaultViewModel.VaultViewModel.VaultModel, _unlockedVaultViewModel.VaultViewModel.Title);
                await _journalViewModel.InitAsync(cancellationToken);
            }
            else
            {
                // Entries may have been added or removed in the file browser in the meantime
                await _journalViewModel.RefreshAsync(cancellationToken);
            }

            return await ApplicationService.TryOpenWindowAsync(_journalViewModel, cancellationToken) ? _journalViewModel : null;
        }

        private async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            IsConfigured = _journalModel.Folders.Count > 0;
            if (!IsConfigured)
            {
                RecentEntries.Clear();
                IsEmpty = false;
                return;
            }

            try
            {
                var entries = await _journalModel.GetEntriesAsync(null, Constants.Widgets.Journal.RECENT_ENTRIES_COUNT, cancellationToken);

                RecentEntries.Clear();
                foreach (var entry in entries)
                    RecentEntries.Add(new JournalEntryViewModel(entry) { OpenCommand = OpenEntryCommand });

                IsEmpty = RecentEntries.Count == 0;
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer refresh
            }
            catch (Exception ex)
            {
                _ = ex;
            }
        }

        private async void JournalModel_Changed(object? sender, EventArgs e)
        {
            // Autosave raises this about once a second while writing, so refreshes are coalesced
            _refreshCts?.Cancel();
            _refreshCts = new();
            var cancellationToken = _refreshCts.Token;

            try
            {
                await Task.Delay(REFRESH_DELAY_MS, cancellationToken);
                await RefreshAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer change
            }
        }

        /// <inheritdoc/>
        public override void Dispose()
        {
            _refreshCts?.Cancel();
            _journalModel.Changed -= JournalModel_Changed;

            // Closes the journal window along with it
            _journalViewModel?.Dispose();
            _journalModel.Dispose();
            base.Dispose();
        }
    }
}
