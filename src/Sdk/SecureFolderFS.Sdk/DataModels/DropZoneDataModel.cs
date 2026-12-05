using System;
using System.Collections.Generic;

namespace SecureFolderFS.Sdk.DataModels
{
    /// <summary>
    /// Holds the items pinned in the DropZone widget of an individual vault.
    /// </summary>
    [Serializable]
    public sealed record DropZoneDataModel(IList<PinnedItemDataModel> PinnedItems)
    {
        public IList<PinnedItemDataModel> PinnedItems { get; set; } = PinnedItems;
    }

    /// <summary>
    /// Represents a single pinned item.
    /// </summary>
    /// <param name="Path">The location of the item relative to the vault root, always separated by '/'.</param>
    /// <param name="IsFolder">Determines whether the item is a folder.</param>
    [Serializable]
    public sealed record PinnedItemDataModel(string Path, bool IsFolder)
    {
        public string Path { get; set; } = Path;
    }
}
