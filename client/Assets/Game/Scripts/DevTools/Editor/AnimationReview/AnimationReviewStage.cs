using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// The animation review room: neutral light and background, a ground grid (10 cm lines, 1 m bold), one player built exactly
    /// as in the game (the real Animator, <see cref="PlayerAnimationDriver"/> and <see cref="PlayerWeaponView"/>), and one
    /// camera per viewpoint. Built in code and by asset id, so nothing paid is referenced.
    /// </summary>
    public sealed class AnimationReviewStage : IDisposable
    {
        public const int Cell = 300;

        public static readonly string[] Views =
        {
            "front", "rear", "left", "right", "gameplay", "front 3/4", "rear 3/4", "right hand", "left hand", "upper body",
        };

        private const string Content = "Assets/Game/Content/";
        private readonly List<Object> _made = new List<Object>();
        private readonly Camera[] _cameras = new Camera[Views.Length];
        private readonly ThirdPersonCameraSettings _rig;
        private WeaponCameraState _weaponCamera;
        private float _aim, _slope;
        private Transform _ground;
        private GameObject _wall;

        public Transform Root { get; private set; }

        public PlayerWeaponView View { get; private set; }

        public PlayerAnimationDriver Driver { get; private set; }

        public CharacterVisual Visual { get; private set; }

        public WeaponVisualDefinition Visuals { get; }

        public WeaponCatalog Catalog { get; }

        public AssetRegistry Registry { get; }

        public AnimationReviewStage()
        {
            Registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            Visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Content + "Weapons/WeaponVisuals.asset");
            Catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Content + "Weapons/WeaponCatalog.asset");
            _rig = AssetDatabase.LoadAssetAtPath<ThirdPersonCameraDefinition>(Content + "Characters/PlayerCamera.asset").Settings;
            WeaponCatalog.SetActive(Catalog);

            var sun = Keep(new GameObject("Review Light")).AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.5f;
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
            var fill = Keep(new GameObject("Review Fill")).AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.6f;
            fill.transform.rotation = Quaternion.Euler(20f, 160f, 0f);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.46f, 0.47f, 0.5f);
            Ground();
            for (var i = 0; i < Views.Length; i++)
            {
                var camera = Keep(new GameObject("Review " + Views[i])).AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.56f, 0.6f, 0.65f);
                camera.nearClipPlane = 0.03f;
                camera.targetTexture = Keep(new RenderTexture(Cell, Cell, 24) { antiAliasing = 4 });
                camera.enabled = i == 0; // one always looks, so the body counts as visible and the arms are posed
                _cameras[i] = camera;
            }
        }

        /// <summary>The ground's height under <paramref name="at"/>.</summary>
        public float GroundAt(Vector3 at) => at.z * Mathf.Tan(_slope * Mathf.Deg2Rad);

        /// <summary>Moves the player over the ground, <paramref name="height"/> metres above it.</summary>
        public void Move(Vector3 by, float height, float yaw)
        {
            var at = Root.position + by;
            at.y = GroundAt(at) + height;
            Root.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
        }

        /// <summary>A fresh player at the origin, on ground that rises by <paramref name="slope"/> degrees along +Z.</summary>
        public void Spawn(float slope = 0f)
        {
            _slope = slope;
            _ground.rotation = Quaternion.Euler(-slope, 0f, 0f);
            Physics.SyncTransforms();
            if (Root != null)
            {
                Object.DestroyImmediate(Root.gameObject);
            }

            var player = new GameObject("Review Player") { layer = GameLayers.Player };
            player.SetActive(false);
            Root = player.transform;
            Driver = player.AddComponent<PlayerAnimationDriver>();
            Visual = player.AddComponent<CharacterVisual>();
            View = player.AddComponent<PlayerWeaponView>();
            Set(Driver, "_definition", AssetDatabase.LoadAssetAtPath<CharacterAnimationDefinition>(Content + "Characters/PlayerAnimation.asset"));
            Set(Visual, "_registry", Registry);
            Set(Visual, "_driver", Driver);
            Set(View, "_registry", Registry);
            Set(View, "_visuals", Visuals);
            Set(View, "_placeholderMaterial", AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Placeholders/Materials/GreyBox_Player.mat"));
            Set(View, "_visual", Visual);
            Set(View, "_driver", Driver);
            player.SetActive(true);
            _aim = 0f;
            _weaponCamera = default;
        }

        /// <summary>A wall straight ahead of the player, which only shows as a line on the ground; 0 = none.</summary>
        public void Wall(float metres)
        {
            if (_wall == null)
            {
                _wall = Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
                _wall.layer = GameLayers.Level;
                _wall.transform.localScale = new Vector3(2f, 0.02f, 0.02f);
                _wall.GetComponent<BoxCollider>().size = new Vector3(1f, 400f, 1f);
            }

            if (metres > 0f || _wall.activeSelf)
            {
                _wall.SetActive(metres > 0f);
                _wall.transform.position = Root.position + new Vector3(0f, 0.01f, metres + 0.01f);
                Physics.SyncTransforms();
            }
        }

        /// <summary>Puts the cameras around the player.</summary>
        public void Frame(in ReviewMoment m, float dt)
        {
            var crouch = m.Body.Posture == Posture.Crouch;
            var hasFeel = View.TryGetFeel(out var feel);
            var rig = WeaponCamera.Step(ref _weaponCamera, _rig, new WeaponCameraInput
            {
                HasFeel = hasFeel, Feel = feel, Crouched = crouch, Reloading = m.Weapon.Phase == WeaponPhase.Reloading, Fold = View.Fold,
            }, dt);
            _aim = CameraRigMath.StepAimBlend(_aim, m.Body.Aiming, rig.AimBlendTime, dt);
            var feet = Root.position;
            var middle = feet + Vector3.up * (crouch ? 0.65f : 0.95f);
            var chest = feet + new Vector3(0.05f, crouch ? 0.95f : 1.4f, 0.2f);
            Place(0, middle + new Vector3(0f, 0.1f, 6f), middle, 21f);
            Place(1, middle + new Vector3(0f, 0.1f, -6f), middle, 21f);
            Place(2, middle + new Vector3(-6f, 0.1f, 0.2f), middle + Vector3.forward * 0.2f, 21f);
            Place(3, middle + new Vector3(6f, 0.1f, 0.2f), middle + Vector3.forward * 0.2f, 21f);
            Place(5, middle + new Vector3(3.6f, 0.9f, 4.2f), middle, 21f);
            Place(6, middle + new Vector3(3.6f, 0.9f, -4.2f), middle, 21f);
            Place(9, chest + new Vector3(1.6f, 0.35f, 2.3f), chest, 24f);

            var right = View.RightArm != null ? View.RightArm.PalmPosition : chest;
            var left = View.LeftArm != null ? View.LeftArm.PalmPosition : chest;
            Place(7, right + new Vector3(0.95f, 0.3f, -0.15f), right, 22f);
            Place(8, left + new Vector3(-0.85f, 0.15f, 0.5f), left, 22f);

            var s = CameraRigMath.ShoulderOffset(rig, 1f, _aim);
            var pivot = feet + Vector3.up * HitboxLayout.Active.EyeHeight(m.Body.Posture);
            var look = Quaternion.Euler(-m.Body.AimPitch, m.Body.Yaw, 0f);
            var game = _cameras[4].transform;
            game.rotation = look;
            game.position = CameraRigMath.ShoulderPoint(pivot, m.Body.Yaw, s) - look * Vector3.forward * CameraRigMath.Distance(rig, _aim);
            _cameras[4].fieldOfView = CameraRigMath.FieldOfView(rig, _aim);
        }

        /// <summary>The gameplay camera's position (which weapon points it can see).</summary>
        public Vector3 GameplayEye => _cameras[4].transform.position;

        /// <summary>Draws every view into column <paramref name="column"/> of the two sheets (views 0-4 and 5-9).</summary>
        public void Read(Texture2D whole, Texture2D close, int column)
        {
            var half = Views.Length / 2;
            for (var i = 0; i < Views.Length; i++)
            {
                _cameras[i].Render();
                RenderTexture.active = _cameras[i].targetTexture;
                (i < half ? whole : close).ReadPixels(new Rect(0, 0, Cell, Cell), column * Cell, (half - 1 - i % half) * Cell);
            }

            RenderTexture.active = null;
        }

        /// <summary>Draws the chosen views into column <paramref name="column"/> of one sheet, the first on top.</summary>
        public void Read(Texture2D sheet, int[] views, int column)
        {
            for (var i = 0; i < views.Length; i++)
            {
                _cameras[views[i]].Render();
                RenderTexture.active = _cameras[views[i]].targetTexture;
                sheet.ReadPixels(new Rect(0, 0, Cell, Cell), column * Cell, (views.Length - 1 - i) * Cell);
            }

            RenderTexture.active = null;
        }

        public void Dispose()
        {
            if (Root != null)
            {
                Object.DestroyImmediate(Root.gameObject);
            }

            foreach (var camera in _cameras)
            {
                camera.targetTexture = null;
            }

            foreach (var made in _made)
            {
                Object.DestroyImmediate(made);
            }
        }

        private void Place(int view, Vector3 position, Vector3 target, float fov)
        {
            _cameras[view].fieldOfView = fov;
            _cameras[view].transform.SetPositionAndRotation(position, Quaternion.LookRotation(target - position));
        }

        private void Ground()
        {
            var texture = Keep(new Texture2D(200, 200, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 });
            for (var y = 0; y < 200; y++)
            {
                for (var x = 0; x < 200; x++)
                {
                    var bold = x < 3 || y < 3;
                    var thin = x % 20 == 0 || y % 20 == 0;
                    var v = bold ? 0.25f : thin ? 0.42f : 0.5f;
                    texture.SetPixel(x, y, new Color(v, v, v));
                }
            }

            texture.Apply();
            var ground = Keep(GameObject.CreatePrimitive(PrimitiveType.Plane));
            ground.name = "Review Ground (1 m grid)";
            ground.transform.localScale = new Vector3(10f, 1f, 10f); // 100 m
            _ground = ground.transform;
            var material = Keep(new Material(Shader.Find("Universal Render Pipeline/Lit")) { mainTexture = texture, mainTextureScale = new Vector2(100f, 100f) });
            material.SetFloat("_Smoothness", 0f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        private static void Set(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private T Keep<T>(T made) where T : Object
        {
            _made.Add(made);
            return made;
        }
    }
}
