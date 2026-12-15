using UnityEditor;

namespace Game.Zombies.Editor
{
    /// <summary>How many zombies a server hosted in this editor spawns (remembered on this PC; 0 = none).</summary>
    public static class ZombieTestMenu
    {
        /// <summary>The same key as <c>FishNetZombies.EditorCountKey</c>.</summary>
        private const string Key = "ZombieGrandZ.EditorZombies";
        private const string Root = "Tools/Zombies/Zombies When Hosting/";

        [MenuItem(Root + "None")] private static void None() => EditorPrefs.SetInt(Key, 0);
        [MenuItem(Root + "5")] private static void Few() => EditorPrefs.SetInt(Key, 5);
        [MenuItem(Root + "20")] private static void Some() => EditorPrefs.SetInt(Key, 20);
        [MenuItem(Root + "60")] private static void Many() => EditorPrefs.SetInt(Key, 60);

        [MenuItem(Root + "None", true)] private static bool IsNone() => Check("None", 0);
        [MenuItem(Root + "5", true)] private static bool IsFew() => Check("5", 5);
        [MenuItem(Root + "20", true)] private static bool IsSome() => Check("20", 20);
        [MenuItem(Root + "60", true)] private static bool IsMany() => Check("60", 60);

        private static bool Check(string name, int count)
        {
            Menu.SetChecked(Root + name, EditorPrefs.GetInt(Key, 0) == count);
            return true;
        }
    }
}
