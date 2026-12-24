using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Game.Contracts.Content;

namespace Game.Weapons
{
    /// <summary>One value that is not the same in two versions, in the owner's words.</summary>
    public sealed class ContentDifference
    {
        public enum When
        {
            /// <summary>A number: players get it when the server starts with the version.</summary>
            WithTheVersion,

            /// <summary>A name, model or sound: the game keeps those of its build, and everything else of the version works.</summary>
            WithTheNextBuild,

            /// <summary>The server cannot use the version at all before it has a build with this.</summary>
            BuildFirst,
        }

        public string Of, What, From, To;
        public When Arrives;

        public override string ToString() => $"{Of}: {What} {From} -> {To}";
    }

    /// <summary>What is different between two versions of the published numbers (ADR 040). Every field of the contracts has a line here; a test checks it.</summary>
    public static class ContentDifferences
    {
        private readonly struct Word
        {
            public readonly string Name, Unit;
            public readonly float Per;
            public readonly ContentDifference.When Arrives;

            public Word(string name, float per, string unit, ContentDifference.When arrives) => (Name, Per, Unit, Arrives) = (name, per, unit, arrives);
        }

        private static readonly Dictionary<string, Word> Weapons = new Dictionary<string, Word>
        {
            ["displayName"] = Later("Name"), ["weaponClass"] = First("Type"), ["slot"] = First("Where it is carried"),
            ["attachmentSlots"] = First("Places for parts"), ["fireModes"] = Of("Ways to fire"), ["defaultFireMode"] = Of("It starts with"),
            ["rpm"] = Of("Shots per minute"), ["burstCount"] = Of("Shots in a burst"), ["burstRpm"] = Of("Speed inside a burst", 1f, " shots per minute"),
            ["burstCooldownMs"] = Time("Pause after a burst"), ["damageCentiHp"] = Of("Damage", 100f, " health points"), ["pelletCount"] = Of("Pellets per shot"),
            ["headMultiplierPermille"] = Percent("Damage on the head"), ["torsoOverridePermille"] = Percent("Damage on the body (0 = as every weapon)"),
            ["legsOverridePermille"] = Percent("Damage on the legs (0 = as every weapon)"), ["falloff"] = Of("Damage far away"),
            ["armorPenetrationPermille"] = Percent("Through a vest"), ["maxRangeCm"] = Metres("Longest range"), ["effectiveRangeCm"] = Metres("Good range"),
            ["allowOneShotHeadshot"] = Of("One shot in the head may kill"), ["ammoId"] = Of("Ammo"), ["compatibleAmmoIds"] = Of("Other ammo it takes"),
            ["magazineSize"] = Of("Magazine", 1f, " rounds"), ["reloadTacticalMs"] = Time("Reload"), ["reloadEmptyMs"] = Time("Reload when empty"),
            ["perShellReload"] = Of("Round by round"), ["reloadStartMs"] = Time("Reload: start"), ["reloadPerRoundMs"] = Time("Reload: each round"),
            ["reloadEndMs"] = Time("Reload: end"), ["equipMs"] = Time("Draw it"), ["holsterMs"] = Time("Put it away"),
            ["spreadHipMillideg"] = Degrees("Spread from the hip"), ["spreadAdsMillideg"] = Degrees("Spread while aiming"),
            ["spreadMovingMillidegPerMps"] = Of("Spread while walking", 1000f, "° for each m per second"), ["crouchSpreadPermille"] = Percent("Spread while crouching"),
            ["bloomPerShotMillideg"] = Degrees("More spread with every shot"), ["bloomMaxMillideg"] = Degrees("Most spread from shooting"),
            ["pelletPattern"] = Of("Pattern of the pellets"), ["pelletJitterPermille"] = Percent("Chance in the pattern of the pellets"),
            ["recoilPattern"] = Of("Recoil"), ["recoilLoopStart"] = Of("Recoil: begins again at shot"), ["recoveryPerSecond"] = Of("Recoil: shots it settles in a second"),
            ["adsRecoilPermille"] = Percent("Recoil while aiming"), ["projectile"] = Of("The bullet flies"), ["muzzleVelocityCmPerS"] = Of("Speed of the bullet", 100f, " m per second"),
            ["gravityPermille"] = Percent("How much the bullet falls"), ["zeroDistanceCm"] = Metres("Distance the sight is set to"), ["maxFlightMs"] = Time("Longest flight"),
            ["windupMs"] = Time("Before it hits"), ["activeMs"] = Time("Time in which it hits"), ["recoveryMs"] = Time("After the hit"),
            ["reachCm"] = Metres("Reach"), ["sweepRadiusCm"] = Metres("Width of the swing"), ["noiseRadiusCm"] = Metres("Noise"),
            ["modelId"] = Later("Model"), ["iconId"] = Later("Picture"), ["fireSoundId"] = Later("Sound of a shot"), ["dryFireSoundId"] = Later("Sound when empty"),
            ["reloadSoundId"] = Later("Sound of the reload"), ["muzzleFlashFxId"] = Later("Flash"), ["tracerFxId"] = Later("Trace of the bullet"), ["impactFxId"] = Later("Hit on a wall"),
        };

        private static readonly Dictionary<string, Word> Ammo = new Dictionary<string, Word>
        {
            ["displayName"] = Later("Name"), ["damagePermille"] = Percent("Damage"), ["penetrationPermille"] = Percent("Through a vest"),
            ["pelletCountOverride"] = Of("Pellets (0 = as the weapon)"), ["velocityPermille"] = Percent("Speed of the bullet"), ["modelId"] = Later("Model"),
        };

