using System;
using System.Threading;
using System.Threading.Tasks;
using SecureFolderFS.Sdk.Attributes;
using SecureFolderFS.Sdk.DataModels;
using SecureFolderFS.Sdk.Models;
using SecureFolderFS.Sdk.Services;
using SecureFolderFS.Shared;
using SecureFolderFS.Shared.Helpers;
using SecureFolderFS.Storage.Extensions;
using SecureFolderFS.Storage.VirtualFileSystem;

namespace SecureFolderFS.Sdk.AppModels
{
    /// <inheritdoc cref="IWidgetModel"/>
    /// <remarks>
    /// Decorates <paramref name="inner"/> by redirecting widget data to a store inside the vault instead of
    /// app settings, which keeps the data encrypted at rest and lets it travel with the vault folder.
    /// The widget's presence and order stay with <paramref name="inner"/>.
    /// </remarks>
    [Inject<IVaultService>]
    public sealed partial class VaultWidgetModel : IWidgetModel
    {
        private readonly IWidgetModel _inner;
        private readonly IVfsRoot _vfsRoot;
        private readonly string _fileName;

        /// <inheritdoc/>
        public string WidgetId => _inner.WidgetId;

        /// <inheritdoc/>
        public WidgetDataModel DataModel => _inner.DataModel;

        public VaultWidgetModel(IWidgetModel inner, IVfsRoot vfsRoot, string fileName)
        {
            ServiceProvider = DI.Default;
            _inner = inner;
            _vfsRoot = vfsRoot;
            _fileName = fileName;
        }

        /// <inheritdoc/>
        public async Task<string?> GetWidgetDataAsync(CancellationToken cancellationToken = default)
        {
            var dataFile = await SafetyHelpers.NoFailureAsync(async () =>
                await VaultService.GetVaultDataFileAsync(_vfsRoot, _fileName, false, cancellationToken));

            if (dataFile is null)
                return await _inner.GetWidgetDataAsync(cancellationToken);

            var contents = await SafetyHelpers.NoFailureAsync(async () => await dataFile.ReadAllTextAsync(cancellationToken: cancellationToken));
            return string.IsNullOrEmpty(contents) ? await _inner.GetWidgetDataAsync(cancellationToken) : contents;
        }

        /// <inheritdoc/>
        public async Task<bool> SetWidgetDataAsync(string? value, CancellationToken cancellationToken = default)
        {
            var dataFile = await SafetyHelpers.NoFailureAsync(async () =>
                await VaultService.GetVaultDataFileAsync(_vfsRoot, _fileName, true, cancellationToken));

            if (dataFile is not null)
            {
                try
                {
                    await dataFile.WriteAllTextAsync(value ?? string.Empty, cancellationToken: cancellationToken);
                    return true;
                }
                catch (Exception ex)
                {
                    _ = ex;
                }
            }

            // The vault cannot be written to (read-only, or an unavailable backing store) - the data is not
            // worth losing over it, so it falls back to the device-local store the decorated model provides
            return await _inner.SetWidgetDataAsync(value, cancellationToken);
        }
    }
}
