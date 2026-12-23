using System.Globalization;
using Game.Core;
using Game.Inventory;
using Game.Missions;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>
    /// The combat HUD (ADR 005 round 2 step 6, W12, W24 "one UGUI HUD canvas"): one screen-space overlay canvas built in
    /// code, client-only (never on the dedicated server or in batch mode, so bots have none), self-installing like the
    /// other overlays. Elements: health bar (bottom left), weapon name, magazine / reserve, fire mode and reload/switch
    /// state (bottom right), the class reticle whose gap is the weapon's current spread cone (bloom, ADS, moving, crouch)
    /// plus the eye-blocked marker (both replace the camera rig's IMGUI dot), the server-confirmed hit marker (body, head,
    /// kill), the kill feed (5 pooled lines, top right), damage direction indicators (4 pooled) and the death screen
    /// with the respawn countdown (replaces the round 2 IMGUI <c>DeathScreenOverlay</c>).
    /// Netcode-free: it reads the local player through <see cref="NetServices.LocalPlayer"/> and
    /// <see cref="IPlayerMotorView"/> (the predicted state and loadout), the server's messages through
    /// <see cref="ClientCombatEvents"/>, weapon names and max health through <see cref="WeaponCatalog.Active"/>.
    /// The logic that is not drawing is pure and tested (<see cref="KillFeedRing"/>, <see cref="DamageIndicatorSet"/>,
    /// <see cref="HitMarkerState"/>, <see cref="ReticleMath"/>, <see cref="HudMath"/>, <see cref="HudText"/>).
    /// Art: plain code-built images and the built-in font are the committed fallback; paid HUD art (Synty Interface) only
    /// through the asset IDs in <see cref="HudSkinIds"/>, resolved from the git-ignored local registry override.
    /// With the owner's Field Kit art mapped (<see cref="HudSkinIds.FieldKit"/>), <see cref="FieldKitView"/> replaces the
    /// plain health bar and weapon panel on the same canvas and adds stamina, weapon slots, compass and injury flash.
    /// No allocation per frame: texts are rebuilt only when the value they show changes.
    /// </summary>
    [DefaultExecutionOrder(1000)] // after the camera rig's LateUpdate (the reticle's blocked state and the camera's yaw)
    public sealed class GameHud : MonoBehaviour
    {
        private const float KillFeedLifetime = 6f;
        private const float KillFeedFade = 1f;
        private const float KillFeedLineHeight = 30f;
        private const float DamageLifetime = 1.5f;
        private const float DamageFade = 0.75f;
        private const float DamageRadius = 170f;
        private const float GapSmoothing = 0.04f;
        private const float ReticleKick = 11f;
        private const float ReticleKickSeconds = 0.07f;

        private static readonly Color Shade = new Color(0f, 0f, 0f, 0.55f);
        private static readonly Color HealthGood = new Color(0.35f, 0.85f, 0.4f, 0.95f);
        private static readonly Color HealthLow = new Color(0.95f, 0.25f, 0.2f, 0.95f);
        private static readonly Color LocalLine = new Color(1f, 0.85f, 0.3f, 1f);
        private static readonly Color DamageRed = new Color(0.9f, 0.1f, 0.1f, 0.85f);

        private readonly KillFeedRing _feed = new KillFeedRing();
        private readonly DamageIndicatorSet _damage = new DamageIndicatorSet();
        private HitMarkerState _hit;

        private Font _font;
        private RectTransform _root;
        private AssetRegistry _skins;

        // The features' own parts (HudParts)
        private HudPartList _parts;

        // The Field Kit art (null without it: the plain health bar and weapon panel are built instead)
        private FieldKitView _kit;
        private InjuryFlash _injury;

        // Health
        private GameObject _healthRoot;
        private RectTransform _healthFill;
        private Image _healthFillImage;
        private Text _healthText;
        private int _shownHealth = int.MinValue;
        private int _shownMaxHealth = int.MinValue;

        // Weapon
        private GameObject _ammoRoot;
        private Text _weaponName;
        private Text _magazineText;
        private Text _reserveText;
        private Text _modeText;
        private int _shownWeaponIndex = int.MinValue;
        private int _shownMagazine = int.MinValue;
        private int _shownCapacity = int.MinValue;
        private int _shownReserve = int.MinValue;
        private FireMode _shownMode;
        private WeaponPhase _shownPhase;
        private bool _shownMelee;
        private bool _modeShown;

        // Reticle
        private GameObject _reticleRoot;
        private RectTransform[] _ticks; // up, down, left, right
        private Image[] _tickImages;
        private RectTransform[] _ringDots;
        private Image[] _ringDotImages;
        private RectTransform _centreDot;
        private Image _centreDotImage;
        private RectTransform _blockedMarker;
        private Image _blockedMarkerImage;
        private bool _shapeArmed;
        private WeaponClass _shapeClass;
        private bool _shapeValid;
        private ReticleShape _shape;
        private float _gap = -1f;
        private float _shownGap = -1f;
        private float _reticleKick;
        private Color _shownReticleColor;

        // Hit marker
        private RectTransform _hitRoot;
        private CanvasGroup _hitGroup;
        private Image[] _hitBars;
        private Graphic[] _hitSkin;
        private HitMarkerKind _shownHitKind;

        // Kill feed
        private Text[] _feedLines;
        private int _shownFeedVersion = -1;
        private readonly float[] _shownFeedAlpha = new float[KillFeedRing.DefaultCapacity];
        private readonly bool[] _feedLocal = new bool[KillFeedRing.DefaultCapacity];

        // Damage direction
        private RectTransform[] _damageRoots;
        private CanvasGroup[] _damageGroups;

        // Death screen
        private GameObject _deathRoot;
        private Text _deathLine;
        private Text _deathCountdown;
        private float _diedAt = -1f;
        private int _shownCountdownTenths = int.MinValue;

        // Items in reach (ADR 007)
        private LootPrompt _loot;
        private InventoryScreen _items;
        private Text _lootPrompt;
        private Text _lootNotice;

        // Missions (ADR 013)
        private MissionHud _missions;

        // Local player
        private Transform _motorOwner;
        private IPlayerMotorView _motor;
        private ThirdPersonCameraRig _rig;
        private Camera _camera;
        private WeaponCatalog _maxHealthFor;
        private int _maxHealth = CombatRulesSettings.Default.MaxHealthCentiHp;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(GameHud));
            DontDestroyOnLoad(go);
            go.AddComponent<GameHud>();
        }

        private void Awake() => Build(AssetRegistry.LocalOverride);

        private void OnDestroy()
        {
            _parts?.Dispose();
            _missions?.Dispose();
        }

        private void OnEnable()
        {
            ClientCombatEvents.HitConfirmed += OnHitConfirmed;
            ClientCombatEvents.Damaged += OnDamaged;
            ClientCombatEvents.KillFeed += OnKillFeed;
            ClientCombatEvents.LocalDied += OnLocalDied;
            ClientCombatEvents.LocalShot += OnLocalShot;
        }

        private void OnDisable()
        {
            ClientCombatEvents.HitConfirmed -= OnHitConfirmed;
            ClientCombatEvents.Damaged -= OnDamaged;
            ClientCombatEvents.KillFeed -= OnKillFeed;
            ClientCombatEvents.LocalDied -= OnLocalDied;
            ClientCombatEvents.LocalShot -= OnLocalShot;
            LeaveGuard.Set(false);
            GameScreens.Close(GameScreens.Current, false);
            if (_rig != null)
            {
                _rig.DrawsCrosshair = true;
            }
        }

        // ---- events (server messages, main thread) ----

        private void OnHitConfirmed(HitConfirmInfo info) => _hit.Trigger(info, Time.unscaledTime);

        /// <summary>The reticle jumps open with every shot and closes again. Only a picture: the bullets go to its middle.</summary>
        private void OnLocalShot(float strength) => _reticleKick = Mathf.Min(_reticleKick + ReticleKick * strength, ReticleKick * 2f);

        private void OnDamaged(DamagedInfo info)
        {
            _damage.Add(info.FromYaw, Time.unscaledTime);
            _injury.Trigger(info.AmountCentiHp, _maxHealth, Time.unscaledTime);
        }

        private void OnKillFeed(KillFeedLine line) => _feed.Add(line, Time.unscaledTime,
            HudText.KillFeedText(line, ClientCombatEvents.LocalClientId, WeaponName(line.WeaponIndex)));

        private void OnLocalDied(LocalDeathInfo info)
        {
            _diedAt = Time.unscaledTime;
            var catalog = WeaponCatalog.Active;
            _deathLine.text = HudText.DeathLine(info, catalog != null ? catalog.DisplayNameAt(info.WeaponIndex) : null);
            _shownCountdownTenths = int.MinValue;
            _damage.Clear();
            _injury = default;
        }

        // ---- per frame ----

        private void LateUpdate()
        {
            var now = Time.unscaledTime;
            var session = NetServices.Session;
            var connected = session != null && session.ClientState == NetConnectionState.Started &&
                            NetServices.Join?.Step != JoinStep.Connecting; // the socket is there before the server lets us in
            LeaveGuard.Set(connected);

            ResolveLocal();
            var dead = connected && ClientCombatEvents.LocalDead && _diedAt >= 0f;
            var alive = connected && !dead && _motor != null;
            var state = alive ? _motor.State : default;
            if (!alive && !(dead && GameScreens.Current is { StaysWhenDead: true }))
            {
                GameScreens.Close(GameScreens.Current, false);
            }

            var showHealth = (alive || dead) && ClientCombatEvents.LocalHealthCentiHp >= 0;
            var showWeapon = alive && state.Armed && (_kit != null || _motor.Loadout.Has(state.Weapon.Slot));
            if (_kit != null)
            {
                UpdateKit(state, now, alive, showHealth, showWeapon);
            }
            else
            {
                UpdatePlain(state, showHealth, showWeapon);
            }

            var following = alive && _rig != null && _rig.IsFollowing && _camera != null;
            var aims = following && GameScreens.Current == null && _rig.Scope <= 0f; // a scope has its own crosshair (ScopeHud)
            SetActive(_reticleRoot, aims);
            if (aims)
            {
                UpdateReticle(state);
            }
            else
            {
                SetActive(_blockedMarker.gameObject, false);
            }

            UpdateHitMarker(now, alive);
            UpdateKillFeed(now);
            UpdateDamage(now, alive);
            UpdateLoot(now, alive, out var frame);
            _parts.Update(frame);

            SetActive(_deathRoot, dead);
            if (dead)
            {
                var tenths = Mathf.CeilToInt(HudMath.RespawnLeft(ClientCombatEvents.LastDeath.RespawnSeconds, _diedAt, now) * 10f);
                if (tenths != _shownCountdownTenths)
                {
                    _shownCountdownTenths = tenths;
                    _deathCountdown.text = tenths > 0
                        ? string.Format(CultureInfo.InvariantCulture, "Respawn in {0:0.0} s", tenths / 10f)
                        : "Respawning...";
                }
            }
        }

        private void ResolveLocal()
        {
            var local = NetServices.LocalPlayer;
            if (local != _motorOwner)
            {
                _motorOwner = local;
                _motor = local != null ? local.GetComponent<IPlayerMotorView>() : null;
            }

            if (_motor != null && local == null)
            {
                _motor = null;
            }

            if (_rig == null || _camera == null || !_camera.isActiveAndEnabled)
            {
                _camera = Camera.main;
                _rig = _camera != null ? _camera.GetComponent<ThirdPersonCameraRig>() : null;
            }

            if (_rig != null && _rig.DrawsCrosshair)
            {
                _rig.DrawsCrosshair = false; // the HUD draws the reticle and the blocked marker
            }

            var catalog = WeaponCatalog.Active;
            if (catalog != _maxHealthFor)
            {
                _maxHealthFor = catalog;
                _maxHealth = catalog != null ? catalog.BakeRules().MaxHealthCentiHp : CombatRulesSettings.Default.MaxHealthCentiHp;
                _shownMaxHealth = int.MinValue;
            }
        }

        private void UpdateKit(in MotorState state, float now, bool alive, bool showHealth, bool showWeapon)
        {
            var compass = alive && _camera != null;
            _kit.SetVisible(showHealth, showWeapon, compass);
            _kit.Fit(_root.rect.size);
            if (showHealth)
            {
                _kit.SetHealth(ClientCombatEvents.LocalHealthCentiHp, _maxHealth);
                _kit.SetStamina(state.Stamina, alive ? _motor.Settings.StaminaMax : 0);
            }

            if (showWeapon)
            {
                _kit.SetWeapons(state.Weapon, _motor.Loadout);
            }

            if (compass)
            {
                _kit.SetHeading(_camera.transform.eulerAngles.y);
            }

            var share = _maxHealth > 0 ? ClientCombatEvents.LocalHealthCentiHp / (float)_maxHealth : 1f;
            _kit.SetInjury(alive ? Mathf.Max(_injury.Alpha(now), LowHealth.Alpha(share, now)) : 0f);
        }

        private void UpdatePlain(in MotorState state, bool showHealth, bool showWeapon)
        {
            SetActive(_healthRoot, showHealth);
            if (showHealth)
            {
                UpdateHealth();
            }

            SetActive(_ammoRoot, showWeapon);
            if (showWeapon)
            {
                UpdateWeapon(state);
            }
        }

        private void UpdateHealth()
        {
            var health = ClientCombatEvents.LocalHealthCentiHp;
            if (health == _shownHealth && _maxHealth == _shownMaxHealth)
            {
                return;
            }

            _shownHealth = health;
            _shownMaxHealth = _maxHealth;
            var fraction = HudMath.HealthFraction(health, _maxHealth);
            _healthFill.anchorMax = new Vector2(fraction, 1f);
            _healthFillImage.color = fraction > 0.3f ? HealthGood : HealthLow;
            _healthText.text = HudMath.DisplayHp(health).ToString(CultureInfo.InvariantCulture);
        }

        private void UpdateWeapon(in MotorState state)
        {
            var w = state.Weapon;
            var slot = _motor.Loadout.Get(w.Slot);
            var settings = slot.Settings;
            var weaponChanged = slot.WeaponIndex != _shownWeaponIndex;
            if (weaponChanged)
            {
                _shownWeaponIndex = slot.WeaponIndex;
                var catalog = WeaponCatalog.Active;
                var name = catalog != null ? catalog.DisplayNameAt(slot.WeaponIndex) : null;
                _weaponName.text = name ?? settings.Class.ToString();
            }

            var melee = settings.IsMelee;
            if (w.Magazine != _shownMagazine || slot.Reserve != _shownReserve || settings.MagazineSize != _shownCapacity ||
                melee != _shownMelee)
            {
                _shownMagazine = w.Magazine;
                _shownReserve = slot.Reserve;
                _shownCapacity = settings.MagazineSize;
                _shownMelee = melee;

                // Cached strings and Text.color: a shot only swaps a reference (no allocation per shot, ADR 005).
                _magazineText.text = melee ? string.Empty : HudText.MagazineCount(w.Magazine);
                _magazineText.color = HudText.MagazineColour(w.Magazine, settings.MagazineSize);
                _reserveText.text = melee ? string.Empty : HudText.ReserveCount(slot.Reserve);
            }

            if (!_modeShown || weaponChanged || w.Mode != _shownMode || w.Phase != _shownPhase)
            {
                _modeShown = true;
                _shownMode = w.Mode;
                _shownPhase = w.Phase;
                var phase = HudText.PhaseLabel(w.Phase);
                _modeText.text = phase.Length > 0 ? HudText.ModeLabel(settings, w.Mode) + "   " + phase : HudText.ModeLabel(settings, w.Mode);
            }
        }

        private void UpdateReticle(in MotorState state)
        {
            var armed = state.Armed && _motor.Loadout.Has(state.Weapon.Slot);
            var settings = armed ? _motor.Loadout.Get(state.Weapon.Slot).Settings : default;
            if (!_shapeValid || armed != _shapeArmed || (armed && settings.Class != _shapeClass))
            {
                _shapeValid = true;
                _shapeArmed = armed;
                _shapeClass = settings.Class;
                _shape = ReticleMath.ShapeFor(armed, settings.Class);
                ApplyShape();
                _gap = -1f; // snap
            }

            var cone = armed
                ? SpreadModel.ConeMillideg(settings, state.Weapon.SprayIndex, state.Aiming, state.Posture == Posture.Crouch,
                    Mathf.RoundToInt(state.HorizontalVelocity.magnitude * 100f))
                : 0;
            var target = ReticleMath.GapUnits(cone, _camera.fieldOfView, ReticleMath.HalfCanvasHeight, _shape.MinGap, _shape.MaxGap);
            _gap = _gap < 0f ? target : Mathf.Lerp(_gap, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime / GapSmoothing));
            _reticleKick *= Mathf.Exp(-Time.unscaledDeltaTime / ReticleKickSeconds);
            var gap = _gap + _reticleKick;
            if (Mathf.Abs(gap - _shownGap) > 0.05f)
            {
                _shownGap = gap;
                PlaceTicks(gap);
            }

            var rigSettings = _rig.Settings;
            var blocked = _rig.HasAim && _rig.CurrentAim.Blocked;
            var colour = blocked ? rigSettings.CrosshairBlockedColor : Color.white;
            if (colour != _shownReticleColor)
            {
                _shownReticleColor = colour;
                foreach (var image in _tickImages)
                {
                    image.color = colour;
                }

                foreach (var image in _ringDotImages)
                {
                    image.color = colour;
                }

                _centreDotImage.color = colour;
                _blockedMarkerImage.color = rigSettings.CrosshairBlockedColor;
            }

            var showMarker = false;
            var markerSize = rigSettings.BlockedMarkerSize;
            if (blocked && markerSize > 0f)
            {
                var screen = _camera.WorldToScreenPoint(_rig.CurrentAim.BlockPoint);
                if (screen.z > 0f &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(_root, screen, null, out var local))
                {
                    showMarker = true;
                    _blockedMarker.anchoredPosition = local;
                    _blockedMarker.sizeDelta = new Vector2(markerSize, markerSize);
                }
            }

            SetActive(_blockedMarker.gameObject, showMarker);
        }

        private void ApplyShape()
        {
            var visible = new[] { _shape.Up, _shape.Down, _shape.Left, _shape.Right };
            for (var i = 0; i < 4; i++)
            {
                SetActive(_ticks[i].gameObject, visible[i] && _shape.TickLength > 0f);
                _ticks[i].sizeDelta = i < 2
                    ? new Vector2(_shape.TickThickness, _shape.TickLength)
                    : new Vector2(_shape.TickLength, _shape.TickThickness);
            }

            for (var i = 0; i < _ringDots.Length; i++)
            {
                SetActive(_ringDots[i].gameObject, i < _shape.RingDots);
                _ringDots[i].sizeDelta = new Vector2(_shape.RingDotSize, _shape.RingDotSize);
            }

            var dot = _rig != null && _rig.Settings.CrosshairSize > 0f ? _rig.Settings.CrosshairSize : 4f;
            _centreDot.sizeDelta = new Vector2(dot, dot);
            SetActive(_centreDot.gameObject, _shape.CentreDot);
            _shownGap = -1f;
        }

        private void PlaceTicks(float gap)
        {
            var half = _shape.TickLength * 0.5f;
            _ticks[0].anchoredPosition = new Vector2(0f, gap + half);
            _ticks[1].anchoredPosition = new Vector2(0f, -(gap + half));
            _ticks[2].anchoredPosition = new Vector2(-(gap + half), 0f);
            _ticks[3].anchoredPosition = new Vector2(gap + half, 0f);
            for (var i = 0; i < _shape.RingDots && i < _ringDots.Length; i++)
            {
                _ringDots[i].anchoredPosition = ReticleMath.RingDot(i, _shape.RingDots, gap);
            }
        }

        private void UpdateHitMarker(float now, bool alive)
        {
            var alpha = alive ? _hit.Alpha(now) : 0f;
            SetActive(_hitRoot.gameObject, alpha > 0f);
            if (alpha <= 0f)
            {
                return;
            }

            _hitGroup.alpha = alpha;
            if (_hit.Kind != _shownHitKind)
            {
                _shownHitKind = _hit.Kind;
                var colour = HitMarkerState.ColourOf(_hit.Kind);
                foreach (var bar in _hitBars)
                {
                    bar.color = colour;
                }

                if (_hitSkin != null)
                {
                    foreach (var graphic in _hitSkin)
                    {
                        graphic.color = colour;
                    }
                }

            }

            _hitRoot.localScale = Vector3.one * _hit.Scale(now);
        }

        private void UpdateKillFeed(float now)
        {
            _feed.Expire(now, KillFeedLifetime);
            var local = ClientCombatEvents.LocalClientId;
            if (_feed.Version != _shownFeedVersion)
            {
                _shownFeedVersion = _feed.Version;
                for (var i = 0; i < _feedLines.Length; i++)
                {
                    var show = i < _feed.Count;
                    SetActive(_feedLineRoots[i], show);
                    if (!show)
                    {
                        continue;
                    }

                    var line = _feed.Get(i);
                    _feedLines[i].text = _feed.TextOf(i);
                    _feedLocal[i] = local >= 0 && (line.KillerClientId == local || line.VictimClientId == local);
                    _shownFeedAlpha[i] = -1f;
                }
            }

            for (var i = 0; i < _feed.Count && i < _feedLines.Length; i++)
            {
                var alpha = HudMath.FadeOut(now - _feed.AddedAt(i), KillFeedLifetime, KillFeedFade);
                if (Mathf.Abs(alpha - _shownFeedAlpha[i]) > 0.01f)
                {
                    _shownFeedAlpha[i] = alpha;
                    var colour = _feedLocal[i] ? LocalLine : Color.white;
                    colour.a = alpha;
                    _feedLines[i].color = colour;
                }
            }
        }

        private void UpdateDamage(float now, bool alive)
        {
            _damage.Expire(now, DamageLifetime);
            var cameraYaw = _camera != null ? _camera.transform.eulerAngles.y : 0f;
            for (var i = 0; i < _damageRoots.Length; i++)
            {
                var show = alive && _damage.IsActive(i);
                SetActive(_damageRoots[i].gameObject, show);
                if (!show)
                {
                    continue;
                }

                var angle = HudMath.ScreenAngle(_damage.Yaw(i), cameraYaw);
                _damageRoots[i].localRotation = Quaternion.Euler(0f, 0f, HudMath.IndicatorRotationZ(angle));
                _damageGroups[i].alpha = HudMath.FadeOut(now - _damage.AddedAt(i), DamageLifetime, DamageFade);
            }
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }

        // ---- building (once) ----

        /// <summary>
        /// Builds the canvas once. <paramref name="skins"/>: the local registry override with the owner's HUD art, null for
        /// the plain HUD (clean clones, CI). Called by Awake; public for the edit-mode tests.
        /// </summary>
        public void Build(AssetRegistry skins)
        {
            _skins = skins;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f; // the canvas is always 1080 units high: ReticleMath.HalfCanvasHeight
            _root = (RectTransform)transform;

            _kit = FieldKitView.TryCreate(skins, _root, WeaponName, WeaponIcon);
            if (_kit == null)
            {
                BuildHealth();
                BuildAmmo();
            }

            BuildReticle();
            BuildHitMarker();
            BuildKillFeed();
            var under = HudPartList.Layer("Under", _root);
            BuildLoot();
            var over = HudPartList.Layer("Over", _root);
            BuildDamage(); // over the inventory screen: the player can be hit while it is open
            BuildDeathScreen();
            _parts = new HudPartList(HudParts.All, under, over, _font, Icon);
        }

        private static string WeaponName(int weaponIndex)
        {
            var catalog = WeaponCatalog.Active;
            return catalog != null ? catalog.DisplayNameAt(weaponIndex) : null;
        }

        /// <summary>The weapon's icon (the sprite on the UI prefab mapped to its <c>IconId</c>), or null without one.</summary>
        private Sprite WeaponIcon(int weaponIndex)
        {
            var weapons = WeaponCatalog.Active != null ? WeaponCatalog.Active.Weapons : null;
            if (weapons == null || weaponIndex < 0 || weaponIndex >= weapons.Length || weapons[weaponIndex] == null)
            {
                return null;
            }

            return Icon(weapons[weaponIndex].IconId);
        }

        /// <summary>The sprite on the UI prefab mapped to an icon id, or null without one.</summary>
        private Sprite Icon(string id)
        {
            var entry = AssetRegistry.Resolve(id, null, _skins);
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<Image>(out var image) ? image.sprite : null;
        }

        private void BuildHealth()
        {
            var root = Rect("Health", _root, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(28f, 28f), new Vector2(360f, 40f));
            _healthRoot = root.gameObject;
            var background = Img("Background", root, Shade);
            Stretch(background.rectTransform, 0f);
            var fillArea = Rect("FillArea", root, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(fillArea, 4f);
            _healthFillImage = Img("Fill", fillArea, HealthGood);
            _healthFill = _healthFillImage.rectTransform;
            _healthFill.anchorMin = Vector2.zero;
            _healthFill.anchorMax = Vector2.one;
            _healthFill.offsetMin = _healthFill.offsetMax = Vector2.zero;
            _healthText = Label("Value", root, 24, TextAnchor.MiddleLeft, Color.white);
            Stretch(_healthText.rectTransform, 0f);
            _healthText.rectTransform.offsetMin = new Vector2(12f, 0f);
            TrySkin(HudSkinIds.Health, root, background);
            _healthRoot.SetActive(false);
        }

        private void BuildAmmo()
        {
            var root = Rect("Weapon", _root, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-28f, 28f), new Vector2(380f, 104f));
            _ammoRoot = root.gameObject;
            var background = Img("Background", root, Shade);
            Stretch(background.rectTransform, 0f);
            _weaponName = Label("Name", root, 20, TextAnchor.UpperLeft, Color.white);
            Stretch(_weaponName.rectTransform, 10f);
            // The magazine (large, coloured by Text.color) right-aligned against a fixed reserve column ("/ 90").
            const float reserveColumn = 72f;
            _magazineText = Label("Magazine", root, 46, TextAnchor.LowerRight, Color.white);
            Stretch(_magazineText.rectTransform, 10f);
            _magazineText.rectTransform.offsetMax = new Vector2(-(10f + reserveColumn + 6f), -10f);
            _reserveText = Label("Reserve", root, 24, TextAnchor.LowerLeft, Color.white);
            Stretch(_reserveText.rectTransform, 10f);
            _reserveText.rectTransform.anchorMin = new Vector2(1f, 0f);
            _reserveText.rectTransform.offsetMin = new Vector2(-(10f + reserveColumn), 10f);
            HudText.WarmCounts();
            _modeText = Label("Mode", root, 18, TextAnchor.LowerLeft, new Color(0.85f, 0.85f, 0.85f, 1f));
            Stretch(_modeText.rectTransform, 10f);
            TrySkin(HudSkinIds.Ammo, root, background);
            _ammoRoot.SetActive(false);
        }

        private void BuildReticle()
        {
            var root = Rect("Reticle", _root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _reticleRoot = root.gameObject;
            _ticks = new RectTransform[4];
            _tickImages = new Image[4];
            for (var i = 0; i < 4; i++)
            {
                _tickImages[i] = Img("Tick" + i, root, Color.white);
                _ticks[i] = _tickImages[i].rectTransform;
                Outlined(_tickImages[i]);
            }

            _ringDots = new RectTransform[8];
            _ringDotImages = new Image[8];
            for (var i = 0; i < 8; i++)
            {
                _ringDotImages[i] = Img("Ring" + i, root, Color.white);
                _ringDots[i] = _ringDotImages[i].rectTransform;
                Outlined(_ringDotImages[i]);
            }

            _centreDotImage = Img("Dot", root, Color.white);
            _centreDot = _centreDotImage.rectTransform;
            Outlined(_centreDotImage);

            _blockedMarkerImage = Img("BlockedMarker", _root, Color.red);
            _blockedMarker = _blockedMarkerImage.rectTransform;
            _blockedMarker.anchorMin = _blockedMarker.anchorMax = new Vector2(0.5f, 0.5f);
            Outlined(_blockedMarkerImage);
            _blockedMarker.gameObject.SetActive(false);
            _shownReticleColor = Color.white;
            _reticleRoot.SetActive(false);
        }

        private void BuildHitMarker()
        {
            _hitRoot = Rect("HitMarker", _root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40f, 40f));
            _hitGroup = _hitRoot.gameObject.AddComponent<CanvasGroup>();
            _hitGroup.interactable = false;
            _hitGroup.blocksRaycasts = false;
            _hitBars = new Image[4];
            for (var i = 0; i < 4; i++)
            {
                var sx = i == 0 || i == 3 ? 1f : -1f;
                var sy = i < 2 ? 1f : -1f;
                _hitBars[i] = Img("Bar" + i, _hitRoot, Color.white);
                var rect = _hitBars[i].rectTransform;
                rect.sizeDelta = new Vector2(3f, 12f);
                rect.anchoredPosition = new Vector2(sx * 11f, sy * 11f);
                rect.localRotation = Quaternion.Euler(0f, 0f, -45f * sx * sy);
                Outlined(_hitBars[i]);
            }

            _hitSkin = TrySkin(HudSkinIds.HitMarker, _hitRoot, null);
            if (_hitSkin != null)
            {
                foreach (var bar in _hitBars)
                {
                    bar.enabled = false;
                }
            }

            _hitRoot.gameObject.SetActive(false);
        }

        private void BuildKillFeed()
        {
            var root = Rect("KillFeed", _root, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-28f, -28f),
                new Vector2(620f, KillFeedRing.DefaultCapacity * KillFeedLineHeight));
            _feedLines = new Text[KillFeedRing.DefaultCapacity];
            _feedLineRoots = new GameObject[_feedLines.Length];
            for (var i = 0; i < _feedLines.Length; i++)
            {
                var line = Rect("Line" + i, root, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -i * KillFeedLineHeight),
                    new Vector2(0f, KillFeedLineHeight - 2f));
                line.anchorMax = new Vector2(1f, 1f);
                TrySkin(HudSkinIds.KillFeedLine, line, null);
                _feedLines[i] = Label("Text", line, 20, TextAnchor.MiddleRight, Color.white);
                Stretch(_feedLines[i].rectTransform, 0f);
                _feedLines[i].rectTransform.offsetMax = new Vector2(-8f, 0f);
                _feedLineRoots[i] = line.gameObject; // shown and hidden as a whole (skin and text)
                line.gameObject.SetActive(false);
            }
        }

        private GameObject[] _feedLineRoots;

        private void BuildDamage()
        {
            _damageRoots = new RectTransform[DamageIndicatorSet.DefaultCapacity];
            _damageGroups = new CanvasGroup[_damageRoots.Length];
            for (var i = 0; i < _damageRoots.Length; i++)
            {
                var root = Rect("Damage" + i, _root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                _damageGroups[i] = root.gameObject.AddComponent<CanvasGroup>();
                _damageGroups[i].interactable = false;
                _damageGroups[i].blocksRaycasts = false;
                var wedge = Img("Wedge", root, DamageRed);
                wedge.rectTransform.sizeDelta = new Vector2(130f, 10f);
                wedge.rectTransform.anchoredPosition = HudMath.IndicatorPosition(0f, DamageRadius);
                TrySkin(HudSkinIds.DamageIndicator, wedge.rectTransform, wedge);
                _damageRoots[i] = root;
                root.gameObject.SetActive(false);
            }
        }

        private void UpdateLoot(float now, bool alive, out HudFrame frame)
        {
            var state = alive ? _motor.State : default;
            var held = alive && state.Armed
                ? new HeldWeapon(state.Weapon.Slot, _motor.Loadout.Get(state.Weapon.Slot).WeaponIndex, state.Weapon.Magazine)
                : HeldWeapon.None;
            var open = GameScreens.Current != null; // the key that closes a screen does nothing else
            _items.Update(alive, state.Position, HitboxLayout.Eye(state.Position, state.Posture), held, _loot.Notice, now);
            _loot.Update(alive ? _motor : null, _camera, !open && !_items.IsOpen, _missions.IsAtStep, now);
            var keys = alive && !open && !PlayerInputSampler.ScreenOpen && !PlayerInputSampler.TypedThisFrame &&
                       Cursor.lockState == CursorLockMode.Locked;
            frame = new HudFrame(alive ? _motor : null, _camera, alive, keys, now);
            var use = Interactions.Update(_loot.UsesKey || GameScreens.Current != null, frame, out var offer);
            var covered = GameScreens.Current != null;
            var prompt = covered ? string.Empty : use != null ? offer : _loot.Prompt;
            if (!ReferenceEquals(_lootPrompt.text, prompt))
            {
                _lootPrompt.text = prompt;
            }

            var notice = covered ? string.Empty : _loot.Notice;
            if (!ReferenceEquals(_lootNotice.text, notice))
            {
                _lootNotice.text = notice;
            }

            _missions.Update(alive ? _motor : null, _camera, !open && !covered, !_loot.UsesKey && use == null, Time.time);
        }

        private void BuildLoot()
        {
            _loot = new LootPrompt(ClientInventory.Local);
            _lootPrompt = Label("LootPrompt", _root, 24, TextAnchor.MiddleCenter, Color.white);
            Band(_lootPrompt.rectTransform, -150f, 34f);
            _lootNotice = Label("LootNotice", _root, 22, TextAnchor.MiddleCenter, new Color(1f, 0.75f, 0.35f, 1f));
            Band(_lootNotice.rectTransform, -186f, 32f);
            _items = new InventoryScreen(ClientInventory.Local, _loot.Looter, _root, _font, Icon);
            _items.Refused += _loot.Tell;
            _loot.OpenContainer = _items.OpenContainer;
            _missions = new MissionHud(ClientMissions.Local, _root, _font);
        }

        private void BuildDeathScreen()
        {
            var root = Rect("DeathScreen", _root, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(root, 0f);
            _deathRoot = root.gameObject;
            var shade = Img("Shade", root, new Color(0f, 0f, 0f, 0.45f));
            Stretch(shade.rectTransform, 0f);
            TrySkin(HudSkinIds.DeathScreen, root, shade);
            var title = Label("Title", root, 56, TextAnchor.MiddleCenter, new Color(0.9f, 0.2f, 0.15f, 1f));
            title.fontStyle = FontStyle.Bold;
            title.text = "YOU DIED";
            Band(title.rectTransform, 80f, 70f);
            _deathLine = Label("Line", root, 26, TextAnchor.MiddleCenter, Color.white);
            Band(_deathLine.rectTransform, 20f, 36f);
            _deathCountdown = Label("Countdown", root, 24, TextAnchor.MiddleCenter, Color.white);
            Band(_deathCountdown.rectTransform, -22f, 34f);
            _deathRoot.SetActive(false);
        }

        // ---- UI helpers ----

        private Text Label(string name, Transform parent, int size, TextAnchor alignment, Color colour) =>
            HudBuilder.Label(name, parent, size, alignment, colour, _font);

        private static void Outlined(Graphic graphic)
        {
            var outline = graphic.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.6f);
            outline.effectDistance = new Vector2(1f, -1f);
        }

        /// <summary>A full-width band <paramref name="height"/> high, its centre <paramref name="y"/> above the screen centre.</summary>
        private static void Band(RectTransform rect, float y, float height)
        {
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0f, y);
            rect.sizeDelta = new Vector2(0f, height);
        }

        /// <summary>
        /// The paid skin for <paramref name="id"/> when the local registry override maps it to a UI prefab: instantiated
        /// behind the element's own children, stretched over it, never a raycast target; <paramref name="fallback"/> (the
        /// plain committed graphic) is hidden then. Returns the skin's graphics (for tinting), or null without a skin.
        /// </summary>
        private Graphic[] TrySkin(string id, RectTransform parent, Graphic fallback)
        {
            var entry = AssetRegistry.Resolve(id, null, _skins);
            if (entry == null || entry.Prefab == null)
            {
                return null;
            }

            var go = Instantiate(entry.Prefab, parent, false);
            if (!(go.transform is RectTransform rect))
            {
                Debug.LogWarning($"[HUD] '{id}' is not a UI prefab (no RectTransform); the plain element is kept.");
                Destroy(go);
                return null;
            }

            rect.SetAsFirstSibling();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one * (entry.Scale > 0f ? entry.Scale : 1f);
            var graphics = go.GetComponentsInChildren<Graphic>(true);
            foreach (var graphic in graphics)
            {
                graphic.raycastTarget = false;
            }

            if (fallback != null)
            {
                fallback.enabled = false;
            }

            return graphics;
        }
    }
}
