namespace SecureFolderFS.Uno
{
    /// <summary>
    /// Compile-time switches for features that are temporarily turned off in desktop (Uno) builds.
    /// </summary>
    internal static class FeatureFlags
    {
        /// <summary>
        /// Gets whether Device Link can be set up as a new authentication method.
        /// </summary>
        public static bool IsDeviceLinkEnabled => false;
    }
}
