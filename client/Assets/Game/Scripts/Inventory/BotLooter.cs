using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// What a bot knows of its own needs (ADR 023 S9), as the server last told it. The survival feature's client side sets
    /// <see cref="BotLooter.Needs"/>; this assembly does not see that feature.
    /// </summary>
    public interface IBotNeeds
    {
        /// <summary>The server has told it something since the connection began.</summary>
        bool IsKnown { get; }

        bool IsBleeding { get; }

        /// <summary>A timed use runs: firing, reloading or switching would cancel it.</summary>
        bool IsUsing { get; }

        /// <summary>Per mille, 0 to 1000.</summary>
        int FoodPermille { get; }

        int WaterPermille { get; }
    }

    /// <summary>
    /// What a bot does with items (ADR 007 V5): walks to things nearby, picks them up, empties bodies and crates, and now
    /// and then drops, splits, moves, swaps, equips or uses something, so every request runs while it also fights. It knows
    /// only what a client knows. With <see cref="Needs"/> it also looks after itself (ADR 023 S9): a bandage when bleeding,
    /// a medkit below 50 HP, food below 30 % and a drink below 30 %, the first fitting stack in the backpack. What parts it
    /// finds it puts on its weapons and takes off again (ADR 034).
    /// </summary>
    public sealed class BotLooter
    {
        private const float SearchMetres = 25f;
        private const float WalkSeconds = 9f;
        private const float IgnoreSeconds = 40f;

        // ADR 023 S9: when a bot treats itself. Bot behaviour only, not game rules.
        private const float TreatSeconds = 1f;
        private const int HealBelowCentiHp = 5000;
        private const int EatBelowPermille = 300;
        private const int DrinkBelowPermille = 300;

        // ADR 023 Q1: firing, reloading or switching cancel a use, also with inputs that were already on their way. So a bot
        // lets go of the trigger a moment before it asks, and holds it until the server said no, or its status showed the
        // use (from then on IBotNeeds.IsUsing holds it), or no word came for a while.
        private const float HoldBeforeUseSeconds = 0.3f;
        private const float UseAnswerSeconds = 2f;

        // A reload or a weapon switch that already runs would cancel the use at once: the bot waits for it, at most this long.
        private const float WeaponBusyMaxSeconds = 6f;

        private enum Want : byte
        {
            StopBleeding,
            Heal,
            Food,
            Water,
        }

        /// <summary>Null = the bot does not look after its needs (no survival feature, or not a bot).</summary>
        public static IBotNeeds Needs { get; set; }

        /// <summary>Uses this bot process asked for, by reason (kept across respawns, like the other bot counters).</summary>
        public static int UsesForBleeding { get; private set; }

        public static int UsesForHealth { get; private set; }
        public static int UsesForFood { get; private set; }
        public static int UsesForWater { get; private set; }

        /// <summary>
        /// A use is running, asked for, or about to be: firing, reloading or switching would cancel it (ADR 023 Q1). The
        /// bot's fighting holds back while this is true.
        /// </summary>
        public static bool HoldsFire => Needs != null && (Needs.IsUsing || _holdForUse);

        /// <summary>
        /// The weapon in the hands reloads or switches (set by the bot's aim every tick before <see cref="Plan"/>): a use asked
        /// for now would be cancelled at once (ADR 023 Q1), so the bot waits with its request until it is done.
        /// </summary>
        public static bool WeaponBusy { get; set; }

        /// <summary>Parts this bot process put on weapons and took off, and how often the server said no (ADR 034).</summary>
        public static int PartsFitted { get; private set; }

        public static int PartsTakenOff { get; private set; }
        public static int PartsRefused { get; private set; }

        /// <summary>Uses the server refused.</summary>
        public static int UsesRefused { get; private set; }

        /// <summary>Uses asked for that no status showed as running within <see cref="UseAnswerSeconds"/>.</summary>
        public static int UsesUnanswered { get; private set; }

        // Held for a use asked for, or about to be: from the decision until the answer (one bot looter per process).
        private static bool _holdForUse;
        private static float _useAskedAt = -1f; // < 0: not asked yet
        private static uint _useHandle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Needs = null;
            WeaponBusy = false;
            UsesForBleeding = UsesForHealth = UsesForFood = UsesForWater = 0;
            UsesRefused = UsesUnanswered = 0;
            PartsFitted = PartsTakenOff = PartsRefused = 0;
            StopHolding();
        }

        private static void StopHolding()
        {
            _holdForUse = false;
            _useAskedAt = -1f;
            _useHandle = 0u;
        }

        private readonly ClientInventory _inventory;
        private readonly ItemContent _content;
        private readonly System.Random _random;
        private readonly ContainerLooter _containers;
        private readonly Dictionary<uint, float> _ignored = new Dictionary<uint, float>();
        private uint _target;
        private float _giveUp;
        private float _nextSearch;
        private float _nextChore;
        private float _nextPart;
        private float _nextTreat;
        private Want _wanted;
        private float _askAt = -1f; // < 0: nothing waits to be asked for
        private float _lastPlan; // the time of the last Plan, for answers that come between them

        /// <summary>False in tests that watch the treating alone: no random chores (a chore can be a use too).</summary>
        internal bool DoesChores { get; set; } = true;

        /// <summary>It is for these items and weapon numbers only.</summary>
        public ItemContent Content => _content;

        public BotLooter(ClientInventory inventory, ItemContent content, int seed)
        {
            _inventory = inventory;
            _content = content;
            _random = new System.Random(unchecked(seed * 421 + 11));
            _containers = new ContainerLooter(inventory);
            _inventory.Answered += OnAnswered;
            StopHolding(); // a new looter: nothing of an old one is asked for
        }

        /// <summary>Turns the walk towards something to pick up, and sends this tick's request. Once per tick.</summary>
        public PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye, int slotInHands, float now)
        {
            _lastPlan = now;
            WatchUse(now);
            Treat(now);
            if (!HoldsFire && DoesChores)
            {
                Chore(slotInHands, now); // a chore could drop or move what is being used
                ChangeParts(now);
            }

            if (_containers.Handle != 0u)
            {
                _containers.Update(now);
                return Stand(input);
            }

            if (_target == 0u)
            {
                if (now >= _nextSearch)
                {
                    _nextSearch = now + 0.5f;
                    Search(feet, now);
                }

                return input;
            }

            if (!_inventory.Ground.TryGetValue(_target, out var thing) || now > _giveUp)
            {
                Ignore(_target, now);
                return input;
            }

            if (InventoryReach.InReach(feet, eye, thing.Position, InventoryReach.ClientMetres * 0.8f))
            {
                if (thing.Kind == GroundKind.Item)
                {
                    _inventory.Request(InventoryRequestKind.Pickup, thing.Handle);
                }
                else
                {
                    _containers.Start(thing.Handle, now);
                }

                Ignore(_target, now); // taken, or it does not fit
                return input;
            }

            var to = thing.Position - feet;
            input.Yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            input.Move = Vector2.up;
            input.Buttons &= ~PlayerButtons.Jump;
            input.RequestedPosture = Posture.Stand;
            return input;
        }

        private static PlayerInput Stand(PlayerInput input)
        {
            input.Move = Vector2.zero;
            input.Buttons &= ~(PlayerButtons.Jump | PlayerButtons.Sprint);
            return input;
        }

        private void Search(Vector3 feet, float now)
        {
            var best = SearchMetres * SearchMetres;
            foreach (var thing in _inventory.Ground.Values)
            {
                var distance = (thing.Position - feet).sqrMagnitude;
                if (distance < best && thing.Kind != GroundKind.Stash && (!_ignored.TryGetValue(thing.Handle, out var until) || until < now))
                {
                    best = distance;
                    _target = thing.Handle;
                }
            }

            _giveUp = now + WalkSeconds;
        }

        private void Ignore(uint handle, float now)
        {
            if (_ignored.Count > 500)
            {
                _ignored.Clear();
            }

            _ignored[handle] = now + IgnoreSeconds;
            _target = 0u;
        }

        // ADR 023 S9: bleeding first, then health, food and water; one request, then wait for the server's word.
        private void Treat(float now)
        {
            var needs = Needs;
            if (needs == null || !needs.IsKnown)
            {
                return;
            }

            if (_askAt >= 0f)
            {
                if (now >= _askAt && WeaponBusy && now < _askAt + WeaponBusyMaxSeconds)
                {
                    return; // a reload or switch still runs: it would cancel the use
                }

                if (now >= _askAt + WeaponBusyMaxSeconds)
                {
                    _askAt = -1f; // the weapon stayed busy: fight on, and try again a moment later
                    StopHolding();
                    _nextTreat = now + TreatSeconds;
                }
                else if (now >= _askAt)
                {
                    Ask(now); // the trigger has been let go long enough for what was on its way
                }

                return;
            }

            if (now < _nextTreat || _holdForUse)
            {
                return;
            }

            _nextTreat = now + TreatSeconds;
            var health = ClientCombatEvents.LocalHealthCentiHp;
            if (needs.IsUsing || health <= 0)
            {
                return;
            }

            if (needs.IsBleeding && Has(Want.StopBleeding))
            {
                HoldThenAsk(Want.StopBleeding, now);
            }
            else if (health < HealBelowCentiHp && Has(Want.Heal))
            {
                HoldThenAsk(Want.Heal, now);
            }
            else if (needs.FoodPermille < EatBelowPermille && Has(Want.Food))
            {
                HoldThenAsk(Want.Food, now);
            }
            else if (needs.WaterPermille < DrinkBelowPermille && Has(Want.Water))
            {
                HoldThenAsk(Want.Water, now);
            }
        }

        private bool Has(Want want) => !Best(want).IsEmpty;

        private void HoldThenAsk(Want want, float now)
        {
            _wanted = want;
            _askAt = now + HoldBeforeUseSeconds;
            _holdForUse = true;
        }

        private void Ask(float now)
        {
            _askAt = -1f;
            var best = Best(_wanted);
            if (best.IsEmpty || !AskUse(best.Handle, now))
            {
                StopHolding(); // it went meanwhile, or nothing could be sent
                return;
            }

            switch (_wanted)
            {
                case Want.StopBleeding:
                    UsesForBleeding++;
                    break;
                case Want.Heal:
                    UsesForHealth++;
                    break;
                case Want.Food:
                    UsesForFood++;
                    break;
                default:
                    UsesForWater++;
                    break;
            }
        }

        /// <summary>Sends Use and holds the fire until the server's word (an instant use answers Done and lets go).</summary>
        private bool AskUse(uint handle, float now)
        {
            if (!_inventory.Request(InventoryRequestKind.Use, handle))
            {
                return false;
            }

            _holdForUse = true;
            _useAskedAt = now;
            _useHandle = handle;
            return true;
        }

        // Once the status shows the use, IBotNeeds.IsUsing holds the fire until it ends; until then, at most a while.
        private void WatchUse(float now)
        {
            if (!_holdForUse || _useAskedAt < 0f)
            {
                return; // nothing asked yet: Treat asks when the moment comes
            }

            var needs = Needs;
            if (needs == null || needs.IsUsing)
            {
                StopHolding();
            }
            else if (now - _useAskedAt > UseAnswerSeconds || now < _useAskedAt)
            {
                UsesUnanswered++;
                StopHolding();
                _nextTreat = Mathf.Max(_nextTreat, now + TreatSeconds); // fight a moment before it asks again
            }
        }

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
        {
            if (request.Kind == InventoryRequestKind.Fit || request.Kind == InventoryRequestKind.Unfit)
            {
                var done = reply == InventoryReply.Done;
                PartsRefused += done ? 0 : 1;
                PartsFitted += done && request.Kind == InventoryRequestKind.Fit ? 1 : 0;
                PartsTakenOff += done && request.Kind == InventoryRequestKind.Unfit ? 1 : 0;
                return;
            }

            if (request.Kind != InventoryRequestKind.Use || request.Handle != _useHandle || _useAskedAt < 0f ||
                reply == InventoryReply.UseStarted)
            {
                return; // started: the status shows it next
            }

            if (reply != InventoryReply.Done)
            {
                UsesRefused++;
                _nextTreat = Mathf.Max(_nextTreat, _lastPlan + TreatSeconds); // fight a moment before it asks again
            }

            StopHolding(); // refused, or used up at once
        }

        /// <summary>
        /// The backpack's best stack for it: to stop bleeding the one that heals least (a bandage before a medkit), to heal
        /// the one that heals most, else the first that gives food or water. By the items' effects, never by their ids.
        /// </summary>
        private ItemView Best(Want want)
        {
            var best = default(ItemView);
            var bestScore = int.MinValue;
            var backpack = _inventory.Backpack;
            for (var i = 0; i < backpack.Count; i++)
            {
                var item = backpack[i];
                if (item.IsEmpty || !_content.Catalog.IsItem(item.Item))
                {
                    continue;
                }

                var settings = _content.Catalog[item.Item];
                if (!settings.Usable || settings.UseTicks <= 0)
                {
                    continue;
                }

                var score = want switch
                {
                    Want.StopBleeding => settings.StopsBleeding ? -settings.HealCentiHp : int.MinValue,
                    Want.Heal => settings.HealCentiHp > 0 ? settings.HealCentiHp : int.MinValue,
                    Want.Food => settings.FoodPermille > 0 ? 0 : int.MinValue,
                    _ => settings.WaterPermille > 0 ? 0 : int.MinValue,
                };
                if (score > bestScore)
                {
                    bestScore = score;
                    best = item;
                }
            }

            return best;
        }

        // Every few seconds one thing a player would do in the inventory screen.
        private void Chore(int slotInHands, float now)
        {
            if (now < _nextChore)
            {
                return;
            }

            _nextChore = now + 2f + (float)_random.NextDouble() * 4f;
            var backpack = _inventory.Backpack;
            var slot = backpack.Count > 0 ? _random.Next(backpack.Count) : 0;
            var item = backpack.Count > 0 ? backpack[slot] : default;
            switch (_random.Next(9))
            {
                case 0: // the weapon in the hands goes: the hardest case for the prediction
                    if (slotInHands != (int)EquipSlot.Melee)
                    {
                        Drop(_inventory.Equipment[slotInHands], 0, now);
                    }

                    break;
                case 1:
                    Drop(item, item.Quantity > 1 ? _random.Next(1, item.Quantity + 1) : 0, now);
                    break;
                case 2:
                    if (item.Quantity > 1)
                    {
                        _inventory.Request(InventoryRequestKind.Split, item.Handle, _random.Next(1, item.Quantity));
                    }

                    break;
                case 3:
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Backpack, _random.Next(_content.Carry.BaseSlots));
                    break;
                case 4: // swap the long guns
                    var gun = _inventory.Equipment[_random.Next(2)];
                    _inventory.Request(InventoryRequestKind.Move, gun.Handle, 0, InventoryPlace.Equipment,
                        gun.Handle == _inventory.Equipment[0].Handle ? 1 : 0);
                    break;
                case 5:
                    var worn = _inventory.Equipment[_random.Next(CarryRules.EquipSlotCount)]; // take something off
                    _inventory.Request(InventoryRequestKind.Move, worn.Handle, 0, InventoryPlace.Backpack,
                        _random.Next(2) == 0 ? InventoryRequest.AnySlot : _random.Next(_content.Carry.BaseSlots));
                    break;
                case 6:
                    if (!item.IsEmpty && !WeaponBusy) // a running reload or switch would cancel it at once
                    {
                        AskUse(item.Handle, now); // a bandage or food has a use time: no firing meanwhile either
                    }

                    break;
                default:
                    Equip(now);
                    break;
            }
        }

        // Every few seconds a part goes on a weapon that takes it, or one comes off; mostly on, or there would be few to see.
        private void ChangeParts(float now)
        {
            if (now < _nextPart)
            {
                return;
            }

            _nextPart = now + 1.5f + (float)_random.NextDouble() * 4f;
            var gun = _inventory.Equipment[_random.Next(3)];
            if (gun.IsEmpty || !_content.Catalog.IsItem(gun.Item))
            {
                return;
            }

            if (_random.Next(3) > 0)
            {
                foreach (var item in _inventory.Backpack)
                {
                    if (!item.IsEmpty && _content.Catalog.IsItem(item.Item) && _content.Catalog.PartGoesOn(gun.Item, item.Item))
                    {
                        _inventory.RequestFit(item.Handle, gun.Handle);
                        return;
                    }
                }
            }

            var place = _random.Next(WeaponParts.Places);
            for (var i = 0; i < WeaponParts.Places; i++, place = (place + 1) % WeaponParts.Places)
            {
                if (gun.Parts[place] != 0)
                {
                    _inventory.RequestUnfit(gun.Handle, place);
                    return;
                }
            }
        }

        // Whatever lies in the backpack and has a slot goes on, in exchange for what is there.
        private void Equip(float now)
        {
            foreach (var item in _inventory.Backpack)
            {
                if (item.IsEmpty || !_content.Catalog.IsItem(item.Item))
                {
                    continue;
                }

                if (_content.Catalog[item.Item].EquipSlots != EquipSlotFlags.None)
                {
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Equipment, InventoryRequest.AnySlot);
                    return;
                }
            }
        }

        private void Drop(in ItemView item, int amount, float now)
        {
            if (!item.IsEmpty && _inventory.Request(InventoryRequestKind.Drop, item.Handle, amount) && amount == 0)
            {
                _ignored[item.Handle] = now + IgnoreSeconds / 4f;
            }
        }
    }
}
