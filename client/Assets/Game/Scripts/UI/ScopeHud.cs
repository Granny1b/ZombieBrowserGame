using System;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>
    /// Looking through a scope (ADR 031): tells the camera rig which magnifications the weapon in the hands has, and draws the
    /// tube, the cross and the magnification while the rig is in it. The picture is made in code, so it costs no download.
    /// </summary>
    public sealed class ScopeHud : IHudPart
    {
        private const float Lens = 0.94f; // of the screen's shorter side
        private const float Beyond = 4000f; // the black around it, wider than any screen
        private const float OpensFrom = 1.12f;
        private const float Overlap = 5f; // of the black with the lens' own black rim: no line of daylight between them

        private readonly Func<WeaponCatalog> _weapons;
        private readonly AttachmentCatalog _attachments;
        private RectTransform _area;
        private GameObject _root;
        private RectTransform _tube;
        private Image _blink;
        private Text _label;
        private Texture2D _lensTexture;
        private Sprite _lensSprite;
        private Camera _camera;
        private ThirdPersonCameraRig _rig;
        private int _weaponIndex = -1;
        private ulong _parts;
        private float[] _zooms;
        private float _shownZoom;

        public ScopeHud(AttachmentCatalog attachments, Func<WeaponCatalog> weapons)
        {
            _attachments = attachments;
            _weapons = weapons;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new ScopeHud(AttachmentCatalog.Load(), () => WeaponCatalog.Active));

        public void Build(HudContext context)
        {
            _area = context.Under;
            var root = Rect("Scope", context.Under, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(root, 0f);
            _root = root.gameObject;

            // Behind the rest of the HUD: health and ammo stay readable on the black.
            var canvas = _root.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 9;

            _tube = Rect("Tube", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1000f, 1000f));
            _lensTexture = ScopePicture.Lens(512);
            _lensSprite = Sprite.Create(_lensTexture, new Rect(0f, 0f, 512f, 512f), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            var lens = Img("Lens", _tube, Color.black);
            lens.sprite = _lensSprite;
            Stretch(lens.rectTransform, 0f);
            Side(new Vector2(0f, 0.5f), new Vector2(1f, 0.5f));
            Side(new Vector2(1f, 0.5f), new Vector2(0f, 0.5f));
            Side(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f));
            Side(new Vector2(0.5f, 1f), new Vector2(0.5f, 0f));
            BuildCross();

            _label = Label("Zoom", _tube, 26, TextAnchor.MiddleCenter, UiKit.Quiet, context.Font);
            _label.rectTransform.anchoredPosition = new Vector2(245f, -245f); // in the glass: the weapon slots cover its lower edge

            _blink = Img("Blink", root, Color.black);
            Stretch(_blink.rectTransform, 0f);
            _root.SetActive(false);
        }

        private void Side(Vector2 anchor, Vector2 pivot)
        {
            var side = Img("Black", _tube, Color.black).rectTransform;
            side.anchorMin = side.anchorMax = anchor;
            side.pivot = pivot;
            side.anchoredPosition = Overlap * (pivot - anchor);
            side.sizeDelta = new Vector2(Beyond, Beyond);
        }

        private void BuildCross()
        {
            var ink = new Color(0f, 0f, 0f, 0.9f);
            for (var i = 0; i < 4; i++)
            {
                var arm = Rect("Arm", _tube, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                arm.localRotation = Quaternion.Euler(0f, 0f, 90f * i);
                Bar(arm, ink, 14f, 260f, 1.6f);
                Bar(arm, ink, 260f, 490f, 7f);
                for (var mark = 1; mark <= 4; mark++)
                {
                    Bar(arm, ink, 55f * mark - 0.8f, 55f * mark + 0.8f, mark % 2 == 0 ? 16f : 9f);
                }

                // Lit, or the middle is lost on a dark body at dusk.
                Bar(arm, new Color(1f, 0.22f, 0.12f, 0.95f), 3f, 12f, 1.8f);
            }
        }

        /// <summary>A bar on the arm's axis from <paramref name="from"/> to <paramref name="to"/> units from the middle.</summary>
        private static void Bar(Transform arm, Color colour, float from, float to, float width)
        {
            var bar = Img("Bar", arm, colour).rectTransform;
            bar.anchoredPosition = new Vector2(0.5f * (from + to), 0f);
            bar.sizeDelta = new Vector2(to - from, width);
        }

        public void Update(in HudFrame frame)
        {
            if (_camera != frame.Camera)
            {
                _camera = frame.Camera;
                _rig = _camera != null ? _camera.GetComponent<ThirdPersonCameraRig>() : null;
            }

            if (_rig == null)
            {
                Show(false);
                return;
            }

            // The rig is a frame ahead of this; the scope opens over several, nobody sees one.
            _rig.ScopeZooms = frame.IsAlive ? ZoomsOf(frame.Motor) : null;
            var open = _rig.Scope;
            Show(open > 0f);
            if (open <= 0f)
            {
                return;
            }

            var lens = Lens * Mathf.Min(_area.rect.width, _area.rect.height);
            var ease = CameraRigMath.Ease(open);
            var scale = lens / 1000f * Mathf.Lerp(OpensFrom, 1f, ease);
            _tube.localScale = new Vector3(scale, scale, 1f);
            var blink = _blink.color;
            if (!Mathf.Approximately(blink.a, 1f - ease))
            {
                blink.a = 1f - ease;
                _blink.color = blink;
            }

            if (!Mathf.Approximately(_shownZoom, _rig.ScopeZoom))
            {
                _shownZoom = _rig.ScopeZoom;
                _label.text = ScopePicture.ZoomText(_shownZoom);
            }
        }

        /// <summary>The scope of the weapon that is up. Not while it is changed or reloaded: the hands are busy, and the player sees them.</summary>
        private float[] ZoomsOf(IPlayerMotorView motor)
        {
            if (motor == null)
            {
                return null;
            }

            var state = motor.State;
            var loadout = motor.Loadout;
            if (!state.Armed || !state.Aiming || state.Weapon.Phase != WeaponPhase.Ready || !loadout.Has(state.Weapon.Slot))
            {
                return null;
            }

            var index = loadout.WeaponIndexAt(state.Weapon.Slot);
            var parts = loadout.Get(state.Weapon.Slot).Parts;
            if (index != _weaponIndex || parts != _parts)
            {
                _weaponIndex = index;
                _parts = parts;
                _zooms = ZoomsAt(_attachments, _weapons(), index, parts);
            }

            return _zooms;
        }

        /// <summary>The magnifications of the sight on the weapon at <paramref name="index"/>, a fitted one or its own; null for none.</summary>
        internal static float[] ZoomsAt(AttachmentCatalog attachments, WeaponCatalog weapons, int index, ulong parts = 0UL)
        {
            var list = weapons != null ? weapons.Weapons : null;
            if (attachments == null || list == null || index < 0 || index >= list.Length)
            {
                return null;
            }

            var optic = AttachmentLooks.PartAt(attachments, list[index], parts, 0);
            return optic != null && optic.Zooms != null && optic.Zooms.Length > 0 ? optic.Zooms : null;
        }

        private void Show(bool shown)
        {
            if (_root != null && _root.activeSelf != shown)
            {
                _root.SetActive(shown);
            }
        }

        public void Dispose()
        {
            if (_rig != null)
            {
                _rig.ScopeZooms = null; // without the picture nobody should be in it
            }

            Release(_lensSprite);
            Release(_lensTexture);
        }

        private static void Release(UnityEngine.Object made)
        {
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(made);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(made);
            }
        }
    }

    /// <summary>The scope's picture, from numbers.</summary>
    public static class ScopePicture
    {
        /// <summary>A clear disc in black, darker towards its edge like glass in a tube. Only the alpha counts.</summary>
        public static Texture2D Lens(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Scope lens", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave,
            };
            var pixels = new Color32[size * size];
            var half = 0.5f * size;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = (x + 0.5f - half) / half;
                    var dy = (y + 0.5f - half) / half;
                    var alpha = Darkness(Mathf.Sqrt(dx * dx + dy * dy), size);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        /// <param name="radius">0 = the middle, 1 = the edge of the picture.</param>
        internal static float Darkness(float radius, int size)
        {
            const float rim = 0.985f;
            var shade = Mathf.SmoothStep(0f, 0.75f, Mathf.InverseLerp(0.8f, rim, radius));
            return Mathf.Lerp(shade, 1f, Mathf.InverseLerp(rim - 3f / size, rim + 1f / size, radius));
        }

        public static string ZoomText(float zoom) => zoom.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "x";
    }
}
