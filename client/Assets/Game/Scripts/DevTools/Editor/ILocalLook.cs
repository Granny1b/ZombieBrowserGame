using Game.Core;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// The bought art of one package in the git-ignored registry of this PC. A class without arguments that implements this is
    /// found by itself and run by <c>Tools &gt; Setup &gt; Apply All Local Looks</c>
    /// (<see cref="LocalAssetRegistrySetup.ApplyAll"/>), so no package edits another one's setup. For a menu item of its own:
    /// <see cref="LocalAssetRegistrySetup.Apply"/>.
    /// </summary>
    public interface ILocalLook
    {
        /// <summary>
        /// Adds or renews its own ids. The caller saves the registry. Art that is not on this PC is named in a warning and its
        /// id left alone; an exception is for what went wrong, and does not stop the other packages.
        /// </summary>
        void AddTo(AssetRegistry registry);
    }
}
