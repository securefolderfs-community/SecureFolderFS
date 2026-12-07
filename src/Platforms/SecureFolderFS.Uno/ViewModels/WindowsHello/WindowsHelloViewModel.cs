using System;
using System.ComponentModel;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using OwlCore.Storage;
using SecureFolderFS.Core;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.ViewModels.Controls.Authentication;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.Shared.SecureStore;
using SecureFolderFS.Storage.Extensions;
using SecureFolderFS.UI.AppModels;

namespace SecureFolderFS.Uno.ViewModels.WindowsHello
{
    /// <inheritdoc cref="AuthenticationViewModel"/>
    [Bindable(true)]
    public abstract class WindowsHelloViewModel : AuthenticationViewModel
    {
        /// <summary>
        /// Gets the unique ID of the vault.
        /// </summary>
        protected string VaultId { get; }

        /// <summary>
        /// Gets the associated folder of the vault.
        /// </summary>
        protected IFolder VaultFolder { get; }

        /// <inheritdoc/>
        public sealed override bool CanComplement { get; } = true;

        /// <inheritdoc/>
        public sealed override AuthenticationStage Availability { get; } = AuthenticationStage.Any;

        protected WindowsHelloViewModel(IFolder vaultFolder, string vaultId)
            : base(Constants.Vault.Authentication.AUTH_WINDOWS_HELLO)
        {
            Title = "WindowsHello".ToLocalized();
            Icon = new ImageGlyph("\uEB68");
            VaultFolder = vaultFolder;
            VaultId = vaultId;
        }

        /// <inheritdoc/>
        public override async Task RevokeAsync(string? id, CancellationToken cancellationToken = default)
        {
            id ??= VaultId;
            await KeyCredentialManager.DeleteAsync(id).AsTask(cancellationToken);
            if (VaultFolder is not IModifiableFolder modifiableFolder)
                return;

            var authenticationFile = await modifiableFolder.TryGetFileByNameAsync($"{Id}{Constants.Vault.Names.CONFIGURATION_EXTENSION}", cancellationToken);
            if (authenticationFile is not null)
                await modifiableFolder.DeleteAsync(authenticationFile, cancellationToken);
        }

        /// <inheritdoc/>
        public override async Task<IResult<IKeyBytes>> EnrollAsync(string id, byte[]? data, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(data);

            // Reuse the existing key, so that an aborted change keeps the current login working
            var result = await KeyCredentialManager.OpenAsync(id).AsTask(cancellationToken);
            if (result.Status == KeyCredentialStatus.NotFound)
                result = await KeyCredentialManager.RequestCreateAsync(id, KeyCredentialCreationOption.ReplaceExisting).AsTask(cancellationToken);

            if (result.Status != KeyCredentialStatus.Success)
                throw new InvalidOperationException("Failed to create the credential.");

            var signature = await MakeSignatureAsync(result.Credential, data, cancellationToken);
            return Result<IKeyBytes>.Success(signature);
        }

        /// <inheritdoc/>
        public override async Task<IResult<IKeyBytes>> AcquireAsync(string id, byte[]? data, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(data);

            var result = await KeyCredentialManager.OpenAsync(id).AsTask(cancellationToken);
            if (result.Status != KeyCredentialStatus.Success)
                throw new InvalidOperationException("Failed to open the credential.");

            var signature = await MakeSignatureAsync(result.Credential, data, cancellationToken);
            return Result<IKeyBytes>.Success(signature);
        }

        protected static async Task<ManagedKey> MakeSignatureAsync(KeyCredential credential, byte[] data, CancellationToken cancellationToken)
        {
            var buffer = data.AsBuffer();
            var signed = await credential.RequestSignAsync(buffer).AsTask(cancellationToken);
            if (signed.Status != KeyCredentialStatus.Success)
                throw new InvalidOperationException("Failed to sign the data.");

            var secretKey = new ManagedKey((int)signed.Result.Length);
            signed.Result.CopyTo(secretKey.Key);

            return secretKey;
        }
    }
}
