using System.Collections.Generic;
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
            _visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset");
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

        private WeaponPose Pose(WeaponVisualDefinition.Entry e, in HandlingInput input)
        {
            Fresh();
            var pose = default(WeaponPose);
            _handling.Turn(e, _visuals.FindHold(e.Hold), _moves, input, 1f, Quaternion.identity);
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
                        Pose(e, input);
                        Assert.That(float.IsNaN(_gun.position.sqrMagnitude) || float.IsNaN(_left.PalmPosition.sqrMagnitude), Is.False, $"{e.ModelId} {part} {i}");
                        Assert.That(Vector3.Distance(_gun.position, new Vector3(0f, 1.3f, 0f)), Is.LessThan(1.3f), $"{e.ModelId} {part} {i}");
                    }
                }
            }

            var weapon = _visuals.Entries[0];
            var quiet = Quiet();
            Pose(weapon, quiet);
            Assert.That(() => { Pose(weapon, quiet); }, UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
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
