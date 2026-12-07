using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using OwlCore.Storage;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.ViewModels.Views.Overlays;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Helpers;

namespace SecureFolderFS.Sdk.ViewModels.Views.Vault
{
    public sealed partial class VaultHealthViewModel
    {
        [RelayCommand]
        private async Task StartScanningAsync(string? mode)
        {
            if (_healthModel is null)
                return;

            // Set IsProgressing status
            IsProgressing = true;
            Title = StatusTitle = "Scanning...";

            // Save last scan state
            _savedState.AddMultiple(FoundIssues);
            FoundIssues.Clear();

            // Determine scan mode
            if (mode?.Contains("rescan", StringComparison.OrdinalIgnoreCase) ?? false)
                mode = _lastScanMode;
            else
                _lastScanMode = mode;

            var includeFileContents = mode?.Contains("include_file_contents", StringComparison.OrdinalIgnoreCase) ?? false;

            // Begin scanning
            await Task.Delay(10);
            _ = Task.Run(async () => await ScanAsync(_healthModel, includeFileContents, _cts?.Token ?? CancellationToken.None));
            await Task.Yield();
        }

        [RelayCommand]
        private async Task ScanFolderAsync(string? mode, CancellationToken cancellationToken)
        {
            if (_contentFolder is null)
                return;

            // Prompt the user to pick a folder
            var pickedFolder = await FileExplorerService.PickFolderAsync(null, false, cancellationToken);
            if (pickedFolder is null)
                return;

            if (SystemPathHelpers.TryGetRelativePath(_unlockedVaultViewModel.StorageRoot.VirtualizedRoot.Id, pickedFolder.Id, out var relativePath))
            {
                // The folder is in the virtual storage directory. Get the ciphertext equivalent
                if (relativePath == ".")
                {
                    pickedFolder = _contentFolder;
                }
                else
                {
                    var plaintextRelativeFolder = await _unlockedVaultViewModel.StorageRoot.PlaintextRoot.GetItemByRelativePathAsync(relativePath, cancellationToken) as IFolder;
                    if (plaintextRelativeFolder is not IWrapper<IFolder> { Inner: { } relativeCiphertextFolder })
                    {
                        await ShowFolderNotInVaultAsync();
                        return;
                    }

                    pickedFolder = relativeCiphertextFolder;
                }
            }
            else if (!SystemPathHelpers.TryGetRelativePath(_contentFolder.Id, pickedFolder.Id, out _))
            {
                // The picked folder is a ciphertext directory outside of the vault's content folder
                await ShowFolderNotInVaultAsync();
                return;
            }

            // Set IsProgressing status
            IsProgressing = true;
            Title = StatusTitle = "Scanning...";

            // Save last scan state
            _savedState.AddMultiple(FoundIssues);
            FoundIssues.Clear();

            // Store scan mode
            _lastScanMode = mode;

            var includeFileContents = mode?.Contains("include_file_contents", StringComparison.OrdinalIgnoreCase) ?? false;

            // Create a health model for the specific folder
            var folderHealthModel = CreateHealthModel(pickedFolder);

            // Begin scanning
            await Task.Delay(10);
            _ = Task.Run(async () =>
            {
                try
                {
                    await ScanAsync(folderHealthModel, includeFileContents, _cts?.Token ?? default);
                }
                finally
                {
                    folderHealthModel.Dispose();
                }
            });
            await Task.Yield();
        }

        private async Task ShowFolderNotInVaultAsync()
        {
            await OverlayService.ShowAsync(new MessageOverlayViewModel()
            {
                Title = "HealthFolderNotInVault".ToLocalized(),
                Message = "HealthFolderNotInVaultDescription".ToLocalized(),
                SecondaryText = "Close".ToLocalized()
            });
        }

        [RelayCommand]
        private void CancelScanning()
        {
            // Restore last scan state
            FoundIssues.AddMultiple(_savedState);

            _cts?.CancelAsync();
            _cts?.Dispose();
            _cts = new();
            EndScanning();
            StateChanged?.Invoke(this, new ScanningFinishedEventArgs(true));
        }

        private async Task ScanAsync(IHealthModel healthModel, bool includeFileContents, CancellationToken cancellationToken)
        {
            try
            {
                // Begin scanning
                StateChanged?.Invoke(this, new ScanningStartedEventArgs());
                await healthModel.ScanAsync(includeFileContents, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _ = ex;
            }

            // Finish scanning
            EndScanning();
            StateChanged?.Invoke(this, new ScanningFinishedEventArgs(false));
        }

        private void EndScanning()
        {
            if (!IsProgressing)
                return;

            _context.PostOrExecute(_ =>
            {
                // Reset progress
                IsProgressing = false;
                CurrentProgress = 0d;
                _savedState.Clear();

                // Update status
                Title = Severity switch
                {
                    Severity.Warning => "HealthAttention".ToLocalized(),
                    Severity.Critical => "HealthProblems".ToLocalized(),
                    _ => "HealthNoProblems".ToLocalized()
                };
                StatusTitle = "Perform integrity check";
                Subtitle = null;
            });
        }
    }
}
