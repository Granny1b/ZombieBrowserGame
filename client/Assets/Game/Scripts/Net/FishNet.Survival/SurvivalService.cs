#if UNITY_SERVER || UNITY_EDITOR
// Authority: the server decides food, water, bleeding and every use (ADR 023 S1). Compiled out of client builds; the
// editor keeps it for the tests. No FishNet here: FishNetSurvival hands in the bodies and sends what comes out.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Inventory;
using Game.Net.Combat;
using Game.Survival;
using UnityEngine;

namespace Game.Net.FishNet.Survival
{
    /// <summary>One player object this tick, as the netcode adapter sees it.</summary>
    public struct SurvivalBody
    {
        public int EntityId;

        /// <summary>Alive on the server (not dead and waiting for its respawn).</summary>
        public bool Alive;

        /// <summary>Its weapon step fired or started a swing in this tick.</summary>
        public bool Fired;

        /// <summary>Its weapon is reloading or switching now.</summary>
        public bool Reloading;

        public bool Switching;

        /// <summary>Where it stands: where bleeding and hunger come from (the safe zone looks there).</summary>
        public Vector3 Feet;
    }

    /// <summary>The needs a client's character was saved with (<see cref="IInventoryServer.TryGetNeeds"/>).</summary>
    public delegate bool SavedNeedsOfClient(int clientId, out int food, out int water, out bool bleeding);

    /// <summary>To the owner only: its needs as they are now.</summary>
    public delegate void SurvivalStatusSink(int clientId, in SurvivalStatus status);

    /// <summary>
    /// Server: everybody's food, water, bleeding and use in progress (ADR 023 S4 to S7), one entry per <b>character</b>,
    /// never per client or body (a body outlives its client, ADR 014). An entry starts with the character's first body
    /// (as saved, else full), starts again full at a death (D1), and goes one tick after the player directory said the
    /// character is gone, so the inventory's last save still finds it. Each tick (<see cref="Tick"/>) it cancels or
    /// finishes uses, runs the rules, hurts through the damage service with <see cref="ShotKind.Survival"/> hits (so the
    /// safe zone and god mode decide, D12, D15), heals through <see cref="IDamageService.Heal"/>, and tells the owner what
    /// changed, at most twice a second. No allocation per tick once every character has its entry.
    /// </summary>
    public sealed class SurvivalService : IItemUseHandler
    {
        /// <summary>At most twice a second per character (S7).</summary>
        public const int SendEveryTicks = SurvivalSettings.TicksPerSecond / 2;

        private sealed class Entry
        {
            public Guid Character;
            public SurvivalState State;

            /// <summary>The character of the player who started the bleeding; empty for a zombie or nobody.</summary>
            public Guid BleedAttacker;

            public int EntityId = -1;
            public int ClientId = -1;

            // The use in progress: what it does, where it is used up, and by whom it was asked.
            public ItemSettings UseItem;
            public IItemUses Uses;
            public int UseClientId = -1;

            public bool MustSend = true;
            public SurvivalStatus Sent;
            public uint NextSend;
        }

        private sealed class UseCounts
        {
            public string Id;
            public int Started;
            public int Finished;
            public int Cancelled;
            public int Refused;
        }

        private readonly SurvivalSettings _settings;
        private readonly IDamageService _damage;
        private readonly PlayerDirectory _players;
        private readonly IChance _chance;
        private readonly Dictionary<Guid, Entry> _entries = new Dictionary<Guid, Entry>();
        private readonly List<Guid> _gone = new List<Guid>();
        private readonly Dictionary<Guid, SurvivalState> _seeds = new Dictionary<Guid, SurvivalState>();
        private readonly Dictionary<int, UseCounts> _uses = new Dictionary<int, UseCounts>();
        private readonly int[] _cancelledBy = new int[(int)UseCancel.AnotherUse + 1];
        private readonly Action<PlayerRecord> _onGone;
        private readonly Action<PlayerRecord> _onJoined;
        private bool _warnedConsume;

