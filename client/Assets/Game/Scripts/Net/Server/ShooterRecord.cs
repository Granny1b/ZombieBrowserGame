using System;
using System.Collections.Generic;
using Game.Net.Combat;

namespace Game.Net.Server
{
    /// <summary>
    /// The numbers of one account (ADR 042). It stays when the player leaves, dies or comes back with another character, so
    /// nobody gets rid of them by a reconnect.
    /// </summary>
    public sealed class ShooterRecord
    {
        /// <summary>How long numbers count together, and how long there is no second word about the same account.</summary>
        public const uint WindowTicks = 600 * NetworkTimings.ServerTickRate;

        // The limits (ADR 042 has the measurements). Far above what a player on a bad connection or an ordinary bot reaches in
        // ten minutes: a line that comes too often is not read. Two of them also need a share, because they grow with the shots.
        public const int MaxWrongDirection = 8;
        public const int MaxNotFired = 30;
        public const int MaxLateView = 60;
        public const int LateViewPercent = 60; // bots on the worst line measured had 8 % (ADR 042); wide on purpose, people are not measured
        public const int MaxThrottled = 200 * NetworkTimings.ServerTickRate;
        public const int MinHeadshotHits = 30;
        public const int HeadshotPercent = 70;

        /// <summary>Since the server started.</summary>
        public ShooterNumbers Numbers;

        private ShooterNumbers _before;
        private uint _since;
        private uint _quietUntil;
        private bool _isJudged;

        /// <summary>
        /// Counts one request to fire. Adds up numbers only: it runs for every shot. A shot that is too old is late only when
        /// the whole measured round trip does not explain it: the hit rules cover no more than 250 ms of it, so they refuse
        /// nearly every shot of an honest player with a steady 400 ms.
        /// </summary>
        /// <param name="roundTripTicks">As measured, not capped; NaN while it is unknown, and then nothing is late.</param>
        public void Count(in FireResult result, double roundTripTicks)
        {
            Numbers.Shots++;
            switch (result.Verdict)
            {
                case FireVerdict.Evaluated:
                case FireVerdict.RejectedDead:
                    return;
                case FireVerdict.RejectedDirection:
                    Numbers.WrongDirection++;
                    break;
                case FireVerdict.RejectedTooOld:
                    const int always = NetworkTimings.InterpolationDelayTicks + HitValidationService.AlignmentTicks;
                    Numbers.LateView += result.AgeTicks > Math.Max(0d, roundTripTicks) + always ? 1 : 0;
                    break;
                case FireVerdict.RejectedNotFired:
                case FireVerdict.RejectedDuplicate:
                    Numbers.NotFired++;
                    break;
            }

            Numbers.Refused++;
        }

        public void CountHit(HitboxRegion region, int distanceCm)
        {
            Numbers.PlayerHits++;
            Numbers.Headshots += region == HitboxRegion.Head ? 1 : 0;
            Numbers.HitCentimetres += Math.Max(0, distanceCm);
        }

        public OddSigns Judge(uint tick, out ShooterNumbers recent)
        {
            if (!_isJudged)
            {
                (_isJudged, _since, _quietUntil) = (true, tick, tick);
            }

            recent = Numbers.Since(_before);
            var signs = unchecked((int)(tick - _quietUntil)) >= 0 ? Signs(recent) : OddSigns.None;
            if (signs != OddSigns.None)
            {
                _quietUntil = tick + WindowTicks;
            }

            if (signs != OddSigns.None || tick - _since >= WindowTicks)
            {
                (_before, _since) = (Numbers, tick);
            }

            return signs;
        }

        public static OddSigns Signs(in ShooterNumbers n) =>
            (n.WrongDirection >= MaxWrongDirection ? OddSigns.WrongDirection : 0) |
            (n.NotFired >= MaxNotFired ? OddSigns.NotFired : 0) |
            (n.LateView >= MaxLateView && n.LateView * 100L >= n.Shots * (long)LateViewPercent ? OddSigns.LateView : 0) |
            (n.Throttled >= MaxThrottled ? OddSigns.Throttled : 0) |
            (n.PlayerHits >= MinHeadshotHits && n.Headshots * 100L >= n.PlayerHits * (long)HeadshotPercent ? OddSigns.Headshots : 0);
    }

    /// <summary>
    /// Finds the record behind a body. A body belongs to one account for all its life, so it is looked up once for each: a shot
    /// that is decided after its player has left, or after somebody else got its client's number, still lands on the right one.
    /// </summary>
    internal sealed class ShooterRecords
    {
        private readonly Dictionary<Guid, ShooterRecord> _byAccount = new Dictionary<Guid, ShooterRecord>();
        private readonly Dictionary<int, ShooterRecord> _byBody = new Dictionary<int, ShooterRecord>();

        /// <summary>
        /// Null for a body that is nobody's, e.g. a load dummy's. Only between the body's first shot and
        /// <see cref="ForgetBody"/>: what it finds is remembered.
        /// </summary>
        public ShooterRecord Of(int entityId)
        {
            if (_byBody.TryGetValue(entityId, out var record))
            {
                return record;
            }

            record = Find(entityId);
            if (record != null)
            {
                _byBody.Add(entityId, record);
            }

            return record;
        }

        /// <summary>The same at any time, for what is not a shot.</summary>
        public ShooterRecord Find(int entityId)
        {
            if (_byBody.TryGetValue(entityId, out var record))
            {
                return record;
            }

            if (!PlayerServices.Directory.TryGetEntity(entityId, out var player))
            {
                return null;
            }

            if (!_byAccount.TryGetValue(player.Account, out record))
            {
                _byAccount.Add(player.Account, record = new ShooterRecord());
            }

            return record;
        }

        public bool TryGet(Guid account, out ShooterRecord record) => _byAccount.TryGetValue(account, out record);

        /// <summary>The body is gone; its number will be another one's.</summary>
        public void ForgetBody(int entityId) => _byBody.Remove(entityId);

        public void Clear()
        {
            _byAccount.Clear();
            _byBody.Clear();
        }
    }
}
