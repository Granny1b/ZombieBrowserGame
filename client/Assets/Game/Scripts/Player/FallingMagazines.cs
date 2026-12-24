using System.Collections.Generic;
using Game.Core;
using Game.Net;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// The empty magazines on the ground (client-only picture; ADR 046, K7): copies that fall (<see cref="MagazineFall"/>), lie
    /// for some seconds and are gone. A few at a time, near the camera, without physics; the oldest makes room. They belong to
    /// the scene and go with it.
    /// </summary>
    public sealed class FallingMagazines : MonoBehaviour
    {
        public const int Most = 6;
        public const float Seconds = 8f;
        public const float Near = 25f; // metres from the camera

        private const float DeepestFloor = 4f;

        private struct Slot
        {
            public GameObject Root;
            public Transform Transform;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public MagazineFall Fall;
            public Vector3 Centre; // of the mesh, scaled
            public float Age;
            public bool Used, Heard;
        }

        private static FallingMagazines _instance;
        private static readonly List<Material> Materials = new List<Material>();

        private readonly Slot[] _slots = new Slot[Most];

        /// <summary>How many are to be seen now.</summary>
        public static int Shown
        {
            get
            {
                var count = 0;
                for (var i = 0; _instance != null && i < Most; i++)
                {
                    count += _instance._slots[i].Used ? 1 : 0;
                }

                return count;
            }
        }

        /// <summary>Lets a copy of this part fall from where it is now.</summary>
        /// <param name="yaw">Of the player.</param>
        /// <returns>False: too far away, no mesh, or no floor.</returns>
        public static bool Drop(MeshRenderer part, float yaw, Vector3 camera)
        {
            var mesh = part.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            if (mesh == null)
            {
                return false;
            }

            var from = part.transform.TransformPoint(mesh.bounds.center); // not the bounds of the part: it is switched off by now
            if ((from - camera).sqrMagnitude > Near * Near || !PhysicsLevelRaycaster.Instance.Raycast(MagazineFall.LandsNear(from, yaw), Vector3.down, DeepestFloor, out var down))
            {
                return false;
            }

            if (_instance == null)
            {
                _instance = new GameObject("Magazines on the ground").AddComponent<FallingMagazines>();
            }

            _instance.Begin(part, mesh, yaw, from.y - down);
            return true;
        }

        private void Begin(MeshRenderer part, Mesh mesh, float yaw, float floor)
        {
            var oldest = 0;
            for (var i = 0; i < Most; i++)
            {
                if (!_slots[i].Used)
                {
                    oldest = i;
                    break;
                }

                oldest = _slots[i].Age > _slots[oldest].Age ? i : oldest;
            }

            ref var slot = ref _slots[oldest];
            if (slot.Root == null)
            {
                slot.Root = new GameObject("Magazine");
                slot.Transform = slot.Root.transform;
                slot.Transform.SetParent(transform, false);
                slot.Filter = slot.Root.AddComponent<MeshFilter>();
                slot.Renderer = slot.Root.AddComponent<MeshRenderer>();
                slot.Renderer.shadowCastingMode = ShadowCastingMode.Off;
            }

            var at = part.transform;
            var scale = at.lossyScale;
            var box = mesh.bounds;
            part.GetSharedMaterials(Materials);
            slot.Filter.sharedMesh = mesh;
            slot.Renderer.SetSharedMaterials(Materials);
            Materials.Clear();
            slot.Root.layer = part.gameObject.layer;
            slot.Transform.localScale = scale;
            slot.Centre = Vector3.Scale(box.center, scale);
            var half = Vector3.Scale(box.extents, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            slot.Fall = MagazineFall.Start(at.position + at.rotation * slot.Centre, at.rotation, yaw, half, floor);
            (slot.Age, slot.Used, slot.Heard) = (0f, true, false);
            slot.Root.SetActive(true);
            Place(ref slot);
            enabled = true;
        }

        private void Update()
        {
            var any = false;
            for (var i = 0; i < Most; i++)
            {
                ref var slot = ref _slots[i];
                if (!slot.Used)
                {
                    continue;
                }

                var moved = slot.Age < slot.Fall.RestsAfter;
                slot.Age += Time.deltaTime;
                if (slot.Age >= Seconds)
                {
                    slot.Used = false;
                    slot.Root.SetActive(false);
                    continue;
                }

                any = true;
                if (moved)
                {
                    Place(ref slot);
                }

                if (!slot.Heard && slot.Age >= slot.Fall.LandsAfter)
                {
                    slot.Heard = true;
                    GameAudio.Play("sfx.loot.thud", slot.Transform.position, 0.3f, 1.5f); // something small lands
                }
            }

            enabled = any;
        }

        private static void Place(ref Slot slot)
        {
            slot.Fall.At(slot.Age, out var middle, out var turn);
            slot.Transform.SetPositionAndRotation(middle - turn * slot.Centre, turn);
        }
    }
}