        // Totals since the start (server stats "survival").
        private int _bleedsStarted;
        private int _bledOut;
        private int _starved;
        private int _consumeFailed;
        private int _statusSent;
        private long _bleedCentiHp;
        private long _hungerCentiHp;
        private long _healedCentiHp;

        public SurvivalService(SurvivalSettings settings, IDamageService damage, PlayerDirectory players, IChance chance)
        {
            _settings = settings ?? SurvivalSettings.Default;
            _damage = damage ?? throw new ArgumentNullException(nameof(damage));
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _chance = chance;
            _onGone = OnGone;
            _onJoined = OnJoined;
            _players.Gone += _onGone;
            _players.Joined += _onJoined;
        }

        public SurvivalSettings Settings => _settings;

        /// <summary>
        /// Where a new entry gets the needs its character was saved with; null = everybody starts full. Asked when the
        /// player comes in (the client is surely there then) and kept by character for its first body.
        /// </summary>
        public SavedNeedsOfClient SavedNeeds { get; set; }

        /// <summary>Where the owner's status goes; null = nobody is told.</summary>
        public SurvivalStatusSink Send { get; set; }

        /// <summary>Characters with an entry.</summary>
        public int Count => _entries.Count;

        /// <summary>The server stops: forget everybody.</summary>
        public void End()
        {
            _players.Gone -= _onGone;
            _players.Joined -= _onJoined;
            _entries.Clear();
            _gone.Clear();
            _seeds.Clear();
        }

        /// <summary>The character's needs now, or false when it has no entry.</summary>
        public bool TryGetState(Guid character, out SurvivalState state)
        {
            var known = _entries.TryGetValue(character, out var entry);
            state = known ? entry.State : default;
            return known;
        }

        /// <summary>For the inventory's saves (<see cref="IInventoryServer.NeedsSource"/>, ADR 023 S8).</summary>
        public bool TryGetNeeds(Guid character, out int food, out int water, out bool bleeding)
        {
            if (!_entries.TryGetValue(character, out var entry))
            {
                (food, water, bleeding) = (SurvivalSettings.Full, SurvivalSettings.Full, false);
                return false;
            }

            (food, water, bleeding) = (entry.State.Food, entry.State.Water, entry.State.Bleeding);
            return true;
        }

        // ------------------------------------------------------------------ the tick

        /// <summary>
        /// Once per server tick, after the damage and the items of the tick (<c>FishNetSession.ServerBeforeStates</c>). The
        /// hits it makes land in the next tick's flush, the heals are told in it.
        /// </summary>
        public void Tick(uint tick, IReadOnlyList<SurvivalBody> bodies)
        {
            DropGone();
            for (var i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i];
                if (!_players.TryGetEntity(body.EntityId, out var player))
                {
                    continue; // load dummies and the like
                }

                var entry = Find(player);
                if (entry.EntityId != body.EntityId || entry.ClientId != player.ClientId)
                {
                    entry.EntityId = body.EntityId; // a new body or a player that came back: tell it once at once
                    entry.ClientId = player.ClientId;
                    entry.MustSend = true;
                }

                if (!body.Alive || !_damage.IsAlive(body.EntityId))
                {
                    if (entry.State.IsUsing)
                    {
                        Cancel(entry, UseCancel.Died);
                    }

                    continue; // a body waiting for its respawn: its needs start again with the next one
                }

                StepUse(entry, body, player.ClientId, tick);
                StepNeeds(entry, body, tick);
                Report(entry, tick);
            }
        }

        private void StepUse(Entry entry, in SurvivalBody body, int clientId, uint tick)
        {
            if (!entry.State.IsUsing)
            {
                return;
            }

            // What the weapon did in the tick the use started in may have come before the request.
            var later = UseRules.IsAfterStart(entry.State, tick);
            var left = clientId < 0 || clientId != entry.UseClientId;
            var cancel = UseRules.ShouldCancel(entry.State, later && body.Fired, later && body.Reloading, later && body.Switching,
                false, left);
            if (cancel != UseCancel.None)
            {
                Cancel(entry, cancel);
                return;
            }

            if (UseRules.IsDone(entry.State, tick))
            {
                Finish(entry, body.EntityId);
            }
        }

