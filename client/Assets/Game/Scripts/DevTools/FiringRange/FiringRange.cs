using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools
{
    /// <summary>
    /// The firing range (ADR 037): the Weapon Creator's button starts the grey box as host, and this puts the lane, the
    /// targets and the panel into it. This assembly is compiled in the editor only (its define constraint): no build has it, nothing of it is sent, and no
    /// server but the one inside the editor can run it.
    /// </summary>
    public sealed class FiringRange : MonoBehaviour
    {
        /// <summary>Set by the button; the editor's session state outlives the way into play mode.</summary>
        private const string Key = "ZombieGrandZ.FiringRange";

        /// <summary>The scene's places where players start (<c>GreyBoxSceneGenerator</c>).</summary>
        private const string SpawnPoints = "SpawnPoints";

        /// <summary>In an assembly with the network library, which the tools do not know.</summary>
        public const string ZombiesName = "FishNetZombies";

        private readonly FiringRangeLog _log = new FiringRangeLog();
        private FiringRangeLane _lane;
        private FiringRangeAmmo _ammo;
        private FiringRangeTargets _targets;
        private RangeArmor[] _armors;
        private int _armor;
        private CombatRulesSettings _rules;
        private Transform _playerRoot;
        private IPlayerMotorView _player;

        public static bool Wanted
        {
            get => SessionState.GetBool(Key, false);
            set
            {
                if (value)
                {
                    SessionState.SetBool(Key, true);
                }
                else
                {
                    SessionState.EraseBool(Key);
                }
            }
        }

        /// <summary>The one that runs, else null.</summary>
        public static FiringRange Current { get; private set; }

        public FiringRangeLog Log => _log;

        /// <summary>Null until the server runs.</summary>
        public FiringRangeTargets Targets => _targets;

        public CombatRulesSettings Rules => _rules;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            Current = null;
            if (Wanted)
            {
                HudParts.Register(() => new FiringRangePanel());
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Begin()
        {
            if (Wanted)
            {
                Current = new GameObject(nameof(FiringRange)).AddComponent<FiringRange>();
            }
        }

        private void Awake()
        {
            var points = GameObject.Find(SpawnPoints);
            if (points != null)
            {
                foreach (Transform point in points.transform)
                {
                    point.SetPositionAndRotation(FiringRangeLane.FiringLine + Vector3.back * 3.2f, Quaternion.identity); // they start up to 3 m from it
                }
            }

            _lane = new FiringRangeLane();
            _ammo = new FiringRangeAmmo();
        }

        private void OnDestroy()
        {
            Stop();
            _lane?.Dispose();
            Current = Current == this ? null : Current;
        }

        /// <summary>
        /// Tools > Zombies may be on from another day, and their server takes every hit on a crowd. They install themselves at
        /// the same moment as the range, in no promised order, so this is asked until the targets stand. Switched off, they
        /// give the damage service back its shots.
        /// </summary>
        private static void SwitchZombiesOff()
        {
            if (NetServices.Session is Component session && session.GetComponent(ZombiesName) is Behaviour zombies && zombies.enabled)
            {
                zombies.enabled = false;
                Debug.Log("[Firing range] the zombies are switched off here.");
            }
        }

        private void Update()
        {
            if (_targets == null)
            {
                SwitchZombiesOff();
            }

            var runs = NetServices.Session != null && NetServices.Session.ServerState == NetConnectionState.Started;
            if (runs && _targets == null && NetServices.HitValidation != null && NetServices.Damage != null)
            {
                Install(); // a frame after the server started: the game has set up its own by then
            }
            else if (!runs && _targets != null)
            {
                Stop();
            }

            var root = NetServices.LocalPlayer;
            if (root != _playerRoot)
            {
                _playerRoot = root;
                _player = root != null ? root.GetComponent<IPlayerMotorView>() : null;
            }

            if (_targets != null && root != null && _player != null)
            {
                _ammo.Update(root.GetComponent<IInventoryPlayer>() as Component, _player, Time.unscaledTime);
            }
        }

        private void LateUpdate() => _lane.Show(_targets, Time.deltaTime);

        private void Install()
        {
            _rules = NetServices.Damage.Rules;
            var quiet = _rules;
            quiet.KillFeedMode = KillFeedMode.Off; // the feed knows players only, and the panel says more
            NetServices.Damage.Configure(quiet);
            _armors = ArmorsOf(ItemContent.Active, _rules);
            _targets = new FiringRangeTargets(NetServices.HitValidation, NetServices.Damage, _log, FiringRangeLane.Feet(), 180f, Shooter);
            _targets.Armor = _armors[_armor];
            _targets.Install();
            Debug.Log($"[Firing range] {_targets.Count} targets stand, up to {FiringRangeLane.MetresOf(_targets.Count - 1):0} m away.");
        }

        private void Stop()
        {
            if (_targets == null)
            {
                return;
            }

            _targets.Remove();
            _targets = null;
            NetServices.Damage?.Configure(_rules);
        }

        /// <summary>
        /// Off; what the game's own vest and helmet stop; and the strongest of the armours that the combat rules want weapons
        /// to be judged against (there is no such item yet).
        /// </summary>
        public static RangeArmor[] ArmorsOf(ItemContent content, in CombatRulesSettings rules)
        {
            var tiers = rules.ArmorPreviewTiersPermille;
            var heavy = 0;
            foreach (var tier in tiers ?? new int[0])
            {
                heavy = Mathf.Max(heavy, tier);
            }

            int body = 0, head = 0;
            for (var i = 0; content != null && i < content.Catalog.Count; i++)
            {
                var item = content.Catalog[i];
                if (item == null || item.ArmorPermille <= 0)
                {
                    continue;
                }

                if ((item.EquipSlots & EquipSlotFlags.Armor) != 0)
                {
                    body = body == 0 ? item.ArmorPermille : Mathf.Min(body, item.ArmorPermille);
                }
                else if ((item.EquipSlots & EquipSlotFlags.Helmet) != 0)
                {
                    head = head == 0 ? item.ArmorPermille : Mathf.Min(head, item.ArmorPermille);
                }
            }

            var armors = new List<RangeArmor> { new RangeArmor("none", 0, 0) };
            if (body > 0)
            {
                armors.Add(new RangeArmor("light vest", body, head));
            }

            if (heavy > body)
            {
                armors.Add(new RangeArmor("heavy (a test value)", heavy, heavy));
            }

            return armors.ToArray();
        }

        public void NextArmor()
        {
            if (_targets != null)
            {
                _armor = (_armor + 1) % _armors.Length;
                _targets.Armor = _armors[_armor];
            }
        }

        /// <summary>
        /// The host's shot is checked in the tick it left the weapon, so the state still is that of the shot; the spray index
        /// counts it already.
        /// </summary>
        private RangeShooter? Shooter()
        {
            if (_player == null || _playerRoot == null)
            {
                return null;
            }

            var state = _player.State;
            var loadout = _player.Loadout;
            if (!state.Armed || !loadout.Has(state.Weapon.Slot))
            {
                return null;
            }

            var held = loadout.Get(state.Weapon.Slot);
            return new RangeShooter
            {
                WeaponIndex = held.WeaponIndex, Settings = held.Settings, Mode = state.Weapon.Mode, Aiming = state.Aiming,
                SprayIndex = Mathf.Max(0, state.Weapon.SprayIndex - 1),
            };
        }

        public static string WeaponName(int index) => WeaponCatalog.Active != null ? WeaponCatalog.Active.DisplayNameAt(index) : null;
    }
}
