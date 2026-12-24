using System;
using System.Collections.Generic;
using Game.Net;
using Game.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools
{
    /// <summary>
    /// The firing range in the grey box: a line to stand on, a mark and a target for each distance, and a wall behind them.
    /// Made in code when play starts and gone with it, so nothing of it is in a scene. What the targets look like comes from
    /// the player's own prefab: the game's character here, the capsule on a clean clone.
    /// </summary>
    public sealed class FiringRangeLane : IDisposable
    {
        private const string Prefab = "Assets/Game/Prefabs/Net/NetPlayer.prefab";
        private const string Materials = "Assets/Game/Placeholders/Materials/";
        private const float Width = 64f;
        private const float WallHeight = 9f;
        private const float FallSeconds = 0.45f;

        /// <summary>A free strip of the grey box: everything in it stands within 40 m of the middle.</summary>
        public static readonly Vector3 FiringLine = new Vector3(110f, 0f, -90f);

        /// <summary>
        /// Metres. The side is how far left (-) or right it stands: no target hides one behind it, and the pellets that pass
        /// a near one meet no other, whose time to kill would begin too early.
        /// </summary>
        private static readonly (float Metres, float Side)[] Places =
        {
            (5f, -3f), (10f, 4.5f), (25f, -3.4f), (50f, 0.6f), (80f, 9f), (150f, 28f),
        };

        private sealed class Body
        {
            public Transform Root;
            public PlayerAnimationDriver Driver;
            public float Fallen;
        }

        private readonly GameObject _root = new GameObject("Firing range");
        private readonly List<Body> _bodies = new List<Body>();
        private readonly MaterialPropertyBlock _paint = new MaterialPropertyBlock();
        private readonly Material _ground;

        public static int Count => Places.Length;

        public static float MetresOf(int target) => Places[target].Metres;

        /// <summary>The feet of a target: its distance is measured straight from the middle of the line.</summary>
        public static Vector3 FeetOf(int target)
        {
            var (metres, side) = Places[target];
            return FiringLine + new Vector3(side, 0f, Mathf.Sqrt(metres * metres - side * side));
        }

        public static IEnumerable<Vector3> Feet()
        {
            for (var i = 0; i < Places.Length; i++)
            {
                yield return FeetOf(i);
            }
        }

        public FiringRangeLane()
        {
            _ground = Load<Material>(Materials + "GreyBox_Block.mat");
            var white = new Color(0.85f, 0.85f, 0.8f);
            var player = Load<GameObject>(Prefab);
            var graphics = player != null ? player.transform.Find("Graphics") : null;
            Box("Line", FiringLine + Vector3.up * 0.01f, new Vector3(6f, 0.02f, 0.12f), new Color(0.9f, 0.55f, 0.15f), false);
            for (var i = 0; i < Places.Length; i++)
            {
                var feet = FeetOf(i);
                var metres = Places[i].Metres;
                Box("Mark", new Vector3(FiringLine.x, 0.01f, feet.z), new Vector3(Width, 0.02f, 0.1f + metres * 0.002f), white, false);
                Sign(metres, feet);
                _bodies.Add(MakeBody(graphics, feet));
            }

            var end = FeetOf(Places.Length - 1).z + 12f;
            Box("Wall", new Vector3(FiringLine.x, WallHeight * 0.5f, end), new Vector3(Width + 10f, WallHeight, 0.5f), new Color(0.35f, 0.37f, 0.36f), true);
        }

        private static T Load<T>(string path) where T : Object => UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);

        private void Box(string name, Vector3 centre, Vector3 size, Color colour, bool solid)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.layer = GameLayers.Level;
            box.transform.SetParent(_root.transform, false);
            box.transform.position = centre;
            box.transform.localScale = size;
            var renderer = box.GetComponent<MeshRenderer>();
            if (_ground != null)
            {
                renderer.sharedMaterial = _ground;
            }

            // Painted on the object: the material is the project's, and it stays as it is.
            _paint.SetColor("_BaseColor", colour);
            renderer.SetPropertyBlock(_paint);
            if (!solid)
            {
                Object.Destroy(box.GetComponent<Collider>()); // a line on the ground: nobody steps on it, no shot stops at it
            }
        }

        /// <summary>The distance above the head, larger the farther away, so that all of them can be read from the line.</summary>
        private void Sign(float metres, Vector3 feet)
        {
            var sign = new GameObject($"{metres:0} m");
            sign.transform.SetParent(_root.transform, false);
            var height = Mathf.Max(0.3f, metres * 0.022f);
            sign.transform.position = feet + Vector3.up * (2.05f + height * 0.6f);
            var text = sign.AddComponent<TextMesh>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.GetComponent<MeshRenderer>().sharedMaterial = text.font.material;
            text.fontSize = 64;
            text.characterSize = height * 10f / 64f;
            text.anchor = TextAnchor.MiddleCenter;
            text.color = new Color(1f, 0.78f, 0.35f);
            text.text = $"{metres:0} m";
        }

        private Body MakeBody(Transform graphics, Vector3 feet)
        {
            var root = new GameObject("Target").transform;
            root.gameObject.SetActive(false); // nothing of the copy wakes up before the parts that need a network are off
            root.SetParent(_root.transform, false);
            root.SetPositionAndRotation(feet, Quaternion.Euler(0f, 180f, 0f));
            var body = new Body { Root = root };
            if (graphics != null)
            {
                var copy = Object.Instantiate(graphics.gameObject, root, false);
                copy.transform.localPosition = Vector3.zero;
                foreach (var part in copy.GetComponents<MonoBehaviour>())
                {
                    if (!(part is CharacterVisual || part is PlayerAnimationDriver))
                    {
                        Object.DestroyImmediate(part);
                    }
                }

                foreach (var collider in copy.GetComponentsInChildren<Collider>(true))
                {
                    Object.DestroyImmediate(collider);
                }

                body.Driver = copy.GetComponent<PlayerAnimationDriver>();
            }

            root.gameObject.SetActive(true);
            return body;
        }

        /// <summary>Every frame: who stands breathes, who was shot falls over.</summary>
        public void Show(FiringRangeTargets targets, float dt)
        {
            for (var i = 0; i < _bodies.Count; i++)
            {
                var body = _bodies[i];
                var standing = targets == null || targets.IsStanding(i);
                body.Fallen = standing ? 0f : Mathf.Min(1f, body.Fallen + dt / FallSeconds);
                body.Root.rotation = Quaternion.Euler(0f, 180f, 0f) * Quaternion.Euler(-88f * body.Fallen * body.Fallen, 0f, 0f);
                if (body.Driver != null)
                {
                    body.Driver.Drive(new CharacterAnimInput { Yaw = 180f, Grounded = true }, dt);
                }
            }
        }

        public void Dispose() => Object.Destroy(_root);
    }
}
