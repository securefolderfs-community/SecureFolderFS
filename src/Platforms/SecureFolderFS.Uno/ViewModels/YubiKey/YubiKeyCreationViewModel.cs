using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using OwlCore.Storage;
using SecureFolderFS.Core;
using SecureFolderFS.Core.Cryptography.Helpers;
using SecureFolderFS.Core.DataModels;
using SecureFolderFS.Core.VaultAccess;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.UI.Helpers;

namespace SecureFolderFS.Uno.ViewModels.YubiKey
{
    /// <inheritdoc cref="YubiKeyViewModel"/>
    [Bindable(true)]
    public sealed class YubiKeyCreationViewModel : YubiKeyViewModel
    {
        private readonly AuthenticationFileBackup _configurationBackup;

        /// <inheritdoc/>
        public override event EventHandler<EventArgs>? StateChanged;

        /// <inheritdoc/>
        public override event EventHandler<CredentialsProvidedEventArgs>? CredentialsProvided;

        public YubiKeyCreationViewModel(IFolder vaultFolder, string vaultId)
            : base(vaultFolder, vaultId)
        {
            _configurationBackup = new(vaultFolder, $"{Id}{Constants.Vault.Names.CONFIGURATION_EXTENSION}");
        }

        /// <inheritdoc/>
        public override async Task RevokeAsync(string? id, CancellationToken cancellationToken = default)
        {
            // Restore the previous configuration instead of deleting it
            if (await _configurationBackup.TryRestoreAsync(cancellationToken))
                return;

            await base.RevokeAsync(id, cancellationToken);
        }

        /// <inheritdoc/>
        protected override async Task ProvideCredentialsAsync(CancellationToken cancellationToken)
        {
            var isConfigurationModified = false;
            try
            {
                var vaultWriter = new VaultWriter(VaultFolder, StreamSerializer.Instance);
                using var challenge = CryptHelpers.GenerateChallenge(VaultId, Core.Cryptography.Constants.KeyTraits.CHALLENGE_KEY_PART_LENGTH_64);

                var keyResult = await EnrollAsync(VaultId, challenge.Key, cancellationToken);
                if (!keyResult.TryGetValue(out var key))
                {
                    Report(keyResult);
                    return;
                }

                await _configurationBackup.CaptureAsync(cancellationToken);
                isConfigurationModified = true;

                // Write authentication data to the vault, including the slot preference
                await vaultWriter.WriteAuthenticationAsync<VaultChallengeDataModel>(
                    $"{Id}{Constants.Vault.Names.CONFIGURATION_EXTENSION}", new()
                    {
                        Capability = "supportsChallenge|" + (UseLongPress ? "useLongPress" : "useShortPress"),
                        Challenge = challenge.Key,
                    }, cancellationToken);

                // Report that credentials were provided
                var tcs = new TaskCompletionSource();
                CredentialsProvided?.Invoke(this, new(key, tcs));

                await tcs.Task;
            }
            catch (Exception ex)
            {
                if (isConfigurationModified)
                    await SafetyHelpers.NoFailureAsync(async () => await _configurationBackup.TryRestoreAsync(CancellationToken.None));

                // Thrown when authentication fails or YubiKey is not present
                Report(Result.Failure(ex));
            }
        }
    }
}
