using System;
using System.Collections.Generic;
using Game.Contracts.Items;
using Game.Inventory.Server;
using Game.Net;
using Game.Net.Combat;
using Game.Persistence;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// Trade between two players in a safe zone (ADR 021). Nothing moves before both have confirmed the same offer; then each
    /// gives up the offered rounds at one of its own input ticks (T4), and when both have, one operation of the
    /// <see cref="InventoryWorld"/> swaps the offers: one group in the journal, so never one side alone.
    /// </summary>
    public sealed partial class InventoryServer
    {
        private enum TradeStep : byte
        {
            /// <summary>Both may change their side; nothing is reserved.</summary>
            Open,

            /// <summary>Both confirmed the same number: waiting for a moment when neither has a change under way.</summary>
            Starting,

            /// <summary>Both were told what leaves them, each for an input tick of its own: waiting for both ticks.</summary>
            Announced,
        }

        private sealed class TradeSide
        {
            public Character Character;

            /// <summary>The connection that started: another one, even with the same number, ends the trade.</summary>
            public Client Client;

            /// <summary>Copies of the offered items, exactly as the other one is shown them.</summary>
            public readonly List<ItemInstance> Offer = new List<ItemInstance>();

            /// <summary>The number this side agreed to, 0 = none.</summary>
            public uint Confirmed;

            /// <summary>Gave up its rounds at its tick and waits for the other one.</summary>
            public bool Held;
        }

        private sealed class TradeDeal
        {
            public readonly TradeSide A = new TradeSide();
            public readonly TradeSide B = new TradeSide();
            public uint Number;
            public TradeStep Step;
            public uint LastInput;

            /// <summary>The attempt that was announced; a tick of an older one finds it changed.</summary>
            public object Attempt;

            public uint AttemptEnds;

            public TradeSide SideOf(Character character) => A.Character == character ? A : B;

            public TradeSide Other(TradeSide side) => side == A ? B : A;
        }

        private sealed class TradeQuestion
        {
            public Character From;
            public Client FromClient;
            public Character To;
            public Client ToClient;
            public uint Ends;

            /// <summary>
            /// One of the two has blocked the other (ADR 042): the one asked is never shown it, and to the asker it is a
            /// question nobody answers, so that nobody learns of a block from here.
            /// </summary>
            public bool Silent;
        }

        /// <summary>What the trade means for one character, for its client's view.</summary>
        /// <summary>(asker, asked): the asker may not ask again before the tick (30 s after a "no", 5 s after taking it back; none after no answer).
        /// By character id: a respawn is a new object, the same person.</summary>
        private readonly Dictionary<(Guid, Guid), uint> _tradePauses = new Dictionary<(Guid, Guid), uint>();

        /// <summary>(who said "never", whom): for as long as this server runs.</summary>
        private readonly HashSet<(Guid, Guid)> _shutOut = new HashSet<(Guid, Guid)>();

        private sealed class TradeState
        {
            public TradeDeal Deal;
            public TradeQuestion Asking;
            public TradeQuestion Asked;

            public bool Dirty;
            public TradeEnd Ended;
            public bool EndedTheirs;
        }

        private readonly List<TradeDeal> _deals = new List<TradeDeal>();
        private readonly List<TradeQuestion> _questions = new List<TradeQuestion>();
        private readonly List<ItemChange> _leaving = new List<ItemChange>();
        private uint _tradeNumbers;
        private int _tradesDone;
        private int _tradesEnded;
        private int _tradeAttempts;
        private int _tradeAttemptsFailed;

        internal int TradesDone => _tradesDone;

        internal int TradeAttempts => _tradeAttempts;

        internal int TradeAttemptsFailed => _tradeAttemptsFailed;

        /// <summary>
        /// Trading is possible only while the server saves normally, or saves nothing at all, and only if its API knows the
        /// reason (T5, T6). While the API is silent a trade could be undone by the end of the run.
        /// </summary>
        internal bool MayTrade => _link == null || _link.State == SaveState.Ready && _link.Knows(ItemReasons.Trade);

        private static uint Ticks(float seconds) => (uint)Mathf.CeilToInt(seconds * TickRate);

        // ------------------------------------------------------------------ requests

        /// <summary>Trade requests do not wait in the queue: none of them changes an item.</summary>
        private void ReceiveTrade(Client client, Character character, in InventoryRequest request)
        {
            var reply = HandleTrade(client, character, request);
            Answer(client, request.Id, reply, 0);
        }

        private InventoryReply HandleTrade(Client client, Character character, in InventoryRequest request)
        {
            var mine = character.Trade;
            if (mine.Deal != null)
            {
                Refresh(mine.Deal);
                mine.Deal.LastInput = _tick;
            }

            switch (request.Kind)
            {
                case InventoryRequestKind.TradeAsk:
                    return Ask(client, character, (int)Math.Min(request.Handle, int.MaxValue));
                case InventoryRequestKind.TradeAnswer:
                    return AnswerQuestion(character, (int)Math.Min(request.Handle, int.MaxValue), (TradeAnswer)Math.Min(request.Amount, 255));
                case InventoryRequestKind.TradeCancel:
                    if (mine.Deal != null)
                    {
                        EndDeal(mine.Deal, character, TradeEnd.CancelledByMe);
                    }
                    else if (mine.Asking != null)
                    {
                        Pause(character, mine.Asking.To, TradeRules.AskAgainSeconds); // no flashing a question at somebody
                        Drop(mine.Asking, TradeEnd.None, TradeEnd.Declined);
                    }

                    return InventoryReply.Done;
            }

            var deal = mine.Deal;
            if (deal == null)
            {
                return InventoryReply.NotOpen;
            }

            var side = deal.SideOf(character);
            if (deal.Step == TradeStep.Announced)
            {
                return InventoryReply.TradeBusy; // being carried out: only cancelling is possible
            }

            switch (request.Kind)
            {
                case InventoryRequestKind.TradeOffer:
                    if (!_items.TryGetValue(request.Handle, out var id) || !_world.TryFind(id, out var at, out var item) ||
                        at.Container != character.Items.Backpack.Id)
                    {
                        return (InventoryReply)InventoryError.ItemGone;
                    }

                    if (side.Offer.Exists(o => o.Id == id))
                    {
                        return (InventoryReply)InventoryError.NothingToDo;
                    }

                    if (side.Offer.Count >= TradeRules.MaxOffers)
                    {
                        return InventoryReply.TradeFull;
                    }

                    side.Offer.Add(item);
                    Changed(deal);
                    return InventoryReply.Done;

                case InventoryRequestKind.TradeTakeBack:
                    if (!_items.TryGetValue(request.Handle, out var back) || side.Offer.RemoveAll(o => o.Id == back) == 0)
                    {
                        return (InventoryReply)InventoryError.ItemGone;
                    }

                    Changed(deal);
                    return InventoryReply.Done;

                case InventoryRequestKind.TradeConfirm:
                    if (request.Handle != deal.Number)
                    {
                        return InventoryReply.TradeChanged; // the client shows the new offer
                    }

                    if (deal.A.Offer.Count == 0 && deal.B.Offer.Count == 0)
                    {
                        return (InventoryReply)InventoryError.NothingToDo; // an empty table is no trade
                    }

                    side.Confirmed = deal.Number;
                    MarkTrade(deal);
                    return InventoryReply.Done;

                default:
                    return InventoryReply.BadRequest;
            }
        }

        private InventoryReply Ask(Client client, Character asker, int otherClientId)
        {
            if (!MayTrade)
            {
                return InventoryReply.TradeOff;
            }

            if (!_clients.TryGetValue(otherClientId, out var otherClient) || otherClient.Character is not { } other || other == asker)
            {
                return InventoryReply.BadRequest;
            }

            var why = MayMeet(asker, client, other, otherClient);
            if (why != InventoryReply.Done)
            {
                return why;
            }

            if (asker.Trade.Asking != null || other.Trade.Asked != null && other.Trade.Asked.From != asker)
            {
                return InventoryReply.TradeBusy;
            }

            if (_shutOut.Contains((other.Id, asker.Id)) ||
                _tradePauses.TryGetValue((asker.Id, other.Id), out var until) && _tick < until)
            {
                return InventoryReply.TradeWait;
            }

            var question = new TradeQuestion
            {
                From = asker, FromClient = client, To = other, ToClient = otherClient, Ends = _tick + Ticks(TradeRules.QuestionSeconds),
                Silent = AreApart(asker, other),
            };
            _questions.Add(question);
            asker.Trade.Asking = question;
            asker.Trade.Dirty = true;
            if (!question.Silent)
            {
                other.Trade.Asked = question;
                other.Trade.Dirty = true;
            }

            return InventoryReply.Done;
        }

        private static bool AreApart(Character a, Character b)
        {
            var players = PlayerServices.Directory;
            return players.TryGetCharacter(a.Id, out var one) && players.TryGetCharacter(b.Id, out var two) && players.AreApart(one, two);
        }

        /// <summary>A block came while the question was open: it goes from the screen of the one asked.</summary>
        private static void Silence(TradeQuestion question)
        {
            question.Silent = true;
            if (question.To.Trade.Asked == question)
            {
                question.To.Trade.Asked = null;
                question.To.Trade.Dirty = true;
            }
        }

        /// <summary>Whether these two could trade now: both playing, neither busy, in a safe zone and close together.</summary>
        private InventoryReply MayMeet(Character a, Client clientOfA, Character b, Client clientOfB)
        {
            if (!IsPlaying(a, clientOfA) || !IsPlaying(b, clientOfB))
            {
                return InventoryReply.Dead;
            }

            if (a.Trade.Deal != null || b.Trade.Deal != null)
            {
                return InventoryReply.TradeBusy;
            }

            return AreTogether(a, b) ? InventoryReply.Done : InventoryReply.TradeNotTogether;
        }

        private InventoryReply AnswerQuestion(Character answerer, int askerClientId, TradeAnswer answer)
        {
            var question = answerer.Trade.Asked;
            if (question == null || question.From.Player.ClientId != askerClientId || question.To != answerer)
            {
                return InventoryReply.BadRequest;
            }

            if (answer != TradeAnswer.Yes)
            {
                if (answer == TradeAnswer.ShutOut)
                {
                    _shutOut.Add((answerer.Id, question.From.Id));
                }

                Drop(question, TradeEnd.Declined, TradeEnd.None);
                return InventoryReply.Done;
            }

            if (AreApart(question.From, answerer))
            {
                Silence(question);
                return InventoryReply.Done;
            }

            if (!MayTrade)
            {
                return InventoryReply.TradeOff;
            }

            var why = MayMeet(question.From, question.FromClient, answerer, question.ToClient);
            if (why != InventoryReply.Done)
            {
                return why;
            }

            Drop(question, TradeEnd.None, TradeEnd.None);
            foreach (var busy in new[] { question.From, answerer })
            {
                // Nobody said no: the others are told that these two trade now, and may ask again later.
                if (busy.Trade.Asking is { } asking)
                {
                    var crossed = asking.To == question.From || asking.To == answerer;
                    Drop(asking, TradeEnd.None, crossed ? TradeEnd.None : TradeEnd.Busy);
                }

                if (busy.Trade.Asked is { } asked)
                {
                    var crossed = asked.From == question.From || asked.From == answerer;
                    Drop(asked, crossed ? TradeEnd.None : TradeEnd.Busy, TradeEnd.None);
                }
            }

            for (var i = _questions.Count - 1; i >= 0; i--)
            {
                if (_questions[i].Silent && (_questions[i].To == question.From || _questions[i].To == answerer))
                {
                    Drop(_questions[i], TradeEnd.Busy, TradeEnd.None); // as for a question that was seen
                }
            }

            var deal = new TradeDeal { Number = ++_tradeNumbers, LastInput = _tick };
            (deal.A.Character, deal.A.Client) = (question.From, question.FromClient);
            (deal.B.Character, deal.B.Client) = (answerer, question.ToClient);
            question.From.Trade.Deal = answerer.Trade.Deal = deal;
            _deals.Add(deal);
            MarkTrade(deal);
            return InventoryReply.Done;
        }

        private void Pause(Character asker, Character asked, float seconds)
        {
            var until = _tick + Ticks(seconds);
            if (!_tradePauses.TryGetValue((asker.Id, asked.Id), out var now) || now < until)
            {
                _tradePauses[(asker.Id, asked.Id)] = until;
            }

            if (_tradePauses.Count > 4096) // a long-running server: forget the pauses that are over
            {
                foreach (var key in new List<(Guid, Guid)>(_tradePauses.Keys))
                {
                    if (_tradePauses[key] <= _tick)
                    {
                        _tradePauses.Remove(key);
                    }
                }
            }
        }

        /// <param name="toAsker">What the asker is told.</param>
        /// <param name="toAsked">What the one asked is told.</param>
        private void Drop(TradeQuestion question, TradeEnd toAsker, TradeEnd toAsked)
        {
            _questions.Remove(question);
            if (question.From.Trade.Asking == question)
            {
                question.From.Trade.Asking = null;
            }

            if (question.To.Trade.Asked == question)
            {
                question.To.Trade.Asked = null;
            }

            if (toAsker == TradeEnd.Declined)
            {
                Pause(question.From, question.To, TradeRules.PauseSeconds);
            }

            Tell(question.From, toAsker, false);
            if (!question.Silent)
            {
                Tell(question.To, toAsked, false);
            }
        }

        private static void Tell(Character character, TradeEnd ended, bool theirs)
        {
            character.Trade.Dirty = true;
            if (ended != TradeEnd.None)
            {
                character.Trade.Ended = ended;
                character.Trade.EndedTheirs = theirs;
            }
        }

        // ------------------------------------------------------------------ every tick

        private void TickTrades()
        {
            for (var i = _questions.Count - 1; i >= 0; i--)
            {
                var question = _questions[i];
                if (!IsPlaying(question.From, question.FromClient) || !IsPlaying(question.To, question.ToClient))
                {
                    Drop(question, TradeEnd.Gone, TradeEnd.None);
                }
                else if (_tick >= question.Ends)
                {
                    Drop(question, TradeEnd.NoAnswer, TradeEnd.None); // no pause: maybe the question was not seen
                }
                else if (!question.Silent && AreApart(question.From, question.To))
                {
                    Silence(question);
                }
            }

            for (var i = _deals.Count - 1; i >= 0; i--)
            {
                var deal = _deals[i];
                var end = Check(deal);
                if (end != TradeEnd.None)
                {
                    EndDeal(deal, null, end);
                    continue;
                }

                Refresh(deal);
                Advance(deal);
            }
        }

        /// <summary>Everything that ends a trade (T5). <see cref="TradeEnd.None"/> = it goes on.</summary>
        private TradeEnd Check(TradeDeal deal)
        {
            if (!IsPlaying(deal.A.Character, deal.A.Client) || !IsPlaying(deal.B.Character, deal.B.Client))
            {
                return TradeEnd.Gone;
            }

            if (!AreTogether(deal.A.Character, deal.B.Character))
            {
                return TradeEnd.NotTogether;
            }

            if (!MayTrade)
            {
                return TradeEnd.NotSaving;
            }

            return _tick - deal.LastInput > Ticks(TradeRules.IdleSeconds) ? TradeEnd.Idle : TradeEnd.None;
        }

        /// <summary>
        /// The client still plays this very character, through the connection that started (T5): a body stands for 15 s
        /// without its player and is alive, and client numbers are used again.
        /// </summary>
        private bool IsPlaying(Character character, Client client) =>
            !character.Dead && character.Player.IsAlive && _characters.TryGetValue(character.Player, out var same) && same == character &&
            _clients.TryGetValue(character.Player.ClientId, out var now) && now == client && client.Character == character;

        private static bool AreTogether(Character a, Character b) =>
            MapInfo.IsSafe(a.Player.Feet) && MapInfo.IsSafe(b.Player.Feet) &&
            (a.Player.Feet - b.Player.Feet).sqrMagnitude <= TradeRules.Metres * TradeRules.Metres;

        /// <summary>
        /// Compares every offered item with its copy (T2): one that left the backpack goes off the table, one that changed
        /// in any way (a reload took rounds) is shown as it is now. Either raises the number.
        /// </summary>
        private void Refresh(TradeDeal deal)
        {
            var changed = Refresh(deal.A) | Refresh(deal.B);
            if (changed)
            {
                Changed(deal);
            }
        }

        private bool Refresh(TradeSide side)
        {
            var changed = false;
            for (var i = side.Offer.Count - 1; i >= 0; i--)
            {
                var copy = side.Offer[i];
                if (!_world.TryFind(copy.Id, out var at, out var now) || at.Container != side.Character.Items.Backpack.Id)
                {
                    side.Offer.RemoveAt(i);
                    changed = true;
                }
                else if (!now.Equals(copy))
                {
                    side.Offer[i] = now;
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>A change on either side: a new number, and neither has agreed to it. An attempt under way is over.</summary>
        private void Changed(TradeDeal deal)
        {
            deal.Number = ++_tradeNumbers;
            deal.A.Confirmed = deal.B.Confirmed = 0u;
            if (deal.Step != TradeStep.Open)
            {
                EndAttempt(deal, TradeEnd.Changed, null);
            }

            MarkTrade(deal);
        }

        private static void MarkTrade(TradeDeal deal) => deal.A.Character.Trade.Dirty = deal.B.Character.Trade.Dirty = true;

        private void Advance(TradeDeal deal)
        {
            switch (deal.Step)
            {
                case TradeStep.Open when deal.A.Confirmed == deal.Number && deal.B.Confirmed == deal.Number:
                    deal.Step = TradeStep.Starting;
                    deal.AttemptEnds = _tick + Ticks(TradeRules.StartSeconds);
                    MarkTrade(deal);
                    goto case TradeStep.Starting;

                case TradeStep.Starting:
                    if (IsQuiet(deal.A.Character) && IsQuiet(deal.B.Character))
                    {
                        BeginAttempt(deal);
                    }
                    else if (_tick > deal.AttemptEnds)
                    {
                        EndAttempt(deal, TradeEnd.NoTick, null); // nothing was announced: both just confirm again
                        deal.Number = ++_tradeNumbers;
                        MarkTrade(deal);
                    }

                    break;

                case TradeStep.Announced when _tick > deal.AttemptEnds:
                    EndAttempt(deal, TradeEnd.NoTick, null); // a client sends no input: its late tick finds the attempt over
                    break;
            }
        }

        /// <summary>No item change waits for a tick, no reload is under way, and the player has a tick to announce for.</summary>
        private static bool IsQuiet(Character character)
        {
            var weapons = character.Weapons;
            if (weapons.HasDeferred || weapons.Waiting > 0 || weapons.IsHeld || !character.Player.TryGetChangeTick(out _))
            {
                return false;
            }

            character.Player.ReadWeapons(out var weapon, out _);
            return weapon.Phase != WeaponPhase.Reloading;
        }

        /// <summary>
        /// T4, starting: the fired rounds of both go into their weapons (a magazine that was just emptied must not weigh), the
        /// trade is tried, and each is told what it gives up, for a tick of its own.
        /// </summary>
        private void BeginAttempt(TradeDeal deal)
        {
            SyncRounds(deal.A.Character);
            SyncRounds(deal.B.Character);
            Refresh(deal);
            if (deal.Step != TradeStep.Starting)
            {
                return; // the rounds were in an offered weapon: look again
            }

            var preview = _world.Preview(w => Carry(w, deal));
            if (!preview.Ok)
            {
                Refused(deal, preview.Error);
                return;
            }

            _tradeAttempts++;
            var attempt = new object();
            deal.Attempt = attempt;
            deal.Step = TradeStep.Announced;
            deal.AttemptEnds = _tick + Ticks(TradeRules.AttemptSeconds);
            MarkTrade(deal);
            foreach (var side in new[] { deal.A, deal.B })
            {
                var backpack = side.Character.Items.Backpack.Id;
                _leaving.Clear();
                foreach (var change in preview.Changes)
                {
                    if (change.From.Container == backpack && change.To.Container != backpack)
                    {
                        _leaving.Add(change);
                    }
                }

                var current = side;
                if (!side.Character.Weapons.AnnounceTrade(_leaving, () => AtTick(deal, attempt, current)))
                {
                    EndAttempt(deal, TradeEnd.NoTick, null);
                    return;
                }
            }
        }

        private static InventoryResult Carry(InventoryWorld world, TradeDeal deal) =>
            world.Trade(deal.A.Character.Id, deal.A.Offer, deal.B.Character.Id, deal.B.Offer);

        /// <summary>
        /// A side's tick came (T4): from the weapon step of that player, so nothing here may throw. True = it is held now;
        /// false = the attempt is over, or it was carried out in this call.
        /// </summary>
        private bool AtTick(TradeDeal deal, object attempt, TradeSide side)
        {
            try
            {
                if (deal.Attempt != attempt || deal.Step != TradeStep.Announced || side.Character.Trade.Deal != deal)
                {
                    return false; // the tick that comes too late: put right at once
                }

                side.Held = true;
                if (!deal.Other(side).Held)
                {
                    return true;
                }

                side.Held = false; // carried out or not, this side is released by returning false
                Commit(deal);
                return false;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                side.Held = false;
                EndDeal(deal, null, TradeEnd.Gone);
                return false;
            }
        }

        /// <summary>T3, after every check of T5 once more.</summary>
        private void Commit(TradeDeal deal)
        {
            var end = Check(deal);
            if (end != TradeEnd.None)
            {
                EndDeal(deal, null, end);
                return;
            }

            Refresh(deal);
            if (deal.Step != TradeStep.Announced)
            {
                return; // something changed: the attempt is over and the number new
            }

            var result = Carry(_world, deal);
            OnCommitted(result);
            if (!result.Ok)
            {
                Refused(deal, result.Error);
                return;
            }

            _tradesDone++;
            EndDeal(deal, null, TradeEnd.Done);
        }

        /// <summary>No room or too heavy on one side, or an item that is not as offered: both are told, and confirm again.</summary>
        private void Refused(TradeDeal deal, InventoryError error)
        {
            var whose = _world.RefusedFor;
            var end = error == InventoryError.NoSpace ? TradeEnd.NoRoom : error == InventoryError.TooHeavy ? TradeEnd.TooHeavy : TradeEnd.Changed;
            if (error == InventoryError.Internal)
            {
                Debug.LogError($"{LogTag} a trade would have lost or duplicated an item and was undone.");
            }

            EndAttempt(deal, end, whose);
            deal.Number = ++_tradeNumbers;
            deal.A.Confirmed = deal.B.Confirmed = 0u;
            MarkTrade(deal);
        }

        /// <summary>The attempt is over, the trade goes on: whoever is held gets what the items say.</summary>
        private void EndAttempt(TradeDeal deal, TradeEnd why, Guid? whose)
        {
            if (deal.Step == TradeStep.Announced)
            {
                _tradeAttemptsFailed++;
            }

            deal.Step = TradeStep.Open;
            deal.Attempt = null;
            deal.A.Confirmed = deal.B.Confirmed = 0u;
            Release(deal.A);
            Release(deal.B);
            foreach (var side in new[] { deal.A, deal.B })
            {
                Tell(side.Character, why, whose.HasValue && whose.Value != Guid.Empty && whose.Value != side.Character.Id);
            }
        }

        private static void Release(TradeSide side)
        {
            if (side.Held)
            {
                side.Held = false;
                side.Character.Weapons.Release();
            }
        }

        /// <param name="by">Who cancelled, null = nobody.</param>
        private void EndDeal(TradeDeal deal, Character by, TradeEnd why)
        {
            if (!_deals.Remove(deal))
            {
                return;
            }

            if (why != TradeEnd.Done)
            {
                _tradesEnded++;
            }

            deal.Step = TradeStep.Open;
            deal.Attempt = null;
            Release(deal.A);
            Release(deal.B);
            foreach (var side in new[] { deal.A, deal.B })
            {
                if (side.Character.Trade.Deal == deal)
                {
                    side.Character.Trade.Deal = null;
                }

                var told = why == TradeEnd.CancelledByMe && side.Character != by ? TradeEnd.CancelledByOther : why;
                Tell(side.Character, told, false);
            }
        }

        /// <summary>Death, leaving, a lost connection: before anything else happens to the items (T5).</summary>
        private void EndTrading(Character character, TradeEnd why)
        {
            if (character.Trade.Deal != null)
            {
                EndDeal(character.Trade.Deal, null, why);
            }

            if (character.Trade.Asking != null)
            {
                Drop(character.Trade.Asking, TradeEnd.None, TradeEnd.Declined);
            }

            if (character.Trade.Asked != null)
            {
                Drop(character.Trade.Asked, TradeEnd.Gone, TradeEnd.None); // not a "no": no pause for the asker
            }
        }

        /// <summary>The character's object is gone (left, or died before a respawn): its trade ends.</summary>
        private void ForgetTrader(Character gone)
        {
            EndTrading(gone, TradeEnd.Gone);
            // The pauses and "never" stay: they are by character id, and a respawn is the same person.
        }

        // ------------------------------------------------------------------ what a client is shown

        private void ComposeTrade(Character character, InventoryMessage m)
        {
            var mine = character.Trade;
            if (!mine.Dirty)
            {
                return;
            }

            mine.Dirty = false;
            var view = m.Trade;
            view.Clear();
            m.HasTrade = true;
            view.Ended = mine.Ended;
            view.EndedTheirs = mine.EndedTheirs;
            mine.Ended = TradeEnd.None;
            view.AskedBy = mine.Asked?.From.Player.ClientId ?? -1;
            view.Asking = mine.Asking?.To.Player.ClientId ?? -1;
            var deal = mine.Deal;
            if (deal == null)
            {
                return;
            }

            var side = deal.SideOf(character);
            var other = deal.Other(side);
            view.Partner = other.Character.Player.ClientId;
            view.Number = deal.Number;
            view.MineConfirmed = side.Confirmed == deal.Number;
            view.TheirsConfirmed = other.Confirmed == deal.Number;
            view.Carrying = deal.Step != TradeStep.Open;
            foreach (var item in side.Offer)
            {
                view.Mine.Add(HandleOf(item.Id));
            }

            foreach (var item in other.Offer)
            {
                view.Theirs.Add(new TradeItem
                {
                    Item = item.Item, Quantity = item.Quantity, Durability = item.Durability, LoadedRounds = item.LoadedRounds,
                    LoadedAmmo = item.LoadedRounds > 0 ? item.LoadedAmmo : -1, Parts = item.Parts,
                });
            }
        }

        private void AppendTradeJson(System.Text.StringBuilder json) =>
            json.Append(",\"trades\":{\"on\":").Append(MayTrade ? "true" : "false").Append(",\"open\":").Append(_deals.Count)
                .Append(",\"done\":").Append(_tradesDone).Append(",\"ended\":").Append(_tradesEnded)
                .Append(",\"attempts\":").Append(_tradeAttempts).Append(",\"attemptsFailed\":").Append(_tradeAttemptsFailed).Append('}');
    }
}
