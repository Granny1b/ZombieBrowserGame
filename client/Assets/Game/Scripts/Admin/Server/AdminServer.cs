using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Admin.Server
{
    /// <summary>
    /// The rules behind the admin panel (ADR 017). One way in (<see cref="Receive"/>) and one question for every request
    /// (<see cref="IsAdmin"/>), asked when it arrives and again when it is carried out. Nothing about the role is kept here.
    /// </summary>
    public sealed partial class AdminServer : IAdminServer
    {
        private const string LogTag = "[Admin]";

        public const float RequestsPerSecond = 5f;
        public const float RequestBurst = 10f;
        public const int MaxZombies = 10;
        public const int MaxCrates = 10;

        /// <summary>The API refuses more than ten years.</summary>
        public const int MaxMinutes = 10 * 365 * 24 * 60;

        /// <summary>How many characters that left are kept, in all and of one account.</summary>
        public const int MaxLeft = 128, MaxLeftOfOne = 6;

        /// <summary>How long those who left can be muted and banned, and how long a crate counts.</summary>
        public const uint RememberTicks = 600 * NetworkTimings.ServerTickRate;

        private const uint ListTicks = NetworkTimings.ServerTickRate;

        /// <summary>
        /// After a teleport zombies take no notice for so long: the ones behind forget the player instead of looking for a way
        /// across the map, also those in the middle of a blow (1 s), and the ones at the new place are on the screen by then.
        /// </summary>
        public const uint UnnoticedTicks = 2 * NetworkTimings.ServerTickRate;

        /// <summary>What one connection has asked so far.</summary>
        private sealed class Asker
        {
            public float Left = RequestBurst;
            public uint Tick;
            public bool Warned;
        }

        /// <summary>One character that is an admin. Gone when the role or the character goes.</summary>
        private sealed class Admin
        {
            public int Client = -1;
            public bool GodMode;
            public bool Watches;
            public Guid Looks; // the character whose numbers it reads
            public uint NextList;
            public bool IsTold;
            public readonly List<(ushort, AdminAnswer)> Answers = new List<(ushort, AdminAnswer)>();
            public readonly List<Action<AdminMessage>> Parts = new List<Action<AdminMessage>>(); // what was asked for once
        }

        private struct Leaver
        {
            public Guid Account, Character;
            public string Name;
            public PlayerStanding Standing;
            public uint Until;
        }

        private readonly Dictionary<int, Asker> _askers = new Dictionary<int, Asker>();
        private readonly Dictionary<Guid, Admin> _admins = new Dictionary<Guid, Admin>();
        private readonly Dictionary<Guid, uint> _unnoticed = new Dictionary<Guid, uint>();
        private readonly List<(PlayerRecord Sender, int Client, AdminRequest Request)> _requests = new List<(PlayerRecord, int, AdminRequest)>();
        private readonly List<Leaver> _left = new List<Leaver>(); // the newest at the end
        private readonly Queue<uint> _crateTicks = new Queue<uint>();
        private readonly List<Guid> _gone = new List<Guid>();
        private readonly Dictionary<Guid, uint> _odd = new Dictionary<Guid, uint>(); // by account, until which tick
        private uint _nextJudge;

        private IAdminWorld _world;
        private PlayerDirectory _players;
        private AdminCrates _crates;
        private Func<IRunApi> _api;
        private uint _tick;

        /// <summary>Requests of people who are not admins.</summary>
        public int Refused { get; private set; }

        public void Begin(IAdminWorld world, PlayerDirectory players, AdminCrates crates, Func<IRunApi> api)
        {
            End();
            (_world, _players, _crates, _api) = (world, players, crates, api);
            _players.Gone += OnGone;
        }

        public void End()
        {
            if (_players != null)
            {
                _players.Gone -= OnGone;
            }

            _players = null;
            _askers.Clear();
            _admins.Clear();
            _unnoticed.Clear();
            _requests.Clear();
            _left.Clear();
            _crateTicks.Clear();
            _odd.Clear();
            EndWeapons();
            _nextJudge = 0;
            Refused = 0;
        }

        public void Forget(int clientId)
        {
            _askers.Remove(clientId);
            _toldOfRestart.Remove(clientId);
        }

        private static bool IsAdmin(PlayerRecord player) => player.Standing.Role == PlayerRole.Admin;

        // ------------------------------------------------------------------ requests

        public void Receive(int clientId, in AdminRequest request)
        {
            if (_players == null || !MayAsk(clientId, out var asker))
            {
                return;
            }

            if (!_players.TryGetClient(clientId, out var sender) || !IsAdmin(sender))
            {
                Refused++;
                if (!asker.Warned)
                {
                    asker.Warned = true; // once: nobody can fill the log
                    Debug.LogWarning($"{LogTag} refused {request.Action} of client {clientId}, " +
                                     $"{(sender != null ? AdminText.Who(sender) : "whom nobody knows")}: not an admin");
                }

                return;
            }

            _requests.Add((sender, clientId, request));
        }

        private bool MayAsk(int clientId, out Asker asker)
        {
            if (!_askers.TryGetValue(clientId, out asker))
            {
                _askers.Add(clientId, asker = new Asker { Tick = _tick });
            }

            asker.Left = Mathf.Min(RequestBurst, asker.Left + (_tick - asker.Tick) * RequestsPerSecond / NetworkTimings.ServerTickRate);
            asker.Tick = _tick;
            if (asker.Left < 1f)
            {
                return false;
            }

            asker.Left -= 1f;
            return true;
        }

        public void Tick(uint tick)
        {
            _tick = tick;
            if (_players == null)
            {
                return;
            }

            _news.Clear(); // everybody has heard those of the tick before
            for (var i = 0; i < _requests.Count; i++)
            {
                var (sender, client, request) = _requests[i];
                if (sender.ClientId != client || !IsAdmin(sender))
                {
                    continue; // gone, taken over, or not an admin any more since it came in
                }

                AdminAnswer? answer;
                try
                {
                    answer = Do(sender, request);
                }
                catch (Exception wrong)
                {
                    Debug.LogException(wrong); // and on with the next one: else all of them would come again every tick
                    answer = AdminAnswer.Wrong;
                }

                if (answer.HasValue)
                {
                    AdminOf(sender).Answers.Add((request.Number, answer.Value));
                }
            }

            _requests.Clear();
            WatchRestart();
            KeepGods();
            JudgeAll();
            while (_crateTicks.Count > 0 && tick - _crateTicks.Peek() >= RememberTicks)
            {
                _crateTicks.Dequeue();
            }

            _left.RemoveAll(one => unchecked((int)(tick - one.Until)) >= 0);
            foreach (var pair in _unnoticed)
            {
                if (unchecked((int)(tick - pair.Value)) >= 0)
                {
                    _gone.Add(pair.Key);
                }
            }

            foreach (var character in _gone)
            {
                _unnoticed.Remove(character);
            }

            _gone.Clear();
        }

        // ------------------------------------------------------------------ who plays oddly (ADR 042)

        /// <summary>
        /// Once a second. The numbers only ask a person to look: a bad connection makes odd ones too, so nothing is done to
        /// anybody here, and the player is not told.
        /// </summary>
        private void JudgeAll()
        {
            if (_nextJudge != 0 && unchecked((int)(_tick - _nextJudge)) < 0 || _world.Records is not { } records)
            {
                return;
            }

            _nextJudge = _tick + NetworkTimings.ServerTickRate;
            var all = _players.All;
            for (var i = 0; i < all.Count; i++)
            {
                var signs = records.Judge(all[i].Account, _tick, out var recent);
                if (signs != OddSigns.None)
                {
                    _odd[all[i].Account] = _tick + RememberTicks;
                    Debug.LogWarning($"[Suspect] look at this player: {AdminText.Who(all[i])}: {AdminText.Why(signs, recent)}");
                }
            }
        }

        private bool IsOdd(Guid account) => _odd.TryGetValue(account, out var until) && unchecked((int)(_tick - until)) < 0;

        private void Numbers(Guid character, AdminMessage message)
        {
            Guid account;
            if (_players.TryGetCharacter(character, out var player))
            {
                account = player.Account;
            }
            else
            {
                var at = _left.FindIndex(one => one.Character == character);
                if (at < 0)
                {
                    return;
                }

                account = _left[at].Account;
            }

            if (_world.Records is { } records)
            {
                message.NumbersOf = character;
                records.TryGetNumbers(account, out message.Numbers); // nothing counted yet: all of them 0
            }
        }

        /// <returns>Null = the answer comes later.</returns>
        private AdminAnswer? Do(PlayerRecord sender, in AdminRequest request)
        {
            switch (request.Action)
            {
                case AdminAction.Watch:
                    var admin = AdminOf(sender);
                    admin.Watches = request.On;
                    admin.NextList = _tick;
                    return AdminAnswer.Done;
                case AdminAction.Look:
                    AdminOf(sender).Looks = request.Player;
                    AdminOf(sender).NextList = _tick;
                    return AdminAnswer.Done;
                case AdminAction.GodMode:
                    AdminOf(sender).GodMode = request.On;
                    AdminOf(sender).IsTold = false;
                    return Log(sender, $"god mode {(request.On ? "on" : "off")}");
                case AdminAction.Mute:
                case AdminAction.Ban:
                    return Moderate(sender, request);
                case AdminAction.TeleportToPlace:
                    return !IsAlive(sender, out _) ? AdminAnswer.Dead
                        : !_world.TryGround(request.X, request.Z, out var ground) || !Move(sender, ground) ? AdminAnswer.NoRoom
                        : Log(sender, $"teleports to {Place(ground)}");
                case AdminAction.SpawnZombies:
                    return SpawnZombies(sender, request);
                case AdminAction.DropCrate:
                    return _crates == null || request.Kind >= _crates.Crates.Length ? AdminAnswer.Wrong
                        : DropCrate(sender, _crates.Crates[request.Kind], $"the crate {AdminText.Quote(_crates.Crates[request.Kind].Name, 60)}");
                case AdminAction.ItemCrate:
                    return DropItems(sender, request.Item, request.Amount);
                case AdminAction.RemoveZombies:
                    return RemoveZombies(sender, request.Metres);
                case AdminAction.Versions:
                    return AskVersions(sender, request.Number);
                case AdminAction.Publish:
                case AdminAction.BackTo:
                    return Publish(sender, request);
                case AdminAction.Restart:
                    return Restart(sender, request.Seconds);
                case AdminAction.StopRestart:
                    return StopRestart(sender);
                case AdminAction.Say:
                    return Say(sender, request.Text);
                case AdminAction.Bans:
                    return AskBans(sender, request.Number);
                case AdminAction.EndBan:
                    return EndBan(sender, request);
                case AdminAction.World:
                    return _world.SetWorld(request.World, out var what) switch
                    {
                        WorldSettingResult.Done => Log(sender, what),
                        WorldSettingResult.Off => AdminAnswer.Off,
                        WorldSettingResult.TooSoon => AdminAnswer.TooMany,
                        _ => AdminAnswer.Wrong,
                    };
            }

            if (!TryFind(sender, request.Player, out var player))
            {
                return AdminAnswer.Gone;
            }

            switch (request.Action)
            {
                case AdminAction.Kick:
                    if (IsAdmin(player))
                    {
                        return AdminAnswer.OtherAdmin;
                    }

                    if (player.ClientId < 0)
                    {
                        return AdminAnswer.Gone;
                    }

                    _world.Kick(player.ClientId);
                    return Log(sender, $"kicks {AdminText.Who(player)}");
                case AdminAction.Heal:
                    if (!IsAlive(player, out _))
                    {
                        return AdminAnswer.Dead;
                    }

                    _world.Heal(player); // false = it had full health
                    return Log(sender, $"heals {AdminText.Who(player)}");
                case AdminAction.Bag:
                    return LookIntoBag(sender, player);
                case AdminAction.TeleportToPlayer:
                    return Join(sender, sender, player, "teleports to");
                case AdminAction.Bring:
                    return player.ClientId < 0 ? AdminAnswer.Gone : Join(sender, player, sender, "brings");
                default:
                    return AdminAnswer.Wrong;
            }
        }

        /// <summary>Moves one player beside another.</summary>
        private AdminAnswer Join(PlayerRecord sender, PlayerRecord who, PlayerRecord to, string what)
        {
            if (who == to)
            {
                return AdminAnswer.Wrong;
            }

            if (!IsAlive(who, out _) || !IsAlive(to, out var there))
            {
                return AdminAnswer.Dead;
            }

            return _world.TryBeside(there.Feet, out var place) && Move(who, place)
                ? Log(sender, $"{what} {AdminText.Who(who == sender ? to : who)} at {Place(place)}")
                : AdminAnswer.NoRoom;
        }

        private bool Move(PlayerRecord player, Vector3 feet)
        {
            if (!_world.Teleport(player, feet))
            {
                return false;
            }

            _unnoticed[player.Character] = _tick + UnnoticedTicks;
            return true;
        }

        private AdminAnswer SpawnZombies(PlayerRecord sender, in AdminRequest request)
        {
            var name = _world.ZombieName(request.Kind);
            if (name == null || request.Count < 1 || request.Count > MaxZombies)
            {
                return AdminAnswer.Wrong;
            }

            if (!_world.HasZombies)
            {
                return AdminAnswer.NoZombies;
            }

            if (!IsAlive(sender, out var body))
            {
                return AdminAnswer.Dead;
            }

            var middle = body.Feet + Quaternion.Euler(0f, body.Yaw, 0f) * new Vector3(0f, 0f, 6f);
            var spawned = 0;
            for (var i = 0; i < request.Count; i++)
            {
                var place = middle + Quaternion.Euler(0f, i * 137.5f, 0f) * new Vector3(0f, 0f, 0.9f * Mathf.Sqrt(i)); // like the seeds of a sunflower
                spawned += _world.TrySpawnZombie(request.Kind, place, body.Yaw + 180f) ? 1 : 0;
            }

            if (spawned == 0)
            {
                return AdminAnswer.NoRoom;
            }

            var done = Log(sender, $"spawns {spawned} {name} at {Place(middle)}");
            return spawned == request.Count ? done : AdminAnswer.Some;
        }

        private AdminAnswer RemoveZombies(PlayerRecord sender, int metres)
        {
            if (metres < 1 || metres > AdminLimits.RemoveMetres)
            {
                return AdminAnswer.Wrong;
            }

            if (!_world.HasZombies)
            {
                return AdminAnswer.NoZombies;
            }

            if (!IsAlive(sender, out var body))
            {
                return AdminAnswer.Dead;
            }

            var removed = _world.RemoveZombies(body.Feet, metres);
            return removed == 0 ? AdminAnswer.Nothing : Log(sender, $"removes {removed} zombies within {metres} m of {Place(body.Feet)}");
        }

        private AdminAnswer DropItems(PlayerRecord sender, int item, int amount)
        {
            var id = _world.ItemId(item, out var stack);
            if (id == null || amount < 1 || amount > (long)AdminLimits.CrateStacks * stack)
            {
                return AdminAnswer.Wrong;
            }

            var crate = new AdminCrate { Name = id, Items = new[] { new AdminCrateItem { ItemId = id, Amount = amount } } };
            return DropCrate(sender, crate, $"a crate with {amount} x {id}");
        }

        /// <summary>Only a look: nothing in the answer can be used to ask for the things.</summary>
        private AdminAnswer LookIntoBag(PlayerRecord sender, PlayerRecord player)
        {
            if (!IsAlive(player, out _))
            {
                return AdminAnswer.Dead; // its things are on the body
            }

            var items = new List<CarriedItem>();
            if (!_world.TryLook(player, items))
            {
                return AdminAnswer.Gone;
            }

            var character = player.Character;
            AdminOf(sender).Parts.Add(message =>
            {
                (message.HasBag, message.BagOf) = (true, character);
                message.Bag.Clear();
                message.Bag.AddRange(items);
            });
            return Log(sender, $"looks at what {AdminText.Who(player)} carries");
        }

        private AdminAnswer DropCrate(PlayerRecord sender, AdminCrate crate, string what)
        {
            if (!IsAlive(sender, out var body))
            {
                return AdminAnswer.Dead;
            }

            if (_crateTicks.Count >= MaxCrates)
            {
                return AdminAnswer.TooMany;
            }

            if (!_world.DropCrate(sender, crate))
            {
                return AdminAnswer.Wrong;
            }

            _crateTicks.Enqueue(_tick);
            return Log(sender, $"drops {what} at {Place(body.Feet)}");
        }

        // ------------------------------------------------------------------ mute and ban

        private AdminAnswer? Moderate(PlayerRecord sender, in AdminRequest request)
        {
            Guid account;
            string name;
            PlayerStanding standing;
            var here = TryFind(sender, request.Player, out var player);
            if (here)
            {
                (account, name, standing) = (player.Account, player.Name, player.Standing);
            }
            else
            {
                var character = request.Player;
                var at = _left.FindIndex(one => one.Character == character);
                if (at < 0)
                {
                    return AdminAnswer.Gone;
                }

                (account, name, standing) = (_left[at].Account, _left[at].Name, _left[at].Standing);
            }

            if (standing.Role == PlayerRole.Admin)
            {
                return AdminAnswer.OtherAdmin;
            }

            if (request.Minutes < 0 || request.Minutes > MaxMinutes)
            {
                return AdminAnswer.Wrong;
            }

            var api = _api();
            if (api == null)
            {
                return AdminAnswer.NoAccounts;
            }

            Moderate(api, sender, request.Number, account, AdminText.Who(name, account),
                request.Action == AdminAction.Ban ? ModerationActions.Ban : ModerationActions.Mute, request.Minutes,
                AdminText.Clean(request.Reason, AdminCodec.MaxReasonLength));
            return null;
        }

        /// <summary>
        /// One from the list of bans. The API checks the account, also that it is no admin's: such a player may never have been
        /// here, so nobody on this server knows it.
        /// </summary>
        private AdminAnswer? EndBan(PlayerRecord sender, in AdminRequest request)
        {
            var api = _api();
            if (api == null)
            {
                return AdminAnswer.NoAccounts;
            }

            if (request.Account == Guid.Empty)
            {
                return AdminAnswer.Wrong;
            }

            Moderate(api, sender, request.Number, request.Account, $"account {request.Account}",
                request.On ? ModerationActions.Ban : ModerationActions.Mute, 0, string.Empty);
            return null;
        }

        private void Moderate(IRunApi api, PlayerRecord sender, ushort number, Guid account, string who, string action, int minutes, string reason)
        {
            var (actor, actorName) = (sender.Character, AdminText.Who(sender));
            var body = new ModerationRequest
            {
                actorAccountId = sender.Account.ToString(), targetAccountId = account.ToString(),
                action = action, minutes = minutes, reason = reason,
            };
            var players = _players;
            api.Post<ModerationResponse>(ApiRoutes.GameServerModeration, body, (status, response, code) =>
            {
                if (response != null)
                {
                    Debug.Log($"{LogTag} {actorName}: {action} {AdminText.Time(minutes)} for {who}, " +
                              $"reason {AdminText.Quote(reason, AdminCodec.MaxReasonLength)}");
                    if (_players == players && action == ModerationActions.Mute)
                    {
                        MuteWhoLeft(account, minutes);
                    }
                }
                else
                {
                    Debug.LogWarning($"{LogTag} {actorName}: {action} of {who} {(status == 0 ? "got no answer, so it may have worked" : $"did not work: {status} {code}")}");
                }

                if (_players == players)
                {
                    Tell(actor, number, response != null ? AdminAnswer.Done : Refusal(status, code));
                }
            });
        }

        /// <summary>
        /// An answer that comes later. Whoever has the admin's connection by now is somebody else's business: it follows the
        /// character, and only while that is an admin.
        /// </summary>
        private void Tell(Guid character, ushort number, AdminAnswer answer, Action<AdminMessage> part = null)
        {
            if (_players.TryGetCharacter(character, out var still) && still.ClientId >= 0 && IsAdmin(still))
            {
                AdminOf(still).Answers.Add((number, answer));
                if (part != null)
                {
                    AdminOf(still).Parts.Add(part);
                }
            }
        }

        private static AdminAnswer Refusal(int status, string code) =>
            status == 0 ? AdminAnswer.NoAnswer
            : code == ApiErrorCodes.NotAllowed || code == ApiErrorCodes.UnknownPlayer ? AdminAnswer.NotThisRun
            : AdminAnswer.Refused;

        private void OnGone(PlayerRecord player)
        {
            _admins.Remove(player.Character);
            _unnoticed.Remove(player.Character);
            if (_api() == null)
            {
                return; // nobody could do anything with it
            }

            // Every character stays its ten minutes: who comes back as another one, or often, does not get rid of the first.
            _left.RemoveAll(one => one.Character == player.Character);
            var account = player.Account;
            if (_left.FindAll(one => one.Account == account).Count >= MaxLeftOfOne)
            {
                _left.RemoveAt(_left.FindLastIndex(one => one.Account == account)); // the older ones say more
            }

            if (_left.Count >= MaxLeft)
            {
                _left.RemoveAt(0);
            }

            _left.Add(new Leaver
            {
                Account = player.Account, Character = player.Character, Name = player.Name, Standing = player.Standing, Until = _tick + RememberTicks,
            });
        }

        /// <summary>The poll only brings what changes for those who are here.</summary>
        private void MuteWhoLeft(Guid account, int minutes)
        {
            for (var i = 0; i < _left.Count; i++)
            {
                var one = _left[i];
                if (one.Account == account)
                {
                    one.Standing.MutedUntilUtc = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : default;
                    _left[i] = one;
                }
            }
        }

        // ------------------------------------------------------------------ god mode (IDamageRule)

        private bool IsGod(PlayerRecord player) => IsAdmin(player) && _admins.TryGetValue(player.Character, out var admin) && admin.GodMode;

        public bool Allows(in ShotHit hit) => _players == null || !_players.TryGetEntity(hit.VictimId, out var victim) || !IsGod(victim);

        public void Landed(in ShotHit hit)
        {
        }

        public bool IsPrey(int entityId, Vector3 feet) =>
            _players == null || !_players.TryGetEntity(entityId, out var player) || !IsGod(player) && !_unnoticed.ContainsKey(player.Character);

        /// <summary>Takes it from who is not an admin any more, and catches who falls out of the world: water ends that for others.</summary>
        private void KeepGods()
        {
            foreach (var pair in _admins)
            {
                if (!_players.TryGetCharacter(pair.Key, out var player) || !IsAdmin(player))
                {
                    _gone.Add(pair.Key);
                    continue;
                }

                if (pair.Value.GodMode && IsAlive(player, out var body) && _world.IsFalling(body.Feet))
                {
                    Move(player, _world.StartOf(player));
                }
            }

            foreach (var character in _gone)
            {
                _admins.Remove(character);
            }

            _gone.Clear();
        }

        // ------------------------------------------------------------------ news

        public bool Compose(int clientId, AdminMessage message)
        {
            message.Clear();
            if (_players == null || !_players.TryGetClient(clientId, out var player) || !IsAdmin(player))
            {
                return false;
            }

            var admin = AdminOf(player);
            message.GodMode = admin.GodMode;
            message.HasPlayers = admin.Watches && unchecked((int)(_tick - admin.NextList)) >= 0;
            if (admin.IsTold && admin.Answers.Count == 0 && !message.HasPlayers)
            {
                return false;
            }

            admin.IsTold = true;
            message.Answers.AddRange(admin.Answers);
            admin.Answers.Clear();
            foreach (var part in admin.Parts) // the newest of a kind wins
            {
                part(message);
            }

            admin.Parts.Clear();
            if (message.HasPlayers)
            {
                admin.NextList = _tick + ListTicks;
                List(player, message.Players);
                if (admin.Looks != Guid.Empty)
                {
                    Numbers(admin.Looks, message);
                }
            }

            return true;
        }

        private void List(PlayerRecord reader, List<AdminPlayerInfo> into)
        {
            var now = DateTime.UtcNow;
            foreach (var player in _players.All)
            {
                var alive = IsAlive(player, out var body);
                into.Add(new AdminPlayerInfo
                {
                    Character = player.Character, Name = player.Name, Health = (byte)Mathf.Clamp(body.HealthPercent, 0, 255),
                    X = (short)Mathf.Clamp(Mathf.RoundToInt(body.Feet.x), short.MinValue, short.MaxValue),
                    Z = (short)Mathf.Clamp(Mathf.RoundToInt(body.Feet.z), short.MinValue, short.MaxValue),
                    Flags = Flags(player.Standing, now) | (IsOdd(player.Account) ? AdminPlayerFlags.Odd : 0) | (alive ? AdminPlayerFlags.Alive : 0) | (IsGod(player) ? AdminPlayerFlags.GodMode : 0) |
                            (player.ClientId < 0 ? AdminPlayerFlags.Left : 0) | (player == reader ? AdminPlayerFlags.Self : 0),
                });
            }

            for (var i = _left.Count - 1; i >= 0; i--)
            {
                var one = _left[i];
                var here = NameHere(one.Account, out var character);
                if (here == null || character != one.Character)
                {
                    into.Add(new AdminPlayerInfo
                    {
                        Character = one.Character, Name = here == null ? one.Name : $"{one.Name} (now {here})",
                        Flags = Flags(one.Standing, now) | (IsOdd(one.Account) ? AdminPlayerFlags.Odd : 0) | AdminPlayerFlags.Left,
                    });
                }
            }
        }

        private static AdminPlayerFlags Flags(in PlayerStanding standing, DateTime now) =>
            (standing.Role == PlayerRole.Admin ? AdminPlayerFlags.Admin : 0) | (standing.MutedUntilUtc > now ? AdminPlayerFlags.Muted : 0);

        // ------------------------------------------------------------------ help

        /// <summary>Null = nobody of this account is in the world.</summary>
        private string NameHere(Guid account, out Guid character)
        {
            foreach (var player in _players.All)
            {
                if (player.Account == account)
                {
                    character = player.Character;
                    return player.Name;
                }
            }

            character = default;
            return null;
        }

        /// <summary>By character; an empty one is the sender itself.</summary>
        private bool TryFind(PlayerRecord sender, Guid character, out PlayerRecord player)
        {
            player = sender;
            return character == Guid.Empty || _players.TryGetCharacter(character, out player);
        }

        private bool IsAlive(PlayerRecord player, out AdminBody body) => _world.TryGetBody(player, out body) && body.IsAlive;

        /// <summary>Only for who is an admin right now. Over another connection it starts anew, except for the god mode.</summary>
        private Admin AdminOf(PlayerRecord player)
        {
            if (!_admins.TryGetValue(player.Character, out var admin))
            {
                _admins.Add(player.Character, admin = new Admin());
            }

            if (admin.Client != player.ClientId)
            {
                admin.Client = player.ClientId;
                admin.Watches = admin.IsTold = false;
                admin.Looks = Guid.Empty;
                admin.Answers.Clear();
                admin.Parts.Clear();
            }

            return admin;
        }

        private static AdminAnswer Log(PlayerRecord sender, string what)
        {
            Debug.Log($"{LogTag} {AdminText.Who(sender)}: {what}");
            return AdminAnswer.Done;
        }

        private static string Place(Vector3 at) => string.Format(CultureInfo.InvariantCulture, "({0:0.0}, {1:0.0}, {2:0.0})", at.x, at.y, at.z);
    }
}
