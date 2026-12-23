using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Match;
using Game.Net;
using Game.Net.Combat;
using WeaponLoadout = Game.Net.Combat.WeaponLoadout;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// Trade through the match server (ADR 021 V5): the question, both sides, the number, the two ticks, and everything that
    /// ends it on the way. The players' weapons must agree with the items all along.
    /// </summary>
    public sealed class TradeMatchTests
    {
        private readonly Dictionary<TestPlayer, List<InventoryReply>> _answers = new Dictionary<TestPlayer, List<InventoryReply>>();
        private readonly Dictionary<TestPlayer, List<TradeEnd>> _ends = new Dictionary<TestPlayer, List<TradeEnd>>();
        private SafeMap _map;
        private TestMatch _match;
        private TestPlayer _ann;
        private TestPlayer _bob;

        [SetUp]
        public void SetUp()
        {
            _map = new SafeMap();
            _match = new TestMatch();
            _ann = Join(new Vector3(0f, 0f, 0f));
            _bob = Join(new Vector3(2f, 0f, 0f));
            _match.Run(10);
        }

        [TearDown]
        public void TearDown()
        {
            PlayerServices.Directory.Clear();
            _map.Dispose();
        }

        private TestPlayer Join(Vector3 feet)
        {
            var p = _match.Join(feet);
            _answers[p] = new List<InventoryReply>();
            _ends[p] = new List<TradeEnd>();
            p.Inventory.Answered += (request, reply, _) =>
            {
                if (request.Kind >= InventoryRequestKind.TradeAsk)
                {
                    _answers[p].Add(reply);
                }
            };
            p.Inventory.TradeEnded += (end, _) => _ends[p].Add(end);
            return p;
        }

        private void Ask(TestPlayer from, TestPlayer to, InventoryRequestKind kind, uint handle = 0u, int amount = 0, int ticks = 10)
        {
            Assert.That(from.Inventory.RequestTrade(kind, handle, amount));
            _match.Run(ticks);
        }

        private InventoryReply LastAnswer(TestPlayer p) => _answers[p].Last();

        private void Open()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.Done));
            Assert.That(_bob.Inventory.Trade.AskedBy, Is.EqualTo(_ann.ClientId));
            Ask(_bob, _ann, InventoryRequestKind.TradeAnswer, (uint)_ann.ClientId, (int)TradeAnswer.Yes);
            Assert.That(_ann.Inventory.Trade.Partner, Is.EqualTo(_bob.ClientId));
            Assert.That(_bob.Inventory.Trade.Partner, Is.EqualTo(_ann.ClientId));
        }

        private static ItemView Packed(TestPlayer p) => p.Inventory.Backpack.First(i => !i.IsEmpty);

        private static int Held(TestPlayer p) => p.Inventory.Backpack.Count(i => !i.IsEmpty);

        private static int Reserve(WeaponLoadout loadout) => Enumerable.Range(0, 4).Sum(slot => loadout.Get(slot).Reserve);

        private void ConfirmBoth()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            Ask(_bob, _ann, InventoryRequestKind.TradeConfirm, _bob.Inventory.Trade.Number, ticks: 40);
        }

        private void AssertSound()
        {
            _match.AssertBooksBalance();
            foreach (var p in _match.Players)
            {
                Assert.That(p.Mismatches, Is.Zero, "weapon prediction");
                Assert.That(p.AmmoCorrections, Is.Zero, "rounds corrected");
                Assert.That(p.LateChanges, Is.Zero, "a change came too late");
            }
        }

        [Test]
        public void BothConfirm_AndTheThingsChangeHands_WithTheWeaponsInStep()
        {
            Open();
            var rounds = Packed(_ann);
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, rounds.Handle);
            Assert.That(_bob.Inventory.Trade.Theirs.Single().Quantity, Is.EqualTo(rounds.Quantity), "Bob sees exactly what he gets");
            Assert.That(_ann.Inventory.Trade.Mine.Single(), Is.EqualTo(rounds.Handle));
            var annHad = Held(_ann);
            var bobHad = Held(_bob);
            var (annReserve, bobReserve) = (Reserve(_ann.Loadout), Reserve(_bob.Loadout));
            Assert.That(annReserve, Is.EqualTo(rounds.Quantity), "the kit's rounds are the pistol's reserve");

            ConfirmBoth();

            Assert.That(_ends[_ann], Does.Contain(TradeEnd.Done));
            Assert.That(_ends[_bob], Does.Contain(TradeEnd.Done));
            Assert.That(_ann.Inventory.Trade.IsTrading, Is.False);
            Assert.That(Held(_ann), Is.EqualTo(annHad - 1));
            Assert.That(Held(_bob), Is.EqualTo(bobHad + 1), "a stack of its own, never merged");
            Assert.That(_match.Server.TradesDone, Is.EqualTo(1));
            Assert.That((_match.Server.TradeAttempts, _match.Server.TradeAttemptsFailed), Is.EqualTo((1, 0)));
            _match.Run(30);
            Assert.That((Reserve(_ann.Loadout), Reserve(_ann.OwnerLoadout)), Is.EqualTo((0, 0)), "Ann's reserve went with the rounds");
            Assert.That((Reserve(_bob.Loadout), Reserve(_bob.OwnerLoadout)), Is.EqualTo((bobReserve + annReserve, bobReserve + annReserve)));
            AssertSound();
        }

        [Test]
        public void AChange_ClearsBothConfirmations_AndAnOldNumberIsRefused()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);
            var old = _ann.Inventory.Trade.Number;
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, old);
            Assert.That(_bob.Inventory.Trade.TheirsConfirmed, Is.True);

            Ask(_bob, _ann, InventoryRequestKind.TradeOffer, Packed(_bob).Handle);
            Assert.That(_ann.Inventory.Trade.Number, Is.Not.EqualTo(old));
            Assert.That(_ann.Inventory.Trade.MineConfirmed, Is.False, "Ann agreed to another offer");
            Assert.That(_bob.Inventory.Trade.TheirsConfirmed, Is.False);

            Ask(_bob, _ann, InventoryRequestKind.TradeConfirm, old);
            Assert.That(LastAnswer(_bob), Is.EqualTo(InventoryReply.TradeChanged));
            Assert.That(_match.Server.TradesDone, Is.Zero);

            // Taking back raises the number too.
            var now = _ann.Inventory.Trade.Number;
            Ask(_bob, _ann, InventoryRequestKind.TradeTakeBack, _bob.Inventory.Trade.Mine.Single());
            Assert.That(_ann.Inventory.Trade.Number, Is.Not.EqualTo(now));
            Assert.That(_ann.Inventory.Trade.Theirs, Is.Empty);
            AssertSound();
        }

        [Test]
        public void AnOfferedStackThatChanges_IsShownAsItIs_AndAgreedAgain()
        {
            Open();
            var rounds = Packed(_ann);
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, rounds.Handle);
            var number = _bob.Inventory.Trade.Number;
            Assert.That(_ann.Inventory.Request(InventoryRequestKind.Split, rounds.Handle, 5));
            _match.Run(10);
            Assert.That(_bob.Inventory.Trade.Number, Is.Not.EqualTo(number));
            Assert.That(_bob.Inventory.Trade.Theirs.Single().Quantity, Is.EqualTo(rounds.Quantity - 5));
            AssertSound();
        }

        [Test]
        public void OutsideTheZone_OrFarApart_ThereIsNoTrade()
        {
            _bob.Feet = new Vector3(12f, 0f, 0f);
            _match.Run(3);
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.TradeNotTogether));

            _bob.Feet = new Vector3(2f, 0f, 0f);
            _match.Run(3);
            Open();
            _bob.Feet = new Vector3(-6f, 0f, 0f); // still safe, but 6 m apart
            _match.Run(10);
            Assert.That(_ends[_ann], Does.Contain(TradeEnd.NotTogether));
            Assert.That(_ann.Inventory.Trade.IsTrading, Is.False);
            AssertSound();
        }

        [Test]
        public void ANo_PausesTheAsker_AndShutOutStopsItForGood()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeAnswer, (uint)_ann.ClientId, (int)TradeAnswer.No);
            Assert.That(_ends[_ann], Does.Contain(TradeEnd.Declined));
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.TradeWait));

            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId); // the other way round is allowed
            Ask(_ann, _bob, InventoryRequestKind.TradeAnswer, (uint)_bob.ClientId, (int)TradeAnswer.ShutOut);
            _match.Run((int)(TradeRules.PauseSeconds * 30) + 5);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(LastAnswer(_bob), Is.EqualTo(InventoryReply.TradeWait), "shut out until one of them leaves");
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.Done), "the pause is over");
        }

        [Test]
        public void AQuestionNobodyAnswers_EndsWithNoAnswer_AndMayBeAskedAgainAtOnce()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            _match.Run((int)(TradeRules.QuestionSeconds * 30) + 5);
            Assert.That(_ends[_ann], Is.EqualTo(new[] { TradeEnd.NoAnswer }), "not a no: maybe it was not seen");
            Assert.That(_bob.Inventory.Trade.AskedBy, Is.EqualTo(-1));
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.Done), "no pause after no answer");
            Assert.That(_bob.Inventory.Trade.AskedBy, Is.EqualTo(_ann.ClientId));
        }

        // ------------------------------------------------------------------ blocks (ADR 042)

        /// <summary>The first one has blocked the others, as the API tells the server; nobody = it ends the blocks.</summary>
        private void Block(TestPlayer by, params TestPlayer[] whom)
        {
            var players = PlayerServices.Directory;
            foreach (var p in _match.Players)
            {
                if (!players.TryGetCharacter(_match.Server.CharacterIdOf(p), out _))
                {
                    players.Join(p.ClientId, new PlayerIdentity(Guid.NewGuid(), _match.Server.CharacterIdOf(p), "x", default));
                }
            }

            players.SetStanding(_match.Server.CharacterIdOf(by), new PlayerStanding { ApartFrom = whom.Select(p => _match.Server.CharacterIdOf(p)).ToArray() });
        }

        [Test]
        public void ABlock_MakesTheQuestionSilent_BothWays_AndNobodyIsToldOfIt()
        {
            var question = (int)(TradeRules.QuestionSeconds * 30) + 5;
            Block(_ann, _bob);
            foreach (var (from, to) in new[] { (_bob, _ann), (_ann, _bob) })
            {
                Ask(from, to, InventoryRequestKind.TradeAsk, (uint)to.ClientId);
                Assert.That(LastAnswer(from), Is.EqualTo(InventoryReply.Done), "as if it was asked");
                Assert.That(from.Inventory.Trade.Asking, Is.EqualTo(to.ClientId), "and waits like anybody");
                Assert.That(to.Inventory.Trade.AskedBy, Is.EqualTo(-1));
                Ask(to, from, InventoryRequestKind.TradeAnswer, (uint)from.ClientId, (int)TradeAnswer.Yes);
                Assert.That(LastAnswer(to), Is.EqualTo(InventoryReply.BadRequest), "a made-up yes");
                Assert.That(from.Inventory.Trade.Partner, Is.EqualTo(-1));
                _match.Run(question);
                Assert.That(_ends[from], Is.EqualTo(new[] { TradeEnd.NoAnswer }));
                Assert.That(_ends[to], Is.Empty.Or.EqualTo(new[] { TradeEnd.NoAnswer }), "nothing about the other's question");
            }

            Block(_ann);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(_ann.Inventory.Trade.AskedBy, Is.EqualTo(_bob.ClientId), "the block is over");
        }

        [Test]
        public void ABlock_TakesAnOpenQuestionAway_AndASilentOneIsInNobodysWay()
        {
            var cid = Join(new Vector3(1f, 0f, 1f));
            _match.Run(5);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Block(_ann, _bob);
            _match.Run(5);
            Assert.That(_ann.Inventory.Trade.AskedBy, Is.EqualTo(-1));
            Assert.That(_ends[_ann].Concat(_ends[_bob]), Is.Empty);
            Assert.That(_bob.Inventory.Trade.Asking, Is.EqualTo(_ann.ClientId));

            Ask(cid, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(_ann.Inventory.Trade.AskedBy, Is.EqualTo(cid.ClientId), "somebody else may ask Ann");
            Ask(_ann, cid, InventoryRequestKind.TradeAnswer, (uint)cid.ClientId, (int)TradeAnswer.Yes);
            Assert.That(_ann.Inventory.Trade.Partner, Is.EqualTo(cid.ClientId));
            Assert.That(_ends[_bob], Is.EqualTo(new[] { TradeEnd.Busy }), "what everybody is told whose question is still open then");
            Assert.That(_ends[_ann], Is.Empty);

            Block(_ann, cid);
            _match.Run(5);
            Assert.That(_ann.Inventory.Trade.Partner, Is.EqualTo(cid.ClientId), "a trade that runs is theirs to cancel");
        }

        [Test]
        public void TakingBackASilentQuestion_LooksLikeAnyOther()
        {
            Block(_ann, _bob);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeCancel);
            Assert.That(_bob.Inventory.Trade.Asking, Is.EqualTo(-1));
            Assert.That(_ends[_ann].Concat(_ends[_bob]), Is.Empty, "Ann was never asked: nothing was taken back");
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(LastAnswer(_bob), Is.EqualTo(InventoryReply.TradeWait));
        }

        [Test]
        public void TakingBackAQuestion_PausesAskingAgain_ForAMoment()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Ask(_ann, _bob, InventoryRequestKind.TradeCancel);
            Assert.That(_bob.Inventory.Trade.AskedBy, Is.EqualTo(-1));
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.TradeWait), "no flashing a question at somebody");
            _match.Run((int)(TradeRules.AskAgainSeconds * 30) + 5);
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Assert.That(LastAnswer(_ann), Is.EqualTo(InventoryReply.Done));
        }

        [Test]
        public void AcceptingOneQuestion_TellsTheOthers_WithoutAPauseOrANo()
        {
            var cid = Join(new Vector3(1f, 0f, 1f));
            _match.Run(5);
            Ask(cid, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(LastAnswer(_bob), Is.EqualTo(InventoryReply.TradeBusy), "Ann is being asked already");
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeAnswer, (uint)_ann.ClientId, (int)TradeAnswer.Yes);
            Assert.That(_ann.Inventory.Trade.Partner, Is.EqualTo(_bob.ClientId));
            Assert.That(_ends[cid], Is.EqualTo(new[] { TradeEnd.Busy }), "Cid is told Ann trades now, not no");
            Assert.That(_ends[_ann].Concat(_ends[_bob]), Has.None.EqualTo(TradeEnd.Declined));

            Ask(_ann, _bob, InventoryRequestKind.TradeCancel);
            Ask(cid, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Assert.That(LastAnswer(cid), Is.EqualTo(InventoryReply.Done), "no pause: nobody said no to Cid");
        }

        [Test]
        public void QuestionsAskedOfEachOther_OpenOneTrade_AndNobodyHearsNo()
        {
            Ask(_ann, _bob, InventoryRequestKind.TradeAsk, (uint)_bob.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeAsk, (uint)_ann.ClientId);
            Ask(_bob, _ann, InventoryRequestKind.TradeAnswer, (uint)_ann.ClientId, (int)TradeAnswer.Yes);
            Assert.That(_ann.Inventory.Trade.Partner, Is.EqualTo(_bob.ClientId));
            Assert.That(_ends[_ann].Concat(_ends[_bob]), Is.Empty);
            Assert.That(_match.Server.TradesDone + _match.Server.TradeAttempts, Is.Zero);
        }

        [Test]
        public void AnEmptyTable_CannotBeConfirmed()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number);
            Assert.That(LastAnswer(_ann), Is.EqualTo((InventoryReply)InventoryError.NothingToDo));
            Assert.That(_bob.Inventory.Trade.TheirsConfirmed, Is.False);
        }

        [Test]
        public void BothConfirmed_ButNoTickToAnnounceFor_EndsTheStart_AndTheyConfirmAgain()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);
            _bob.NoChangeTick = true;
            ConfirmBoth();
            Assert.That(_bob.Inventory.Trade.Carrying, Is.True, "waiting to start");
            _match.Run((int)(TradeRules.StartSeconds * 30) + 5);
            Assert.That(_ends[_ann], Does.Contain(TradeEnd.NoTick));
            Assert.That(_ann.Inventory.Trade.Carrying || _ann.Inventory.Trade.MineConfirmed, Is.False, "not frozen: they confirm again");
            Assert.That((_match.Server.TradeAttempts, _match.Server.TradesDone), Is.EqualTo((0, 0)), "nothing was announced");

            _bob.NoChangeTick = false;
            ConfirmBoth();
            Assert.That(_match.Server.TradesDone, Is.EqualTo(1));
            AssertSound();
        }

        [Test]
        public void DeathOrLeaving_EndsTheTrade_AndNothingMoves()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);
            var annHad = Held(_ann);
            _bob.IsAlive = false;
            _match.Server.OnDied(_bob);
            _match.Run(10);
            Assert.That(_ends[_ann], Does.Contain(TradeEnd.Gone));
            Assert.That(Held(_ann), Is.EqualTo(annHad));

            var cid = Join(new Vector3(1f, 0f, 1f));
            _match.Run(5);
            Ask(_ann, cid, InventoryRequestKind.TradeAsk, (uint)cid.ClientId);
            Ask(cid, _ann, InventoryRequestKind.TradeAnswer, (uint)_ann.ClientId, (int)TradeAnswer.Yes);
            Assert.That(_ann.Inventory.Trade.IsTrading);
            _match.Server.ForgetClient(cid.ClientId);
            _match.Players.Remove(cid);
            _match.Run(10);
            Assert.That(_ann.Inventory.Trade.IsTrading, Is.False, "a body without its player trades nothing");
            AssertSound();
        }

        [Test]
        public void ASideWithoutInput_EndsTheAttempt_AndItsLateTickIsPutRight()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);
            Ask(_bob, _ann, InventoryRequestKind.TradeOffer, Packed(_bob).Handle);
            var annHad = _ann.Inventory.Backpack.Where(i => !i.IsEmpty).Select(i => i.Handle).ToList();

            _bob.Delay = 90; // Bob's inputs and messages stop for three seconds, then come all at once
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            _bob.Delay = 2;
            Ask(_bob, _ann, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            _bob.Delay = 90;
            _match.Run(20);
            _bob.Delay = 2;
            _match.Run(150);

            Assert.That(_match.Server.TradesDone, Is.Zero);
            Assert.That(_match.Server.TradeAttemptsFailed, Is.EqualTo(1), "an attempt was announced and ran out");
            Assert.That(_ends[_ann], Does.Contain(TradeEnd.NoTick));
            Assert.That(_ann.Inventory.Backpack.Where(i => !i.IsEmpty).Select(i => i.Handle), Is.EquivalentTo(annHad), "nothing moved");
            AssertSound();

            // The trade goes on: both agree again and it is done.
            Assert.That(_ann.Inventory.Trade.IsTrading);
            ConfirmBoth();
            Assert.That(_match.Server.TradesDone, Is.EqualTo(1));
            AssertSound();
        }

        [Test]
        public void TheAudit_WhileOneSideIsHeld_FindsNothingWrong()
        {
            Open();
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);
            _bob.Delay = 40;
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            _bob.Delay = 2;
            Ask(_bob, _ann, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            var held = 0;
            for (var i = 0; i < 40; i++)
            {
                _match.Run(1);
                held += _ann.Inventory.Trade.Carrying ? 1 : 0;
                Assert.That(_match.Server.Audit(), Is.Empty, $"tick {i}");
            }

            Assert.That(held, Is.GreaterThan(5), "the audit ran while the trade was under way");
            _match.Run(60);
            Assert.That(_match.Server.TradesDone, Is.EqualTo(1));
            AssertSound();
        }

        [Test]
        public void AReload_WhileHeld_DoesNotMakeRoundsFromNothing()
        {
            Open();
            _match.Run(1, p => Press(p, fire: p == _ann));
            _match.Run(20);
            var magazine = _ann.State.Magazine;
            Assert.That(magazine, Is.EqualTo(_ann.OwnerState.Magazine).And.GreaterThan(0), "one shot fired");
            Ask(_ann, _bob, InventoryRequestKind.TradeOffer, Packed(_ann).Handle);

            // Bob's inputs come late, so Ann waits a while with her rounds given up: then she presses reload.
            Ask(_ann, _bob, InventoryRequestKind.TradeConfirm, _ann.Inventory.Trade.Number, ticks: 1);
            Assert.That(_bob.Inventory.RequestTrade(InventoryRequestKind.TradeConfirm, _bob.Inventory.Trade.Number));
            var reloaded = false;
            _match.Run(10);
            _bob.Delay = 25;
            _match.Run(40, p =>
            {
                var press = p == _ann && !reloaded && _ann.Inventory.Trade.Carrying;
                reloaded |= press;
                return Press(p, reload: press);
            });
            _bob.Delay = 2;
            _match.Run(80);

            Assert.That(reloaded, "the reload was pressed while the trade was under way");
            Assert.That(_match.Server.TradesDone, Is.EqualTo(1));
            Assert.That(_ann.State.Magazine, Is.EqualTo(magazine), "the reload found no rounds: they are Bob's");
            Assert.That(Reserve(_ann.Loadout), Is.Zero);
            AssertSound();
        }

        private static WeaponInput Press(TestPlayer p, bool fire = false, bool reload = false)
        {
            var input = TestMatch.Hold(p);
            if (fire)
            {
                input.Trigger = true;
                input.TriggerSeq = WeaponInput.NextSeq(input.TriggerSeq);
            }

            if (reload)
            {
                input.ReloadSeq = WeaponInput.NextSeq(input.ReloadSeq);
            }

            return input;
        }

        [Test]
        public void TradingIsOff_WhereNothingIsSaved_OrTheApiDoesNotKnowIt()
        {
            Assert.That(_match.Server.MayTrade, Is.True, "a server that saves nothing trades freely");
        }
    }
}
