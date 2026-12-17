#if !UNITY_WEBGL || UNITY_EDITOR // no bots in a browser
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet.SafeZone
{
    /// <summary>
    /// A bot for tests of the stash (<c>-botStash</c>): it goes to the chest, puts things in and takes them out at random, walks
    /// off with the stash open or a weapon on its way, picks up what lies outside the zone, and comes back. After the given
    /// seconds it stays at the open chest, touches nothing more, and writes down every item it sees ("[Bot] has"), to compare
    /// with the database. It knows only what a client knows and never fires.
    /// </summary>
    public sealed class BotStasher : IBotErrand
    {
        private readonly ClientInventory _inventory;
        private readonly Vector3 _chest;
        private readonly Vector3 _front;
        private readonly MapZone _zone;
        private readonly System.Random _random;
        private readonly Dictionary<InventoryReply, int> _answers = new Dictionary<InventoryReply, int>();
        private readonly float _restsAt;
        private Vector3 _goal;
        private bool _toChest = true;
        private float _until;
        private float _next;
        private float _report;
        private Vector3 _last;
        private float _stuckSince;
        private float _sideUntil;

        private BotStasher(ClientInventory inventory, StashChest chest, MapZone zone, float seconds, int seed)
        {
            _inventory = inventory;
            _chest = chest.Place;
            _front = chest.transform.position + chest.transform.forward * 1.3f;
            _zone = zone;
            _random = new System.Random(seed);
            _restsAt = seconds > 0f ? Time.time + seconds : float.PositiveInfinity;
            _goal = _front;
            inventory.Answered += (_, reply, _) => _answers[reply] = _answers.TryGetValue(reply, out var n) ? n + 1 : 1;
        }

        /// <summary>Null when this map has no chest in a safe zone. 0 seconds = it goes on for ever.</summary>
        public static BotStasher Create(ClientInventory inventory, float seconds, int seed)
        {
            foreach (var chest in Object.FindObjectsByType<StashChest>(FindObjectsSortMode.None))
            {
                foreach (var zone in MapInfo.Active != null ? MapInfo.Active.Zones : System.Array.Empty<MapZone>())
                {
                    if (zone.IsSafe && zone.Contains(chest.Place))
                    {
                        return new BotStasher(inventory, chest, zone, seconds, seed);
                    }
                }
            }

            return null;
        }

        public bool MayLoot => !_toChest && Time.time < _until;

        public PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye)
        {
            var now = Time.time;
            input.Move = Vector2.zero;
            input.Buttons = PlayerButtons.None;
            input.RequestedPosture = Posture.Stand;
            Report(now);
            if (!_toChest)
            {
                if (now > _until || now > _restsAt)
                {
                    (_toChest, _goal) = (true, _front);
                }

                if (_inventory.IsStashOpen && now < _restsAt)
                {
                    Shuffle(now); // on the way out: the server has to say when it is over
                }
            }
            else if (InventoryReach.InReach(feet, eye, _chest, InventoryReach.ClientMetres))
            {
                AtTheChest(now);
                return input;
            }

            return Walk(input, feet, now);
        }

        private void AtTheChest(float now)
        {
            if (!_inventory.IsStashOpen)
            {
                if (now >= _next)
                {
                    var chest = _inventory.Ground.Values.FirstOrDefault(g => g.Kind == GroundKind.Stash && (g.Position - _chest).sqrMagnitude < 1f);
                    _inventory.Request(InventoryRequestKind.Open, chest.Handle);
                    _next = now + 0.6f;
                }

                return;
            }

            if (now > _restsAt)
            {
                return;
            }

            Shuffle(now);
            if (_random.Next(300) == 0) // about ten seconds
            {
                if (_random.Next(3) == 0)
                {
                    _inventory.Request(InventoryRequestKind.Close, _inventory.OpenHandle);
                }

                var angle = (float)(_random.NextDouble() * 2d * Mathf.PI);
                var metres = _zone.Radius + 4f + _random.Next(12);
                _goal = _zone.Centre + new Vector3(Mathf.Sin(angle) * metres, 0f, Mathf.Cos(angle) * metres);
                (_toChest, _until) = (false, now + 15f + _random.Next(15));
            }
        }

        private void Shuffle(float now)
        {
            if (now < _next)
            {
                return;
            }

            _next = now + 0.15f + (float)_random.NextDouble() * 0.3f;
            var stored = _inventory.OpenItems.Where(i => !i.IsEmpty).ToList();
            var worn = _inventory.Equipment.Where(i => !i.IsEmpty).ToList();
            var packed = _inventory.Backpack.Where(i => !i.IsEmpty).ToList();
            var from = _random.Next(5) switch { 0 => worn, 1 => packed, 2 => packed, _ => stored };
            if (from.Count == 0)
            {
                return;
            }

            var item = from[_random.Next(from.Count)];
            var amount = item.Quantity > 1 && _random.Next(2) == 0 ? _random.Next(1, item.Quantity) : 0;
            switch (_random.Next(from == stored ? 3 : 4))
            {
                case 0 when from == stored:
                    _inventory.Request(InventoryRequestKind.Pickup, item.Handle, amount);
                    break;
                case 1:
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, amount, InventoryPlace.Backpack, _random.Next(8));
                    break;
                case 2 when from == stored:
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, amount, InventoryPlace.Open, _random.Next(12));
                    break;
                default:
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, amount, InventoryPlace.Open,
                        _random.Next(3) == 0 ? InventoryRequest.AnySlot : _random.Next(12));
                    break;
            }
        }

        private PlayerInput Walk(PlayerInput input, Vector3 feet, float now)
        {
            var to = _goal - feet;
            if (to.x * to.x + to.z * to.z < 0.1f)
            {
                return input;
            }

            input.Yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            input.Move = Vector2.up;
            if ((feet - _last).sqrMagnitude > 0.25f)
            {
                (_last, _stuckSince) = (feet, now);
            }
            else if (now - _stuckSince > 1.5f)
            {
                (_sideUntil, _stuckSince) = (now + 0.7f, now);
            }

            if (now < _sideUntil)
            {
                input.Yaw += 70f;
                input.Buttons = PlayerButtons.Jump;
            }

            return input;
        }

        private void Report(float now)
        {
            if (now < _report)
            {
                return;
            }

            _report = now + 10f;
            Debug.Log($"[Bot] stash: {(_inventory.IsStashOpen ? $"open with {_inventory.OpenItems.Count(i => !i.IsEmpty)} things" : "closed")}, answers " +
                      string.Join(", ", _answers.Select(a => $"{a.Key} {a.Value}")));
            if (now > _restsAt && _inventory.IsStashOpen && _inventory.Pending == 0)
            {
                Debug.Log($"[Bot] has{List("equipment", _inventory.Equipment)}{List("backpack", _inventory.Backpack)}{List("stash", _inventory.OpenItems)}");
            }
        }

        // " stash/3:ammo.9mm*60 d0 l0;" for every item.
        private static string List(string place, IReadOnlyList<ItemView> items)
        {
            var text = new System.Text.StringBuilder();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (!item.IsEmpty)
                {
                    text.Append($" {place}/{i}:{ItemContent.Active.Catalog[item.Item].Id}*{item.Quantity} d{item.Durability} l{item.LoadedRounds};");
                }
            }

            return text.ToString();
        }
    }
}
#endif
