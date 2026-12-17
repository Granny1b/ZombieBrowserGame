using System;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Where gameplay, UI and tools find the running netcode services without referencing the netcode library.
    /// The adapter registers itself when the NetworkManager wakes up; values are null before that (and offline).
    /// </summary>
    public static class NetServices
    {
        public static INetworkSession Session { get; private set; }
        public static INetworkClock Clock { get; private set; }
        public static INetStats Stats { get; private set; }

        /// <summary>How this process was started (command line / environment). Never null after the bootstrap ran.</summary>
        public static LaunchOptions Launch { get; set; }

        /// <summary>The local player's root transform while it is spawned, else null.</summary>
        public static Transform LocalPlayer { get; set; }

        /// <summary>The client's way into the game, or null before the bootstrap ran.</summary>
        public static ClientJoin Join { get; set; }

        /// <summary>Automatic client reconnect state (for status displays), or null before the bootstrap ran.</summary>
        public static ReconnectBackoff Reconnect { get; set; }

        /// <summary>The server-only implementation of <see cref="HitValidation"/>, found by name.</summary>
        public const string HitValidationTypeName = "Game.Net.Server.HitValidationService, Game.Net.Server";

        /// <summary>The server-only implementation of <see cref="Damage"/>, found by name (ADR 005 W9, W13).</summary>
        public const string DamageTypeName = "Game.Net.Server.DamageService, Game.Net.Server";

        private static IHitValidationService _hitValidation;
        private static bool _hitValidationResolved;
        private static Combat.IDamageService _damage;
        private static bool _damageResolved;

        /// <summary>
        /// Server-side hit validation from the server-only <c>Game.Net.Server</c> assembly (dedicated server build and
        /// editor); null in client builds, which do not contain that assembly. Nothing may reference that assembly
        /// (client builds would break), and Unity does not run <c>[RuntimeInitializeOnLoadMethod]</c> in an
        /// unreferenced assembly of a player build, so it is created by type name on first use.
        /// </summary>
        public static IHitValidationService HitValidation
        {
            get
            {
                if (!_hitValidationResolved)
                {
                    _hitValidationResolved = true;
                    var type = Type.GetType(HitValidationTypeName, throwOnError: false);
                    _hitValidation = type != null ? (IHitValidationService)Activator.CreateInstance(type) : null;
                    if (_hitValidation != null && _hitValidation.ResultSink == null)
                    {
                        _hitValidation.ResultSink = Damage; // every hit goes to the damage service (ADR 005 W7)
                    }
                }

                return _hitValidation;
            }
            set
            {
                _hitValidation = value;
                _hitValidationResolved = true;
            }
        }

        /// <summary>
        /// Server-side health and damage (ADR 005 W9, W10) from the server-only <c>Game.Net.Server</c> assembly, created
        /// by type name like <see cref="HitValidation"/> (which hands it every hit); null in client builds.
        /// </summary>
        public static Combat.IDamageService Damage
        {
            get
            {
                if (!_damageResolved)
                {
                    _damageResolved = true;
                    var type = Type.GetType(DamageTypeName, throwOnError: false);
                    _damage = type != null ? (Combat.IDamageService)Activator.CreateInstance(type) : null;
                }

                return _damage;
            }
            set
            {
                _damage = value;
                _damageResolved = true;
            }
        }

        public static void Register(INetworkSession session, INetworkClock clock, INetStats stats)
        {
            Session = session;
            Clock = clock;
            Stats = stats;
        }

        /// <summary>Clears the services if <paramref name="session"/> is the registered one.</summary>
        public static void Unregister(INetworkSession session)
        {
            if (Session != session)
            {
                return;
            }

            Session = null;
            Clock = null;
            Stats = null;
            LocalPlayer = null;
        }

        // Statics survive play-mode restarts when domain reload is off: start every session clean.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Session = null;
            Clock = null;
            Stats = null;
            Launch = null;
            LocalPlayer = null;
            Reconnect = null;
            _hitValidation = null; // resolved again (fresh history) on first use
            _hitValidationResolved = false;
            _damage = null;
            _damageResolved = false;
        }
    }
}
