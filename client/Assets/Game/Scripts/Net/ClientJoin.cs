using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Net
{
    public struct TicketAnswer
    {
        /// <summary>Empty = try without one.</summary>
        public string Ticket;

        /// <summary>Anything but None: there is no ticket, so do not connect.</summary>
        public JoinRefusal Why;

        /// <summary>
        /// The API knows no running server, but one that saves nothing never tells it: worth a try without a ticket. When the
        /// server then wants one, it is just not ready yet.
        /// </summary>
        public bool IsProbe;
    }

    /// <summary>Makes the client play with the numbers of the server before it connects (ADR 040).</summary>
    public interface IJoinContent
    {
        /// <summary>Answers once: None = this version is in use now. Version 0 = the numbers of the build.</summary>
        void Prepare(long version, Action<JoinRefusal> ready);
    }

    /// <summary>Who gets the tickets (the menu, with the player's login). Null in a game without accounts.</summary>
    public interface IJoinTickets
    {
        /// <summary>A fresh ticket for one connect. Answers once, also when it takes long.</summary>
        void Get(Action<TicketAnswer> answer);
    }

    public enum JoinStep
    {
        /// <summary>Not in the game and not on the way: the player decides.</summary>
        Idle,
        Ticket,
        Connecting,
        Joined,

        /// <summary>A pause before the next try.</summary>
        Waiting,
    }

    /// <summary>
    /// The client's way into a game (ADR 011 S8): ticket, connection and the server's yes are one attempt. An attempt that
    /// fails anywhere is followed by the next one after the pauses of <see cref="ReconnectBackoff"/>, which start again only
    /// once the server has let the client in. Reasons that trying again cannot change end it. Free of Unity and the library.
    /// </summary>
    public sealed class ClientJoin
    {
        /// <summary>
        /// The pause after "every place is taken" (ADR 036): each try costs the API a ticket and a session, and only the server
        /// knows who still gets in (admins, and a body that waits), so it cannot say no any earlier.
        /// </summary>
        public const float FullServerSeconds = 15f;

        private readonly ReconnectBackoff _pauses;
        private readonly Func<NetEndpoint, bool> _connect;
        private readonly Func<float> _now;
        private int _attempt; // an answer to an earlier one is ignored
        private bool _isProbe;
        private JoinRefusal _refusal;

        /// <param name="connect">Starts the connection; false = it could not.</param>
        /// <param name="now">Seconds; answers come at any moment.</param>
        public ClientJoin(ReconnectBackoff pauses, Func<NetEndpoint, bool> connect, Func<float> now, ulong page)
        {
            _pauses = pauses;
            _connect = connect;
            _now = now;
            Page = page;
        }

        /// <summary>
        /// Goes on when the very first connection fails. Off for an address typed in by hand: a mistyped one would be tried
        /// for ever.
        /// </summary>
        public bool KeepsTrying { get; set; } = true;

        /// <summary>The server of the last <see cref="Play"/> or <see cref="Follow"/>.</summary>
        public NetEndpoint Target { get; private set; }

        public IJoinTickets Tickets { get; set; }

        public JoinStep Step { get; private set; }

        /// <summary>For the server: the same for every connection of this page or program.</summary>
        public ulong Page { get; }

        /// <summary>For the server: nobody pressed Play for this one, so it takes no character from another window.</summary>
        public bool IsAutomatic { get; private set; }

        /// <summary>It was in this game before, so what happens now is coming back.</summary>
        public bool WasIn { get; private set; }

        /// <summary>The ticket of this attempt. Never log it.</summary>
        public string Ticket { get; private set; } = string.Empty;

        /// <summary>Why the last attempt failed; None when nobody said.</summary>
        public JoinRefusal LastRefusal { get; private set; }

        /// <summary>The server let this client in; <see cref="ReconnectBackoff.Attempt"/> still tells how often it was tried.</summary>
        public event Action Joined;

        /// <summary>It is over: show the player why (None = left on purpose).</summary>
        public event Action<JoinRefusal> Ended;

        /// <summary>The player wants in.</summary>
        public void Play(NetEndpoint target) => Start(target, false);

        /// <summary>Into a game without the player having pressed anything, for example because its party goes there.</summary>
        public void Follow(NetEndpoint target) => Start(target, true);

        private void Start(NetEndpoint target, bool automatic)
        {
            Target = target;
            _pauses.Reset();
            IsAutomatic = automatic;
            WasIn = false;
            LastRefusal = JoinRefusal.None;
            Begin();
        }

        /// <summary>The player wants out; the caller stops the connection.</summary>
        public void Leave() => End(JoinRefusal.None);

        public void Tick()
        {
            if (Step == JoinStep.Waiting && _pauses.TryConsume(_now()))
            {
                Begin();
            }
        }

        private void Begin()
        {
            var attempt = ++_attempt;
            _refusal = JoinRefusal.None;
            Ticket = string.Empty;
            _isProbe = false;
            if (Tickets == null)
            {
                Connect();
                return;
            }

            Step = JoinStep.Ticket;
            Tickets.Get(answer =>
            {
                if (attempt != _attempt)
                {
                    return;
                }

                if (answer.Why != JoinRefusal.None)
                {
                    Fail(answer.Why);
                    return;
                }

                Ticket = answer.Ticket ?? string.Empty;
                _isProbe = answer.IsProbe;
                Connect();
            });
        }

        private void Connect()
        {
            Step = JoinStep.Connecting;
            if (!_connect(Target) && Step == JoinStep.Connecting) // it may have called OnStopped already
            {
                Fail(JoinRefusal.None);
            }
        }

        // ------------------------------------------------------------------ what the connection says

        /// <summary>The server let this client in.</summary>
        public void OnAccepted()
        {
            if (Step != JoinStep.Connecting)
            {
                return; // the editor's host, which never comes back by itself
            }

            Step = JoinStep.Joined;
            Ticket = string.Empty;
            IsAutomatic = WasIn = true; // from now on
            LastRefusal = JoinRefusal.None;
            Joined?.Invoke();
            _pauses.Reset();
        }

        /// <summary>The server says why it sends this client away; the connection ends right after.</summary>
        public void OnRefused(JoinRefusal why) =>
            _refusal = why == JoinRefusal.LoginNeeded && _isProbe ? JoinRefusal.NotReady : why;

        /// <summary>The connection is gone, or never came to be.</summary>
        public void OnStopped()
        {
            if (Step == JoinStep.Connecting || Step == JoinStep.Joined)
            {
                Fail(_refusal);
            }
        }

        private void Fail(JoinRefusal why)
        {
            if (!why.TryAgain() || why == JoinRefusal.None && !IsAutomatic && !KeepsTrying)
            {
                End(why);
                return;
            }

            _attempt++;
            Ticket = string.Empty;
            LastRefusal = why;
            Step = JoinStep.Waiting;
            _pauses.Schedule(_now(), why == JoinRefusal.ServerFull ? FullServerSeconds : 0f);
        }

        private void End(JoinRefusal why)
        {
            _attempt++;
            Ticket = string.Empty;
            LastRefusal = why;
            _pauses.Reset();
            if (Step != JoinStep.Idle)
            {
                Step = JoinStep.Idle;
                Ended?.Invoke(why);
            }
        }
    }

    /// <summary>
    /// Everything the server's and the client's build must agree on (definitions, items, map): each part tells its hash at
    /// start, and a client with another one is asked to load the page again.
    /// </summary>
    public static class SharedContent
    {
        private static readonly SortedDictionary<string, uint> Parts = new SortedDictionary<string, uint>(StringComparer.Ordinal);

        public static void Set(string part, uint hash) => Parts[part] = hash;

        public static uint Hash
        {
            get
            {
                var hash = StableHash.Begin();
                foreach (var part in Parts)
                {
                    hash = StableHash.Add(StableHash.Add(hash, part.Key), part.Value);
                }

                return hash;
            }
        }

        public static string Describe()
        {
            var text = new StringBuilder(StableHash.Format(Hash)).Append(" (");
            foreach (var part in Parts)
            {
                text.Append(part.Key).Append(' ').Append(StableHash.Format(part.Value)).Append(' ');
            }

            return text.ToString().TrimEnd() + ")";
        }
    }
}