        /// <summary>S4.4: used up through the inventory first; only then the effect.</summary>
        private void Finish(Entry entry, int entityId)
        {
            var item = entry.UseItem;
            var counts = CountsOf(entry.State.UseItem, item);
            bool consumed;
            try
            {
                consumed = entry.Uses != null && entry.Uses.ConsumeForUse(entry.UseClientId, entry.State.UseItemId, entry.State.UseItem);
            }
            catch (Exception wrong)
            {
                consumed = false;
                if (!_warnedConsume)
                {
                    _warnedConsume = true;
                    Debug.LogException(wrong);
                }
            }

            if (!consumed)
            {
                // Gone from the backpack, dropped, traded, or a trade's hand-over holds it: nothing happens.
                _consumeFailed++;
                counts.Cancelled++;
                UseRules.Cancel(ref entry.State);
                ForgetUse(entry);
                return;
            }

            counts.Finished++;
            var heal = SurvivalRules.ApplyUse(ref entry.State, item);
            ForgetUse(entry);
            if (!entry.State.Bleeding)
            {
                entry.BleedAttacker = Guid.Empty;
            }

            Heal(entityId, heal);
        }

        private void Cancel(Entry entry, UseCancel why)
        {
            CountsOf(entry.State.UseItem, entry.UseItem).Cancelled++;
            _cancelledBy[(int)why]++;
            UseRules.Cancel(ref entry.State);
            ForgetUse(entry);
        }

        // A use that starts or ends is told to the owner in this tick, past the twice-a-second limit: a bot holds its fire
        // until it hears the end.
        private static void ForgetUse(Entry entry)
        {
            entry.MustSend = true;
            entry.UseItem = null;
            entry.Uses = null;
            entry.UseClientId = -1;
        }

        private void StepNeeds(Entry entry, in SurvivalBody body, uint tick)
        {
            var health = _damage.HealthCentiHp(body.EntityId);
            SurvivalRules.Step(ref entry.State, _settings, health, MaxHealth, out var bleed, out var hunger, out var heal);
            if (bleed > 0)
            {
                Hurt(entry, body, bleed, true, tick);
            }

            if (hunger > 0)
            {
                Hurt(entry, body, hunger, false, tick);
            }

            if (heal > 0)
            {
                Heal(body.EntityId, heal);
            }
        }

        /// <summary>
        /// S5: a synthetic hit like drowning: torso, no armor, every multiplier 1. Bleeding is the attacker's who started it
        /// (weapon "bled out"), hunger and thirst nobody's ("starved").
        /// </summary>
        private void Hurt(Entry entry, in SurvivalBody body, int centiHp, bool bleeding, uint tick)
        {
            var attackerId = -1;
            var attackerClientId = KillFeed.HungerClientId;
            var weaponIndex = -1;
            if (bleeding)
            {
                weaponIndex = KillFeed.BledOutWeaponIndex;
                attackerId = entry.State.BleedAttackerId; // a zombie, or nobody known (-1)
                attackerClientId = entry.State.BleedAttackerClientId;
                if (entry.BleedAttacker != Guid.Empty)
                {
                    BleedAttackerNow(entry.BleedAttacker, out attackerId, out attackerClientId);
                }
            }

            _damage.OnHit(new ShotHit
            {
                AttackerId = attackerId,
                AttackerClientId = attackerClientId,
                VictimId = body.EntityId,
                Region = HitboxRegion.Torso,
                Kind = ShotKind.Survival,
                InputTick = tick,
                ShotServerTick = tick,
                WeaponIndex = weaponIndex,
                AmmoKey = -1,
                Origin = body.Feet,
                VictimFeet = body.Feet,
            }, Pure(centiHp));
        }

