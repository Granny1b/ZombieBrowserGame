using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// A picture of the owner's character (or the capsule of a clean clone) with a weapon in its hands, outside play mode and
    /// in a scene of its own: for the sliders of the Weapon Creator. It reads the weapon's entry in <c>WeaponVisuals.asset</c>
    /// for every picture and places weapon and hands as <see cref="PlayerWeaponView"/> does for a player who stands still.
    /// What moves (shots, reloads, running) is only to be seen in play mode. Dispose it, also before a domain reload.
    /// </summary>
    public sealed class WeaponHoldPreview : IDisposable
    {
        public enum Pose
        {
            Ready,
            Aim,
            ModelOnly,
        }

        public static readonly Color GripColour = new Color(1f, 0.55f, 0.1f);
        public static readonly Color LeftHandColour = new Color(0.25f, 0.65f, 1f);
        public static readonly Color MuzzleColour = new Color(1f, 0.2f, 0.2f);

        private static readonly Vector3 RightPole = new Vector3(1f, -1f, -0.1f);
        private static readonly HumanBodyBones[] Back = { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest };

        private readonly PreviewRenderUtility _preview = new PreviewRenderUtility();
        private readonly WeaponVisualDefinition _visuals;
        private readonly AssetRegistry _registry;
        private readonly Material _placeholder;
        private readonly List<Material> _materials = new List<Material>();
        private readonly Transform _grip, _leftHand, _muzzle;

        private readonly GameObject _body;
        private readonly Transform[] _bones = Array.Empty<Transform>();
        private readonly Quaternion[] _rest = Array.Empty<Quaternion>();
        private readonly List<Transform> _back = new List<Transform>();
        private readonly Transform _neck, _head;
        private readonly Vector3 _headToShoulder;
        private readonly ArmIk _right, _left; // null for the capsule

        private RenderTexture _target;
        private GameObject _weapon;
        private GameObject _weaponSource;
        private string _weaponId;
        private WeaponClass? _weaponClass;
        private WeaponHold _weaponHold;
        private int _weaponChange = -1;
        private string _weaponParts;

        /// <summary>The weapon to show: <see cref="WeaponDefinition.ModelId"/>.</summary>
        public string ModelId { get; set; }

        /// <summary>When known, the parts it comes with are shown too, such as the sniper's scope (ADR 031).</summary>
        public WeaponDefinition Weapon { get; set; }

        /// <summary>The parts to show on it instead, also ones that are not in the game yet; null = those it comes with.</summary>
        public IReadOnlyList<AttachmentDefinition> Parts { get; set; }

        /// <summary>Small dots where the right palm, the left palm and the muzzle are, seen through everything.</summary>
        public bool ShowMarkers { get; set; }

        /// <summary>What the picture cannot show, in plain words; null when it is complete.</summary>
        public string Message { get; private set; }

        public WeaponHoldPreview(string modelId = null)
        {
            ModelId = modelId;
            _visuals = WeaponVisualsGenerator.Ensure();
            _registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>("Assets/Game/Content/AssetRegistry.asset");
            _placeholder = AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Placeholders/Materials/GreyBox_Player.mat");
            _preview.ambientColor = new Color(0.45f, 0.46f, 0.5f);
            _preview.lights[0].intensity = 1.4f;
            _preview.lights[1].intensity = 0.6f;

            var character = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, _registry);
            var prefab = character != null ? character.Prefab : null;
            if (prefab != null)
            {
                _body = _preview.InstantiatePrefabInScene(prefab);
                _body.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var animator = _body.GetComponentInChildren<Animator>();
                if (animator != null && animator.isHuman)
                {
                    var right = new ArmIk(animator, false);
                    var left = new ArmIk(animator, true);
                    if (right.Valid && left.Valid)
                    {
                        (_right, _left) = (right, left);
                        _neck = animator.GetBoneTransform(HumanBodyBones.Neck);
                        _head = animator.GetBoneTransform(HumanBodyBones.Head);
                        _headToShoulder = _head != null ? right.Shoulder.position - _head.position : Vector3.zero;
                        foreach (var bone in Back)
                        {
                            var t = animator.GetBoneTransform(bone);
                            if (t != null)
                            {
                                _back.Add(t);
                            }
                        }
                    }

                    animator.enabled = false;
                }

                _bones = _body.GetComponentsInChildren<Transform>();
                _rest = Array.ConvertAll(_bones, b => b.localRotation);
                foreach (var skin in _body.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    skin.forceMatrixRecalculationPerRender = true; // else the skin stays as it was in the first picture
                    skin.updateWhenOffscreen = true;
                }
            }
            else
            {
                _body = Shape(PrimitiveType.Capsule, _placeholder);
                _body.transform.SetPositionAndRotation(new Vector3(0f, 0.9f, 0f), Quaternion.identity);
                _body.transform.localScale = new Vector3(0.5f, 0.9f, 0.5f);
            }

            _grip = Marker(GripColour);
            _leftHand = Marker(LeftHandColour);
            _muzzle = Marker(MuzzleColour);
        }

        /// <summary>The longest side of the picture, pixels.</summary>
        private const int MostPixels = 2048;

        /// <summary>
        /// Draws the weapon as its numbers are now, up to twice as large as asked for: shown in the size that was asked for, its
        /// edges are smooth. (Not with MSAA: URP cannot copy the depth of a preview into such a target and then draws nothing.)
        /// The texture belongs to this object and is drawn over by the next call.
        /// <paramref name="yaw"/> 0 looks from behind, 90 from the left, 180 from the front; <paramref name="pitch"/> above 0
        /// from higher up; <paramref name="zoom"/> 1 shows the upper body, 2 half of it. Null when Unity runs without graphics.
        /// </summary>
        public Texture Render(int width, int height, float yaw, float pitch, float zoom, Pose pose)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return null;
            }

            var larger = Mathf.Min(2f, (float)MostPixels / Mathf.Max(width, height, 1));
            width = Mathf.Clamp(Mathf.RoundToInt(width * larger), 16, MostPixels);
            height = Mathf.Clamp(Mathf.RoundToInt(height * larger), 16, MostPixels);
            if (_target == null || _target.width != width || _target.height != height)
            {
                Release();
                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
                };
            }

            Place(pose, out var centre, out var size);
            var camera = _preview.camera;
            var rotation = Quaternion.Euler(Mathf.Clamp(pitch, -89f, 89f), yaw, 0f);
            const float fieldOfView = 24f;
            var narrow = Mathf.Min(1f, (float)width / height);
            var distance = size / (Mathf.Tan(fieldOfView * 0.5f * Mathf.Deg2Rad) * narrow * Mathf.Clamp(zoom, 0.1f, 20f));
            _preview.lights[0].transform.rotation = Quaternion.Euler(45f, yaw + 35f, 0f);
            _preview.lights[1].transform.rotation = Quaternion.Euler(15f, yaw - 100f, 0f);

            _preview.BeginPreview(new Rect(0f, 0f, width, height), GUIStyle.none);
            try
            {
                camera.transform.SetPositionAndRotation(centre - rotation * Vector3.forward * distance, rotation);
                camera.fieldOfView = fieldOfView;
                camera.nearClipPlane = Mathf.Max(0.02f, distance - 2.5f);
                camera.farClipPlane = distance + 5f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.32f, 0.34f, 0.37f);
                camera.targetTexture = _target;
                camera.aspect = (float)width / height;
                _preview.Render(true, false);
            }
            finally
            {
                _preview.EndPreview();
            }

            return _target;
        }

        /// <summary>Puts everything in its place; <paramref name="centre"/> and <paramref name="size"/> (half the height) are what to look at.</summary>
        private void Place(Pose pose, out Vector3 centre, out float size)
        {
            centre = new Vector3(0.05f, 1.35f, 0.2f);
            size = 0.62f;
            for (var i = 0; i < _bones.Length; i++)
            {
                _bones[i].localRotation = _rest[i];
            }

            _body.SetActive(pose != Pose.ModelOnly);
            var known = TakeWeapon(out var entry, out var hold);
            foreach (var marker in new[] { _grip, _leftHand, _muzzle })
            {
                marker.gameObject.SetActive(known && ShowMarkers);
            }

            if (!known)
            {
                return;
            }

            var weapon = _weapon.transform;
            weapon.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            if (pose == Pose.ModelOnly)
            {
                var bounds = new Bounds(entry.GripPosition, Vector3.zero);
                foreach (var renderer in _weapon.GetComponentsInChildren<Renderer>())
                {
                    bounds.Encapsulate(renderer.bounds);
                }

                centre = bounds.center;
                size = Mathf.Max(bounds.extents.magnitude, 0.05f);
            }
            else
            {
                Hold(weapon, hold, entry, pose == Pose.Aim);
            }

            Mark(_grip, weapon, entry.GripPosition, true);
            Mark(_leftHand, weapon, entry.SupportHandPosition, entry.HasSupportHand);
            Mark(_muzzle, weapon, entry.MuzzlePosition, entry.Hold != WeaponHold.TwoHandedMelee);
        }

        private void Mark(Transform marker, Transform weapon, Vector3 position, bool used)
        {
            marker.position = weapon.TransformPoint(position);
            marker.gameObject.SetActive(used && ShowMarkers);
        }

        private void Hold(Transform weapon, WeaponVisualDefinition.HoldProfile hold, in WeaponVisualDefinition.Entry entry, bool aim)
        {
            var pose = aim ? hold.Aim : hold.Ready;
            var place = pose.Position + entry.HoldOffset + (aim ? entry.AdsOffset : Vector3.zero);
            var turn = Quaternion.Euler(pose.Euler);
            if (_right == null)
            {
                weapon.SetPositionAndRotation(PlayerWeaponView.CapsuleShoulder + Vector3.up * HitboxLayout.Active.EyeHeight(Posture.Stand) + place, turn);
                return;
            }

            // The chest turns, the head keeps looking ahead and leans onto the stock.
            foreach (var bone in _back)
            {
                bone.rotation = Quaternion.AngleAxis(pose.TorsoYaw / _back.Count, Vector3.up) * bone.rotation;
            }

            var tilt = aim ? hold.AimHeadTilt : 0f;
            Lean(_neck, tilt * 0.6f, pose.TorsoYaw * 0.5f);
            Lean(_head, _neck != null ? tilt * 0.4f : tilt, _neck != null ? pose.TorsoYaw * 0.5f : pose.TorsoYaw);

            var origin = aim && _head != null ? _head.position + Quaternion.Euler(0f, pose.TorsoYaw, 0f) * _headToShoulder : _right.Shoulder.position;
            place += origin;
            var support = Quaternion.Euler(entry.SupportHandEuler);
            if (entry.HasSupportHand)
            {
                place -= TooFar(place + turn * _left.Wrist(entry.SupportHandPosition, support) - _left.Shoulder.position, aim);
            }

            weapon.SetPositionAndRotation(place, turn);
            _right.Solve(weapon.TransformPoint(entry.GripPosition), turn * Quaternion.Euler(entry.GripEuler), RightPole, 1f);
            _right.Shape(entry.GripShape, 1f);
            if (entry.HasSupportHand)
            {
                _left.Solve(weapon.TransformPoint(entry.SupportHandPosition), turn * support, LeftPole(entry.Hold), 1f);
                _left.Shape(entry.SupportShape, 1f);
            }
            else
            {
                _left.Solve(_left.Shoulder.position + new Vector3(-0.12f, -0.58f, 0.06f), Quaternion.LookRotation(Vector3.down, Vector3.left),
                    new Vector3(-0.8f, -1f, -0.2f), 1f);
                _left.Shape(HandShape.Relaxed, 1f);
            }
        }

        private static void Lean(Transform bone, float tilt, float back)
        {
            if (bone != null)
            {
                bone.rotation = Quaternion.AngleAxis(-tilt, Vector3.forward) * Quaternion.AngleAxis(-back, Vector3.up) * bone.rotation;
            }
        }

        /// <summary>The game brings a weapon closer when the left arm is too short for it (<see cref="PlayerWeaponView"/>).</summary>
        private Vector3 TooFar(Vector3 wrist, bool aim)
        {
            var along = aim ? Vector3.forward : wrist.normalized;
            var forward = Vector3.Dot(wrist, along);
            var most = _left.Reach * 0.985f;
            var room = most * most - (wrist - along * forward).sqrMagnitude;
            return along * Mathf.Clamp(forward - Mathf.Sqrt(Mathf.Max(0f, room)), 0f, 0.2f);
        }

        private static Vector3 LeftPole(WeaponHold hold) => hold == WeaponHold.Pistol ? new Vector3(-1f, -0.8f, 0.1f)
            : hold == WeaponHold.TwoHandedMelee ? new Vector3(-1f, -0.35f, 0.5f) : new Vector3(-0.85f, -1f, -0.1f);

        /// <summary>Makes the weapon when another one is wanted, or its copy was made again, and reads its numbers.</summary>
        private bool TakeWeapon(out WeaponVisualDefinition.Entry entry, out WeaponVisualDefinition.HoldProfile hold)
        {
            var asset = string.IsNullOrEmpty(ModelId) ? null : AssetRegistry.Resolve(ModelId, _registry);
            var prefab = asset != null ? asset.Prefab : null;
            var found = _visuals.TryFind(ModelId, prefab != null ? prefab.name : string.Empty, out entry);
            hold = found ? _visuals.FindHold(entry.Hold) : null;
            Message = null;
            if (hold == null)
            {
                DropWeapon();
                Message = "This weapon has no look yet.";
                return false;
            }

            if (prefab == null || entry.PrefabName != prefab.name)
            {
                prefab = null;
                Message = "The model of this weapon is not on this computer. A simple shape stands in for it.";
            }

            if (_weapon == null || _weaponId != ModelId || _weaponSource != prefab || _weaponHold != entry.Hold || _weaponChange != LocalWeaponSetup.Changes ||
                _weaponClass != Weapon?.Class || _weaponParts != PartIds())
            {
                DropWeapon();
                if (prefab != null)
                {
                    _weapon = _preview.InstantiatePrefabInScene(prefab);
                    if (Parts != null)
                    {
                        AddParts();
                    }
                    else if (Weapon != null)
                    {
                        AttachmentLooks.FitStandards(_weapon.transform, Weapon, _registry);
                    }
                }
                else
                {
                    _weapon = PlaceholderWeapon.Create(entry.Hold, _placeholder);
                    _preview.AddSingleGO(_weapon);
                }

                (_weaponId, _weaponSource, _weaponHold, _weaponChange) = (ModelId, prefab, entry.Hold, LocalWeaponSetup.Changes);
                (_weaponClass, _weaponParts) = (Weapon?.Class, PartIds());
            }

            PlaceParts();
            return true;
        }

        private string PartIds() => Parts != null ? string.Join("|", Parts.Select(p => p.Id)) : null;

        /// <summary>Like <see cref="AttachmentLooks"/>, with the copies of this PC for parts that no weapon in the game takes yet.</summary>
        private void AddParts()
        {
            foreach (var part in Parts)
            {
                var asset = AssetRegistry.Resolve(part.ModelId, _registry);
                var prefab = asset != null && asset.Prefab != null ? asset.Prefab : AttachmentLocalLook.CopyOf(part.ModelId);
                if (prefab != null)
                {
                    Object.Instantiate(prefab, _weapon.transform, false).name = part.Id;
                }
            }
        }

        /// <summary>For every picture anew: the owner moves the places with sliders.</summary>
        private void PlaceParts()
        {
            var visuals = Parts != null ? AttachmentCatalog.Load()?.Visuals : null;
            foreach (var part in Parts ?? Array.Empty<AttachmentDefinition>())
            {
                var model = _weapon.transform.Find(part.Id);
                if (model == null)
                {
                    continue;
                }

                var mount = default(AttachmentVisualDefinition.Mount);
                var hasPlace = visuals != null && visuals.TryFindMount(ModelId, part.Slot, out mount);
                model.gameObject.SetActive(hasPlace);
                if (hasPlace)
                {
                    model.localPosition = mount.Position;
                    model.localScale = Vector3.one * (mount.Scale > 0f ? mount.Scale : 1f);
                }
            }
        }

        private void DropWeapon()
        {
            if (_weapon != null)
            {
                Object.DestroyImmediate(_weapon);
            }

            _weapon = null;
        }

        private Transform Marker(Color colour)
        {
            var material = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 4000 };
            material.SetColor("_Color", colour);
            material.SetFloat("_ZTest", (float)CompareFunction.Always);
            material.SetFloat("_ZWrite", 0f);
            _materials.Add(material);
            var marker = Shape(PrimitiveType.Sphere, material).transform;
            marker.localScale = Vector3.one * 0.018f;
            return marker;
        }

        private GameObject Shape(PrimitiveType type, Material material)
        {
            var shape = GameObject.CreatePrimitive(type);
            Object.DestroyImmediate(shape.GetComponent<Collider>());
            shape.GetComponent<Renderer>().sharedMaterial = material;
            _preview.AddSingleGO(shape);
            return shape;
        }

        private void Release()
        {
            if (_target != null)
            {
                _preview.camera.targetTexture = null;
                Object.DestroyImmediate(_target);
                _target = null;
            }
        }

        public void Dispose()
        {
            Release();
            DropWeapon();
            _preview.Cleanup(); // the scene with everything in it
            foreach (var material in _materials)
            {
                Object.DestroyImmediate(material);
            }

            _materials.Clear();
        }
    }
}
