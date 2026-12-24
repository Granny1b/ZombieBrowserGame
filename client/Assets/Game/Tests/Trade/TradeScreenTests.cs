using System;
using System.Linq;
using Game.Inventory;
using Game.Trade.UI;
using NUnit.Framework;
using UnityEngine.InputSystem.Controls;

namespace Game.Tests.Trade
{
    /// <summary>What the trade screen marks, allows and says (ADR 021), without a screen.</summary>
    public sealed class TradeScreenTests
    {
        private static TradeView Trading(uint number, params int[] theirs)
        {
            var view = new TradeView { Partner = 3, Number = number };
            view.Theirs.AddRange(theirs.Select(i => new TradeItem { Item = i, Quantity = 1, LoadedAmmo = -1 }));
            return view;
        }

        [Test]
        public void WhatTheOtherAdds_IsMarkedNew_UntilTheNextLook()
        {
            var table = new TradeTable();
            table.Begin(0f);
            table.Look(Trading(1, 4), 0f);
            Assert.That(table.IsNew(0), "everything is new at first");
            table.Look(Trading(2, 4, 5), 1f);
            Assert.That(table.IsNew(0), Is.False);
            Assert.That(table.IsNew(1), Is.True);
            table.Look(Trading(3, 5, 5), 2f);
            Assert.That((table.IsNew(0), table.IsNew(1)), Is.EqualTo((false, true)), "a second one of the same kind is new");
            table.Look(Trading(3, 5, 5), 9f);
            Assert.That(table.AnyNew, "the same number: nothing to look at again");
        }

        [Test]
        public void Confirming_WaitsAMoment_AfterEveryChange()
        {
            var table = new TradeTable();
            table.Begin(0f);
            var view = Trading(7, 1);
            table.Look(view, 10f);
            Assert.That(table.MayConfirm(view, 10f + TradeRules.ConfirmDelaySeconds - 0.1f), Is.False);
            Assert.That(table.MayConfirm(view, 10f + TradeRules.ConfirmDelaySeconds), Is.True);
            view.Number = 8;
            Assert.That(table.MayConfirm(view, 100f), Is.False, "a number it has not looked at");
            table.Look(view, 100f);
            view.MineConfirmed = true;
            Assert.That(table.MayConfirm(view, 200f), Is.False, "once is enough");
            view.MineConfirmed = false;
            view.Carrying = true;
            Assert.That(table.MayConfirm(view, 200f), Is.False);
        }

        [Test]
        public void AnEmptyTable_CannotBeConfirmed()
        {
            var table = new TradeTable();
            table.Begin(0f);
            var view = Trading(4);
            table.Look(view, 0f);
            Assert.That(table.MayConfirm(view, 100f), Is.False, "nothing on either side");
            view.Mine.Add(17u);
            Assert.That(table.MayConfirm(view, 100f), Is.True, "a present is fine");
        }

        [Test]
        public void TheBackpackList_ScrollsOneRowPerNotch_AndStaysWithinTheList()
        {
            Assert.That(TradeTable.Scroll(0, -120f, 30, 12), Is.EqualTo(1), "down shows later rows");
            Assert.That(TradeTable.Scroll(0, 120f, 30, 12), Is.Zero);
            Assert.That(TradeTable.Scroll(18, -120f, 30, 12), Is.EqualTo(18), "the last page");
            Assert.That(TradeTable.Scroll(18, 0f, 20, 12), Is.EqualTo(8), "the list got shorter");
            Assert.That(TradeTable.Scroll(3, 0f, 5, 12), Is.Zero, "everything fits");
            Assert.That(TradeWords.BackpackPage(0, 12, 8), Is.EqualTo(TradeWords.YourBackpack));
            Assert.That(TradeWords.BackpackPage(12, 12, 30), Does.Contain("13-24 of 30"));
        }

        [Test]
        public void WhenTheTradeEnds_TheScreenStaysOpen_AndOnlyEscapeCloses_WithoutACancel()
        {
            Assert.That(TradeScreenRules.WhileOpen(false, false, false), Is.EqualTo(TradeScreenStep.None),
                "the server's end does not close it: a browser would not give the mouse back");
            Assert.That(TradeScreenRules.WhileOpen(false, true, false), Is.EqualTo(TradeScreenStep.Close), "Escape after the end");
            Assert.That(TradeScreenRules.WhileOpen(false, false, true), Is.EqualTo(TradeScreenStep.None), "nothing left to cancel");
        }

        [Test]
        public void Cancel_OnlyTellsTheServer_AndEscapeCancelsAndCloses()
        {
            Assert.That(TradeScreenRules.WhileOpen(true, false, true), Is.EqualTo(TradeScreenStep.Cancel), "the screen stays");
            Assert.That(TradeScreenRules.WhileOpen(true, true, false), Is.EqualTo(TradeScreenStep.CancelAndClose));
            Assert.That(TradeScreenRules.WhileOpen(true, false, false), Is.EqualTo(TradeScreenStep.None));
        }