        /// <summary>
        /// The player who started the bleeding, as it is now: ids are used again once their owner has gone, so they are
        /// looked up by character at every bleeding hit. Its body now (-1 = none) and the client id the others know it by;
        /// both -1 (nobody known) when its record has ended or another player has that client id by now.
        /// </summary>
        private void BleedAttackerNow(Guid character, out int entityId, out int clientId)
        {
            entityId = clientId = -1;
            if (!_players.TryGetCharacter(character, out var attacker))
            {
                return; // gone: whoever has its numbers now did nothing
            }

            entityId = attacker.EntityId;
            clientId = attacker.ClientId >= 0 ? attacker.ClientId
                : _players.TryGetClient(attacker.LastClientId, out var other) && other != attacker ? -1
                : attacker.LastClientId;
        }

        /// <summary>A "weapon" that deals exactly this much: no falloff, every multiplier 1000, armor ignored.</summary>
        internal static WeaponSettings Pure(int centiHp) => new WeaponSettings
        {
            DamageCentiHp = centiHp, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000, AmmoDamagePermille = 1000,
            PelletCount = 1, ArmorPenetrationPermille = 1000,
        };

        private void Heal(int entityId, int centiHp)
        {
            var missing = MaxHealth - _damage.HealthCentiHp(entityId);
            if (centiHp > 0 && missing > 0 && _damage.Heal(entityId, centiHp))
            {
                _healedCentiHp += Math.Min(centiHp, missing);
            }
        }

        private void Report(Entry entry, uint tick)
        {
            var send = Send;
            if (send == null || entry.ClientId < 0)
            {
                return;
            }

            var now = SurvivalStatus.Of(entry.State);
            if (!entry.MustSend && (!SurvivalStatus.ShouldSend(entry.Sent, now) || (int)(tick - entry.NextSend) < 0))
            {
                return;
            }

            entry.MustSend = false;
            entry.Sent = now;
            entry.NextSend = tick + SendEveryTicks;
            _statusSent++;
            send(entry.ClientId, now);
        }

        private int MaxHealth => Math.Max(1, Math.Min(_damage.Rules.MaxHealthCentiHp, ushort.MaxValue));

        // ------------------------------------------------------------------ characters

        private Entry Find(PlayerRecord player)
        {
            if (_entries.TryGetValue(player.Character, out var entry))
            {
                return entry;
            }

            // The first body of this character here: as it was saved (D14), else a new life (D1). By character: its client
            // may have gone before the body's first tick, and with it the inventory's answer by client.
            if (!_seeds.Remove(player.Character, out var state) && !TrySaved(player.ClientId, out state))
            {
                state = SurvivalState.NewLife;
            }

            entry = new Entry { Character = player.Character, State = state };
            _entries.Add(player.Character, entry);
            return entry;
        }

        private bool TrySaved(int clientId, out SurvivalState state)
        {
            state = default;
            if (SavedNeeds == null || clientId < 0 || !SavedNeeds(clientId, out var food, out var water, out var bleeding))
            {
                return false;
            }

            state = SurvivalState.Saved(food, water, bleeding);
            return true;
        }

        // A character without an entry came in: what it was saved with, while its client can still be asked.
        private void OnJoined(PlayerRecord player)
        {
            if (_entries.ContainsKey(player.Character))
            {
                return; // came back or taken over: its entry knows better than any save
            }

            if (TrySaved(player.ClientId, out var state))
            {
                _seeds[player.Character] = state;
            }
            else
            {
                _seeds.Remove(player.Character);
            }
        }

        private void OnGone(PlayerRecord player)
        {
            _gone.Add(player.Character);
            _seeds.Remove(player.Character); // it never had a body
        }

        // A tick later: the inventory saved the body that went with what it has (it asks TryGetNeeds).
        private void DropGone()
        {
            for (var i = 0; i < _gone.Count; i++)
            {
                if (!_players.TryGetCharacter(_gone[i], out _))
                {
                    _entries.Remove(_gone[i]); // not back in the meantime
                }
            }

            _gone.Clear();
        }

