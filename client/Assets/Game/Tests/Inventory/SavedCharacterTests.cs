using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Net;
using Game.Net.Combat;
using Game.Persistence;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// The API in short: it keeps what the journal says. Everything goes through JSON as on the wire. The real rules are tested
    /// against the same saving code in <c>backend/Api.Tests</c>.
    /// </summary>
    internal sealed class FakeSaveApi : ISaveApi
    {
        private sealed class Saved
        {
            public bool KitDue = true;
            public CharacterStateDto State;
            public readonly string Account = Guid.NewGuid().ToString();
        }

        private readonly Dictionary<string, Saved> _characters = new Dictionary<string, Saved>();
        private readonly Dictionary<string, (ItemStateDto State, string Definition)> _items =
            new Dictionary<string, (ItemStateDto, string)>();

        private readonly Queue<Action> _answers = new Queue<Action>();
        private long _lastSeq;

        public readonly List<string> Kinds = new List<string>();
        public bool IsDown;
        public bool RefusesJournal;
        public PlayerStandingDto Standing;
        public int StashSlots = 200;

        /// <summary>An API from before ADR 021: its answers have no <c>reasons</c> at all, as a rolled-back API sends them.</summary>
        public bool OldApi;

        /// <summary>What a newer one lists.</summary>
        public string[] Reasons = { ItemReasons.Trade, ItemReasons.Fit, ItemReasons.Unfit };

        /// <summary>The kinds of entries it takes besides the ones from the start (ADR 039).</summary>
        public string[] ExtraKinds = { JournalKinds.Mission };

        /// <summary>What it has of the missions, by character and mission.</summary>
        public readonly Dictionary<(string Character, string Mission), MissionProgressDto> Missions =
            new Dictionary<(string, string), MissionProgressDto>();

        /// <summary>The entries themselves, as they arrived.</summary>
        public readonly List<JournalEntryDto> Entries = new List<JournalEntryDto>();

        private static T Wire<T>(T value) => JsonUtility.FromJson<T>(JsonUtility.ToJson(value));

        /// <summary>The ticket is the character's id.</summary>
        public string NewCharacter()
        {
            var id = Guid.NewGuid().ToString();
            _characters.Add(id, new Saved());
            return id;
        }

        public string AccountOf(string character) => _characters.TryGetValue(character, out var saved) ? saved.Account : string.Empty;

        /// <summary>Of a character, or of the account of a stash.</summary>
        public List<string> Carried(string character) => _items.Where(i => i.Value.State.ownerId == character)
            .Select(i => $"{i.Value.Definition} {i.Value.State.container} {i.Value.State.slot} x{i.Value.State.quantity} " +
                         $"{i.Value.State.durability} {i.Value.State.loadedAmmoId} {i.Value.State.loadedRounds}").OrderBy(s => s).ToList();

        public void Give(string character, string definition, string container, int slot) =>
            _items.Add(Guid.NewGuid().ToString(), (new ItemStateDto
            {
                owner = ItemOwners.Character, ownerId = character, container = container, slot = slot, quantity = 1,
            }, definition));

        /// <summary>Something in the stash of a character's account.</summary>
        public void GiveStash(string character, string definition, int slot) =>
            _items.Add(Guid.NewGuid().ToString(), (new ItemStateDto
            {
                owner = ItemOwners.Stash, ownerId = AccountOf(character), container = string.Empty, slot = slot, quantity = 1, durability = 1,
            }, definition));

        /// <summary>Another game server process: its journal starts at 1.</summary>
        public void Restart()
        {
            Deliver();
            _lastSeq = 0;
        }

        public CharacterStateDto StateOf(string character) => _characters[character].State;

        public bool IsKitDue(string character) => _characters[character].KitDue;

        public void Deliver()
        {
            while (_answers.Count > 0)
            {
                _answers.Dequeue()();
            }
        }

        public void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer)
        {
            var down = IsDown;
            _answers.Enqueue(() => answer(down
                ? new ApiAnswer<StartRunResponse>(0, null)
                : new ApiAnswer<StartRunResponse>(201, OldApi
                    ? JsonUtility.FromJson<StartRunResponse>("{\"runId\":\"run\"}")
                    : Wire(new StartRunResponse { runId = "run", reasons = Reasons, kinds = ExtraKinds }))));
        }

        public void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer)
        {
            if (IsDown)
            {
                _answers.Enqueue(() => answer(new ApiAnswer<JournalResponse>(0, null)));
                return;
            }

            if (RefusesJournal)
            {
                var no = new JournalResponse { lastSeq = _lastSeq, code = ApiErrorCodes.JournalInvalid, error = "test" };
                _answers.Enqueue(() => answer(new ApiAnswer<JournalResponse>(409, Wire(no), no.code)));
                return;
            }

            request = Wire(request);
            Assert.That(request.firstSeq, Is.EqualTo(_lastSeq + 1));
            foreach (var entry in request.entries)
            {
                _lastSeq++;
                Kinds.Add(entry.kind);
                Entries.Add(entry);
                switch (entry.kind)
                {
                    case JournalKinds.Item when entry.item.after.owner == ItemOwners.None:
                        _items.Remove(entry.item.itemId);
                        break;
                    case JournalKinds.Item:
                        _items[entry.item.itemId] = (entry.item.after, entry.item.definitionId);
                        if (entry.item.reason == ItemReasons.StarterKit)
                        {
                            _characters[entry.item.after.ownerId].KitDue = false;
                        }

                        break;
                    case JournalKinds.State: _characters[entry.characterId].State = entry.state; break;
                    case JournalKinds.Mission:
                        Assert.That(!OldApi && ExtraKinds.Contains(entry.kind), "an older API refuses the whole batch for this, and the server stops");
                        Missions[(entry.characterId, entry.mission.missionId)] = entry.mission;
                        break;
                    case JournalKinds.Died:
                        Assert.That(Carried(entry.characterId), Is.Empty);
                        (_characters[entry.characterId].State, _characters[entry.characterId].KitDue) = (null, true);
                        break;
                }
            }

            var answered = OldApi
                ? JsonUtility.FromJson<JournalResponse>("{\"lastSeq\":" + _lastSeq + "}")
                : Wire(new JournalResponse { lastSeq = _lastSeq, reasons = Reasons, kinds = ExtraKinds });
            _answers.Enqueue(() => answer(new ApiAnswer<JournalResponse>(200, answered)));
        }

        public void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer)
        {
            if (!_characters.TryGetValue(request.ticket, out var saved))
            {
                _answers.Enqueue(() => answer(new ApiAnswer<RedeemTicketResponse>(409, null, ApiErrorCodes.TicketRefused)));
                return;
            }

            var found = new RedeemTicketResponse
            {
                accountId = saved.Account, stash = ItemsOf(saved.Account), stashSlots = StashSlots,
                characterId = request.ticket, characterName = "x", kitDue = saved.KitDue, hasState = saved.State != null,
                state = saved.State, standing = Standing, items = ItemsOf(request.ticket),
                missions = OldApi || ExtraKinds.Length == 0 ? null : Missions.Where(m => m.Key.Character == request.ticket).Select(m => m.Value).ToArray(),
            };
            _answers.Enqueue(() => answer(new ApiAnswer<RedeemTicketResponse>(200, Wire(found))));
        }

        private ItemDto[] ItemsOf(string owner) => _items.Where(i => i.Value.State.ownerId == owner).Select(i => new ItemDto
        {
            itemId = i.Key, definitionId = i.Value.Definition, container = i.Value.State.container, slot = i.Value.State.slot,
            quantity = i.Value.State.quantity, durability = i.Value.State.durability,
            loadedAmmoId = i.Value.State.loadedAmmoId, loadedRounds = i.Value.State.loadedRounds,
        }).ToArray();
    }

    /// <summary>The match server with saved characters (ADR 011 S3 to S7).</summary>
    public sealed partial class SavedCharacterTests
    {
        private static readonly SaveOptions Options = new SaveOptions { ServerId = "1", MapId = "test", Build = "test" };

        private FakeSaveApi _api;
        private TestMatch _match;
        private double _now;
        private int _lastClient;
        private List<(int Client, JoinRefusal Why)> _sentAway;

        [SetUp]
        public void Start()
        {
            _api = new FakeSaveApi();
            _lastClient = 0;
            StartServer();
        }

        private void StartServer()
        {
            _now = 0d;
            _sentAway = new List<(int, JoinRefusal)>();
            _match = new TestMatch(server =>
            {
                server.SaveApi = _api;
                server.Clock = () => _now;
                server.SendAway = (client, why) => _sentAway.Add((client, why));
            }, Options);
            Run(5);
        }

        private void Run(int ticks, Func<TestPlayer, WeaponInput> input = null)
        {
            for (var i = 0; i < ticks; i++)
            {
                _now += 1d / 30d;
                _match.Run(1, input);
                _api.Deliver();
            }
        }

        private JoinRefusal? Ask(int client, string ticket, ulong page = 1, bool automatic = false)
        {
            JoinRefusal? answer = null;
            _match.Server.Join(client, ticket, page, automatic, why => answer = why);
            Run(90);
            return answer;
        }

        private TestPlayer Spawn(int client, Vector3 feet = default)
        {
            Assert.That(_match.Server.MaySpawn(client));
            if (_match.Server.StandingBody(client) is TestPlayer old)
            {
                Remove(old);
            }

            var player = new TestPlayer(_match.Server, client) { Feet = feet };
            _match.Players.Add(player);
            Run(10);
            return player;
        }

        private TestPlayer Join(string character, Vector3 feet = default)
        {
            var client = ++_lastClient;
            Assert.That(Ask(client, character), Is.EqualTo(JoinRefusal.None));
            return Spawn(client, feet);
        }

        private void Remove(TestPlayer player)
        {
            _match.Server.RemovePlayer(player);
            _match.Players.Remove(player);
        }

        private void Leave(TestPlayer player)
        {
            _match.Server.ForgetClient(player.ClientId);
            Remove(player);
            Run(90);
        }

        private static string[] Worn(TestPlayer player) =>
            player.Inventory.Equipment.Where(i => !i.IsEmpty).Select(i => TestMatch.Content.Definition(i.Item).Id).ToArray();

        [Test]
        public void ANewCharacter_GetsTheKitOnce_AndComesBackAsItLeft()
        {
            var character = _api.NewCharacter();
            var first = Join(character, new Vector3(3f, 1f, -7f));
            Assert.That(Worn(first), Is.EquivalentTo(new[] { "weapon.pistol_light", "weapon.melee_fireaxe" }));
            Assert.That(_match.Server.TryGetPlace(first.ClientId, out _, out _, out _), Is.False, "nowhere yet: a spawn point");
            Run(60);
            Assert.That(_api.Carried(character), Has.Count.EqualTo(3), "axe, pistol, rounds");

            Shoot(first, 4);
            (first.Yaw, first.HealthCentiHp) = (90f, 4200);
            Leave(first);
            Assert.That(_api.Kinds.TakeLast(2), Is.EqualTo(new[] { JournalKinds.State, JournalKinds.Left }));
            Assert.That(_match.Server.World.Characters, Is.Empty);
            var saved = _api.Carried(character);
            Assert.That(saved, Has.Some.Match($"^weapon.pistol_light equipment 2 x1 0 ammo.9mm {PistolMagazine - 4}$"));

            _api.Restart();
            StartServer();
            Assert.That(Ask(++_lastClient, character), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetPlace(_lastClient, out var feet, out var yaw, out var health));
            Assert.That((feet, yaw, health), Is.EqualTo((new Vector3(3f, 1f, -7f), 90f, 4200)));
            var second = Spawn(_lastClient, feet);
            Assert.That(second.State.Magazine, Is.EqualTo(PistolMagazine - 4));
            Assert.That(second.Inventory.Count(Index("ammo.9mm")), Is.EqualTo(KitRounds));
            Run(60);
            Assert.That(_api.Carried(character), Is.EqualTo(saved));
            _match.AssertBooksBalance();
        }

        private static int Index(string id) => TestMatch.Content.Catalog.IndexOf(id);

        /// <summary>The owner changes these in the Weapon Creator, so no test may know them by heart (ADR 012 E8).</summary>
        private static int KitRounds => TestMatch.Content.Weapons.StarterKit.ReserveOf("ammo.9mm");

        private static int PistolMagazine => TestMatch.Content.Catalog[Index("weapon.pistol_light")].MagazineSize;

        private void Shoot(TestPlayer player, int shots)
        {
            var loaded = player.State.Magazine;
            for (var i = 0; i < shots; i++)
            {
                var pressed = (byte)(player.OwnerState.SeenTriggerSeq + 1 & 3);
                Run(12, p =>
                {
                    var now = TestMatch.Hold(p);
                    now.TriggerSeq = p == player ? pressed : now.TriggerSeq;
                    return now;
                });
            }

            Assert.That(player.State.Magazine, Is.EqualTo(loaded - shots));
        }

        [Test]
        public void AnApiThatWasRolledBack_TurnsTradingOff_AfterItsNextBatch_WithoutARestart()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Run(60);
            Assert.That(_match.Server.MayTrade, "this API takes trades (ADR 021 T6)");

            // The API is rolled back under a running game server: no new run, only the next batch tells it.
            _api.OldApi = true;
            Assert.That(_match.Server.DropCrate(player, new[] { ("helmet.combat", 1) }));
            Run(60);
            Assert.That(_match.Server.MayTrade, Is.False, "an answer without reasons takes trading away");

            _api.OldApi = false;
            Assert.That(_match.Server.DropCrate(player, new[] { ("helmet.combat", 1) }));
            Run(60);
            Assert.That(_match.Server.MayTrade, "the new API again: trading comes back");

            _api.Reasons = new[] { ItemReasons.Fit, ItemReasons.Unfit };
            _api.Restart();
            StartServer();
            Assert.That(_match.Server.MayTrade, Is.False, "not listed from the start: never");
        }

        [Test]
        public void AnApiThatListsNoParts_TurnsFittingOff_AndNothingOfItReachesTheJournal()
        {
            var player = Join(_api.NewCharacter());
            Run(60);
            Assert.That(_match.Server.MayFit, "this API takes parts (ADR 034)");
            var answers = new List<InventoryReply>();
            player.Inventory.Answered += (request, reply, _) => answers.Add(reply);
            Assert.That(_match.Server.DropCrate(player, new[] { ("attachment.silencer", 1), ("attachment.sight_red_dot", 1) }));
            Run(30);
            var crate = player.Inventory.Ground.Values.Last(g => g.Kind == GroundKind.Crate);
            player.Feet = crate.Position;
            player.Inventory.Request(InventoryRequestKind.Open, crate.Handle);
            Run(30);
            foreach (var part in player.Inventory.OpenItems.Where(i => !i.IsEmpty).ToArray())
            {
                player.Inventory.Request(InventoryRequestKind.Pickup, part.Handle);
                Run(30);
            }

            ItemView Packed(string id) => player.Inventory.Backpack.First(i => !i.IsEmpty && i.Item == Index(id));
            ItemView Pistol() => player.Inventory.Equipment[(int)EquipSlot.Sidearm];
            answers.Clear();
            Assert.That(player.Inventory.RequestFit(Packed("attachment.silencer").Handle, Pistol().Handle));
            Run(60);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.Done }));
            Assert.That(Pistol().Parts.IsEmpty, Is.False);
            var fits = _api.Entries.Count(e => e.kind == JournalKinds.Item && e.item.reason == ItemReasons.Fit);
            Assert.That(fits, Is.EqualTo(2), "the part and the weapon");

            _api.Reasons = new[] { ItemReasons.Trade }; // the next answer says so
            Assert.That(_match.Server.DropCrate(player, new[] { ("helmet.combat", 1) }));
            Shoot(player, 1);
            Run(40 * 30);
            Assert.That(_match.Server.MayFit, Is.False);
            answers.Clear();
            Assert.That(player.Inventory.RequestFit(Packed("attachment.sight_red_dot").Handle, Pistol().Handle));
            Run(30);
            Assert.That(player.Inventory.RequestUnfit(Pistol().Handle, 1));
            Run(40 * 30);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.PartsOff, InventoryReply.PartsOff }));
            Assert.That(_api.Entries.Count(e => e.kind == JournalKinds.Item && (e.item.reason == ItemReasons.Fit || e.item.reason == ItemReasons.Unfit)),
                Is.EqualTo(fits));
            Assert.That(player.Inventory.Count(Index("attachment.sight_red_dot")), Is.EqualTo(1));
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Ready));
        }

        [Test]
        public void AnApiFromBeforeTheParts_StopsTheServer_BeforeAnybodyJoins()
        {
            foreach (var reasons in new[] { null, new[] { ItemReasons.Trade } })
            {
                (_api.OldApi, _api.Reasons) = (reasons == null, reasons);
                _api.Restart();
                LogAssert.Expect(LogType.Error, new Regex("update the API first"));
                StartServer();
                Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Failed));
                Assert.That(Ask(1, _api.NewCharacter()), Is.EqualTo(JoinRefusal.NotReady));
                Assert.That(_api.Entries, Is.Empty);
            }
        }

        [Test]
        public void AMissionsCrate_GoesThroughTheSameBooks_AndWhatIsTakenIsSaved()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Assert.That(_match.Server.CharacterOf(player.ClientId), Is.EqualTo(Guid.Parse(character)));
            Assert.That(_match.Server.CharacterOf(player.ClientId + 1), Is.EqualTo(Guid.Empty));
            Assert.That(_match.Server.DropCrate(player, new[] { ("helmet.combat", 1) }));
            Run(60);
            Assert.That(_api.Carried(character), Has.None.StartsWith("helmet.combat"));
            player.Inventory.Request(InventoryRequestKind.Open, player.Inventory.Ground.Values.Single().Handle);
            Run(10);
            player.Inventory.Request(InventoryRequestKind.Pickup, player.Inventory.OpenItems.First(i => !i.IsEmpty).Handle);
            Run(60);
            Assert.That(_api.Carried(character), Has.Some.StartsWith("helmet.combat"));
            _match.AssertBooksBalance();
        }

        [Test]
        public void WithoutATicket_OrBeforeTheApiAnswered_NobodyGetsIn()
        {
            Assert.That(Ask(1, string.Empty), Is.EqualTo(JoinRefusal.LoginNeeded));
            Assert.That(Ask(1, "nonsense"), Is.EqualTo(JoinRefusal.TicketRefused));
            Assert.That(_match.Server.MaySpawn(1), Is.False);

            _api = new FakeSaveApi { IsDown = true };
            StartServer();
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Starting));
            Assert.That(Ask(1, _api.NewCharacter()), Is.EqualTo(JoinRefusal.NotReady));
        }

        [Test]
        public void AnotherWindow_TakesThePlayerOver_WithEveryRoundAndWhereItStands()
        {
            var character = _api.NewCharacter();
            var old = Join(character, new Vector3(5f, 0f, 5f));
            Shoot(old, 2);
            old.HealthCentiHp = 5000;

            // A forgotten tab comes back by itself: it may not.
            Assert.That(Ask(8, character, page: 2, automatic: true), Is.EqualTo(JoinRefusal.TakenOver));
            Assert.That(_sentAway, Is.Empty);

            Assert.That(Ask(9, character, page: 2), Is.EqualTo(JoinRefusal.None));
            Assert.That(_sentAway, Is.EqualTo(new[] { (old.ClientId, JoinRefusal.TakenOver) }));
            Assert.That(_match.Server.MaySpawn(old.ClientId), Is.False);
            Assert.That(_match.Server.StandingBody(9), Is.SameAs(old));
            Remove(old);
            Assert.That(_match.Server.TryGetPlace(9, out var feet, out _, out var health));
            Assert.That((feet, health), Is.EqualTo((new Vector3(5f, 0f, 5f), 5000)));
            var now = Spawn(9, feet);
            Assert.That(now.State.Magazine, Is.EqualTo(PistolMagazine - 2));
            _match.Server.ForgetClient(old.ClientId); // its connection closes a moment later
            Run(60);
            Assert.That(_match.Server.MaySpawn(9));
            Assert.That(_api.Kinds, Has.None.EqualTo(JournalKinds.Left));
            _match.AssertBooksBalance();
        }

        [Test]
        public void ItsOwnPage_ComesBackByItself_WhileTheOldConnectionStillHangs()
        {
            var character = _api.NewCharacter();
            var old = Join(character);
            Assert.That(Ask(9, character, page: 1, automatic: true), Is.EqualTo(JoinRefusal.None));
            Assert.That(_sentAway, Has.Count.EqualTo(1));
            Assert.That(_match.Server.StandingBody(9), Is.SameAs(old));
        }

        [Test]
        public void Death_LeavesTheItems_AndTheNextLifeStartsOver([Values] bool hadItems)
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            if (!hadItems)
            {
                foreach (var item in player.Inventory.Equipment.Concat(player.Inventory.Backpack).Where(i => !i.IsEmpty).ToList())
                {
                    Assert.That(player.Inventory.Request(InventoryRequestKind.Drop, item.Handle));
                    Run(30);
                }

                Assert.That(_api.Carried(character), Is.Empty);
            }

            player.IsAlive = false;
            player.HealthCentiHp = 0;
            _match.Server.OnDied(player);
            Run(60);
            Assert.That(_api.Carried(character), Is.Empty);
            Assert.That(_api.IsKitDue(character));
            Assert.That(_api.StateOf(character), Is.Null);

            Remove(player);
            Assert.That(_match.Server.TryGetPlace(player.ClientId, out _, out _, out _), Is.False);
            var next = Spawn(player.ClientId);
            Run(60);
            Assert.That(Worn(next), Has.Length.EqualTo(2));
            Assert.That(_api.Carried(character), Has.Count.EqualTo(3));
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Ready));
            _match.AssertBooksBalance();
        }

        [Test]
        public void WhoLeavesDead_HasNoPlaceToComeBackTo()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            player.IsAlive = false;
            _match.Server.OnDied(player);
            Leave(player);
            Assert.That(_api.StateOf(character), Is.Null);
            Assert.That(_api.Kinds.Last(), Is.EqualTo(JournalKinds.Left));
            Assert.That(Worn(Join(character)), Has.Length.EqualTo(2), "a new life");
        }

        [Test]
        public void APlayerIsStoredEveryMinute_WithTheRoundsItFired()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Shoot(player, 3);
            Run(63 * 30);
            Assert.That(_api.StateOf(character), Is.Not.Null);
            Assert.That(_api.Carried(character), Has.Some.Match("pistol_light.* 12$"));
            Assert.That(_api.Kinds.Count(k => k == JournalKinds.State), Is.InRange(1, 3));
        }

        [Test]
        public void AnItemThisBuildDoesNotKnow_KeepsTheCharacterOut_AndUntouched()
        {
            var character = _api.NewCharacter();
            _api.Give(character, "weapon.from_the_future", ItemContainers.Backpack, 0);
            LogAssert.Expect(LogType.Error, new Regex("cannot be loaded"));
            Assert.That(Ask(1, character), Is.EqualTo(JoinRefusal.UnknownItems));
            Assert.That(_match.Server.MaySpawn(1), Is.False);
            Run(60);
            Assert.That(_api.Carried(character), Has.Count.EqualTo(1));
            Assert.That(_api.Kinds, Is.EqualTo(new[] { JournalKinds.Left }));
        }

        [Test]
        public void WhenTheServerStops_EverythingIsStoredFirst()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Shoot(player, 1);
            Assert.That(_match.Server.Stop(), Is.False, "somebody is here still");
            Remove(player);
            for (var i = 0; i < 60 && !_match.Server.Stop(); i++)
            {
                Run(1);
            }

            Assert.That(_match.Server.Stop());
            Assert.That(_api.Carried(character), Has.Some.Match("pistol_light.* 14$"));
            Assert.That(_api.Kinds.Last(), Is.EqualTo(JournalKinds.Left));
        }

        [Test]
        public void ARefusedJournal_MeansNothingIsSavedAnyMore()
        {
            Join(_api.NewCharacter());
            _api.RefusesJournal = true;
            LogAssert.ignoreFailingMessages = true;
            Run(120);
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Failed));
        }

        [Test]
        public void WhenTheApiIsGone_ThePlayersPlayOn_AndNothingIsLost()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            _api.IsDown = true;
            Shoot(player, 2);
            Run(40 * 30);
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Stalled));
            Assert.That(Ask(7, _api.NewCharacter()), Is.EqualTo(JoinRefusal.NotReady));

            _api.IsDown = false;
            Leave(player);
            Run(15 * 30);
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Ready));
            Assert.That(_api.Carried(character), Has.Some.Match("pistol_light.* 13$"));
        }
    }
}
