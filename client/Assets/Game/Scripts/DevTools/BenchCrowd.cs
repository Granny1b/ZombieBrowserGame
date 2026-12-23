using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Net;
using Game.Player;
using Game.Zombies;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools
{
    /// <summary>
    /// The benchmark's zombies: always the same ones, on the same walk, without a server. It speaks to the game's own crowd
    /// and views in the server's messages, so what is measured is what a player's browser does with them.
    /// </summary>
    public sealed class BenchCrowd : IDisposable
    {
        private const float WalkRadius = 2f;
        private const float WalkSpeed = 1.1f; // m/s
        private const float Nearest = 4f;
        private const float Farthest = 55f;

        /// <summary>Half the angle in which three of four stand; the fourth is anywhere, like in the game.</summary>
        private const float InView = 38f;

        private readonly ZombieCrowd _crowd = new ZombieCrowd();
        private readonly ZombieViews _views;
        private readonly ZombieMessage _message = new ZombieMessage();
        private readonly List<Vector3> _centres = new List<Vector3>();
        private readonly List<GameObject> _players = new List<GameObject>();
        private ZombieKey[] _keys;
        private float _time;
        private uint _tick;

        public BenchCrowd(ZombieCatalog catalog, Vector3 eye, float yaw, int zombies, int players, Func<Vector3, Vector3?> ground)
        {
            catalog.RegisterHitShapes();
            _views = new ZombieViews(catalog);
            var types = OrdinaryTypes(catalog);
            _crowd.Listener = _views;
            _centres.AddRange(Places(eye, yaw, zombies, ground));
            _keys = new ZombieKey[_centres.Count];
            _message.Tick = _tick = 1;
            for (var i = 0; i < _centres.Count; i++)
            {
                _keys[i] = KeyAt(i, 1);
                _message.Enters.Add(new ZombieEnter
                {
                    Index = i, Definition = (byte)Type(i, types), Outfit = ZombieAnatomy.Preset((ZombieStyle)(i % ZombieAnatomy.Styles)),
                    Loss = Loss(i), Dead = i % 20 == 19, From = _keys[i], To = _keys[i],
                });
            }

            _crowd.Apply(_message);
            for (var i = 0; i < players; i++)
            {
                AddPlayer(eye, yaw, i, ground);
            }
        }

        public int Zombies => _centres.Count;

        /// <summary>
        /// The types that zones spawn by themselves. A mission's guards are left out: with every new one the crowd would be
        /// another one, and two builds could not be compared.
        /// </summary>
        public static int[] OrdinaryTypes(ZombieCatalog catalog) =>
            Enumerable.Range(0, catalog.Definitions.Length).Where(i => catalog.Definitions[i].SpawnWeight > 0).ToArray();

        /// <summary>Four of five are the ordinary kind, the others soldiers in turn.</summary>
        private static int Type(int i, int[] types) => i % 5 == 4 && types.Length > 1 ? types[1 + i / 5 % (types.Length - 1)] : types[0];

        /// <summary>One of six was shot before: an arm, a leg or a hand is gone.</summary>
        private static LimbLoss Loss(int i) => i % 6 != 5 ? LimbLoss.None
            : ZombieAnatomy.Normalize(i / 6 % 3 == 0 ? LimbLoss.ForearmL : i / 6 % 3 == 1 ? LimbLoss.ShinR : LimbLoss.HandR);

        /// <summary>
        /// Where they stand: the first 40 of 80 are the same 40. Near ones are as frequent as in a horde that comes at the player.
        /// </summary>
        public static List<Vector3> Places(Vector3 eye, float yaw, int count, Func<Vector3, Vector3?> ground)
        {
            var places = new List<Vector3>(count);
            for (var i = 0; places.Count < count && i < count * 8 + 64; i++)
            {
                var across = Mathf.Repeat((i + 1) * 0.618034f, 1f) * 2f - 1f;
                var away = Mathf.Repeat((i + 1) * 0.754878f, 1f);
                var angle = yaw + across * (i % 4 == 3 ? 180f : InView);
                var at = eye + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * Mathf.Lerp(Nearest, Farthest, away * away);
                var feet = ground(at);
                if (feet.HasValue)
                {
                    places.Add(feet.Value);
                }
            }

            return places;
        }

        /// <summary>Each walks its own small circle, one of five stands still.</summary>
        private ZombieKey KeyAt(int i, uint tick)
        {
            var still = i % 5 == 0 || i % 20 == 19;
            var turn = still ? 0f : tick * WalkSpeed / (NetworkTimings.ServerTickRate * WalkRadius) * (i % 2 == 0 ? 1f : -1f);
            var angle = i * 2.4f + turn;
            var forward = still ? angle : angle + (i % 2 == 0 ? Mathf.PI / 2f : -Mathf.PI / 2f);
            return new ZombieKey
            {
                Tick = tick, Feet = PoseQuantization.ToGrid(_centres[i] + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * WalkRadius),
                Yaw = ZombieKey.PackYaw(forward * Mathf.Rad2Deg), Flags = still ? ZombieKeyFlags.None : ZombieKeyFlags.Moving,
            };
        }

        /// <summary>One frame, after everything else has moved.</summary>
        public void Step(float seconds)
        {
            _time += seconds;
            var now = 1u + (uint)(_time * NetworkTimings.ServerTickRate);
            while (_tick < now)
            {
                _tick++;
                Tick();
            }

            var alpha = Mathf.Clamp01(_time * NetworkTimings.ServerTickRate + 1f - now);
            _crowd.Advance(new ViewTime(now, Mathf.Min(alpha, 0.999f)));
            _views.Update(_crowd);
        }

        private void Tick()
        {
            _message.Clear();
            _message.Tick = _tick;
            for (var i = (int)(_tick % ZombieKey.NearTicks); i < _keys.Length; i += ZombieKey.NearTicks)
            {
                var next = KeyAt(i, _tick + ZombieKey.NearTicks);
                if (!next.SameAs(_keys[i]))
                {
                    _message.Moves.Add(new ZombieMove { Index = i, Step = next.Feet - _keys[i].Feet, Yaw = next.Yaw, Flags = next.Flags });
                    _keys[i] = next;
                }
            }

            if (_keys.Length > 0)
            {
                // Somebody attacks twice a second, somebody is hit three times a second.
                var some = (int)(_tick * 7 % (uint)_keys.Length);
                if (_tick % 15 == 0 && some % 20 != 19)
                {
                    _message.Events.Add(new ZombieEvent { Index = some, Kind = ZombieEventKind.Attack, Data = (byte)(_tick / 15 % 8), Tick = _tick });
                }

                if (_tick % 10 == 5)
                {
                    _message.Events.Add(new ZombieEvent { Index = some, Kind = ZombieEventKind.Hit, Part = ZombiePart.Torso, Direction = (byte)_tick, Tick = _tick });
                }
            }

            _crowd.Apply(_message);
        }

        private void AddPlayer(Vector3 eye, float yaw, int i, Func<Vector3, Vector3?> ground)
        {
            var at = eye + Quaternion.Euler(0f, yaw + (i % 7 - 3) * 9f, 0f) * Vector3.forward * (5f + i * 0.7f);
            var body = new GameObject($"Bench player {i}") { layer = GameLayers.Player };
            body.transform.SetPositionAndRotation(ground(at) ?? at, Quaternion.Euler(0f, yaw + 180f, 0f));
            body.AddComponent<CharacterVisual>().EnsureBuilt();
            _players.Add(body);
        }

        public void Dispose()
        {
            _crowd.Clear();
            _views.Clear();
            _views.Dispose();
            foreach (var player in _players)
            {
                Object.Destroy(player);
            }
        }
    }
}
