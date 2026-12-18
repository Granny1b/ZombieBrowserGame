using System.Globalization;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.UI
{
    /// <summary>
    /// The kill feed's lines (ADR 005 W10, round 2 step 6): a fixed ring of <see cref="DefaultCapacity"/> lines, newest
    /// first; a new line over a full ring replaces the oldest. Pure and allocation-free after construction; the HUD
    /// rewrites its pooled texts only when <see cref="Version"/> changed.
    /// </summary>
    public sealed class KillFeedRing
    {
        public const int DefaultCapacity = 5;

        private readonly KillFeedLine[] _lines;
        private readonly float[] _times;
        private readonly string[] _texts;
        private int _newest = -1;

        public KillFeedRing(int capacity = DefaultCapacity)
        {
            Capacity = Mathf.Max(1, capacity);
            _lines = new KillFeedLine[Capacity];
            _times = new float[Capacity];
            _texts = new string[Capacity];
        }

        public int Capacity { get; }

        public int Count { get; private set; }

        /// <summary>Changes whenever a line is added, expired or cleared.</summary>
        public int Version { get; private set; }

        /// <param name="text">What the line says. Kept, because a name can be gone before the line is.</param>
        public void Add(in KillFeedLine line, float now, string text = "")
        {
            _newest = (_newest + 1) % Capacity;
            _texts[_newest] = text;
            _lines[_newest] = line;
            _times[_newest] = now;
            if (Count < Capacity)
            {
                Count++;
            }

            Version++;
        }

        /// <summary>Line <paramref name="i"/>, 0 = the newest.</summary>
        public KillFeedLine Get(int i) => _lines[Index(i)];

        public string TextOf(int i) => _texts[Index(i)];

        /// <summary>When line <paramref name="i"/> (0 = the newest) was added.</summary>
        public float AddedAt(int i) => _times[Index(i)];

        /// <summary>Drops lines at least <paramref name="lifetime"/> seconds old (oldest first). True when any went.</summary>
        public bool Expire(float now, float lifetime)
        {
            var removed = false;
            while (Count > 0 && now - AddedAt(Count - 1) >= lifetime)
            {
                Count--;
                removed = true;
            }

            if (removed)
            {
                Version++;
            }

            return removed;
        }

        public void Clear()
        {
            Count = 0;
            _newest = -1;
            Version++;
        }

        private int Index(int i)
        {
            if (i < 0 || i >= Count)
            {
                throw new System.ArgumentOutOfRangeException(nameof(i));
            }

            return (_newest - i + Capacity) % Capacity;
        }
    }

    /// <summary>
    /// The victim's damage direction indicators (ADR 005 W12, round 2 step 6): a few pooled slots, each holding the world
    /// yaw the damage came from and when. A hit within <see cref="MergeDegrees"/> of a showing indicator refreshes it
    /// instead of taking a new slot; with every slot busy the oldest is reused. Pure, no allocation after construction.
    /// </summary>
    public sealed class DamageIndicatorSet
    {
        public const int DefaultCapacity = 4;

        /// <summary>Hits from directions closer than this (degrees) share one indicator.</summary>
        public const float MergeDegrees = 30f;

        private readonly float[] _yaw;
        private readonly float[] _time;
        private readonly bool[] _active;

        public DamageIndicatorSet(int capacity = DefaultCapacity)
        {
            Capacity = Mathf.Max(1, capacity);
            _yaw = new float[Capacity];
            _time = new float[Capacity];
            _active = new bool[Capacity];
        }

        public int Capacity { get; }

        public bool IsActive(int slot) => _active[slot];

        /// <summary>World yaw from the victim towards the damage's origin, degrees (0 = +Z, clockwise from above).</summary>
        public float Yaw(int slot) => _yaw[slot];

        public float AddedAt(int slot) => _time[slot];

        /// <summary>Shows damage from <paramref name="fromYaw"/>; returns the slot used.</summary>
        public int Add(float fromYaw, float now)
        {
            var slot = -1;
            for (var i = 0; i < Capacity && slot < 0; i++)
            {
                if (_active[i] && Mathf.Abs(Mathf.DeltaAngle(_yaw[i], fromYaw)) <= MergeDegrees)
                {
                    slot = i;
                }
            }

            for (var i = 0; i < Capacity && slot < 0; i++)
            {
                if (!_active[i])
                {
                    slot = i;
                }
            }

            if (slot < 0)
            {
                slot = 0;
                for (var i = 1; i < Capacity; i++)
                {
                    if (_time[i] < _time[slot])
                    {
                        slot = i;
                    }
                }
            }

            _yaw[slot] = fromYaw;
            _time[slot] = now;
            _active[slot] = true;
            return slot;
        }

        /// <summary>Frees indicators at least <paramref name="lifetime"/> seconds old.</summary>
        public void Expire(float now, float lifetime)
        {
            for (var i = 0; i < Capacity; i++)
            {
                if (_active[i] && now - _time[i] >= lifetime)
                {
                    _active[i] = false;
                }
            }
        }

        public void Clear()
        {
            for (var i = 0; i < Capacity; i++)
            {
                _active[i] = false;
            }
        }
    }

    /// <summary>The hit marker's variants (ADR 005 W12: server-confirmed only, never predicted).</summary>
    public enum HitMarkerKind : byte
    {
        None = 0,
        Body = 1,
        Head = 2,
        Kill = 3,

        /// <summary>A helmet stopped the shot: the head is still alive (ADR 015).</summary>
        Blocked = 4,
    }

    /// <summary>
    /// The hit marker (ADR 005 round 2 step 6): shown on the server's <c>HitConfirm</c>, body (white), head (red) or kill
    /// (red, larger, longer), fading out. A weaker hit while a stronger marker still shows refreshes it without
    /// downgrading it (a body hit right after a kill keeps the kill marker). Pure.
    /// </summary>
    public struct HitMarkerState
    {
        public const float HitSeconds = 0.25f;
        public const float KillSeconds = 0.6f;

        public HitMarkerKind Kind;
        public float StartedAt;

        public static HitMarkerKind Classify(in HitConfirmInfo info) =>
            info.Killed ? HitMarkerKind.Kill : info.Blocked ? HitMarkerKind.Blocked : info.Region == HitboxRegion.Head ? HitMarkerKind.Head : HitMarkerKind.Body;

        /// <summary>Which marker stays when two meet: the numbers of the kinds are in the order they were added.</summary>
        private static int Rank(HitMarkerKind kind) => kind switch
        {
            HitMarkerKind.Kill => 4,
            HitMarkerKind.Head => 3,
            HitMarkerKind.Blocked => 2,
            HitMarkerKind.Body => 1,
            _ => 0,
        };

        private static readonly Color HeadRed = new Color(1f, 0.25f, 0.2f, 1f);

        /// <summary>Metal, not blood: a helmet stopped it.</summary>
        private static readonly Color BlockedSteel = new Color(0.55f, 0.8f, 1f, 1f);

        public static Color ColourOf(HitMarkerKind kind) =>
            kind == HitMarkerKind.Body ? Color.white : kind == HitMarkerKind.Blocked ? BlockedSteel : HeadRed;

        public static float Duration(HitMarkerKind kind) =>
            kind == HitMarkerKind.Kill ? KillSeconds : kind == HitMarkerKind.None ? 0f : HitSeconds;

        public void Trigger(in HitConfirmInfo info, float now)
        {
            var kind = Classify(info);
            if (Alpha(now) <= 0f || Rank(kind) >= Rank(Kind))
            {
                Kind = kind;
            }
            else if (Kind == HitMarkerKind.Blocked)
            {
                return; // shown for its own time only: a burst into the body must not look stopped to its end
            }

            StartedAt = now;
        }

        /// <summary>1 when it starts, falling linearly to 0 at the end of its duration.</summary>
        public float Alpha(float now)
        {
            var duration = Duration(Kind);
            if (duration <= 0f)
            {
                return 0f;
            }

            var age = now - StartedAt;
            return age < 0f ? 1f : Mathf.Clamp01(1f - age / duration);
        }

        public const float PopSeconds = 0.11f;

        /// <summary>Its size: it slams in too big and settles within <see cref="PopSeconds"/>. Heads and kills are bigger.</summary>
        public float Scale(float now)
        {
            var left = 1f - Mathf.Clamp01((now - StartedAt) / PopSeconds);
            var size = Kind == HitMarkerKind.Kill ? 1.6f : Kind == HitMarkerKind.Head ? 1.25f : Kind == HitMarkerKind.Blocked ? 1.1f : 1f;
            return size * (1f + 0.75f * left * left);
        }
    }

    /// <summary>The red edge that beats like a heart while the player is nearly dead. Pure.</summary>
    public static class LowHealth
    {
        public const float Below = 0.35f;

        public static float Alpha(float healthShare, float now)
        {
            if (healthShare <= 0f || healthShare >= Below)
            {
                return 0f;
            }

            var danger = 1f - healthShare / Below;
            var beat = Mathf.Repeat(now * Mathf.Lerp(1f, 1.7f, danger), 1f);
            var pulse = Mathf.Exp(-beat * 7f) + 0.6f * Mathf.Exp(-Mathf.Repeat(beat - 0.22f, 1f) * 8f); // lub-dub
            return Mathf.Clamp01((0.16f + 0.3f * pulse) * Mathf.Lerp(0.6f, 1.1f, danger));
        }
    }

    /// <summary>
    /// The injury flash of the Field Kit HUD: a short red edge when the server reports damage, stronger for a bigger share
    /// of the player's health, held briefly and then fading. A weaker hit never dims a stronger flash that still shows.
    /// Pure; it says nothing about the health left (no effect stays on).
    /// </summary>
    public struct InjuryFlash
    {
        public const float Seconds = 0.9f;
        public const float FadeSeconds = 0.75f;

        /// <summary>The flash of the smallest hit; a hit of <see cref="FullShare"/> of the health or more flashes at 1.</summary>
        public const float MinStrength = 0.4f;

        public const float FullShare = 0.4f;

        public float Strength;
        public float StartedAt;

        public void Trigger(int amountCentiHp, int maxCentiHp, float now)
        {
            if (amountCentiHp <= 0)
            {
                return;
            }

            var share = maxCentiHp > 0 ? Mathf.Clamp01(amountCentiHp / (float)maxCentiHp / FullShare) : 1f;
            Strength = Mathf.Max(Alpha(now), Mathf.Lerp(MinStrength, 1f, share));
            StartedAt = now;
        }

        public float Alpha(float now) =>
            Strength <= 0f ? 0f : Strength * HudMath.FadeOut(now - StartedAt, Seconds, FadeSeconds);
    }

    /// <summary>
    /// The compass of the Field Kit HUD: a label every 15 degrees and four ticks per label, scrolled by the camera's yaw.
    /// Heading 0 is +Z ("N"), 90 is +X ("E"). Pure; the labels are constant strings.
    /// </summary>
    public static class CompassMath
    {
        public const int TicksPerMark = 4;
        public const float DegreesPerMark = 15f;
        public const float DegreesPerTick = DegreesPerMark / TicksPerMark;
        public const int Marks = 24;

        /// <summary>Ticks on each side of the needle: the art shows 16, the rest scroll in from behind the mask.</summary>
        public const int TicksPerSide = 20;

        private static readonly string[] Labels =
        {
            "N", "15", "30", "NE", "60", "75", "E", "105", "120", "SE", "150", "165",
            "S", "195", "210", "SW", "240", "255", "W", "285", "300", "NW", "330", "345",
        };

        /// <summary>The label nearest to <paramref name="yawDegrees"/> (0-23) and how far past it the heading is, degrees in [-7.5, 7.5].</summary>
        public static void Split(float yawDegrees, out int mark, out float offset)
        {
            var yaw = Mathf.Repeat(yawDegrees, 360f);
            var nearest = Mathf.FloorToInt(yaw / DegreesPerMark + 0.5f);
            offset = yaw - nearest * DegreesPerMark;
            mark = Wrap(nearest);
        }

        public static int Wrap(int mark) => (mark % Marks + Marks) % Marks;

        public static string Label(int mark) => Labels[Wrap(mark)];

        public static bool IsCardinal(int mark) => Wrap(mark) % 6 == 0;
    }

    /// <summary>How the class reticle is drawn (ADR 005 round 2 step 6), in canvas units of a 1080-high canvas.</summary>
    public struct ReticleShape
    {
        public bool Up, Down, Left, Right;
        public float TickLength;
        public float TickThickness;

        /// <summary>Dots on a ring at the gap (shotguns: where the pellets go), 0 = none.</summary>
        public int RingDots;

        public float RingDotSize;
        public bool CentreDot;

        /// <summary>The smallest and largest gap from the centre to a tick or the ring.</summary>
        public float MinGap;

        public float MaxGap;
    }

    /// <summary>
    /// The class reticle (ADR 005 round 2 step 6): a shape per weapon class whose gap is the weapon's current spread cone
    /// (<see cref="SpreadModel.ConeMillideg"/>: hip or ADS, moving, bloom by the spray index, crouch) projected through the
    /// camera's vertical field of view, so the reticle shows the cone the server draws pellets and bullets from. Pure.
    /// </summary>
    public static class ReticleMath
    {
        /// <summary>Half the canvas height in canvas units (the HUD's canvas scales to a 1080-unit-high screen).</summary>
        public const float HalfCanvasHeight = 540f;

        /// <summary>
        /// Distance from the screen centre, in units of a screen whose half height is <paramref name="halfHeight"/>, of a
        /// ray <paramref name="coneMillideg"/> off the view axis with vertical field of view
        /// <paramref name="verticalFovDegrees"/>; clamped to [<paramref name="minGap"/>, <paramref name="maxGap"/>].
        /// </summary>
        public static float GapUnits(int coneMillideg, float verticalFovDegrees, float halfHeight, float minGap, float maxGap)
        {
            var gap = 0f;
            var cone = Mathf.Clamp(coneMillideg / 1000f, 0f, 89f);
            var fov = Mathf.Clamp(verticalFovDegrees, 1f, 179f);
            if (cone > 0f && halfHeight > 0f)
            {
                gap = Mathf.Tan(cone * Mathf.Deg2Rad) / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * halfHeight;
            }

            return Mathf.Clamp(gap, minGap, Mathf.Max(minGap, maxGap));
        }

        /// <summary>The shape for a weapon class; <paramref name="armed"/> false = a plain dot.</summary>
        public static ReticleShape ShapeFor(bool armed, WeaponClass weaponClass)
        {
            var shape = new ReticleShape { CentreDot = true, MinGap = 0f, MaxGap = 0f, RingDotSize = 4f };
            if (!armed)
            {
                return shape;
            }

            switch (weaponClass)
            {
                case WeaponClass.AssaultRifle:
                    shape.Up = shape.Down = shape.Left = shape.Right = true;
                    shape.TickLength = 10f;
                    shape.TickThickness = 2f;
                    shape.MinGap = 5f;
                    shape.MaxGap = 220f;
                    break;
                case WeaponClass.Pistol:
                    shape.Down = shape.Left = shape.Right = true;
                    shape.TickLength = 7f;
                    shape.TickThickness = 2f;
                    shape.MinGap = 5f;
                    shape.MaxGap = 220f;
                    break;
                case WeaponClass.Shotgun:
                    shape.RingDots = 8;
                    shape.RingDotSize = 4f;
                    shape.MinGap = 12f;
                    shape.MaxGap = 300f;
                    break;
                case WeaponClass.Sniper:
                    shape.Up = shape.Down = shape.Left = shape.Right = true;
                    shape.TickLength = 16f;
                    shape.TickThickness = 1f;
                    shape.MinGap = 4f;
                    shape.MaxGap = 300f;
                    break;
                case WeaponClass.Melee:
                    shape.RingDots = 4;
                    shape.RingDotSize = 3f;
                    shape.MinGap = 8f;
                    shape.MaxGap = 8f;
                    break;
            }

            return shape;
        }

        /// <summary>Position of ring dot <paramref name="index"/> of <paramref name="count"/> at radius <paramref name="gap"/> (the first at the top).</summary>
        public static Vector2 RingDot(int index, int count, float gap)
        {
            var a = count > 0 ? index * (2f * Mathf.PI / count) : 0f;
            return new Vector2(Mathf.Sin(a) * gap, Mathf.Cos(a) * gap);
        }
    }

    /// <summary>The damage indicator's placement and the HUD's fades (ADR 005 round 2 step 6). Pure.</summary>
    public static class HudMath
    {
        /// <summary>
        /// Where damage from world yaw <paramref name="fromYaw"/> lies on screen for a camera facing
        /// <paramref name="cameraYaw"/>: degrees clockwise from the top of the screen, -180..180 (0 = ahead, 90 = right,
        /// +-180 = behind).
        /// </summary>
        public static float ScreenAngle(float fromYaw, float cameraYaw) => Mathf.DeltaAngle(cameraYaw, fromYaw);

        /// <summary>The indicator's centre at <paramref name="radius"/> from the screen centre (canvas units, y up).</summary>
        public static Vector2 IndicatorPosition(float screenAngle, float radius)
        {
            var a = screenAngle * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a) * radius, Mathf.Cos(a) * radius);
        }

        /// <summary>UGUI's z rotation (counter-clockwise) that turns an indicator pointing up to <paramref name="screenAngle"/>.</summary>
        public static float IndicatorRotationZ(float screenAngle) => -screenAngle;

        /// <summary>1 until <paramref name="lifetime"/> - <paramref name="fade"/>, then linear to 0 at <paramref name="lifetime"/>.</summary>
        public static float FadeOut(float age, float lifetime, float fade)
        {
            if (age < 0f)
            {
                return 1f;
            }

            if (age >= lifetime)
            {
                return 0f;
            }

            return fade <= 0f ? 1f : Mathf.Clamp01((lifetime - age) / fade);
        }

        /// <summary>The canvas width the Field Kit art is laid out for (the canvas is always 1080 units high).</summary>
        public const float FieldKitWidth = 1920f;

        /// <summary>The Field Kit's scale on a canvas <paramref name="canvasWidth"/> wide: 1, or less when it is narrower than the art.</summary>
        public static float FieldKitScale(float canvasWidth) =>
            canvasWidth > 0f ? Mathf.Min(1f, canvasWidth / FieldKitWidth) : 1f;

        /// <summary>Health bar fill, 0..1 (unknown health or max = empty).</summary>
        public static float HealthFraction(int healthCentiHp, int maxCentiHp) =>
            healthCentiHp <= 0 || maxCentiHp <= 0 ? 0f : Mathf.Clamp01(healthCentiHp / (float)maxCentiHp);

        /// <summary>Health shown as whole HP, rounded up (a player with 0.4 HP left shows 1, never 0 while alive).</summary>
        public static int DisplayHp(int healthCentiHp) => healthCentiHp <= 0 ? 0 : (healthCentiHp + 99) / 100;

        /// <summary>Seconds until the respawn (never negative).</summary>
        public static float RespawnLeft(float respawnSeconds, float diedAt, float now) =>
            Mathf.Max(0f, respawnSeconds - (now - diedAt));
    }

    /// <summary>The HUD's texts (ADR 005 round 2 step 6); only rebuilt when the shown value changes. Pure.</summary>
    public static class HudText
    {
        /// <summary>Magazine and reserve counts below this come from cached strings (no allocation per shot).</summary>
        public const int CachedCounts = 1000;

        private static readonly Color AmmoEmpty = new Color(1f, 0.267f, 0.2f, 1f);
        private static readonly Color AmmoLow = new Color(1f, 0.667f, 0.2f, 1f);
        private static string[] _counts;
        private static string[] _reserves;

        /// <summary>Builds the cached count strings (once; the HUD calls it when it is built, so no shot pays for it).</summary>
        public static void WarmCounts()
        {
            if (_counts != null)
            {
                return;
            }

            var counts = new string[CachedCounts];
            var reserves = new string[CachedCounts];
            for (var i = 0; i < CachedCounts; i++)
            {
                counts[i] = i.ToString(CultureInfo.InvariantCulture);
                reserves[i] = "/ " + counts[i];
            }

            _reserves = reserves;
            _counts = counts;
        }

        /// <summary>
        /// The magazine count as shown ("30"): a cached string for 0..<see cref="CachedCounts"/> - 1 (the wire limit of
        /// a magazine is 255), so the per-shot HUD update only swaps a reference (review finding on round 2: the old rich
        /// text <c>string.Format</c> allocated on every shot).
        /// </summary>
        public static string MagazineCount(int magazine)
        {
            WarmCounts();
            return magazine >= 0 && magazine < CachedCounts ? _counts[magazine] : magazine.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The reserve as shown after the magazine ("/ 90"); cached like <see cref="MagazineCount"/>.</summary>
        public static string ReserveCount(int reserve)
        {
            WarmCounts();
            return reserve >= 0 && reserve < CachedCounts ? _reserves[reserve] : "/ " + reserve.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The magazine count's colour: red when empty, orange at a quarter of the magazine or less, else white.</summary>
        public static Color MagazineColour(int magazine, int capacity) =>
            magazine == 0 ? AmmoEmpty : capacity > 0 && magazine * 4 <= capacity ? AmmoLow : Color.white;

        /// <summary>"You" for the local client, else the player's name, or "Player N" when it is not known.</summary>
        public static string Player(int clientId, int localClientId) =>
            clientId == KillFeed.ZombieClientId ? "Zombie"
            : clientId >= 0 && clientId == localClientId
                ? "You"
                : Named(clientId);

        private static string Named(int clientId) =>
            ClientPlayers.NameOf(clientId) ?? "Player " + clientId.ToString(CultureInfo.InvariantCulture);

        /// <summary>"Killed by Player 3 with Pump Shotgun (Head, 12.4 m)", or "You died (...)" without a killer.</summary>
        /// <param name="weaponName">The weapon's display name; null = the info's weapon id.</param>
        public static string DeathLine(in LocalDeathInfo info, string weaponName = null)
        {
            if (info.KillerClientId == KillFeed.WaterClientId)
            {
                return "You drowned";
            }

            if (info.KillerClientId == KillFeed.HungerClientId)
            {
                return "You starved";
            }

            if (info.WeaponIndex == KillFeed.BledOutWeaponIndex)
            {
                // ADR 023 S5: the kill belongs to whoever started the bleeding.
                return info.KillerClientId >= 0 ? "You bled out, wounded by " + Named(info.KillerClientId)
                    : info.KillerClientId == KillFeed.ZombieClientId ? "You bled out, bitten by a zombie" : "You bled out";
            }

            var who = info.KillerClientId >= 0
                ? "Killed by " + Named(info.KillerClientId)
                : info.KillerClientId == KillFeed.ZombieClientId ? "Killed by a zombie" : "You died";
            var name = !string.IsNullOrEmpty(weaponName) ? weaponName : info.WeaponId;
            var weapon = !string.IsNullOrEmpty(name) ? " with " + name : string.Empty;
            var region = info.Region != HitboxRegion.None ? info.Region + ", " : string.Empty;
            return string.Format(CultureInfo.InvariantCulture, "{0}{1} ({2}{3:0.0} m)", who, weapon, region, info.DistanceMetres);
        }

        /// <summary>"Player 3  [Carbine]  You  HEAD 23 m".</summary>
        public static string KillFeedText(in KillFeedLine line, int localClientId, string weaponName)
        {
            if (line.WeaponIndex == KillFeed.BledOutWeaponIndex)
            {
                // ADR 023 S5: "Player 3  [bled out]  You"; whoever started the bleeding has the kill.
                return line.KillerClientId >= 0 || line.KillerClientId == KillFeed.ZombieClientId
                    ? Player(line.KillerClientId, localClientId) + "  [bled out]  " + Player(line.VictimClientId, localClientId)
                    : Player(line.VictimClientId, localClientId) + " bled out";
            }

            if (line.KillerClientId == KillFeed.ZombieClientId)
            {
                return "Zombie killed " + Player(line.VictimClientId, localClientId); // no weapon, no distance
            }

            if (line.KillerClientId == KillFeed.WaterClientId)
            {
                return Player(line.VictimClientId, localClientId) + " drowned";
            }

            if (line.KillerClientId == KillFeed.HungerClientId)
            {
                return Player(line.VictimClientId, localClientId) + " starved";
            }

            var weapon = string.IsNullOrEmpty(weaponName) ? "?" : weaponName;
            var killer = line.KillerClientId >= 0 ? Player(line.KillerClientId, localClientId) : "Someone"; // -1: not known
            return string.Format(CultureInfo.InvariantCulture, "{0}  [{1}]  {2}{3}  {4:0} m",
                killer, weapon, Player(line.VictimClientId, localClientId),
                line.Region == HitboxRegion.Head ? "  HEAD" : string.Empty, line.DistanceMetres);
        }

        /// <summary>The fire mode label: "MELEE" for melee weapons, else SEMI/BURST/AUTO.</summary>
        public static string ModeLabel(in WeaponSettings settings, FireMode mode) =>
            settings.IsMelee ? "MELEE" : mode switch
            {
                FireMode.Semi => "SEMI",
                FireMode.Burst => "BURST",
                _ => "AUTO",
            };

        /// <summary>A weapon slot's content when no icon is mapped for it.</summary>
        public static string ClassLabel(WeaponClass weaponClass) => weaponClass switch
        {
            WeaponClass.AssaultRifle => "RIFLE",
            WeaponClass.Pistol => "PISTOL",
            WeaponClass.Shotgun => "SHOTGUN",
            WeaponClass.Sniper => "SNIPER",
            WeaponClass.Melee => "MELEE",
            _ => "GUN",
        };

        /// <summary>What the weapon is busy with (empty when ready or swinging).</summary>
        public static string PhaseLabel(WeaponPhase phase) => phase switch
        {
            WeaponPhase.Reloading => "RELOADING",
            WeaponPhase.Switching => "SWITCHING",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Asset IDs of the HUD's optional skins (roadmap section 6, rule 4): resolved through the local asset registry
    /// override only (paid HUD art, e.g. Synty Interface prefabs mapped on the owner's PC). Without an entry the HUD keeps
    /// its plain, code-built element, which is the committed fallback (clean clones, CI, the server build).
    /// </summary>
    public static class HudSkinIds
    {
        /// <summary>
        /// The whole Field Kit HUD (<see cref="FieldKitView"/>): when it is mapped and usable it replaces the plain health
        /// bar and weapon panel (and their skins <see cref="Health"/> and <see cref="Ammo"/>) and adds stamina, the weapon
        /// slots, the compass and the injury flash. Weapon icons come from the weapons' own icon ids
        /// (<c>icon.weapon.*</c>: a UI prefab whose Image holds the sprite).
        /// </summary>
        public const string FieldKit = "ui.hud.field_kit";

        public const string Health = "ui.hud.health";
        public const string Ammo = "ui.hud.ammo";
        public const string HitMarker = "ui.hud.hitmarker";
        public const string DamageIndicator = "ui.hud.damage_indicator";
        public const string KillFeedLine = "ui.hud.killfeed_line";
        public const string DeathScreen = "ui.hud.death_screen";

        public static readonly string[] All = { FieldKit, Health, Ammo, HitMarker, DamageIndicator, KillFeedLine, DeathScreen };
    }
}
