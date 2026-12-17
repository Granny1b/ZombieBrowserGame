#if !UNITY_WEBGL || UNITY_EDITOR // no bots in a browser
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet.Trade
{
    /// <summary>
    /// A bot for tests of trading (<c>-botTrade</c>): it waits in a safe zone, asks the nearest player or answers yes, puts
    /// things on the table and takes them back at random, confirms, moves weapons between hands and backpack while it
    /// trades, cancels now and then and sometimes walks off in the middle. After the given seconds it trades no more and
    /// writes down every item it has ("[Bot] has"), to compare with the database. It knows only what a client knows.
    /// </summary>
    public sealed class BotTrader : IBotErrand
    {
        private readonly ClientInventory _inventory;
        private readonly ITradePartners _partners;
        private readonly Vector3 _post;
        private readonly MapZone _zone;
        private readonly System.Random _random;
        private int _wanted = -1;
        private readonly float _restsAt;
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();
        private Vector3 _goal;
        private float _awayUntil;
        private float _next;
        private float _report;
        private uint _number;
        private float _numberSince;
        private Vector3 _last;
        private float _stuckSince;
        private float _sideUntil;

        private BotTrader(ClientInventory inventory, ITradePartners partners, MapZone zone, float seconds, int seed)
        {
            _inventory = inventory;
            _partners = partners;
            _zone = zone;
            _random = new System.Random(seed);
            var angle = (float)(_random.NextDouble() * 2d * Mathf.PI);
            _post = zone.Centre + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * 0.8f;
            _goal = _post;
            _restsAt = seconds > 0f ? Time.time + seconds : float.PositiveInfinity;
            inventory.Answered += (request, reply, _) =>
            {
                if (request.Kind >= InventoryRequestKind.TradeAsk)
                {
                    Count("reply " + reply);
                }
            };
            inventory.TradeEnded += (end, _) => Count("end " + end);
        }

        /// <summary>Null when this map has no safe zone. 0 seconds = it goes on for ever.</summary>
        public static BotTrader Create(ClientInventory inventory, ITradePartners partners, float seconds, int seed)
        {
            foreach (var zone in MapInfo.Active != null ? MapInfo.Active.Zones : System.Array.Empty<MapZone>())
            {
                if (zone.IsSafe)
                {
                    return new BotTrader(inventory, partners, zone, seconds, seed);
                }
            }

            return null;
        }

        public bool MayLoot => false;

        private void Count(string what) => _counts[what] = _counts.TryGetValue(what, out var n) ? n + 1 : 1;

        public PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye)
        {
            var now = Time.time;
            input.Move = Vector2.zero;
            input.Buttons = PlayerButtons.None;
            input.RequestedPosture = Posture.Stand;
            Report(now);
            if (now >= _awayUntil)
            {
                _goal = _post;
            }

            var trade = _inventory.Trade;
            if (trade.Number != _number)
            {
                (_number, _numberSince) = (trade.Number, now);
            }

            if (now >= _next && now < _restsAt && _inventory.Pending == 0)
            {
                _next = now + 0.2f + (float)_random.NextDouble() * 0.5f;
                Act(trade, feet, now);
            }
            else if (now >= _restsAt && trade.IsTrading && now >= _next)
            {
                _next = now + 1f;
                _inventory.RequestTrade(InventoryRequestKind.TradeCancel);
            }

            return Walk(input, feet, now);
        }

        private void Act(TradeView trade, Vector3 feet, float now)
        {
            if (trade.AskedBy >= 0)
            {
                var yes = _random.Next(10) > 0;
                _inventory.RequestTrade(InventoryRequestKind.TradeAnswer, (uint)trade.AskedBy, (int)(yes ? TradeAnswer.Yes : TradeAnswer.No));
                Count(yes ? "said yes" : "said no");
                return;
            }

            if (!trade.IsTrading)
            {
                _wanted = -1;
                if (trade.Asking < 0 && _zone.Contains(feet) && _random.Next(4) == 0 &&
                    _partners.TryFindNearest(feet, 3f, out var other, out _))
                {
                    _inventory.RequestTrade(InventoryRequestKind.TradeAsk, (uint)other);
                    Count("asked");
                }

                return;
            }

            if (trade.Carrying)
            {
                return; // only cancelling would do anything now; that is tried below at random times anyway
            }

            // Every change asks both to confirm again, so a bot first puts what it wants on the table (a present now and
            // then), then mostly confirms, and only sometimes changes its mind.
            if (_wanted < 0)
            {
                _wanted = _random.Next(5) == 0 ? 0 : 1 + _random.Next(3);
            }

            var roll = _random.Next(100);
            var packed = _inventory.Backpack.Where(i => !i.IsEmpty).ToList();
            var free = packed.Where(i => !trade.Mine.Contains(i.Handle)).ToList();
            if (trade.Mine.Count < _wanted && free.Count > 0 && roll < 80)
            {
                _inventory.RequestTrade(InventoryRequestKind.TradeOffer, free[_random.Next(free.Count)].Handle);
            }
            else if (roll < 4)
            {
                if (free.Count > 0 && trade.Mine.Count < TradeRules.MaxOffers)
                {
                    _inventory.RequestTrade(InventoryRequestKind.TradeOffer, free[_random.Next(free.Count)].Handle);
                    Count("changed mind");
                }
            }
            else if (roll < 8)
            {
                if (trade.Mine.Count > 0)
                {
                    _inventory.RequestTrade(InventoryRequestKind.TradeTakeBack, trade.Mine[_random.Next(trade.Mine.Count)]);
                    Count("changed mind");
                }
            }
            else if (roll < 88)
            {
                if (!trade.MineConfirmed && now - _numberSince >= TradeRules.ConfirmDelaySeconds + 0.1f)
                {
                    _inventory.RequestTrade(InventoryRequestKind.TradeConfirm, trade.Number);
                    Count("confirmed");
                }
            }
            else if (roll < 94)
            {
                Shuffle(packed); // a weapon into the hands or out of them, while the trade runs
            }
            else if (roll < 97)
            {
                _inventory.RequestTrade(InventoryRequestKind.TradeCancel);
                Count("cancelled");
            }
            else
            {
                var away = _zone.Centre + (_post - _zone.Centre).normalized * (_zone.Radius + 6f);
                (_goal, _awayUntil) = (away, now + 8f);
                Count("walked off");
            }
        }

        private void Shuffle(List<ItemView> packed)
        {
            var worn = _inventory.Equipment.Where(i => !i.IsEmpty).ToList();
            if (_random.Next(2) == 0 && worn.Count > 0)
            {
                _inventory.Request(InventoryRequestKind.Move, worn[_random.Next(worn.Count)].Handle, 0, InventoryPlace.Backpack, InventoryRequest.AnySlot);
            }
            else if (packed.Count > 0)
            {
                _inventory.Request(InventoryRequestKind.Move, packed[_random.Next(packed.Count)].Handle, 0, InventoryPlace.Equipment, InventoryRequest.AnySlot);
            }

            Count("shuffled");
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
            input.Buttons = PlayerButtons.Walk;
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
            var trade = _inventory.Trade;
            Debug.Log($"[Bot] trade: {(trade.IsTrading ? $"with {trade.Partner}, offer {trade.Number}, mine {trade.Mine.Count}, theirs {trade.Theirs.Count}" : "none")}, " +
                      string.Join(", ", _counts.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}")));
            if (now > _restsAt && !trade.IsTrading && _inventory.Pending == 0)
            {
                Debug.Log($"[Bot] has{List("equipment", _inventory.Equipment)}{List("backpack", _inventory.Backpack)}");
            }
        }

        // " backpack/3:ammo.9mm*60 d0 l0;" for every item.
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
