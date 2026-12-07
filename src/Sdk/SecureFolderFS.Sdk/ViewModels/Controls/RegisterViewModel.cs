using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Sdk.ViewModels.Controls.Authentication;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Shared.Models;
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SecureFolderFS.Sdk.ViewModels.Controls
{
    [Bindable(true)]
    public sealed partial class RegisterViewModel : ObservableObject, IDisposable
    {
        private readonly AuthenticationStage _authenticationStage;
        private bool _credentialsAdded;
        private bool _committed;
        private IKeyUsage? _replacedKey;

        [ObservableProperty] private bool _CanContinue;
        [ObservableProperty] private AuthenticationViewModel? _CurrentViewModel;

        /// <summary>
        /// Occurs when the user has provided credentials.
        /// </summary>
        public event EventHandler<CredentialsProvidedEventArgs>? CredentialsProvided;

        /// <summary>
        /// Gets the user credentials.
        /// </summary>
        public KeySequence Credentials { get; }

        public RegisterViewModel(AuthenticationStage authenticationStage, KeySequence? credentials = null)
        {
            _authenticationStage = authenticationStage;
            Credentials = credentials ?? new();
        }

        /// <summary>
        /// Marks the credentials as committed to the vault, preventing any subsequent revocation
        /// from deleting the newly-enrolled authenticator the vault now depends on.
        /// </summary>
        public void MarkCommitted()
        {
            _committed = true;
        }

        public async Task RevokeCredentialsAsync(CancellationToken cancellationToken)
        {
            try
            {
                // Never revoke once the change has been written: the vault now depends on these credentials.
                if (_committed || !_credentialsAdded)
                    return;

                if (CurrentViewModel is null)
                    return;

                await CurrentViewModel.RevokeAsync(null, cancellationToken);
                RestoreReplacedKey();
                CanContinue = false;
                _credentialsAdded = false;
            }
            catch (Exception ex)
            {
                _ = ex;
            }
        }

        [RelayCommand]
        private async Task ConfirmCredentialsAsync()
        {
            // In case the authentication was not reported, try to extract it manually, if possible
            if (!_credentialsAdded && CurrentViewModel is IWrapper<IKeyBytes> keyWrapper)
            {
                RememberReplacedKey();
                Credentials.SetOrAdd(_authenticationStage == AuthenticationStage.FirstStageOnly ? 0 : 1, keyWrapper.Inner);
                _credentialsAdded = true;
            }

            if (Credentials.Count == 0)
                return;

            var tcs = new TaskCompletionSource();
            CredentialsProvided?.Invoke(this, new(Credentials, tcs));

            await tcs.Task;
        }

        async partial void OnCurrentViewModelChanged(AuthenticationViewModel? oldValue, AuthenticationViewModel? newValue)
        {
            // Make sure to dispose the old value in case there was authentication data provided
            oldValue?.Dispose();

            if (oldValue is not null)
            {
                oldValue.StateChanged -= CurrentViewModel_StateChanged;
                oldValue.CredentialsProvided -= CurrentViewModel_CredentialsProvided;

                // Only revoke when the user actually enrolled a credential in this view model. Gating on
                // Credentials.Count would also fire for a pre-seeded first-stage key, destroying a live
                // authenticator (e.g. deleting windows_hello.cfg) merely by browsing the method list.
                if (_credentialsAdded && !_committed)
                    await SafetyHelpers.NoFailureAsync(async () => await oldValue.RevokeAsync(null));
            }

            // The new view model has no enrolled credentials yet
            RestoreReplacedKey();
            _credentialsAdded = false;

            if (newValue is not null)
            {
                newValue.StateChanged += CurrentViewModel_StateChanged;
                newValue.CredentialsProvided += CurrentViewModel_CredentialsProvided;
            }

            CanContinue = false;
        }

        private void CurrentViewModel_CredentialsProvided(object? sender, CredentialsProvidedEventArgs e)
        {
            try
            {
                RememberReplacedKey();
                _credentialsAdded = true;
                Credentials.SetOrAdd(_authenticationStage == AuthenticationStage.FirstStageOnly ? 0 : 1, e.Authentication);
                CanContinue = true;
            }
            finally
            {
                e.TaskCompletion?.TrySetResult();
            }
        }

        private void RememberReplacedKey()
        {
            // Remember the original key, so that it can be restored if the change is aborted
            var index = _authenticationStage == AuthenticationStage.FirstStageOnly ? 0 : 1;
            if (!_credentialsAdded)
                _replacedKey = index < Credentials.Count ? Credentials.Keys.ElementAt(index) : null;
        }

        private void RestoreReplacedKey()
        {
            var index = _authenticationStage == AuthenticationStage.FirstStageOnly ? 0 : 1;
            if (_credentialsAdded && !_committed && index < Credentials.Count)
            {
                if (_replacedKey is not null)
                    Credentials.SetOrAdd(index, _replacedKey);
                else
                    Credentials.RemoveAt(index);
            }

            _replacedKey = null;
        }

        private void CurrentViewModel_StateChanged(object? sender, EventArgs e)
        {
            if (e is PasswordChangedEventArgs args)
                CanContinue = args.IsMatch;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_replacedKey is not null && !Credentials.Keys.Contains(_replacedKey))
                _replacedKey.Dispose();

            _replacedKey = null;
            Credentials.Dispose();
            CredentialsProvided = null;
            if (CurrentViewModel is not null)
            {
                CurrentViewModel.StateChanged -= CurrentViewModel_StateChanged;
                CurrentViewModel.CredentialsProvided -= CurrentViewModel_CredentialsProvided;
            }
        }
    }
}
