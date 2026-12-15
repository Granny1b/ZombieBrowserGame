using FishNet.Connection;
using FishNet.Object;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// The timing side of a player's shots (split out of the Phase 2 debug fire in ADR 005 round 1). Server: pings the
    /// owner every <see cref="PingIntervalTicks"/> ticks to measure its round trip (<see cref="RoundTripEstimate"/>),
    /// which bounds how old a view time its shots may claim. Owner: <see cref="CurrentViewTime"/>, the view time the
    /// other players are drawn at right now (<see cref="FishNetRemoteView.Current"/>, or on a host the tick simulated
    /// before the last render).
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class NetRoundTrip : NetworkBehaviour
    {
        /// <summary>Server: ping the owner every this many ticks (0.5 s at 30 Hz).</summary>
        public const uint PingIntervalTicks = 15;

        /// <summary>Server: the owner's round trip, ticks, from pings (bounds the rewind of its shots).</summary>
        private readonly RoundTripEstimate _roundTrip = new RoundTripEstimate();
        private bool _pinging;
        private bool _firstPingSent;

        // Host, owner: the newest tick simulated when the last frame was rendered (what other players were drawn at).
        private uint _hostDrawnTick;
        private bool _hasHostDrawnTick;

        public override void OnStartServer()
        {
            _roundTrip.Reset();
            _firstPingSent = false;
            TimeManager.OnTick += ServerPing;
            _pinging = true;
        }

        public override void OnStopServer()
        {
            if (_pinging && TimeManager != null)
            {
                TimeManager.OnTick -= ServerPing;
            }

            _pinging = false;
        }

        /// <summary>
        /// The server's estimate of the owner's round trip, ticks: 0 for a host's own player,
        /// <see cref="RoundTripEstimate.NotMeasured"/> before the first pong (the window is then the cap).
        /// </summary>
        public double RoundTripTicks => Owner.IsValid && !Owner.IsLocalClient ? _roundTrip.TicksOrNotMeasured : 0d;

        private void ServerPing()
        {
            var tick = TimeManager.Tick;
            if (!IsSpawned || !Owner.IsActive || Owner.IsLocalClient)
            {
                return;
            }

            // The first ping goes out on the first tick after the spawn (the spawn message is already on its way), not
            // at the next interval: until its pong the window is the cap.
            if (tick % PingIntervalTicks != 0u && _firstPingSent)
            {
                return;
            }

            _firstPingSent = true;
            _roundTrip.OnPingSent(tick);
            PingTargetRpc(Owner, tick);
        }

        /// <summary>Owner: echo the ping at once (reliable, like the pong).</summary>
        [TargetRpc]
        private void PingTargetRpc(NetworkConnection target, uint serverTick) => PongServerRpc(serverTick);

        [ServerRpc]
        private void PongServerRpc(uint serverTick) => _roundTrip.OnPong(serverTick, TimeManager.Tick);

        /// <summary>Host, owner: remember which tick the other players are drawn at in the frame about to render.</summary>
        private void LateUpdate()
        {
            if (!IsOwner || !IsServerStarted)
            {
                return;
            }

            // Ticks run in Update; Tick is incremented after each tick's post-tick, so the newest simulated (and
            // recorded) tick is Tick - 1. Other players render at the state recorded after it.
            var tick = TimeManager.Tick;
            _hostDrawnTick = tick > 0u ? tick - 1u : 0u;
            _hasHostDrawnTick = true;
        }

        /// <summary>
        /// The view time other players are drawn at right now. Shots are sent in the owner's tick, before this frame's
        /// LateUpdate, so the remote players still stand where the last frame drew them, at this view time.
        /// </summary>
        public ViewTime CurrentViewTime()
        {
            if (IsServerStarted)
            {
                // Host: other players are drawn at the state recorded after the newest tick simulated before the last
                // render (not Tick - 1 now: a frame that runs two ticks has not drawn the first one's state yet).
                if (_hasHostDrawnTick)
                {
                    return new ViewTime(_hostDrawnTick, 0f);
                }

                var tick = TimeManager.Tick;
                return new ViewTime(tick > 1u ? tick - 2u : 0u, 0f);
            }

            var crowd = CrowdServices.View; // zombies are drawn at the same view time (ADR 006)
            if (FishNetRemoteView.Clock.IsRunning &&
                (FishNetPredictedMotor.AnyDrawnRemotePlayer || (crowd != null && crowd.AnyDrawn)))
            {
                return FishNetRemoteView.Current;
            }

            // No other player is drawn (nothing to hit, and the view clock stands still without their states; a player
            // spawned this frame is not drawn yet and the clock is still where it stopped). A recent tick keeps the
            // request inside the server's window, but it must be before the earliest state of every hidden player:
            // the server lets a shot hit a player from the earliest state this client acknowledged on, and this client
            // has not drawn any of them. Players without a stored state were not acknowledged, so they cannot be hit, and
            // for despawned players the client reported that it stopped drawing them (PlayerStatesStopBroadcast, sent
            // before this shot on the same reliable channel), so the server no longer counts their acknowledged states.
            var newest = TimeManager.LastPacketTick.LastRemoteTick;
            var delay = (uint)NetworkTimings.InterpolationDelayTicks;
            var view = newest > delay ? newest - delay : 0u;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other.TryGetEarliestStateTick(out var earliest) && view >= earliest)
                {
                    view = earliest > 0u ? earliest - 1u : 0u;
                }
            }

            // The same for zombies that entered this client's set but are not drawn yet.
            if (crowd != null && view >= crowd.EarliestEnterTick)
            {
                view = crowd.EarliestEnterTick > 0u ? crowd.EarliestEnterTick - 1u : 0u;
            }

            return new ViewTime(view, 0f);
        }
    }
}
