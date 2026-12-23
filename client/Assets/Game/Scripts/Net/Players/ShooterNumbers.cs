using System;

namespace Game.Net
{
    /// <summary>What the server has counted about how one account plays (ADR 042). Counted, never judged by itself.</summary>
    public struct ShooterNumbers : IEquatable<ShooterNumbers>
    {
        /// <summary>Requests to fire, also the refused ones.</summary>
        public int Shots;

        /// <summary>Refused, for any reason but the shooter's own death, which happens to everybody.</summary>
        public int Refused;

        /// <summary>Of those: it would have hit, but not where the player was looking.</summary>
        public int WrongDirection;

        /// <summary>Of those: its own gun could not fire then, or had fired that shot already.</summary>
        public int NotFired;

        /// <summary>
        /// Aimed at where the others were longer ago than its connection explains; refused or not. No <see cref="OddSigns"/>: a
        /// connection that loses packets does this to a third of all shots, a very poor one to nearly all.
        /// </summary>
        public int LateView;

        /// <summary>Ticks in which it had sent more movement than there was time for. A bad connection does that too.</summary>
        public int Throttled;

        /// <summary>Shots, swings and bullets that hit a player: once each, however many pellets.</summary>
        public int PlayerHits;

        /// <summary>Of those: in the head.</summary>
        public int Headshots;

        /// <summary>All the distances of <see cref="PlayerHits"/> together.</summary>
        public long HitCentimetres;

        /// <summary>Players, not zombies.</summary>
        public int Kills;

        /// <summary>How far away the players are that it hits, on average.</summary>
        public int HitMetres => PlayerHits > 0 ? (int)(HitCentimetres / PlayerHits / 100L) : 0;

        /// <summary>What was counted since <paramref name="before"/>.</summary>
        public ShooterNumbers Since(in ShooterNumbers before) => new ShooterNumbers
        {
            Shots = Shots - before.Shots,
            Refused = Refused - before.Refused,
            WrongDirection = WrongDirection - before.WrongDirection,
            NotFired = NotFired - before.NotFired,
            LateView = LateView - before.LateView,
            Throttled = Throttled - before.Throttled,
            PlayerHits = PlayerHits - before.PlayerHits,
            Headshots = Headshots - before.Headshots,
            HitCentimetres = HitCentimetres - before.HitCentimetres,
            Kills = Kills - before.Kills,
        };

        public bool Equals(ShooterNumbers o) =>
            Shots == o.Shots && Refused == o.Refused && WrongDirection == o.WrongDirection && NotFired == o.NotFired && LateView == o.LateView &&
            Throttled == o.Throttled && PlayerHits == o.PlayerHits && Headshots == o.Headshots && HitCentimetres == o.HitCentimetres && Kills == o.Kills;

        public override bool Equals(object obj) => obj is ShooterNumbers other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Shots, PlayerHits, Kills);
    }

    /// <summary>Why a person should look at a player. No proof of anything: a bad connection or a good day can do it too.</summary>
    [Flags]
    public enum OddSigns : byte
    {
        None = 0,
        WrongDirection = 1,
        NotFired = 2,
        Throttled = 4,
        Headshots = 8,
    }

    /// <summary>
    /// Server: the numbers of everybody who played since it started, by account, in memory only (ADR 042). The server's hit
    /// validation keeps them (<c>NetServices.HitValidation as IShooterRecords</c>); a client has none.
    /// </summary>
    public interface IShooterRecords
    {
        /// <summary>Since the server started. False: nothing was counted yet.</summary>
        bool TryGetNumbers(Guid account, out ShooterNumbers numbers);

        /// <param name="entityId">The body that did it.</param>
        void CountKill(int entityId);

        void CountThrottled(int entityId, int ticks);

        /// <summary>
        /// Whether somebody should look at this account. Not None at most once in ten minutes for each. Ask about once a second
        /// for everybody who plays.
        /// </summary>
        /// <param name="recent">What it was judged by: the last ten minutes at most.</param>
        OddSigns Judge(Guid account, uint tick, out ShooterNumbers recent);
    }
}