        [Test]
        public void ATrade_DoesNotOpenUnderThePauseMenu_ButTheFrameAfterItCloses()
        {
            Assert.That(TradeScreenRules.Opens(true, false, false, true, screenOpen: true, gameScreenOpen: false), Is.False, "the menu is up");
            Assert.That(TradeScreenRules.Opens(true, false, false, true, screenOpen: false, gameScreenOpen: false), Is.True, "it closed");
            Assert.That(TradeScreenRules.Opens(true, false, false, true, screenOpen: true, gameScreenOpen: true), Is.True, "over the inventory");
            Assert.That(TradeScreenRules.Opens(true, false, true, true, false, false), Is.False, "another screen closed it");
            Assert.That(TradeScreenRules.Opens(true, false, false, false, false, false), Is.False, "dead");
        }

        [Test]
        public void YOrN_AnswerAlsoWithTheStashOpen_ButNotWhileTyping_OrUnderTheMenu()
        {
            Assert.That(TradeScreenRules.MayAnswer(true, true, keysAreFree: false, gameScreenOpen: true, typed: false), Is.True, "stash open");
            Assert.That(TradeScreenRules.MayAnswer(true, true, false, true, typed: true), Is.False, "a letter for a text");
            Assert.That(TradeScreenRules.MayAnswer(true, true, false, gameScreenOpen: false, typed: false), Is.False, "the pause menu");
            Assert.That(TradeScreenRules.MayAnswer(true, true, keysAreFree: true, gameScreenOpen: false, typed: false), Is.True, "in the game");
            Assert.That(TradeScreenRules.MayAnswer(false, true, true, false, false), Is.False, "nobody asked");
            Assert.That(TradeScreenRules.MayAnswer(true, false, true, false, false), Is.False, "dead");
        }

        private sealed class LabelledKey : KeyControl
        {
            private readonly string _label;

            public LabelledKey(string label) => _label = label;

            protected override void RefreshConfiguration() => displayName = _label;
        }

        [Test]
        public void ALetterInAText_IsTheKeyWithThatLabel_ElseItsPlace()
        {
            // A German keyboard: at the place of the US Y key stands Z, and the other way round.
            var placeOfY = new LabelledKey("Z");
            var placeOfZ = new LabelledKey("Y");
            Assert.That(LetterKeys.Find(new KeyControl[] { placeOfY, null, placeOfZ }, "Y", placeOfY), Is.SameAs(placeOfZ));

            var russian = new LabelledKey("\u041D");
            Assert.That(LetterKeys.Find(new KeyControl[] { russian }, "Y", russian), Is.SameAs(russian), "no such label: the place");
        }

        [Test]
        public void TheQuestion_HasAKeyThatIsTheSameOnEveryKeyboard()
        {
            Assert.That(TradeScreenRules.AnswerOf(true, false, false, false, false), Is.EqualTo(TradeAnswer.Yes));
            Assert.That(TradeScreenRules.AnswerOf(false, false, true, false, false), Is.EqualTo(TradeAnswer.Yes));
            Assert.That(TradeScreenRules.AnswerOf(false, true, false, false, false), Is.EqualTo(TradeAnswer.No));
            Assert.That(TradeScreenRules.AnswerOf(false, false, false, true, false), Is.EqualTo(TradeAnswer.No));
            Assert.That(TradeScreenRules.AnswerOf(false, true, false, false, true), Is.EqualTo(TradeAnswer.ShutOut));
            Assert.That(TradeScreenRules.AnswerOf(false, false, false, true, true), Is.EqualTo(TradeAnswer.No), "Shift is part of the digit in France");
            Assert.That(TradeScreenRules.AnswerOf(false, false, false, false, true), Is.Null);
            Assert.That(TradeWords.Question("Bo"), Does.Contain("[9] Yes").And.Contain("[0] No"));
        }

        [Test]
        public void EveryEndAndRefusal_HasPlainWords()
        {
            foreach (TradeEnd end in Enum.GetValues(typeof(TradeEnd)))
            {
                Assert.That(TradeWords.Ended(end, true, "Bo"), end == TradeEnd.None ? Is.Empty : Is.Not.Empty, end.ToString());
            }

            foreach (var reply in new[] { InventoryReply.TradeOff, InventoryReply.TradeBusy, InventoryReply.TradeNotTogether, InventoryReply.TradeWait,
                         InventoryReply.TradeFull, InventoryReply.TradeChanged })
            {
                Assert.That(TradeWords.Refused(reply), Is.Not.Empty, reply.ToString());
            }

            Assert.That(TradeWords.Ended(TradeEnd.NoRoom, true, "Bo"), Does.StartWith("Bo's backpack"));
            Assert.That(TradeWords.Ended(TradeEnd.NoRoom, false, "Bo"), Does.StartWith("Your backpack"));
            Assert.That(TradeWords.NameOf("", 4), Is.EqualTo("Player 4"));
        }
    }
}