        // ------------------------------------------------------------------ what happened elsewhere

        /// <summary>
        /// Every damage event of the flush (S6): a player's hit of 10 HP or more, or a zombie's by chance, starts bleeding a
        /// victim that is still alive. Water and the survival hits themselves never do.
        /// </summary>
        public void OnDamaged(in DamageEvent damage)
        {
            if (damage.Kind == ShotKind.Survival)
            {
                if (damage.WeaponIndex == KillFeed.BledOutWeaponIndex)
                {
                    _bleedCentiHp += damage.FinalCentiHp;
                }
                else
                {
                    _hungerCentiHp += damage.FinalCentiHp;
                }

                return;
            }

            if (damage.Killed || damage.HealthAfterCentiHp <= 0 || damage.AttackerClientId == KillFeed.WaterClientId ||
                !_players.TryGetEntity(damage.VictimId, out var victim))
            {
                return;
            }

            var entry = Find(victim);
            var zombie = damage.AttackerClientId == KillFeed.ZombieClientId;
            var playerWeapon = !zombie && damage.AttackerClientId >= 0;
            if (!SurvivalRules.OnHit(ref entry.State, _settings, damage.FinalCentiHp, zombie, playerWeapon, damage.AttackerId,
                    damage.AttackerClientId, _chance))
            {
                return; // no bleeding, or it bled already: the hit that started it keeps the kill (S5)
            }

            _bleedsStarted++;
            // Remember the attacker's character: its body and its client id may go, and both are used again by others.
            entry.BleedAttacker = !zombie && _players.TryGetEntity(damage.AttackerId, out var attacker) ? attacker.Character : Guid.Empty;
            if (playerWeapon && entry.BleedAttacker == Guid.Empty)
            {
                // A player that is not in the directory (already gone): nobody it could be named by later.
                entry.State.BleedAttackerId = entry.State.BleedAttackerClientId = -1;
            }
        }

        /// <summary>A player died: its character starts again full and not bleeding with its next body (D1).</summary>
        public void OnDied(in DeathEvent death)
        {
            if (death.WeaponIndex == KillFeed.BledOutWeaponIndex)
            {
                _bledOut++;
            }
            else if (death.KillerClientId == KillFeed.HungerClientId)
            {
                _starved++;
            }

            if (!_players.TryGetEntity(death.VictimId, out var victim) || !_entries.TryGetValue(victim.Character, out var entry))
            {
                return;
            }

            if (entry.State.IsUsing)
            {
                Cancel(entry, UseCancel.Died);
            }

            entry.State = SurvivalState.NewLife;
            entry.BleedAttacker = Guid.Empty;
        }

        /// <summary>The admin's heal (D15): not bleeding, full food and water. False when nothing changed or it is not here.</summary>
        public bool Refill(Guid character)
        {
            if (!_entries.TryGetValue(character, out var entry))
            {
                return false;
            }

            var changed = entry.State.Bleeding || entry.State.Food < SurvivalSettings.Full || entry.State.Water < SurvivalSettings.Full;
            SurvivalRules.Refill(ref entry.State);
            entry.BleedAttacker = Guid.Empty;
            entry.MustSend |= changed;
            return changed;
        }

        // ------------------------------------------------------------------ timed use (S4)

