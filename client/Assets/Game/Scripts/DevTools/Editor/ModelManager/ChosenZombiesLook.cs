using Game.Core;
using Game.DevTools.Editor;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// Part of <c>Apply All Local Looks</c>: the zombies the owner chose get their lighter meshes again (ADR 026). The choices
    /// themselves go into the registry when it is saved, <see cref="ModelSwitch.Apply"/>.
    /// </summary>
    internal sealed class ChosenZombiesLook : ILocalLook
    {
        public void AddTo(AssetRegistry registry) => ModelSwitch.MakeLighterMeshesAgain();
    }
}
