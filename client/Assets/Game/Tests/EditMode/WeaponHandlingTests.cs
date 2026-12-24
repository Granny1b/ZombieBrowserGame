using System.Collections.Generic;
using Game.DevTools.Editor;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The Hunter's handling and his ways between body and hands (ADR 028), on a body made here.</summary>
    public sealed class WeaponHandlingTests
    {
        private readonly List<Object> _made = new List<Object>();
        private WeaponVisualDefinition _visuals;
        private GameObject _body;
        private ArmIk _right, _left;
        private WeaponTransfer _transfer;
        private WeaponHandling _handling;
        private Transform[] _bones;
        private Quaternion[] _rest;
        private Transform _gun;
        private readonly TransferSet.Moves _moves = new TransferSet.Moves { Stock = new Vector3(0f, 0f, -0.3f), CrouchLift = 0.1f };

        [SetUp]
        public void SetUp()
        {
            // The numbers the game came with: what the owner sets in the Weapon Creator must not turn these red.
            _visuals = ScriptableObject.CreateInstance<WeaponVisualDefinition>();
            _made.Add(_visuals);
            WeaponVisualsGenerator.Fill(_visuals);
            _body = new GameObject("Body");
            _made.Add(_body);
            var animator = TestHuman.Build(_body, _made);
            _right = new ArmIk(animator, false);
            _left = new ArmIk(animator, true);
            _transfer = WeaponTransfer.Create(animator, _right, _left);
            Assert.That(_transfer, Is.Not.Null);
            _handling = _transfer.Handling(animator);
            _bones = _body.GetComponentsInChildren<Transform>();
            _rest = System.Array.ConvertAll(_bones, b => b.localRotation);
            _gun = new GameObject("Gun").transform;
            _made.Add(_gun.gameObject);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made)
            {
                Object.DestroyImmediate(o);
            }

            _made.Clear();
        }

        private void Fresh()
        {
            for (var i = 0; i < _bones.Length; i++)
            {
                _bones[i].localRotation = _rest[i];
            }
        }

        private WeaponFeel FeelOf(in WeaponVisualDefinition.Entry e)
        {
            Assert.That(_visuals.TryFindFeel(e.ModelId, e.Hold, out var feel), e.ModelId);
            return feel;
        }

        private WeaponPose Pose(WeaponVisualDefinition.Entry e, in HandlingInput input) => Pose(e, input, FeelOf(e));

        private WeaponPose Pose(WeaponVisualDefinition.Entry e, in HandlingInput input, in WeaponFeel feel)
        {
            Fresh();
            var pose = default(WeaponPose);
            _handling.Turn(e, _visuals.FindHold(e.Hold), _moves, input, 1f, Quaternion.identity, feel);
            _handling.Place(Vector3.zero, Quaternion.identity, e.ActionPosition, ref pose, out var at, out var turn);
            _gun.SetPositionAndRotation(at, turn);
            _handling.Arms(_gun, Quaternion.identity);
            return pose;
        }

        private static HandlingInput Quiet(float aim = 1f, float pitch = 0f, float crouch = 0f) =>
            new HandlingInput { Aim = aim, Pitch = pitch, Crouch = crouch, SinceShot = 100f, ShotInterval = 0.2f };

        [Test]
        public void Muzzle_LooksWhereThePlayerLooks_AimedAtEveryAngle()
        {
            foreach (var e in _visuals.Entries)
            {
                if (e.Hold == WeaponHold.TwoHandedMelee)
                {
                    continue;
                }

                foreach (var crouch in new[] { 0f, 1f })
                {
                    foreach (var pitch in new[] { -70f, -35f, 0f, 30f, 60f })
                    {
                        Pose(e, Quiet(1f, pitch, crouch));
                        var forward = _gun.forward;
                        var up = Mathf.Asin(forward.y) * Mathf.Rad2Deg;
                        Assert.That(up, Is.EqualTo(pitch).Within(3f), $"{e.ModelId} at {pitch}, crouch {crouch}");
                        Assert.That(Vector3.Distance(_right.PalmPosition, _gun.TransformPoint(e.GripPosition)), Is.LessThan(0.01f), $"right hand, {e.ModelId} at {pitch}");
                    }
                }
            }
        }

        [Test]
        public void Reload_StartsAndEndsInTheHold_WithTheMagazineBack()
        {
            foreach (var e in _visuals.Entries)
            {
                if (e.Hold == WeaponHold.TwoHandedMelee)
                {
                    continue;
                }

                Pose(e, Quiet());
                var (held, turned) = (_gun.position, _gun.rotation);
                foreach (var part in new[] { ReloadPart.Tactical, ReloadPart.Empty })
                {
                    foreach (var t in new[] { 0f, 1f })
                    {
                        var input = Quiet();
                        input.Reload = part;
                        input.Progress = t;
                        var pose = Pose(e, input);
                        Assert.That(Vector3.Distance(_gun.position, held), Is.LessThan(0.002f), $"{e.ModelId} {part} at {t}");
                        Assert.That(Quaternion.Angle(_gun.rotation, turned), Is.LessThan(0.5f), $"{e.ModelId} {part} at {t}");
                        Assert.That(pose.MagazineInHand || pose.RoundInHand || pose.MagazineOut > 0.001f, Is.False, $"{e.ModelId} {part} at {t}");
                    }
                }
            }
        }

        [Test]
        public void EveryPose_IsANumber_AndAllocatesNothing()
        {
            foreach (var e in _visuals.Entries)
            {
                for (var i = 0; i <= 20; i++)
                {
                    foreach (var part in new[] { ReloadPart.None, ReloadPart.Tactical, ReloadPart.Empty, ReloadPart.ShellStart, ReloadPart.ShellRound, ReloadPart.ShellEnd })
                    {
                        var input = Quiet(i % 2, 60f - i * 6.5f, i % 3 * 0.5f);
                        input.Reload = part;
                        input.Progress = i / 20f;
                        input.SinceShot = i * 0.03f;
                        input.Fold = i % 4 / 3f;
                        input.Inspect = i / 20f;
                        input.InspectWeight = i % 5 / 4f;
                        input.Sway = new Vector2(i % 3 - 1f, 1f - i % 3);
                        Pose(e, input);
                        Assert.That(float.IsNaN(_gun.position.sqrMagnitude) || float.IsNaN(_left.PalmPosition.sqrMagnitude), Is.False, $"{e.ModelId} {part} {i}");
                        Assert.That(Vector3.Distance(_gun.position, new Vector3(0f, 1.3f, 0f)), Is.LessThan(1.3f), $"{e.ModelId} {part} {i}");
                    }
                }
            }

            var weapon = _visuals.Entries[0];
            var quiet = Quiet();
            var feel = FeelOf(weapon);
            (quiet.Fold, quiet.Inspect, quiet.InspectWeight) = (0.5f, 0.5f, 0.5f);
            Pose(weapon, quiet, feel);
            Assert.That(() => { Pose(weapon, quiet, feel); }, UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        /// <summary>Degrees the muzzle is up, frame by frame: shots every <paramref name="interval"/> seconds, then none.</summary>
        private List<float> Fire(in WeaponVisualDefinition.Entry e, in WeaponFeel feel, HandlingInput input, float interval, int shots, List<Vector3> places)
        {
            const float frame = 1f / 60f;
            var up = new List<float>();
            input.SinceShot = 100f;
            var fired = 0;
            for (var t = 0f; t < shots * interval + 1f; t += frame)
            {
                if (fired < shots && t >= fired * interval)
                {
                    input.SinceShot = 0f;
                    fired++;
                }

                input.SinceShot += frame;
                Pose(e, input, feel);
                up.Add(Mathf.Asin(_gun.forward.y) * Mathf.Rad2Deg);
                places.Add(_gun.position);
            }

            return up;
        }

        [Test]
        public void AShot_KicksByTheFeel_NotByTheEntryToo_AndLessCrouched()
        {
            foreach (var e in _visuals.Entries)
            {
                if (e.Hold == WeaponHold.TwoHandedMelee)
                {
                    continue;
                }

                var input = Quiet();
                input.ShotInterval = 0.5f;
                var feel = FeelOf(e);
                var most = Mathf.Max(Fire(e, feel, input, 0.5f, 1, new List<Vector3>()).ToArray());
                Assert.That(most, Is.InRange(feel.KickPitch * 0.75f, feel.KickPitch * 1.05f + 0.3f), e.ModelId);
                input.Crouch = 1f;
                Assert.That(Mathf.Max(Fire(e, feel, input, 0.5f, 1, new List<Vector3>()).ToArray()), Is.LessThan(most), e.ModelId + " crouched");
            }
        }

        [TestCase(700)]
        [TestCase(900)]
        public void AutomaticFire_NeitherPilesUpNorJumps(int rpm)
        {
            foreach (var e in _visuals.Entries)
            {
                if (e.Hold != WeaponHold.Rifle || e.Cycle != WeaponCycle.None)
                {
                    continue;
                }

                var feel = FeelOf(e);
                var input = Quiet();
                input.ShotInterval = 60f / 700f;
                Pose(e, input, feel);
                var rest = _gun.position;
                var places = new List<Vector3>();
                var up = Fire(e, feel, input, 60f / rpm, 30, places);
                for (var i = 1; i < up.Count; i++)
                {
                    Assert.That(up[i], Is.LessThan(feel.KickPitch * 1.05f + 0.3f), $"{e.ModelId} frame {i}: it climbs");
                    Assert.That(Mathf.Abs(up[i] - up[i - 1]), Is.LessThan(feel.KickPitch), $"{e.ModelId} frame {i}: it jumps");
                    Assert.That(Vector3.Distance(places[i], rest), Is.LessThan(feel.KickBack + 0.03f), $"{e.ModelId} frame {i}: it wanders off");
                }

                Assert.That(Vector3.Distance(places[places.Count - 1], rest), Is.LessThan(0.001f), e.ModelId);
            }
        }

        [Test]
        public void BeforeAWall_TheMuzzleComesDown_WithBothHandsOnTheWeapon()
        {
            foreach (var e in _visuals.Entries)
            {
                foreach (var crouch in new[] { 0f, 1f })
                {
                    foreach (var pitch in new[] { -30f, 0f, 45f })
                    {
                        Pose(e, Quiet(1f, 0f, crouch));
                        var held = _gun.TransformPoint(e.MuzzlePosition);
                        var input = Quiet(1f, pitch, crouch);
                        input.Fold = 1f;
                        Pose(e, input);
                        if (e.Hold != WeaponHold.TwoHandedMelee)
                        {
                            // Two hands on a pistol cannot turn it down further; it is short enough as it is.
                            var pistol = e.Hold == WeaponHold.Pistol;
                            var tip = _gun.TransformPoint(e.MuzzlePosition);
                            Assert.That(Mathf.Asin(_gun.forward.y) * Mathf.Rad2Deg, Is.LessThan(pistol ? -25f : -35f), $"{e.ModelId} at {pitch}");
                            Assert.That(tip.z, Is.LessThan(pistol ? held.z + 0.02f : held.z - 0.1f), $"{e.ModelId} at {pitch}");
                            Assert.That(tip.y, Is.GreaterThan(0f), $"{e.ModelId} at {pitch}: in the ground");
                        }

                        Assert.That(Vector3.Distance(_right.PalmPosition, _gun.TransformPoint(e.GripPosition)), Is.LessThan(0.01f), $"right hand, {e.ModelId}");
                    }
                }
            }
        }

        [Test]
        public void LookingItOver_BeginsAndEndsInTheHold()
        {
            foreach (var e in _visuals.Entries)
            {
                Pose(e, Quiet(0f));
                var (held, turned) = (_gun.position, _gun.rotation);
                foreach (var (at, weight) in new[] { (0f, 1f), (1f, 1f), (0.5f, 0f) })
                {
                    var input = Quiet(0f);
                    (input.Inspect, input.InspectWeight) = (at, weight);
                    Pose(e, input);
                    Assert.That(Vector3.Distance(_gun.position, held), Is.LessThan(0.002f), $"{e.ModelId} at {at}");
                    Assert.That(Quaternion.Angle(_gun.rotation, turned), Is.LessThan(0.5f), $"{e.ModelId} at {at}");
                }

                var half = Quiet(0f);
                (half.Inspect, half.InspectWeight) = (0.5f, 1f);
                Pose(e, half);
                Assert.That(Quaternion.Angle(_gun.rotation, turned), Is.GreaterThan(20f), e.ModelId);
            }
        }

        [Test]
        public void Way_BeginsAtThePlaceOnTheBody_AndEndsInTheHold()
        {
            var mount = new GameObject("Mount").transform;
            _made.Add(mount.gameObject);
            mount.SetPositionAndRotation(new Vector3(0.1f, 1.3f, -0.2f), Quaternion.Euler(80f, 20f, 0f));
            foreach (var e in _visuals.Entries)
            {
                Pose(e, Quiet(0f));
                var hold = new WeaponTransfer.Hold { Entry = e, Position = _gun.position, Rotation = _gun.rotation, SupportBack = 1f };
                var key = new TransferSet.Key { mount = 1f, orient = 1f };
                _transfer.Place(key, hold, _moves, mount, Vector3.zero, Quaternion.identity, out var at, out var turn);
                Assert.That(Vector3.Distance(at, mount.position), Is.LessThan(0.002f), e.ModelId);
                Assert.That(Quaternion.Angle(turn, mount.rotation), Is.LessThan(0.5f), e.ModelId);

                key = new TransferSet.Key { progress = 1f, contactR = 1f, contactL = 1f, closeR = 1f, closeL = 1f, reachR = 1f, reachL = 1f, ready = 1f };
                _transfer.Place(key, hold, _moves, mount, Vector3.zero, Quaternion.identity, out at, out turn);
                Assert.That(Vector3.Distance(at, hold.Position), Is.LessThan(0.02f), e.ModelId);
                Assert.That(Quaternion.Angle(turn, hold.Rotation), Is.LessThan(1f), e.ModelId);
            }
        }
    }
}
