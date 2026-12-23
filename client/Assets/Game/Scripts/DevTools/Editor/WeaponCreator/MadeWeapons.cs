using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// Lets Ctrl+Z take back a weapon that was just made, and Ctrl+Y make it again. Files have no Undo in Unity, so this list has
    /// it, and after an Undo the files follow the list. A weapon that git or a build knows by now stays
    /// (<see cref="WeaponCreation.WhyNotDelete"/>). Lives as long as Unity is open, like Undo.
    /// </summary>
    internal sealed class MadeWeapons : ScriptableSingleton<MadeWeapons>
    {
        /// <summary>Every weapon this list may touch, also the taken back ones. Not part of Undo.</summary>
        private const string KnownKey = "ZombieGrandZ.MadeWeapons";

        [Serializable]
        internal struct Made
        {
            public string Id, Name, SourceId, StartName;
        }

        [Serializable]
        private sealed class Known
        {
            public List<Made> Weapons = new List<Made>();
        }

        [SerializeField] private List<Made> _made = new List<Made>();

        [InitializeOnLoadMethod]
        private static void Listen() => Undo.undoRedoPerformed += () => EditorApplication.delayCall += () => instance.FollowUndo();

        /// <summary>Remembers a weapon that was made just now, as a step of Undo.</summary>
        public void Add(string id, string name, string sourceId, string startName)
        {
            var made = new Made { Id = id, Name = name, SourceId = sourceId, StartName = startName ?? string.Empty };
            Undo.RegisterCompleteObjectUndo(this, "Make " + name);
            _made.RemoveAll(m => m.Id == id);
            _made.Add(made);
            var known = Load();
            known.Weapons.RemoveAll(m => m.Id == id);
            known.Weapons.Add(made);
            Save(known);
        }

        /// <summary>The owner deleted it: no Undo may bring it back.</summary>
        public void Forget(string id)
        {
            var known = Load();
            known.Weapons.RemoveAll(m => m.Id == id);
            Save(known);
        }

        public bool Has(string id) => Load().Weapons.Any(m => m.Id == id) && _made.Any(m => m.Id == id);

        /// <summary>Takes away what Undo took from the list, and makes again what Redo put back.</summary>
        internal void FollowUndo()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var changed = false;
            foreach (var weapon in Load().Weapons)
            {
                var catalog = ItemContentGenerator.LoadItems().Weapons;
                var there = catalog != null ? catalog.FindWeapon(weapon.Id) : null;
                var wanted = _made.Any(m => m.Id == weapon.Id);
                if (there == null && wanted)
                {
                    changed |= MakeAgain(weapon);
                }
                else if (there != null && !wanted)
                {
                    var why = WeaponCreation.WhyNotDelete(there);
                    if (why != null)
                    {
                        Debug.LogWarning($"[Weapon Creator] {weapon.Name} was not taken back. {why}");
                        _made.Add(weapon);
                        continue;
                    }

                    WeaponCreation.Delete(there, forget: false);
                    changed = true;
                }
            }

            if (changed)
            {
                WeaponCreatorWindow.ReloadAll();
            }
        }

        private static bool MakeAgain(Made weapon)
        {
            var catalog = ItemContentGenerator.LoadItems().Weapons;
            var source = catalog.FindWeapon(weapon.SourceId);
            if (source == null)
            {
                return false;
            }

            var made = WeaponCreation.Create(weapon.Name, source, WeaponStarts.All.FirstOrDefault(s => s.Name == weapon.StartName));
            UseItsModel(made);
            return true;
        }

        /// <summary>Redo brought the entries of its model back, and the weapon has to use them again.</summary>
        private static void UseItsModel(WeaponDefinition weapon)
        {
            var (model, icon) = (weapon.ModelId, weapon.IconId);
            weapon.ModelId = WeaponModelSetup.OwnModelId(weapon);
            if (!WeaponModelSetup.TryFindOwn(weapon, out _) || LocalWeaponSetup.Refresh(weapon.ModelId) != null)
            {
                weapon.ModelId = model;
                return;
            }

            weapon.IconId = WeaponModelSetup.OwnIconId(weapon);
            if (LocalHudSetup.MakeIcon(weapon.IconId, weapon.ModelId) != null)
            {
                weapon.IconId = icon;
            }

            EditorUtility.SetDirty(weapon);
            WeaponItemSync.Sync(weapon);
            AssetDatabase.SaveAssets();
        }

        private static Known Load() => JsonUtility.FromJson<Known>(SessionState.GetString(KnownKey, "{}")) ?? new Known();

        private static void Save(Known known) => SessionState.SetString(KnownKey, JsonUtility.ToJson(known));
    }
}
