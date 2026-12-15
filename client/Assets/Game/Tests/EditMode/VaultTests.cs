using System.Collections.Generic;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The simple vault (ADR 003 step S12) with fake level boxes (<see cref="FakeCeilingBody"/>): the trigger rules for
    /// each obstacle height and every way a vault is refused, the arc as a pure function of the reconciled state, exact
    /// replays from mid-vault states, the input and push being ignored while it runs, stamina, the broadcast flag, and the
    /// bots' run along the grey box's vault lane. The real probes are in <c>CharacterControllerBodyTests</c>.
    /// </summary>
    public sealed class VaultTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Settings = PlayerMotorSettings.Default;
        private static int Duration => PlayerMotorSimulation.VaultDuration(Settings);

        /// <summary>Thin-wall landing: face + max depth + radius + landing offset.</summary>
        private static float ThinLanding(float face) =>
            face + Settings.Vault.MaxDepth + Settings.StandCapsule.Radius + Settings.Vault.LandingOffset;

        private static MotorState Standing(Vector3 feet = default, float yaw = 0f) => PlayerMotorSimulation.Spawn(feet, yaw, Settings);

        private static PlayerInput Forward(PlayerButtons buttons = PlayerButtons.None, float forward = 1f, float sideways = 0f) =>
            new PlayerInput { Move = new Vector2(sideways, forward), Buttons = buttons };

        /// <summary>A wall across the way (3 m wide), its near face <paramref name="face"/> ahead of the origin along +Z.</summary>
        private static FakeCeilingBody Wall(float height, float depth, float face = 0.6f) =>
            new FakeCeilingBody { IsUnderCeiling = _ => false }
                .AddBox(new Vector3(0f, 0f, face + depth / 2f), new Vector3(3f, height, depth));

        private static VaultCheck Check(IMotorBody body, out VaultPlan plan) =>
            PlayerMotorSimulation.CheckVault(body, Vector3.zero, 0f, Settings, out plan);

        // ------------------------------------------------------------------ trigger rules

        [TestCase(0.5f)]
        [TestCase(1.0f)]
        [TestCase(1.2f)]
        public void ThinWall_WithinTheHeightRange_IsVaultedOver_LandingBeyond(float height)
        {
            Assert.That(Check(Wall(height, 0.3f), out var plan), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(plan.ObstacleHeight, Is.EqualTo(height).Within(1e-4f));
            Assert.That(plan.ObstacleDistance, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(plan.End.x, Is.EqualTo(0f));
            Assert.That(plan.End.y, Is.EqualTo(0f).Within(1e-4f), "on the ground beyond");
            Assert.That(plan.End.z, Is.EqualTo(ThinLanding(0.6f)).Within(1e-4f));
            Assert.That(plan.ArcHeight, Is.EqualTo(height + Settings.Vault.Clearance).Within(1e-4f), "the feet clear the top");
            Assert.That(plan.Rise, Is.EqualTo(0.6f - Settings.StandCapsule.Radius).Within(1e-4f), "up where the capsule meets the face");
        }

        [TestCase(0.5f)]
        [TestCase(1.0f)]
        [TestCase(1.2f)]
        public void FeetRestingAboveTheGround_MeasureFromTheGround(float height)
        {
            // Review round 4: a grounded CharacterController rests up to its skin width above the floor; measured from the
            // feet, the 0.5 m wall read 0.46 m (TooLow). Measured from the ground under them, every height is the same.
            const float rest = 0.04f;
            var body = Wall(height, 0.3f);
            body.RestHeight = rest;
            var feet = new Vector3(0f, rest, 0f);
            Assert.That(PlayerMotorSimulation.CheckVault(body, feet, 0f, Settings, out var plan), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(plan.ObstacleHeight, Is.EqualTo(height).Within(1e-4f));
            Assert.That(plan.End.y, Is.EqualTo(0f).Within(1e-4f), "lands on the ground, not 4 cm above it");
            Assert.That(feet.y + plan.ArcHeight, Is.EqualTo(height + Settings.Vault.Clearance).Within(1e-4f), "apex above the top");

            // Through Step, from a state that walked onto the ground (resting 4 cm up).
            var s = Standing(new Vector3(0f, 0f, -1f));
            for (var k = 0; k < 3; k++)
            {
                s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
            }

            Assert.That(s.Position.y, Is.EqualTo(rest).Within(1e-6f));
            s.Position = feet;
            s = PlayerMotorSimulation.Step(s, Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - 1), $"{height} m wall vaulted from resting feet");
        }

        [Test]
        public void ThinPanel_ThinnerThanTheTopProbeInset_IsVaultedOver()
        {
            // Review round 4: the top ray 5 cm behind the face missed a 3 cm fence panel and hit the ground (TooLow).
            Assert.That(Check(Wall(1f, 0.03f), out var plan), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(plan.ObstacleHeight, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(Check(Wall(0.6f, 0.03f), out plan), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(plan.ObstacleHeight, Is.EqualTo(0.6f).Within(1e-4f));
        }

        [TestCase(0.39f)]
        [TestCase(0.6f)]
        [TestCase(0.79f)]
        public void VaultPath_NeverPassesThroughTheObstacle(float face)
        {
            // Review round 4: the sine arc moved forward while it rose, so a wall close ahead was entered before the feet
            // were over it. Every tick, wherever the capsule is over the wall horizontally, the feet are above its top, and
            // the standing capsule (the controller's) overlaps nothing.
            foreach (var (height, depth) in new[] { (0.5f, 0.3f), (1.2f, 0.3f), (1.2f, Settings.Vault.MaxDepth), (1f, 0.03f), (1f, 2f) })
            {
                var body = Wall(height, depth, face);
                var probe = Wall(height, depth, face);
                var s = PlayerMotorSimulation.Step(Standing(), Forward(PlayerButtons.Jump), Dt, Settings, body);
                Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - 1), $"face {face}, {height} x {depth}");
                var r = Settings.StandCapsule.Radius;
                for (var k = 1; k <= Duration; k++)
                {
                    if (k > 1)
                    {
                        s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
                    }

                    var p = s.Position;
                    var at = $"face {face}, {height} x {depth}, tick {k}: feet {p.z:0.###}, {p.y:0.###}";
                    if (p.z + r > face && p.z - r < face + depth)
                    {
                        Assert.That(p.y, Is.GreaterThanOrEqualTo(height - 1e-4f), at);
                    }

                    Assert.That(probe.CanOccupy(p, Settings.StandCapsule.Height, r), Is.True, at);
                }
            }
        }

        [TestCase(1.5f, VaultCheck.TooHigh)] // reaches the chest probe (1.4 m): the grey box's too-high wall
        [TestCase(1.3f, VaultCheck.TooHigh)] // below the chest, above the 1.2 m maximum
        [TestCase(0.45f, VaultCheck.TooLow)] // the knee probe (0.4 m) sees it, below the 0.5 m minimum
        [TestCase(0.3f, VaultCheck.NoObstacle)] // under the knee probe (and under the step offset: walked over)
        public void Obstacle_OutsideTheHeightRange_IsNotVaulted(float height, VaultCheck expected)
        {
            Assert.That(Check(Wall(height, 0.3f), out _), Is.EqualTo(expected));
        }

        [Test]
        public void DeepBox_IsMantledOnto_LandingOnTop()
        {
            Assert.That(Check(Wall(1f, 2f), out var plan), Is.EqualTo(VaultCheck.OntoObstacle));
            Assert.That(plan.End.y, Is.EqualTo(1f).Within(1e-4f), "on top");
            Assert.That(plan.End.z, Is.EqualTo(0.6f + Settings.StandCapsule.Radius + Settings.Vault.LandingOffset).Within(1e-4f));

            // Exactly max depth is still thin (the probe looks VaultDepthEpsilon beyond it); a little deeper is a mantle.
            Assert.That(Check(Wall(1f, Settings.Vault.MaxDepth), out var exact), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(exact.End.z, Is.EqualTo(ThinLanding(0.6f)).Within(1e-4f));
            Assert.That(Check(Wall(1f, Settings.Vault.MaxDepth - 0.01f), out _), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(Check(Wall(1f, Settings.Vault.MaxDepth + 0.05f), out _), Is.EqualTo(VaultCheck.OntoObstacle));
        }

        [Test]
        public void Obstacle_BeyondTheProbeReach_IsNotVaulted()
        {
            Assert.That(Check(Wall(1f, 0.3f, face: Settings.Vault.ProbeDistance + 0.05f), out _), Is.EqualTo(VaultCheck.NoObstacle));
            Assert.That(Check(Wall(1f, 0.3f, face: Settings.Vault.ProbeDistance - 0.05f), out _), Is.EqualTo(VaultCheck.OverObstacle));
        }

        [Test]
        public void ChestBlocked_BeforeTheLanding_IsNotVaulted()
        {
            // A beam at chest height just behind the wall.
            var body = Wall(1f, 0.3f).AddBox(new Vector3(0f, 1.3f, 1.2f), new Vector3(3f, 0.7f, 0.4f));
            Assert.That(Check(body, out _), Is.EqualTo(VaultCheck.PathBlocked));
        }

        [Test]
        public void NoRoomOverTheTop_IsNotVaulted()
        {
            // A lintel over the wall (a window 0.6 m high): the chest probe passes under it, the tucked body does not fit.
            var body = Wall(1f, 0.3f).AddBox(new Vector3(0f, 1.6f, 0.7f), new Vector3(3f, 0.4f, 0.6f));
            Assert.That(Check(body, out _), Is.EqualTo(VaultCheck.PathBlocked));
        }

        [Test]
        public void LandingBlocked_IsNotVaulted()
        {
            // A slab above the landing (from 1.5 m): over the chest probe, but the standing capsule does not fit under it.
            var body = Wall(1f, 0.3f).AddBox(new Vector3(0f, 1.5f, 1.9f), new Vector3(3f, 0.5f, 1f));
            Assert.That(Check(body, out _), Is.EqualTo(VaultCheck.LandingBlocked));
            Assert.That(body.BlockedStandUps, Is.EqualTo(1));
        }

        [Test]
        public void LandingHigherThanTheObstacle_IsNotVaulted()
        {
            // A 0.6 m wall with a 1 m block right behind it: the landing would be above the top.
            var body = Wall(0.6f, 0.3f).AddBox(new Vector3(0f, 0f, 2.15f), new Vector3(3f, 1f, 1.7f));
            Assert.That(Check(body, out _), Is.EqualTo(VaultCheck.NoLanding));
        }

        [Test]
        public void Jump_WhereNoVaultFits_IsANormalJump([Values(1.5f, 1.3f, 0.45f)] float height)
        {
            var body = Wall(height, 0.3f);
            var s = PlayerMotorSimulation.Step(Standing(), Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(0));
            Assert.That(s.VerticalVelocity, Is.EqualTo(Settings.JumpSpeed));
            Assert.That(s.Grounded, Is.False);
        }

        [Test]
        public void NoVault_WhenCrouchedAirborneOrNotMovingForward()
        {
            var body = Wall(1f, 0.3f);
            var crouched = Standing();
            crouched.Posture = Posture.Crouch;
            var s = PlayerMotorSimulation.Step(crouched, Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(0), "a crouched Jump only stands up");
            Assert.That(s.Posture, Is.EqualTo(Posture.Stand));
            Assert.That(s.VerticalVelocity, Is.LessThanOrEqualTo(0f));

            var airborne = Standing();
            airborne.Grounded = false;
            airborne.VerticalVelocity = 1f;
            Assert.That(PlayerMotorSimulation.Step(airborne, Forward(PlayerButtons.Jump), Dt, Settings, body).VaultTicksLeft, Is.EqualTo(0));

            foreach (var move in new[] { new Vector2(0f, 0.4f), new Vector2(1f, 0f), new Vector2(0f, -1f), Vector2.zero })
            {
                var jump = PlayerMotorSimulation.Step(Standing(), new PlayerInput { Move = move, Buttons = PlayerButtons.Jump },
                    Dt, Settings, body);
                Assert.That(jump.VaultTicksLeft, Is.EqualTo(0), $"move {move}");
                Assert.That(jump.VerticalVelocity, Is.EqualTo(Settings.JumpSpeed), $"move {move}: a normal jump");
            }

            var noJump = PlayerMotorSimulation.Step(Standing(), Forward(), Dt, Settings, body);
            Assert.That(noJump.VaultTicksLeft, Is.EqualTo(0), "no Jump, no vault");
        }

        // ------------------------------------------------------------------ the vault in Step

        [Test]
        public void Jump_AtAThinWall_VaultsAlongAPureArc_AndLandsBeyond()
        {
            var body = Wall(1f, 0.3f);
            var start = Standing();
            var s = PlayerMotorSimulation.Step(start, Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - 1));
            Assert.That(s.VaultStart, Is.EqualTo(start.Position));
            var end = s.VaultEnd;
            var arc = s.VaultArcHeight;
            var rise = s.VaultRise;
            Assert.That(rise, Is.EqualTo(0.6f - Settings.StandCapsule.Radius).Within(1e-4f));
            Assert.That(end.z, Is.EqualTo(ThinLanding(0.6f)).Within(1e-4f));
            Assert.That((int)s.Stamina, Is.EqualTo(Settings.StaminaMax - Settings.Vault.StaminaCost));
            Assert.That(s.RegenDelayTicks, Is.EqualTo(Settings.StaminaRegenDelayTicks));
            Assert.That(s.HorizontalVelocity, Is.EqualTo(new Vector2(0f, Settings.RunSpeed)), "run speed along the vault");

            var peak = 0f;
            for (var k = 1; k <= Duration; k++)
            {
                if (k > 1)
                {
                    s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
                }

                var expected = k == Duration
                    ? end
                    : PlayerMotorSimulation.VaultPosition(start.Position, end, arc, rise,
                        PlayerMotorSimulation.VaultOverLength(Settings), k / (float)Duration);
                Assert.That(s.Position, Is.EqualTo(expected).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer), $"tick {k}");
                Assert.That(body.LastTeleport, Is.EqualTo(expected).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer), $"tick {k}");
                Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - k), $"tick {k}");
                Assert.That(s.Grounded, Is.EqualTo(k == Duration), $"tick {k}: airborne until the landing");
                Assert.That(s.Yaw, Is.EqualTo(0f));
                Assert.That(s.Posture, Is.EqualTo(Posture.Stand), "vaulting keeps the Stand posture and hitboxes");
                var flags = PoseQuantization.Quantize(1, s).Flags;
                Assert.That(PoseFlagBits.Has(flags, PoseFlags.Vaulting), Is.EqualTo(k < Duration), $"tick {k}: the broadcast flag");
                Assert.That(PoseFlagBits.GetPosture(flags), Is.EqualTo(Posture.Stand));
                peak = Mathf.Max(peak, s.Position.y);
            }

            Assert.That(body.Moves, Is.EqualTo(0), "a vault never moves the body with collision");
            Assert.That(body.Teleports, Is.EqualTo(Duration));
            Assert.That(peak, Is.EqualTo(1f + Settings.Vault.Clearance).Within(1e-4f), "the middle ticks are at the apex, above the top");
            Assert.That(s.Position, Is.EqualTo(end).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer), "exactly the end");
            Assert.That(s.VerticalVelocity, Is.EqualTo(0f));
            Assert.That(s.VaultStart, Is.EqualTo(Vector3.zero), "an idle state carries no old vault");
            Assert.That(s.VaultEnd, Is.EqualTo(Vector3.zero));
            Assert.That(s.VaultArcHeight, Is.EqualTo(0f));
            Assert.That(s.VaultRise, Is.EqualTo(0f));

            // Normal movement again: on the ground, at run speed along the vault, slowing down without input.
            var next = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
            Assert.That(body.Moves, Is.EqualTo(1));
            Assert.That(next.Grounded, Is.True);
            Assert.That(next.HorizontalVelocity.y, Is.LessThan(Settings.RunSpeed));
            Assert.That(next.Position.z, Is.GreaterThan(end.z));
        }

        [Test]
        public void DeepBox_Mantle_EndsOnTop_AndWalksOn()
        {
            var body = Wall(1f, 2f);
            var s = PlayerMotorSimulation.Step(Standing(), Forward(PlayerButtons.Jump), Dt, Settings, body);
            for (var k = 1; k < Duration; k++)
            {
                s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
            }

            Assert.That(s.VaultTicksLeft, Is.EqualTo(0));
            Assert.That(s.Grounded, Is.True);
            Assert.That(s.Position.y, Is.EqualTo(1f).Within(1e-4f));
            for (var k = 0; k < 5; k++)
            {
                s = PlayerMotorSimulation.Step(s, Forward(), Dt, Settings, body);
            }

            Assert.That(s.Grounded, Is.True);
            Assert.That(s.Position.y, Is.EqualTo(1f).Within(1e-4f), "walks on along the top");
        }

        [Test]
        public void WhileVaulting_TheInputAndThePushAreIgnored_ExceptThePitch()
        {
            // Lost inputs (D8) cannot break a vault either: it needs no input at all.
            var quiet = Wall(1f, 0.3f);
            var busy = Wall(1f, 0.3f);
            var a = PlayerMotorSimulation.Step(Standing(), Forward(PlayerButtons.Jump), Dt, Settings, quiet);
            var b = PlayerMotorSimulation.Step(Standing(), Forward(PlayerButtons.Jump), Dt, Settings, busy);
            var noisy = new PlayerInput
            {
                Move = new Vector2(1f, -1f),
                Yaw = 90f,
                Pitch = 30f,
                Buttons = PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Aim | PlayerButtons.Walk | PlayerButtons.Trigger,
                RequestedPosture = Posture.Crouch,
            };
            for (var k = 1; k < Duration; k++)
            {
                a = PlayerMotorSimulation.Step(a, default, Dt, Settings, quiet);
                b = PlayerMotorSimulation.Step(b, noisy, Dt, Settings, busy, new Vector3(5f, 0f, 5f));
                Assert.That(b.Position, Is.EqualTo(a.Position).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer), $"tick {k}");
                Assert.That(b.VaultTicksLeft, Is.EqualTo(a.VaultTicksLeft));
                Assert.That(b.Yaw, Is.EqualTo(0f), "facing locked to the vault");
                Assert.That(b.Posture, Is.EqualTo(Posture.Stand), "no crouch while vaulting");
                Assert.That(b.Aiming, Is.False);
                Assert.That(b.Pitch, Is.EqualTo(30f), "the look still moves");
            }

            Assert.That(b.VaultTicksLeft, Is.EqualTo(0));
            Assert.That(busy.Moves, Is.EqualTo(0));
            var after = PlayerMotorSimulation.Step(b, noisy, Dt, Settings, busy);
            Assert.That(after.VaultTicksLeft, Is.EqualTo(0), "the Jump held through the landing does not chain a vault (no wall ahead)");
            Assert.That(after.Posture, Is.EqualTo(Posture.Stand), "Jump still asks for Stand; the crouch comes once it is released");
        }

        [Test]
        public void SprintingIntoAVault_GoesOnSprintingAfterIt_WithoutTheRestartThreshold()
        {
            var body = Wall(1f, 0.3f);
            var s = Standing();
            s.Sprinting = true;
            s.HorizontalVelocity = new Vector2(0f, Settings.SprintSpeed);
            s.Stamina = (ushort)(Settings.SprintRestartStamina - 500); // a running sprint only needs some stamina
            s = PlayerMotorSimulation.Step(s, Forward(PlayerButtons.Jump | PlayerButtons.Sprint), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - 1), "a sprint jump at a wall vaults");
            for (var k = 1; k < Duration; k++)
            {
                s = PlayerMotorSimulation.Step(s, Forward(PlayerButtons.Sprint), Dt, Settings, body);
                Assert.That(s.Sprinting, Is.True, "carried through the vault");
            }

            Assert.That((int)s.Stamina, Is.GreaterThan(0));
            Assert.That((int)s.Stamina, Is.LessThan(Settings.SprintRestartStamina));
            s = PlayerMotorSimulation.Step(s, Forward(PlayerButtons.Sprint), Dt, Settings, body);
            Assert.That(s.Sprinting, Is.True, "the sprint goes on after the landing");
        }

        [Test]
        public void Vault_CostsStamina_IsNeverRefused_AndOnlyRegensWhileRunning()
        {
            var body = Wall(1f, 0.3f);
            var s = Standing();
            s.Stamina = 300;
            s = PlayerMotorSimulation.Step(s, Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(s.VaultTicksLeft, Is.EqualTo(Duration - 1), "never refused for stamina");
            Assert.That((int)s.Stamina, Is.EqualTo(0));
            for (var k = 1; k < Duration; k++)
            {
                s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
            }

            Assert.That((int)s.RegenDelayTicks, Is.EqualTo(Settings.StaminaRegenDelayTicks - (Duration - 1)), "the delay counts down");
            Assert.That((int)s.Stamina, Is.EqualTo(0));
        }

        [Test]
        public void VaultPosition_IsAPureFunction_RiseOverDrop_AtOneSpeed()
        {
            // Along +Z, 2 m, ending 0.5 m higher: up 1.5 m within the first 0.4 m, 1 m over at the apex, then down to the end.
            var start = new Vector3(1f, 2f, 3f);
            var end = new Vector3(1f, 2.5f, 5f);
            const float apex = 1.5f, rise = 0.4f, over = 1f;
            Vector3 At(float p) => PlayerMotorSimulation.VaultPosition(start, end, apex, rise, over, p);
            Assert.That(At(0f), Is.EqualTo(start));
            Assert.That(At(1f), Is.EqualTo(end).Within(1e-5f));

            var rising = Mathf.Sqrt(rise * rise + apex * apex);
            var landing = Mathf.Sqrt(0.6f * 0.6f + 1f * 1f); // 0.6 m on, 1 m down
            var total = rising + over + landing;
            var top = At(rising / total);
            Assert.That(top.z, Is.EqualTo(3.4f).Within(1e-5f), "the apex where the rise ends");
            Assert.That(top.y, Is.EqualTo(3.5f).Within(1e-5f));
            var middle = At((rising + over / 2f) / total);
            Assert.That(middle.z, Is.EqualTo(3.9f).Within(1e-5f));
            Assert.That(middle.y, Is.EqualTo(3.5f).Within(1e-5f), "level over the obstacle");
            var drop = At((rising + over) / total);
            Assert.That(drop.z, Is.EqualTo(4.4f).Within(1e-5f));
            Assert.That(drop.y, Is.EqualTo(3.5f).Within(1e-5f));

            // One speed: equal progress steps move equal distances along the path.
            for (var i = 0; i < 12; i++)
            {
                var a = At(i / 12f);
                var b = At((i + 1) / 12f);
                Assert.That(Vector3.Distance(a, b), Is.LessThanOrEqualTo(total / 12f + 1e-4f), $"step {i}");
                Assert.That(b.z, Is.GreaterThanOrEqualTo(a.z), "never back");
                Assert.That(b.x, Is.EqualTo(1f));
                Assert.That(At(i / 12f), Is.EqualTo(At(i / 12f)).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer));
            }

            // A mantle: the over part reaches past the end, so the path stops there and settles straight down.
            var mantleEnd = new Vector3(1f, 3f, 4f);
            var settle = PlayerMotorSimulation.VaultPosition(start, mantleEnd, apex, rise, over, 0.99f);
            Assert.That(settle.z, Is.EqualTo(4f).Within(1e-5f));
            Assert.That(settle.y, Is.InRange(3f, 3.5f));
            Assert.That(PlayerMotorSimulation.VaultPosition(start, start, 1f, 0f, 1f, 0.25f), Is.EqualTo(start + Vector3.up * 0.5f),
                "no horizontal length: straight up (half way at a quarter) and down");
            Assert.That(PlayerMotorSimulation.VaultPosition(start, start, 1f, 0f, 1f, 0.5f), Is.EqualTo(start + Vector3.up));
        }

        [Test]
        public void ReplayFromAnyReconciledMidVaultState_IsBitIdentical()
        {
            // What prediction relies on: the vault is all in MotorState, so a reconcile in the middle of one, replayed
            // with the same inputs on a body that has seen nothing (a fresh one), gives every later state bit for bit.
            var inputs = new List<PlayerInput>();
            var random = new System.Random(7);
            for (var i = 0; i < 150; i++)
            {
                var jump = i == 3 || random.Next(0, 6) == 0;
                inputs.Add(new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 0.4f - 0.2f, 0.6f + (float)random.NextDouble() * 0.4f),
                    Yaw = (float)random.NextDouble() * 10f - 5f,
                    Pitch = (float)random.NextDouble() * 60f - 30f,
                    Buttons = (jump ? PlayerButtons.Jump : PlayerButtons.None) |
                              (random.Next(0, 3) == 0 ? PlayerButtons.Sprint : PlayerButtons.None),
                    RequestedPosture = random.Next(0, 8) == 0 ? Posture.Crouch : Posture.Stand,
                });
            }

            FakeCeilingBody Level()
            {
                var body = new FakeCeilingBody { IsUnderCeiling = _ => false };
                body.AddBox(new Vector3(0f, 0f, 0.75f), new Vector3(20f, 1f, 0.3f)); // thin wall
                body.AddBox(new Vector3(0f, 0f, 5.5f), new Vector3(20f, 0.8f, 3f)); // deep box, face at 4
                body.AddBox(new Vector3(0f, 0f, 10.15f), new Vector3(20f, 1.2f, 0.3f)); // thin wall, face at 10
                return body;
            }

            var first = Level();
            var states = new MotorState[inputs.Count + 1];
            states[0] = Standing();
            var vaults = 0;
            var mantles = 0;
            for (var i = 0; i < inputs.Count; i++)
            {
                states[i + 1] = PlayerMotorSimulation.Step(states[i], inputs[i], Dt, Settings, first);
                if (states[i].VaultTicksLeft == 0 && states[i + 1].VaultTicksLeft > 0)
                {
                    vaults++;
                    if (states[i + 1].VaultEnd.y > 0.5f) mantles++;
                }
            }

            TestContext.WriteLine($"vaults {vaults}, mantles {mantles}");
            Assert.That(vaults, Is.GreaterThanOrEqualTo(3), "over the wall, onto the box, over the last wall");
            Assert.That(mantles, Is.EqualTo(1));
            for (var reconciled = 0; reconciled < states.Length; reconciled++)
            {
                var replay = states[reconciled];
                var fresh = Level();
                for (var i = reconciled; i < inputs.Count; i++)
                {
                    replay = PlayerMotorSimulation.Step(replay, inputs[i], Dt, Settings, fresh);
                    PlayerMotorSimulationTests.AssertBitIdentical(replay, states[i + 1], $"replay from {reconciled}, tick {i}");
                }
            }
        }

        [Test]
        public void IsVaultTick_CoversTheFirstMiddleAndLastTick()
        {
            var body = Wall(1f, 0.3f);
            var before = Standing();
            var s = PlayerMotorSimulation.Step(before, Forward(PlayerButtons.Jump), Dt, Settings, body);
            Assert.That(PlayerMotorSimulation.IsVaultTick(before, s), Is.True, "first");
            var ticks = 1;
            while (s.VaultTicksLeft > 0)
            {
                before = s;
                s = PlayerMotorSimulation.Step(s, default, Dt, Settings, body);
                Assert.That(PlayerMotorSimulation.IsVaultTick(before, s), Is.True);
                ticks++;
            }

            Assert.That(ticks, Is.EqualTo(Duration));
            Assert.That(PlayerMotorSimulation.IsVaultTick(s, PlayerMotorSimulation.Step(s, default, Dt, Settings, body)), Is.False);
        }

        // ------------------------------------------------------------------ bots

        [Test]
        public void BotInput_VaultLane_VaultsOverAndOnto_AndJumpsAtTheTooHighWall()
        {
            // The grey box's vault lane as fake boxes, and its bot route: the lane's start, then each obstacle's face.
            var z = GreyBoxSceneGenerator.VaultLaneZ;
            var obstacles = GreyBoxSceneGenerator.VaultLaneObstacles;
            var points = new List<Vector3> { new Vector3(GreyBoxSceneGenerator.VaultLaneStartX, 0f, z) };
            FakeCeilingBody Level()
            {
                var body = new FakeCeilingBody { IsUnderCeiling = _ => false };
                foreach (var o in obstacles)
                {
                    body.AddBox(new Vector3(o.FaceX + o.Depth / 2f, 0f, z), new Vector3(o.Depth, o.Height, GreyBoxSceneGenerator.VaultLaneWidth));
                }

                return body;
            }

            foreach (var o in obstacles)
            {
                points.Add(new Vector3(o.FaceX, 0f, z));
            }

            var route = new BotRoute(points.ToArray());
            var thinVaultable = 0;
            foreach (var o in obstacles)
            {
                if (o.Height <= Settings.Vault.MaxHeight && o.Depth <= Settings.Vault.MaxDepth) thinVaultable++;
            }

            for (var seed = 0; seed < 40; seed++)
            {
                var body = Level();
                var bot = new BotInputSource(seed, strafe: false, initialYaw: 90f, route: null, vaultRoute: route);
                var s = Standing(new Vector3(GreyBoxSceneGenerator.VaultLaneStartX - 3f, 0f, z), 90f);
                bool started = false, finished = false;
                int vaults = 0, overs = 0, mantles = 0, jumpsAtTooHigh = 0;
                for (var tick = 0; tick < 4000 && !finished; tick++)
                {
                    var onLane = bot.OnVaultLane; // the lane's last tick (the Jump at the last wall) ends it
                    var input = bot.Sample(s.Position, Dt);
                    var before = s;
                    s = PlayerMotorSimulation.Step(s, input, Dt, Settings, body);
                    started |= bot.OnVaultLane;
                    finished = started && !bot.OnVaultLane;
                    if (!onLane)
                    {
                        continue; // random legs before the lane may jump or vault anywhere
                    }

                    if (before.VaultTicksLeft == 0 && s.VaultTicksLeft > 0)
                    {
                        vaults++;
                        if (s.VaultEnd.y > 0.5f) mantles++;
                        else overs++;
                    }

                    if (before.Grounded && s.VerticalVelocity == Settings.JumpSpeed && s.Position.x > obstacles[obstacles.Length - 1].FaceX - 2f)
                    {
                        jumpsAtTooHigh++;
                    }
                }

                if (!finished || bot.VaultJumps < obstacles.Length)
                {
                    continue; // this seed's lane leg did not start, or gave up (walked into the lane from the side)
                }

                Assert.That(overs, Is.EqualTo(thinVaultable), $"seed {seed}: over every thin wall up to 1.2 m");
                Assert.That(mantles, Is.EqualTo(1), $"seed {seed}: onto the deep box");
                Assert.That(vaults, Is.EqualTo(thinVaultable + 1));
                Assert.That(jumpsAtTooHigh, Is.EqualTo(1), $"seed {seed}: a plain jump at the 1.5 m wall");
                return;
            }

            Assert.Fail("no seed ran the whole vault lane");
        }
    }
}