        /// <summary>S4.2: called by the inventory server for an item with a use time; nothing is used up here.</summary>
        public InventoryReply Begin(in ItemUseStart use)
        {
            if (!_players.TryGetClient(use.ClientId, out var player))
            {
                return (InventoryReply)InventoryError.NotYours;
            }

            var entry = Find(player);
            var entity = player.EntityId;
            var alive = use.Player != null && use.Player.IsAlive && entity >= 0 && _damage.IsAlive(entity);
            var health = alive ? _damage.HealthCentiHp(entity) : 0;
            var counts = CountsOf(use.CatalogIndex, use.Settings);
            switch (UseRules.CanUse(entry.State, use.Settings, health, MaxHealth, alive))
            {
                case UseCheck.Ok:
                    UseRules.Begin(ref entry.State, use.CatalogIndex, use.Settings, use.Tick, use.Item, use.Handle);
                    entry.UseItem = use.Settings;
                    entry.Uses = use.Inventory;
                    entry.UseClientId = use.ClientId;
                    entry.MustSend = true;
                    counts.Started++;
                    return InventoryReply.UseStarted;
                case UseCheck.NothingToGain:
                    counts.Refused++;
                    return InventoryReply.NothingToGain;
                case UseCheck.Busy:
                    counts.Refused++;
                    return InventoryReply.Busy;
                case UseCheck.Dead:
                    return InventoryReply.Dead;
                default:
                    return (InventoryReply)InventoryError.NotUsable; // never: the server asks only for items with a use time
            }
        }

        private UseCounts CountsOf(int catalogIndex, ItemSettings item)
        {
            if (!_uses.TryGetValue(catalogIndex, out var counts))
            {
                counts = new UseCounts
                {
                    Id = item != null && !string.IsNullOrEmpty(item.Id) ? item.Id : catalogIndex.ToString(CultureInfo.InvariantCulture),
                };
                _uses.Add(catalogIndex, counts);
            }

            return counts;
        }

        // ------------------------------------------------------------------ stats

        /// <summary>
        /// The server stats' <c>survival</c> object (S9), totals since the start: who has an entry and who bleeds now,
        /// bleedings started, deaths by bleeding and starving, the damage that landed from bleeding and from hunger, the
        /// health given back, statuses sent, cancelled uses by reason, and per item kind the uses started, finished,
        /// cancelled and refused.
        /// </summary>
        public void AppendJson(StringBuilder j)
        {
            var bleeding = 0;
            var inUse = 0;
            foreach (var entry in _entries.Values)
            {
                bleeding += entry.State.Bleeding ? 1 : 0;
                inUse += entry.State.IsUsing ? 1 : 0;
            }

            var c = CultureInfo.InvariantCulture;
            j.Append("{\"characters\":").Append(_entries.Count)
                .Append(",\"bleeding\":").Append(bleeding)
                .Append(",\"using\":").Append(inUse)
                .Append(",\"timeScale\":").Append(_settings.TimeScale)
                .Append(",\"bleedsStarted\":").Append(_bleedsStarted)
                .Append(",\"bledOut\":").Append(_bledOut)
                .Append(",\"starved\":").Append(_starved)
                .Append(",\"bleedHp\":").Append((_bleedCentiHp / 100d).ToString("0.0", c))
                .Append(",\"hungerHp\":").Append((_hungerCentiHp / 100d).ToString("0.0", c))
                .Append(",\"healedHp\":").Append((_healedCentiHp / 100d).ToString("0.0", c))
                .Append(",\"statusSent\":").Append(_statusSent)
                .Append(",\"cancelledBy\":{\"fired\":").Append(_cancelledBy[(int)UseCancel.Fired])
                .Append(",\"reloading\":").Append(_cancelledBy[(int)UseCancel.Reloading])
                .Append(",\"switching\":").Append(_cancelledBy[(int)UseCancel.Switching])
                .Append(",\"died\":").Append(_cancelledBy[(int)UseCancel.Died])
                .Append(",\"left\":").Append(_cancelledBy[(int)UseCancel.Left])
                .Append(",\"itemGone\":").Append(_consumeFailed).Append('}')
                .Append(",\"uses\":{");
            var first = true;
            foreach (var counts in _uses.Values)
            {
                j.Append(first ? "\"" : ",\"").Append(counts.Id)
                    .Append("\":{\"started\":").Append(counts.Started)
                    .Append(",\"finished\":").Append(counts.Finished)
                    .Append(",\"cancelled\":").Append(counts.Cancelled)
                    .Append(",\"refused\":").Append(counts.Refused).Append('}');
                first = false;
            }

            j.Append("}}");
        }
    }
}
#endif
