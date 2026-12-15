using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 005 W22: the bounded server input catch-up and its mandatory step budget (<see cref="InputCatchUp"/>), driven
    /// through a model of the embedded FishNet's server replicate queue (ZGZ patch (a): cap 15, the oldest dropped above it,
    /// one input per tick, then the catch-up asked) and of the motor's D8 fallback (hold or repeat), plus the speed-hack
    /// and lag-switch cases and the determinism of two inputs simulated in one server tick.
    /// </summary>
    public sealed class InputCatchUpTests
    {
        private const int Cap = 15; // PredictionManager._maximumServerReplicates in GreyBox
        private const int Window = 60; // the default window: 2 s of 30 Hz ticks
        private const int Slack = InputCatchUpSettings.DefaultSlack;

        /// <summary>
        /// FishNet 4.7.5's server side of one player's replicate queue (NetworkBehaviour.Prediction.cs), with ZGZ patch (a):
        /// Replicate_EnqueueReceivedReplicate drops the oldest when more than the cap are queued before an enqueue;
        /// Replicate_NonAuthoritative runs one per tick, then runs what the catch-up returns. A tick with an empty queue is
        /// a D8 fallback tick (FishNetPredictedMotor.SimulateStep): with repeat, within InputRepeatTicks, it is a motor step
        /// (<see cref="InputCatchUp.CountRepeatedStep"/>); with hold it is not.
        /// </summary>
        private sealed class ServerQueue
        {
            public readonly Queue<uint> Queue = new Queue<uint>();
            public readonly InputCatchUp CatchUp;
            public readonly InputQueueStats Stats = new InputQueueStats();
            public readonly List<(uint Input, int ServerTick)> Ran = new List<(uint, int)>();
            public readonly List<int> StepsPerTick = new List<int>(); // motor steps of each server tick (index = tick - 1)
            private readonly LostInputFallback _fallback;
            private int _missed;
            public int Dropped;
            public int FallbackTicks;
            public int ServerTick;
            public long Steps;

            public ServerQueue(InputCatchUpSettings settings, LostInputFallback fallback = LostInputFallback.Hold)
            {
                CatchUp = new InputCatchUp(settings);
                _fallback = fallback;
            }

            public void Receive(uint inputTick)
            {
                if (Queue.Count > Cap)
                {
                    Queue.Dequeue();
                    Dropped++;
                }

                Queue.Enqueue(inputTick);
            }

            public void Tick()
            {
                ServerTick++;
                Stats.RecordDepth(Queue.Count);
                CatchUp.BeginTick();
                if (Queue.Count == 0)
                {
                    FallbackTicks++;
                    _missed++;
                    var repeated = Ran.Count > 0 &&
                                   PlayerMotorSimulation.RepeatsInput(_fallback, _missed, PlayerMotorSettings.Default);
                    if (repeated)
                    {
                        CatchUp.CountRepeatedStep();
                    }

                    StepsPerTick.Add(repeated ? 1 : 0);
                    Steps += repeated ? 1 : 0;
                    return;
                }

                _missed = 0;
                Ran.Add((Queue.Dequeue(), ServerTick));
                var extra = Mathf.Clamp(CatchUp.AfterConsume(Queue.Count, out var throttled), 0, Queue.Count);
                Stats.RecordCatchUp(extra, throttled);
                for (var i = 0; i < extra; i++)
                {
                    Ran.Add((Queue.Dequeue(), ServerTick));
                }

                StepsPerTick.Add(1 + extra);
                Steps += 1 + extra;
            }

            /// <summary>The motor steps of the <paramref name="ticks"/> server ticks ending with tick <paramref name="lastTick"/>.</summary>
            public int StepsInWindow(int lastTick, int ticks = Window)
            {
                var sum = 0;
                for (var t = Math.Max(1, lastTick - ticks + 1); t <= lastTick; t++)
                {
                    sum += StepsPerTick[t - 1];
                }

                return sum;
            }

            /// <summary>
            /// The step budget's window bound: every 2 s window that ends on a tick with a caught-up input holds at most its
            /// ticks + slack steps.
            /// </summary>
            public void AssertWindowBound()
            {
                for (var t = 1; t <= StepsPerTick.Count; t++)
                {
                    if (StepsPerTick[t - 1] > 1)
                    {
                        Assert.That(StepsInWindow(t), Is.LessThanOrEqualTo(Window + Slack), $"window ending on tick {t}");
                    }
                }
            }
        }

        /// <summary>
        /// The models' exact expectations are for a depth of 3 (the strictest setting measured); the default depth has its
        /// own test, <see cref="DefaultDepth_DrainsABurstBackToSixWaiting_AndKeepsMoreBufferThanThree"/>.
        /// </summary>
        private static InputCatchUpSettings Settings(bool enabled = true, int aboveDepth = 3) =>
            new InputCatchUpSettings
            {
                Enabled = enabled,
                AboveDepth = aboveDepth,
                Slack = InputCatchUpSettings.DefaultSlack,
                WindowSeconds = InputCatchUpSettings.DefaultWindowSeconds,
            };

        [Test]
        public void SteadyClient_AtDepthThree_NeverCatchesUp_AndKeepsItsSlack()
        {
            var server = new ServerQueue(Settings());
            uint next = 0;
            for (var i = 0; i < 2; i++)
            {
                server.Receive(next++); // two queued: three wait before every tick (the VM A run's p99 was 3)
            }

            for (var tick = 0; tick < 3000; tick++)
            {
                server.Receive(next++);
                server.Tick();
            }

            Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(0));
            Assert.That(server.Stats.ThrottledTotal, Is.EqualTo(0));
            Assert.That(server.Stats.Max, Is.EqualTo(3));
            Assert.That(server.CatchUp.Credit, Is.EqualTo(4), "one input per tick: the slack is all that is left");
            Assert.That(server.CatchUp.SlackLeft, Is.EqualTo(4));
            Assert.That(server.CatchUp.IdleTokens, Is.EqualTo(0));
            Assert.That(server.Dropped, Is.EqualTo(0));
        }

        [Test]
        public void BurstAfterAStall_IsDrainedOneExtraPerTick_BackToThreeWaiting()
        {
            // The TCP case of the VM's C run: a lost segment stalls the input stream for 8 ticks (the server runs 8 ticks
            // without input), then the 8 inputs arrive at once. Without catch-up they stay queued for the rest of the run.
            foreach (var enabled in new[] { true, false })
            {
                var server = new ServerQueue(Settings(enabled));
                uint next = 0;
                server.Receive(next++);
                for (var tick = 0; tick < 300; tick++)
                {
                    if (tick >= 100 && tick < 108)
                    {
                        server.Tick(); // stalled: nothing arrives
                        continue;
                    }

                    if (tick == 108)
                    {
                        for (var i = 0; i < 8; i++)
                        {
                            server.Receive(next++);
                        }
                    }

                    server.Receive(next++);
                    server.Tick();
                }

                var finalDepth = server.Queue.Count;
                TestContext.WriteLine($"catch-up {enabled}: caught up {server.Stats.CaughtUpTotal}, depth {finalDepth}, " +
                                      $"fallback ticks {server.FallbackTicks}, credit {server.CatchUp.Credit}");
                Assert.That(server.Dropped, Is.EqualTo(0));
                if (enabled)
                {
                    Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(6), "depth 9 at the burst, back to 3 before a tick");
                    Assert.That(finalDepth, Is.EqualTo(2), "2 waiting after a tick: 3 before the next");
                    Assert.That(server.Stats.ThrottledTotal, Is.EqualTo(0), "the stall's idle ticks paid for the catch-up");
                    Assert.That(server.CatchUp.SlackLeft, Is.EqualTo(4), "the slack was not needed");
                    // At most one extra per tick, in order, every input exactly once.
                    for (var i = 1; i < server.Ran.Count; i++)
                    {
                        Assert.That(server.Ran[i].Input, Is.EqualTo(server.Ran[i - 1].Input + 1));
                    }

                    Assert.That(server.StepsPerTick, Has.All.LessThanOrEqualTo(2));
                    server.AssertWindowBound();
                }
                else
                {
                    Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(0));
                    Assert.That(finalDepth, Is.EqualTo(8), "upstream FishNet keeps the 7 late ticks queued for good");
                }
            }
        }

        [Test]
        public void DefaultDepth_DrainsABurstBackToSixWaiting_AndKeepsMoreBufferThanThree()
        {
            // Owner decision W27 (ADR 005, "Results: W22 VM rerun"): 12 late inputs arrive at once, then short 4-tick stalls
            // follow. Depth 6 trims the burst back to 6 waiting and the buffer then hides every short stall; depth 3 trims
            // further and runs fallback ticks in each of them.
            var fallbackAfterBurst = new Dictionary<int, int>();
            foreach (var depth in new[] { InputCatchUpSettings.DefaultAboveDepth, 3 })
            {
                var server = new ServerQueue(Settings(aboveDepth: depth));
                uint next = 0;
                uint late = 0;
                var before = 0;
                for (var tick = 0; tick < 900; tick++)
                {
                    var stalled = (tick >= 100 && tick < 112) || (tick >= 300 && tick % 100 < 4);
                    late++;
                    if (!stalled)
                    {
                        for (; late > 0; late--)
                        {
                            server.Receive(next++);
                        }
                    }

                    if (tick == 290)
                    {
                        before = server.FallbackTicks;
                        Assert.That(server.Queue.Count, Is.EqualTo(depth), "waiting before the tick");
                    }

                    server.Tick();
                    Assert.That(server.Steps, Is.LessThanOrEqualTo(server.ServerTick + Slack));
                }

                fallbackAfterBurst[depth] = server.FallbackTicks - before;
                Assert.That(server.Dropped, Is.EqualTo(0));
                server.AssertWindowBound();
            }

            Assert.That(InputCatchUpSettings.DefaultAboveDepth, Is.EqualTo(6));
            Assert.That(fallbackAfterBurst[6], Is.EqualTo(0));
            Assert.That(fallbackAfterBurst[3], Is.GreaterThan(0));
        }

        [Test]
        public void RepeatedStalls_RatchetUpstream_ToTheCap_ButNotWithCatchUpAndHold()
        {
            // The ratchet of W22 (VM C run: depth at the cap all run): over TCP every input arrives in order, so one held
            // back by jitter arrives with the next (15% of ticks here), and a lost segment stalls the stream for a
            // retransmit (3-9 ticks, about one per 2 s), once for a backed-off one (20 ticks). Upstream the queue grows by
            // each stall's ticks without input and never shrinks: after the long stall it sits at the cap (16 waiting,
            // 533 ms late) for good. With the catch-up and the hold fallback (auto's pairing) it is back at 3 within a few
            // ticks of each stall; only the long stall overflows the cap, either way. With repeat, a stall's first 4 ticks
            // already moved the player, so they pay for nothing: the queue stays deep (why auto keeps it off with repeat).
            var upstreamDropped = -1;
            var cases = new[]
            {
                (Enabled: false, Fallback: LostInputFallback.Hold),
                (Enabled: true, Fallback: LostInputFallback.Hold),
                (Enabled: true, Fallback: LostInputFallback.Repeat),
            };
            foreach (var (enabled, fallback) in cases)
            {
                var server = new ServerQueue(Settings(enabled), fallback);
                var random = new System.Random(7);
                var pending = new Queue<(int Due, uint Input)>();
                var lastDue = 0;
                var stalledUntil = -1;
                uint next = 0;
                const int ticks = 3600;
                for (var tick = 0; tick < ticks; tick++)
                {
                    if (stalledUntil < tick && random.Next(0, 60) == 0)
                    {
                        stalledUntil = tick + random.Next(3, 10);
                    }

                    if (tick == 600)
                    {
                        stalledUntil = tick + 19;
                    }

                    var due = tick + (random.NextDouble() < 0.15 ? 1 : 0);
                    if (stalledUntil >= tick)
                    {
                        due = Math.Max(due, stalledUntil + 1);
                    }

                    lastDue = Math.Max(lastDue, due); // in order: nothing overtakes an input held back before it
                    pending.Enqueue((lastDue, next++));
                    while (pending.Count > 0 && pending.Peek().Due <= tick)
                    {
                        server.Receive(pending.Dequeue().Input);
                    }

                    if (tick == 700)
                    {
                        server.Stats.ResetInterval();
                    }

                    server.Tick();
                    Assert.That(server.Steps, Is.LessThanOrEqualTo(server.ServerTick + Slack), "never more steps than ticks + slack");
                }

                var p50 = server.Stats.Percentile(0.5);
                var p99 = server.Stats.Percentile(0.99);
                TestContext.WriteLine($"catch-up {enabled}, {fallback}: dropped {server.Dropped}, depth after the long stall " +
                                      $"p50 {p50} p99 {p99}, caught up {server.Stats.CaughtUpTotal}, throttled " +
                                      $"{server.Stats.ThrottledTotal}, fallback ticks {server.FallbackTicks}");
                server.AssertWindowBound();
                if (!enabled)
                {
                    upstreamDropped = server.Dropped;
                    Assert.That(p50, Is.EqualTo(Cap + 1), "upstream stays at the cap");
                    Assert.That(server.Dropped, Is.GreaterThan(0));
                }
                else if (fallback == LostInputFallback.Hold)
                {
                    Assert.That(p50, Is.LessThanOrEqualTo(3));
                    Assert.That(p99, Is.LessThanOrEqualTo(10));
                    Assert.That(server.Dropped, Is.LessThanOrEqualTo(upstreamDropped), "only the long stall overflows");
                    // A few refusals: a stall within 2 s after the long one, whose catch-up is still in the window while the
                    // long stall's idle ticks have left it. The queue then stays a little deeper for a few ticks.
                    Assert.That(server.Stats.ThrottledTotal, Is.LessThan(ticks / 100), "an honest client is rarely refused");
                    Assert.That(server.FallbackTicks, Is.GreaterThan(0),
                        "the price: a 3-deep buffer no longer hides a stall from the D8 fallback");
                }
                else
                {
                    Assert.That(p50, Is.GreaterThan(3), "with repeat the late inputs of repeated ticks are not caught up");
                    Assert.That(server.Stats.CaughtUpTotal, Is.LessThan(ticks / 50));
                }
            }
        }

        [Test]
        public void Speedhack_TwoInputsPerTick_RunsAtTickRate_PlusTheSlack_AndAnIdleStretchBuysOnlyHalfOfIt()
        {
            // A client that sends two inputs per server tick (a speed hack): its queue is always full, the catch-up wants an
            // extra input every tick, the budget allows the 4 of the slack and then none. Inputs run = ticks + 4, exactly.
            var server = new ServerQueue(Settings());
            uint next = 0;
            const int ticks = 1800;
            for (var tick = 0; tick < ticks; tick++)
            {
                server.Receive(next++);
                server.Receive(next++);
                server.Tick();
            }

            Assert.That(server.Ran.Count, Is.EqualTo(ticks + Slack));
            Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(Slack));
            Assert.That(server.Stats.ThrottledTotal, Is.GreaterThan(ticks - 20));
            Assert.That(server.CatchUp.Credit, Is.EqualTo(0));
            Assert.That(server.Dropped, Is.GreaterThan(ticks - 30), "the rest piles up and FishNet drops it at its cap");

            // The lag switch (review finding authority-1): 10 s without input (the server ran its fallback ticks), then two
            // inputs per tick again. Only the last 2 s of idle ticks are still tokens, and every extra must fit a 2 s window
            // with at most 60 + 4 steps: 31 doubled ticks (about 1 s), then the tick rate. The old bank allowed 64.
            for (var tick = 0; tick < 300; tick++)
            {
                server.Tick();
            }

            Assert.That(server.Queue.Count, Is.EqualTo(0));
            Assert.That(server.CatchUp.IdleTokens, Is.EqualTo(Window - 1), "older idle ticks expired");
            var before = server.Ran.Count;
            var caughtBefore = server.Stats.CaughtUpTotal;
            var idleEnd = server.ServerTick;
            for (var tick = 0; tick < 600; tick++)
            {
                server.Receive(next++);
                server.Receive(next++);
                server.Tick();
            }

            Assert.That(server.Stats.CaughtUpTotal - caughtBefore, Is.EqualTo(31));
            Assert.That(server.Ran.Count - before, Is.EqualTo(600 + 31));
            for (var t = idleEnd + 1; t <= idleEnd + 40; t++)
            {
                // The first two ticks fill the empty queue (2 and 3 waiting: no extra), then 31 doubled ticks in a row.
                var doubled = t >= idleEnd + 3 && t <= idleEnd + 33;
                Assert.That(server.StepsPerTick[t - 1], Is.EqualTo(doubled ? 2 : 1), $"tick {t - idleEnd} after the idle stretch");
            }

            server.AssertWindowBound();
            Assert.That(server.Steps, Is.LessThanOrEqualTo(server.ServerTick + Slack));
        }

        [Test]
        public void IdleCredit_ExpiresAfterTheWindow_AndLoadingEarnsNone()
        {
            // Review finding bucket-no-expiry: a client goes quiet for 100 ticks (cover), comes back at one input per tick
            // for 61 ticks (more than the window), then sends two per tick when it needs to cross open ground: the idle
            // stretch bought nothing any more, only the slack runs.
            var server = new ServerQueue(Settings());
            uint next = 0;
            for (var i = 0; i < 2; i++)
            {
                server.Receive(next++);
            }

            for (var tick = 0; tick < 300; tick++)
            {
                server.Receive(next++);
                server.Tick();
            }

            for (var tick = 0; tick < 100; tick++)
            {
                server.Tick(); // drains the 2 queued, then idles
            }

            Assert.That(server.CatchUp.IdleTokens, Is.GreaterThan(50), "the idle ticks of the last 2 s");
            for (var tick = 0; tick < 61; tick++)
            {
                server.Receive(next++);
                server.Tick();
            }

            Assert.That(server.CatchUp.IdleTokens, Is.EqualTo(0), "expired");
            Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(0));
            for (var tick = 0; tick < 600; tick++)
            {
                server.Receive(next++);
                server.Receive(next++);
                server.Tick();
            }

            Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(Slack), "only the slack");
            server.AssertWindowBound();

            // Loading and WaitsForOwnerInput: ticks before the first input earn nothing (the motor calls BeginTick from its
            // spawn on; nothing is counted until the first input ran).
            var loading = new ServerQueue(Settings());
            for (var tick = 0; tick < 500; tick++)
            {
                loading.CatchUp.BeginTick();
            }

            Assert.That(loading.CatchUp.Credit, Is.EqualTo(Slack));
            Assert.That(loading.CatchUp.ElapsedTicks, Is.EqualTo(0));
            for (var tick = 0; tick < 600; tick++)
            {
                loading.Receive(next++);
                loading.Receive(next++);
                loading.Tick();
            }

            Assert.That(loading.Stats.CaughtUpTotal, Is.EqualTo(Slack));
            Assert.That(loading.Ran.Count, Is.EqualTo(600 + Slack));
        }

        [Test]
        public void BurstAndStall_WithRepeat_NeverRunsMoreMotorStepsThanTicksPlusSlack()
        {
            // Review finding authority-2: a client sends its inputs in bursts of 11 every 11 ticks. With the repeat fallback
            // the empty ticks repeat the last input (the player moves), so they must not also pay for the late inputs as
            // extras: before the fix the 4 repeated ticks banked the 4 tokens the next burst spent, 15 motor steps per 11
            // ticks (1.36x) and never throttled. Now: the slack once, then one step per tick, and the repeated ticks and
            // the throttling show in the counters. With hold the empty ticks are idle: they pay for the extras, and the
            // motor steps are still at most ticks + slack.
            foreach (var fallback in new[] { LostInputFallback.Repeat, LostInputFallback.Hold })
            {
                var server = new ServerQueue(Settings(), fallback);
                uint next = 0;
                for (var tick = 0; tick < 3300; tick++)
                {
                    if (tick % 11 == 0)
                    {
                        for (var i = 0; i < 11; i++)
                        {
                            server.Receive(next++);
                        }
                    }

                    server.Tick();
                    Assert.That(server.Steps, Is.LessThanOrEqualTo(server.ServerTick + Slack), $"{fallback}, tick {server.ServerTick}");
                }

                TestContext.WriteLine($"{fallback}: caught up {server.Stats.CaughtUpTotal}, throttled {server.Stats.ThrottledTotal}, " +
                                      $"fallback ticks {server.FallbackTicks}, steps {server.Steps} in {server.ServerTick} ticks");
                server.AssertWindowBound();
                if (fallback == LostInputFallback.Repeat)
                {
                    Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(Slack));
                    Assert.That(server.FallbackTicks, Is.LessThanOrEqualTo(Slack), "no extras, so the queue covers every tick");
                    Assert.That(server.Stats.ThrottledTotal, Is.GreaterThan(1000));
                }
                else
                {
                    Assert.That(server.Stats.CaughtUpTotal, Is.GreaterThan(1000), "hold: the idle ticks pay for the catch-up");
                }
            }
        }

        [Test]
        public void Speedhack_WithCatchUpOff_IsTickRate_AndOn_NeverMoreThanTicksPlusSlack_SinceTheFirstInput()
        {
            // Whatever the pattern (bursts, pauses, double rate), steps never exceed the ticks since the first input + slack,
            // and every 2 s window ending on a caught-up input holds at most 60 + 4. Off: never more than one per tick.
            foreach (var enabled in new[] { false, true })
            {
                foreach (var fallback in new[] { LostInputFallback.Hold, LostInputFallback.Repeat })
                {
                    var server = new ServerQueue(Settings(enabled), fallback);
                    var random = new System.Random(99);
                    uint next = 0;
                    for (var tick = 0; tick < 6000; tick++)
                    {
                        var send = random.Next(0, 4); // 0-3 inputs a tick: 1.5 per tick on average
                        for (var i = 0; i < send; i++)
                        {
                            server.Receive(next++);
                        }

                        server.Tick();
                        Assert.That(server.Steps, Is.LessThanOrEqualTo(server.ServerTick + (enabled ? Slack : 0)));
                        Assert.That(server.CatchUp.Steps, Is.EqualTo(server.Steps), "the budget counts what the motor ran");
                    }

                    server.AssertWindowBound();
                    if (!enabled)
                    {
                        Assert.That(server.Stats.CaughtUpTotal, Is.EqualTo(0));
                    }
                }
            }
        }

        [Test]
        public void AtMostOneExtraPerTick_AndTheDepthRuleCountsTheInputThatRan()
        {
            var catchUp = new InputCatchUp(new InputCatchUpSettings
            {
                Enabled = true, AboveDepth = 3, Slack = 16, WindowSeconds = 10f,
            });
            catchUp.BeginTick();
            Assert.That(catchUp.AfterConsume(2, out var throttled), Is.EqualTo(0), "3 waited before the tick: not over 3");
            Assert.That(throttled, Is.False);
            catchUp.BeginTick();
            Assert.That(catchUp.AfterConsume(3, out _), Is.EqualTo(1), "4 waited: one extra");
            catchUp.BeginTick();
            Assert.That(catchUp.AfterConsume(200, out _), Is.EqualTo(1), "never more than one");
            catchUp.BeginTick();
            Assert.That(catchUp.AfterConsume(0, out _), Is.EqualTo(0));
            Assert.That(catchUp.Steps, Is.EqualTo(6));
            Assert.That(catchUp.ElapsedTicks, Is.EqualTo(4));
            Assert.That(catchUp.SlackLeft, Is.EqualTo(14));

            // Off: never, and never throttled; the budget still counts.
            var off = new InputCatchUp(Settings(enabled: false));
            off.BeginTick();
            Assert.That(off.AfterConsume(14, out var offThrottled), Is.EqualTo(0));
            Assert.That(offThrottled, Is.False);
            Assert.That(off.Credit, Is.EqualTo(4));
            Assert.That(off.Steps, Is.EqualTo(1));

            // Idle ticks are tokens only while they are in the window; Reset (a respawn) starts over at the slack.
            var bucket = new InputCatchUp(Settings());
            Assert.That(bucket.WindowTicks, Is.EqualTo(60));
            bucket.BeginTick();
            bucket.AfterConsume(0, out _); // the first input
            for (var i = 0; i < 1000; i++)
            {
                bucket.BeginTick();
            }

            Assert.That(bucket.IdleTokens, Is.EqualTo(59), "the window's other ticks");
            Assert.That(bucket.Credit, Is.EqualTo(59 + 4));
            bucket.Reset();
            Assert.That(bucket.Credit, Is.EqualTo(4));
            Assert.That(bucket.IdleTokens, Is.EqualTo(0));

            // A repeated fallback tick is a step: it leaves no token.
            bucket.BeginTick();
            bucket.AfterConsume(0, out _);
            bucket.BeginTick();
            bucket.CountRepeatedStep();
            bucket.BeginTick();
            Assert.That(bucket.IdleTokens, Is.EqualTo(0));
            bucket.BeginTick(); // the tick before had no step
            Assert.That(bucket.IdleTokens, Is.EqualTo(1));
            Assert.That(bucket.Steps, Is.EqualTo(2));

            // Without slack and with a 1-tick window the tick's own input still runs and nothing is ever caught up.
            var tight = new InputCatchUp(new InputCatchUpSettings { Enabled = true, AboveDepth = 3, Slack = 0, WindowSeconds = 0f });
            Assert.That(tight.WindowTicks, Is.EqualTo(1));
            for (var i = 0; i < 10; i++)
            {
                tight.BeginTick();
                Assert.That(tight.AfterConsume(10, out var tightThrottled), Is.EqualTo(0));
                Assert.That(tightThrottled, Is.True);
            }
        }

        // ------------------------------------------------------------ two inputs in one server tick: determinism

        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Motor = PlayerMotorSettings.Default;

        private struct Player
        {
            public MotorState State;
            public WeaponLoadout Loadout;

            public WeaponStepResult Step(in PlayerInput input, bool received = true)
            {
                var before = State;
                State = PlayerMotorSimulation.Step(State, input, Dt, Motor, FlatGround.Instance, Vector3.zero, Loadout,
                    received, out var result);
                Loadout.Apply(result, before.Weapon);
                return result;
            }
        }

        private static Player Armed()
        {
            var rifle = WeaponSettings.TestRifle;
            var player = new Player { State = PlayerMotorSimulation.Spawn(new Vector3(1f, 0f, 2f), 0f, Motor) };
            player.State.Grounded = true;
            player.Loadout.Set(0, WeaponSlotLoadout.Of(rifle, 30, 300, ammoKey: 0, weaponIndex: 3));
            player.State.Armed = true;
            player.State.Weapon = WeaponState.Spawn(WeaponSlot.Primary, rifle, 30);
            return player;
        }

        private static List<PlayerInput> Script()
        {
            // Walking, turning, sprays, taps and a reload: every input changes the state.
            var inputs = new List<PlayerInput>();
            var random = new System.Random(5);
            byte trigger = 0, reload = 0;
            var held = false;
            for (var tick = 0; tick < 3000; tick++)
            {
                if (random.Next(0, 15) == 0) held = !held;
                if (random.Next(0, 10) == 0) trigger = WeaponInput.NextSeq(trigger);
                if (random.Next(0, 120) == 0) reload = WeaponInput.NextSeq(reload);
                var buttons = held ? PlayerButtons.Trigger : PlayerButtons.None;
                if (random.Next(0, 4) == 0) buttons |= PlayerButtons.Aim;
                inputs.Add(new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble()),
                    Yaw = tick * 0.7f,
                    Pitch = (float)random.NextDouble() * 40f - 20f,
                    Buttons = buttons,
                    RequestedPosture = Posture.Stand,
                    Weapon = new WeaponInput
                    {
                        RequestedSlot = 0, RequestedFireMode = FireMode.Auto, TriggerSeq = trigger, ReloadSeq = reload,
                    }.Pack(),
                });
            }

            return inputs;
        }

        [Test]
        public void CaughtUpInputs_AreSimulatedAsTheirOwnTicks_SoTheServerEndsOnTheOwnersPrediction()
        {
            // The owner predicts one input per tick. The server gets them with stalls of up to 4 ticks and bursts, runs a
            // tick without input as hold (D8: within 4 missing ticks the state stays, so a late input catches up exactly;
            // with repeat the server is one step ahead, as before the catch-up) and catches up one extra input per tick.
            // After every input the server's state, step result and loadout equal the owner's prediction for that input
            // tick bit for bit, whether it ran alone or as the second input of a server tick; both inputs of such a tick
            // build their own ShooterSnapshot (own input tick, own fire flag) under the same server tick.
            var inputs = Script();
            var owner = Armed();
            var predicted = new List<(MotorState State, WeaponStepResult Step, LoadoutAmmo Ammo)>();
            foreach (var input in inputs)
            {
                var step = owner.Step(input);
                predicted.Add((owner.State, step, owner.Loadout.GetAmmo()));
            }

            var server = Armed();
            var queue = new ServerQueue(Settings());
            var arrivals = new Queue<uint>();
            var random = new System.Random(11);
            var stalledUntil = -1;
            int sharedTicks = 0, sharedFired = 0, missed = 0;
            var lastServerTick = -1;
            var lastSnapshot = default(ShooterSnapshot);
            var next = 0u;
            while (queue.Ran.Count < inputs.Count)
            {
                if (next < inputs.Count)
                {
                    arrivals.Enqueue(next++);
                }

                if (stalledUntil < 0 && random.Next(0, 20) == 0)
                {
                    stalledUntil = queue.ServerTick + random.Next(2, 5);
                }

                if (queue.ServerTick >= stalledUntil)
                {
                    stalledUntil = -1;
                    while (arrivals.Count > 0)
                    {
                        queue.Receive(arrivals.Dequeue());
                    }
                }

                var ranBefore = queue.Ran.Count;
                queue.Tick();
                if (queue.Ran.Count == ranBefore)
                {
                    missed++;
                    Assert.That(PlayerMotorSimulation.HoldsState(LostInputFallback.Hold, missed, Motor), Is.True,
                        "stalls stay within the hold window");
                    continue;
                }

                missed = 0;
                for (var i = ranBefore; i < queue.Ran.Count; i++)
                {
                    var (inputTick, serverTick) = queue.Ran[i];
                    var step = server.Step(inputs[(int)inputTick]);
                    var expected = predicted[(int)inputTick];
                    PlayerMotorSimulationTests.AssertBitIdentical(server.State, expected.State, $"input {inputTick}");
                    Assert.That(step, Is.EqualTo(expected.Step), $"input {inputTick}: step result");
                    Assert.That(server.Loadout.GetAmmo(), Is.EqualTo(expected.Ammo), $"input {inputTick}: loadout");

                    var snapshot = ShooterSnapshot.FromStep(inputTick, (uint)serverTick, server.State, server.Loadout, step);
                    Assert.That(snapshot.InputTick, Is.EqualTo(inputTick));
                    Assert.That(snapshot.Fire, Is.EqualTo(expected.Step.Fired));
                    if (serverTick == lastServerTick)
                    {
                        sharedTicks++;
                        Assert.That(snapshot.ServerTick, Is.EqualTo(lastSnapshot.ServerTick));
                        Assert.That(snapshot.InputTick, Is.EqualTo(lastSnapshot.InputTick + 1));
                        sharedFired += snapshot.Fire ? 1 : 0;
                    }

                    lastServerTick = serverTick;
                    lastSnapshot = snapshot;
                }
            }

            var ownerShots = 0;
            foreach (var p in predicted)
            {
                ownerShots += p.Step.Fired ? 1 : 0;
            }

            TestContext.WriteLine($"owner shots {ownerShots}; server ticks {queue.ServerTick} for {inputs.Count} inputs, caught up {queue.Stats.CaughtUpTotal} " +
                                  $"(fired {sharedFired}), fallback ticks {queue.FallbackTicks}, max depth {queue.Stats.Max}");
            Assert.That(sharedTicks, Is.EqualTo(queue.Stats.CaughtUpTotal));
            Assert.That(sharedTicks, Is.GreaterThan(100));
            Assert.That(sharedFired, Is.GreaterThan(0), "some caught-up inputs fired");
            Assert.That(queue.Dropped, Is.EqualTo(0));
        }
    }
}