        private static readonly Dictionary<string, Word> Rules = new Dictionary<string, Word>
        {
            ["maxHealthCentiHp"] = Of("Health of a player", 100f, " health points"), ["headPermille"] = Percent("Damage on the head"),
            ["torsoPermille"] = Percent("Damage on the body"), ["legsPermille"] = Percent("Damage on the legs"), ["deathScreenMs"] = Time("Time until a new life"),
            ["respawnRule"] = Of("Where a new life starts"), ["killFeedMode"] = Of("Who reads who was killed"), ["spreadSeedMode"] = Of("How chance is made for the spread"),
            ["semiRpmCap"] = Of("Fastest single shots", 1f, " per minute"), ["ttkFloorMs"] = Time("Shortest time to kill that is allowed"),
            ["armorPreviewTiersPermille"] = Of("Vests in the tables"), ["pelletHitFractions"] = Of("Pellets that hit (not used any more)"),
            ["rangeTargetsRespawnAtOnce"] = Of("Targets on the range come back at once"), ["headshotsKill"] = Of("A shot in the head kills"),
        };

        /// <summary>The words and the unit of a field of <see cref="WeaponDefinitionDto"/>. What is stored, divided by Per, is what people read.</summary>
        internal static (string Name, int Per, string Unit) OfWeapon(string field) => (Weapons[field].Name, (int)Weapons[field].Per, Weapons[field].Unit);

        private static Word Of(string name, float per = 1f, string unit = "") => new Word(name, per, unit, ContentDifference.When.WithTheVersion);

        private static Word Time(string name) => Of(name, 1000f, " s");

        private static Word Metres(string name) => Of(name, 100f, " m");

        private static Word Percent(string name) => Of(name, 10f, " %");

        private static Word Degrees(string name) => Of(name, 1000f, "°");

        private static Word Later(string name) => new Word(name, 1f, "", ContentDifference.When.WithTheNextBuild);

        private static Word First(string name) => new Word(name, 1f, "", ContentDifference.When.BuildFirst);

        /// <summary>This catalog as if it had been published.</summary>
        public static ContentSnapshotResponse Mine(WeaponCatalog catalog)
        {
            var mine = WeaponContentMapper.ToPublishRequest(catalog, string.Empty);
            return new ContentSnapshotResponse
            {
                version = new ContentVersionDto { contentHash = mine.contentHash }, schemaVersion = mine.schemaVersion,
                weapons = mine.weapons, ammo = mine.ammo, rules = mine.rules,
            };
        }

        /// <summary>In the order of the lists. A weapon that only one of them has is one line.</summary>
        public static List<ContentDifference> Between(ContentSnapshotResponse from, ContentSnapshotResponse to)
        {
            var found = new List<ContentDifference>();
            Lists(from.weapons, to.weapons, w => w.id, w => w.displayName, Weapons, found);
            Lists(from.ammo, to.ammo, a => a.id, a => a.displayName, Ammo, found);
            Fields("All weapons", from.rules, to.rules, Rules, found);
            return found;
        }

        private static void Lists<T>(T[] from, T[] to, Func<T, string> id, Func<T, string> name, Dictionary<string, Word> words, List<ContentDifference> found)
        {
            foreach (var old in from.Where(f => to.All(t => id(t) != id(f))))
            {
                found.Add(new ContentDifference { Of = name(old), What = "In the list", From = "yes", To = "no", Arrives = ContentDifference.When.BuildFirst });
            }

            foreach (var now in to)
            {
                var old = from.FirstOrDefault(f => id(f) == id(now));
                if (old == null)
                {
                    found.Add(new ContentDifference { Of = name(now), What = "In the list", From = "no", To = "yes", Arrives = ContentDifference.When.BuildFirst });
                }
                else
                {
                    Fields(name(now), old, now, words, found);
                }
            }
        }

        private static void Fields<T>(string of, T from, T to, Dictionary<string, Word> words, List<ContentDifference> found)
        {
            foreach (var field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.Name != "id"))
            {
                var word = words.TryGetValue(field.Name, out var known) ? known : Of(field.Name);
                var (before, after) = (Say(field.GetValue(from), word), Say(field.GetValue(to), word));
                if (before == after)
                {
                    continue;
                }

                found.Add(new ContentDifference { Of = of, What = word.Name, From = Short(before), To = Short(after), Arrives = word.Arrives });
            }

            string Short(string text) => text.Length > 60 ? text.Substring(0, 57) + "..." : text;
        }

        private static string Say(object value, Word word) => value switch
        {
            null => "nothing",
            bool on => on ? "yes" : "no",
            int number => (number / word.Per).ToString("0.###", CultureInfo.InvariantCulture) + word.Unit,
            string text => text.Length == 0 ? "nothing" : text,
            FalloffKeyDto key => $"{Number(key.multiplierPermille / 10f)} % at {Number(key.distanceCm / 100f)} m",
            RecoilKickDto kick => $"{Number(kick.pitchMillideg / 1000f)}°/{Number(kick.yawMillideg / 1000f)}°",
            PelletOffsetDto pellet => $"{pellet.xPermille}/{pellet.yPermille}",
            IEnumerable list => string.Join(", ", list.Cast<object>().Select(v => Say(v, word))) is { Length: > 0 } text ? text : "nothing",
            _ => value.ToString(),
        };

        private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
