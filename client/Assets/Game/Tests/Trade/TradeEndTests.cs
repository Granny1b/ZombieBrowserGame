using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.Trade.UI;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Trade
{
    /// <summary>
    /// Whom the screen names when a trade or question ends (ADR 021). The message with the end names nobody any more. These
    /// players never saw the prompt of the F key: at the stash chest that key belongs to the chest.
    /// </summary>
    public sealed class TradeEndTests
    {
        private const int Bo = 3, Kim = 4;

        private ClientInventory _inventory;
        private GameObject _hud;
        private TradeScreen _screen;

        [SetUp]
        public void SetUp()
        {
            ClientPlayers.Clear();
            Know(Bo, "Bo");
            Know(Kim, "Kim");
            _inventory = new ClientInventory();
            _hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            var layer = (RectTransform)_hud.transform;
            _screen = new TradeScreen(_inventory);
            _screen.Build(new HudContext { Under = layer, Over = layer, Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") });
        }

        [TearDown]
        public void TearDown()
        {
            _screen.Dispose();
            Object.DestroyImmediate(_hud);
            ClientPlayers.Clear();
        }

        private static void Know(int id, string name) =>
            ClientPlayers.Apply(new List<RosterEntry> { new RosterEntry { ClientId = (ushort)id, Name = name } });

        private static void Leaves(int id) =>
            ClientPlayers.Apply(new List<RosterEntry> { new RosterEntry { ClientId = (ushort)id, Flags = RosterFlags.Gone } });

        /// <summary>A message of the server.</summary>
        private void Tell(int partner = -1, int asking = -1, int askedBy = -1, TradeEnd end = TradeEnd.None, bool theirs = false)
        {
            var message = new InventoryMessage { HasTrade = true };
            message.Trade.Partner = partner;
            message.Trade.Asking = asking;
            message.Trade.AskedBy = askedBy;
            message.Trade.Ended = end;
            message.Trade.EndedTheirs = theirs;
            _inventory.Apply(message);
        }

        /// <summary>A frame without a living player: then the panel stays shut, and the line says it.</summary>
        private void Frame() => _screen.Update(new HudFrame(null, null, false, false, Time.unscaledTime));

        private string Line()
        {
            Frame();
            return _screen.Line;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WhoCancels_IsThePartner_WhoeverAsked(bool iAsked)
        {
            Tell(asking: iAsked ? Bo : -1, askedBy: iAsked ? -1 : Bo);
            Frame();
            Tell(partner: Bo);
            Frame();
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ATradeThatIsOverBeforeTheClientHearsOfIt_WasWithTheOneOfTheQuestion(bool iAsked)
        {
            Tell(asking: iAsked ? Bo : -1, askedBy: iAsked ? -1 : Bo);
            Frame();
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."));
        }

        [Test]
        public void TheNextTradeInTheSameMessage_DoesNotTakeTheBlame()
        {
            Tell(partner: Bo);
            Frame();
            Tell(partner: Kim, end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."));
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Kim cancelled the trade."));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WhoTradesWithSomebodyElse_IsTheOneOfTheQuestion(bool iAsked)
        {
            Tell(asking: iAsked ? Bo : -1, askedBy: iAsked ? -1 : Bo);
            Frame();
            Tell(end: TradeEnd.Busy);
            Assert.That(Line(), Is.EqualTo("Bo is trading with somebody else now."));
        }

        [Test]
        public void OfTwoQuestions_TheOneThatIsGoneIsMeant()
        {
            Tell(asking: Bo, askedBy: Kim);
            Frame();
            Tell(askedBy: Kim, end: TradeEnd.Busy);
            Assert.That(Line(), Does.StartWith("Bo is trading"));

            Tell(asking: Bo, askedBy: Kim);
            Frame();
            Tell(asking: Bo, end: TradeEnd.Busy);
            Assert.That(Line(), Does.StartWith("Kim is trading"));

            // I said yes to Kim in the same moment: that question is no more, but Kim trades with me.
            Tell(asking: Bo, askedBy: Kim);
            Frame();
            Tell(partner: Kim, end: TradeEnd.Busy);
            Assert.That(Line(), Does.StartWith("Bo is trading"));
        }

        [Test]
        public void WhenItCouldBeEither_NobodyIsNamed()
        {
            Tell(asking: Bo, askedBy: Kim);
            Frame();
            Tell(end: TradeEnd.Busy);
            Assert.That(Line(), Is.EqualTo("The other player is trading with somebody else now."));
        }

        [Test]
        public void SeveralMessagesInOneFrame_NeverNameSomebodyElse()
        {
            Tell(askedBy: Bo);
            Frame();
            Tell(askedBy: Kim);
            Tell(end: TradeEnd.Busy);
            Assert.That(Line(), Does.StartWith("The other player is trading"), "Kim's question was never looked at");

            Tell(partner: Bo);
            Frame();
            Tell(partner: Bo);
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."), "a trade does not change its partner");
        }

        [Test]
        public void WhoHasLeft_KeepsTheNameThatWasShown()
        {
            Tell(partner: Bo);
            Frame();
            Leaves(Bo);
            Frame();
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."));

            Tell(asking: Kim);
            Frame();
            Leaves(Kim);
            Tell(end: TradeEnd.Busy);
            Assert.That(Line(), Does.StartWith("Kim is trading"));
        }

        [Test]
        public void AClientNumberThatIsUsedAgain_HasNotTheNameFromBefore()
        {
            Tell(partner: Bo);
            Frame();
            Tell(end: TradeEnd.Done);
            Leaves(Bo);
            Frame();
            Know(Bo, "Liv");
            Tell(partner: Bo);
            Frame();
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Liv cancelled the trade."));
        }

        [Test]
        public void ANameThatComesLate_IsUsed_AndWithoutOneItIsTheNumber()
        {
            const int late = 9;
            Tell(partner: late);
            Frame();
            Know(late, "Liv");
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Liv cancelled the trade."));

            Leaves(late);
            Frame();
            Tell(partner: late);
            Frame();
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Player 9 cancelled the trade."));
        }

        [Test]
        public void AnAttemptThatFailed_NamesThePartner_AndTheTradeGoesOn()
        {
            Tell(partner: Bo);
            Tell(partner: Bo, end: TradeEnd.NoRoom, theirs: true);
            Assert.That(Line(), Does.StartWith("Bo's backpack"));
            Tell(end: TradeEnd.CancelledByOther);
            Assert.That(Line(), Is.EqualTo("Bo cancelled the trade."));
        }
    }
}
