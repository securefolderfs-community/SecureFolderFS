using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using OwlCore.Storage;
using SecureFolderFS.Sdk.AppModels;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Sdk.ViewModels.Controls;
using SecureFolderFS.Sdk.ViewModels.Controls.Authentication;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Shared.Models;

namespace SecureFolderFS.Sdk.ViewModels.Views.Credentials
{
    [Bindable(true)]
    [Inject<IVaultManagerService>, Inject<IVaultService>]
    public sealed partial class CredentialsConfirmationViewModel : ObservableObject, IDisposable
    {
        private readonly IFolder _vaultFolder;
        private readonly AuthenticationStage _authenticationStage;
        private readonly TaskCompletionSource<IKeyUsage> _credentialsTcs;

        [ObservableProperty] private bool _IsRemoving;
        [ObservableProperty] private bool _IsComplementing;
        [ObservableProperty] private bool _IsComplementationAvailable;
        [ObservableProperty] private RegisterViewModel _RegisterViewModel;
        [ObservableProperty] private AuthenticationViewModel? _ConfiguredViewModel;

        public required IDisposable UnlockContract { private get; init; }

        public CredentialsConfirmationViewModel(IFolder vaultFolder, RegisterViewModel registerViewModel, AuthenticationStage authenticationStage)
        {
            ServiceProvider = DI.Default;
            _vaultFolder = vaultFolder;
            _RegisterViewModel = registerViewModel;
            _authenticationStage = authenticationStage;
            _credentialsTcs = new();

            RegisterViewModel.CredentialsProvided += RegisterViewModel_CredentialsProvided;
        }

        /// <summary>
        /// Confirms the credentials by performing either a removal or modification operation, depending on the current context.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> that cancels this action.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation. Value is a result of type <see cref="IResult"/> indicating the success or failure of the operation.</returns>
        public async Task<IResult> ConfirmAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                if (IsRemoving)
                    await RemoveAsync(cancellationToken);
                else
                    await ModifyAsync(cancellationToken);

                return Result.Success;
            }
            catch (Exception ex)
            {
                return Result.Failure(ex);
            }
        }

        private async Task ModifyAsync(CancellationToken cancellationToken)
        {
            RegisterViewModel.ConfirmCredentialsCommand.Execute(null);
            var key = await _credentialsTcs.Task;
            var configuredOptions = await VaultService.GetVaultOptionsAsync(_vaultFolder, cancellationToken);
            var authenticationMethod = GetAuthenticationMethod();

            await ChangeCredentialsAsync(key, configuredOptions, authenticationMethod, cancellationToken);
            return;

            AuthenticationMethod GetAuthenticationMethod()
            {
                ArgumentNullException.ThrowIfNull(RegisterViewModel.CurrentViewModel);
                return IsComplementing
                    ? _authenticationStage switch
                    {
                        AuthenticationStage.ProceedingStageOnly => new AuthenticationMethod([configuredOptions.UnlockProcedure.Methods[0]], RegisterViewModel.CurrentViewModel.Id),
                        AuthenticationStage.FirstStageOnly => throw new InvalidOperationException(),
                        _ => throw new ArgumentOutOfRangeException(nameof(_authenticationStage))
                    }
                    : _authenticationStage switch
                    {
                        AuthenticationStage.ProceedingStageOnly => new AuthenticationMethod([configuredOptions.UnlockProcedure.Methods[0], RegisterViewModel.CurrentViewModel.Id], null),
                        AuthenticationStage.FirstStageOnly => configuredOptions.UnlockProcedure with { Methods = configuredOptions.UnlockProcedure.Methods.SetAndGet(0, RegisterViewModel.CurrentViewModel.Id) },
                        _ => throw new ArgumentOutOfRangeException(nameof(_authenticationStage))
                    };
            }
        }

        private async Task RemoveAsync(CancellationToken cancellationToken)
        {
            if (_authenticationStage != AuthenticationStage.ProceedingStageOnly)
                return;

            var key = RegisterViewModel.Credentials.Keys.First();
            var configuredOptions = await VaultService.GetVaultOptionsAsync(_vaultFolder, cancellationToken);
            var authenticationMethod = new AuthenticationMethod([configuredOptions.UnlockProcedure.Methods[0]], null);

            await ChangeCredentialsAsync(key, configuredOptions, authenticationMethod, cancellationToken);
        }

        private async Task ChangeCredentialsAsync(IKeyUsage key, VaultOptions configuredOptions, AuthenticationMethod unlockProcedure, CancellationToken cancellationToken)
        {
            // Modify the current unlock procedure
            await VaultManagerService.ModifyAuthenticationAsync(_vaultFolder, UnlockContract, key, configuredOptions with
            {
                UnlockProcedure = unlockProcedure
            }, cancellationToken);

            // The change has been written. From here on the vault depends on the newly-enrolled credentials,
            // so any failure must not bubble out of confirmation (which would keep the dialog open and let a
            // subsequent "Back" revoke the credential the vault now requires), and the credentials must be
            // locked against revocation.
            RegisterViewModel.MarkCommitted();

            if (!string.IsNullOrEmpty(configuredOptions.VaultId))
                PersistedCredentialsModel.Instance.Remove(configuredOptions.VaultId);

            // Revoke (invalidate) old configured credentials if those are different from newly configured ones.
            // If both are the same, the authentication method should override the old ones; otherwise we would be deleting
            // the reconfigured ones, essentially breaking the vault!
            if (ConfiguredViewModel is not null
                && (IsRemoving || (RegisterViewModel.CurrentViewModel is not null && !RegisterViewModel.CurrentViewModel.Id.Equals(ConfiguredViewModel.Id))))
                await SafetyHelpers.NoFailureAsync(async () => await ConfiguredViewModel.RevokeAsync(configuredOptions.VaultId, CancellationToken.None));
        }

        private void RegisterViewModel_CredentialsProvided(object? sender, CredentialsProvidedEventArgs e)
        {
            try
            {
                _credentialsTcs.TrySetResult(e.Authentication);
            }
            finally
            {
                // Release RegisterViewModel.ConfirmCredentialsAsync, which awaits this completion source;
                // otherwise that task would hang forever, leaking on every confirmation.
                e.TaskCompletion?.TrySetResult();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            RegisterViewModel.CredentialsProvided -= RegisterViewModel_CredentialsProvided;
        }
    }
}
