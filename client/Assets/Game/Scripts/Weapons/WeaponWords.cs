using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Net.Combat;

namespace Game.Weapons
{
    /// <summary>Something wrong, in plain words. <see cref="Weapon"/> is null when it is about the game as a whole.</summary>
    public readonly struct WeaponProblem
    {
        public readonly WeaponDefinition Weapon;
        public readonly string Text;

        public WeaponProblem(WeaponDefinition weapon, string text) => (Weapon, Text) = (weapon, text);

        /// <summary>With the weapon's name in front.</summary>
        public override string ToString() => Weapon != null ? $"{WeaponWords.Name(Weapon)}: {Text}" : Text;
    }

    /// <summary>
    /// The words of the Weapon Creator and the admin's page. The checks of the game speak of permille, ticks and ids, for programmers; the owner reads
    /// what is wrong and what to change.
    /// </summary>
    public static class WeaponWords
    {
        /// <summary>In the order of the list of weapons.</summary>
        public static readonly WeaponClass[] Types =
        {
            WeaponClass.Pistol, WeaponClass.Shotgun, WeaponClass.AssaultRifle, WeaponClass.Sniper, WeaponClass.Melee,
        };

        public static string Type(WeaponClass type) => type switch
        {
            WeaponClass.Pistol => "Pistol",
            WeaponClass.Shotgun => "Shotgun",
            WeaponClass.AssaultRifle => "Rifle",
            WeaponClass.Sniper => "Sniper rifle",
            _ => "Melee weapon",
        };

        public static string Carried(WeaponSlot slot) => slot switch
        {
            WeaponSlot.Sidearm => "Sidearm, at the hip (key 3)",
            WeaponSlot.Melee => "Melee weapon (key 4)",
            _ => "Long gun, on the back (keys 1 and 2)",
        };

        public static string Mode(FireMode mode) => mode switch
        {
            FireMode.Semi => "Single shots",
            FireMode.Burst => "Burst",
            _ => "Automatic",
        };

        public static string Seconds(int ms) => $"{ms / 1000f:0.##} s";

        public static string Metres(int cm) => $"{cm / 100f:0.##} m";

        public static string Name(WeaponDefinition weapon) =>
            weapon == null ? "(missing weapon)" : string.IsNullOrWhiteSpace(weapon.DisplayName) ? weapon.Id : weapon.DisplayName;

        /// <summary>The names in "name value must be a..b." with ours, what to divide by, and the unit.</summary>
        private static readonly (string Name, string Plain, float Per, string Unit)[] Ranges =
        {
            ("RPM", "Shots per minute", 1f, ""),
            ("Burst count", "Shots in a burst", 1f, ""),
            ("Burst RPM", "Speed inside a burst", 1f, " shots per minute"),
            ("Burst cooldown (ms)", "Pause after a burst", 1000f, " s"),
            ("Damage (centi-HP)", "Damage", 100f, " health points"),
            ("Pellet count", "Pellets per shot", 1f, ""),
            ("Head multiplier (permille)", "Damage on the head", 10f, " %"),
            ("Torso override (permille, 0 = default)", "Damage on the body", 10f, " %"),
            ("Legs override (permille, 0 = default)", "Damage on the legs", 10f, " %"),
            ("Armor penetration (permille)", "Armor penetration", 10f, " %"),
            ("Max range (cm)", "Longest range", 100f, " m"),
            ("Effective range (cm)", "Good range", 100f, " m"),
            ("Windup (ms)", "Time before the hit", 1000f, " s"),
            ("Active (ms)", "Time in which it hits", 1000f, " s"),
            ("Recovery (ms)", "Time after the hit", 1000f, " s"),
            ("Reach (cm)", "Reach", 100f, " m"),
            ("Sweep radius (cm)", "Width of the swing", 100f, " m"),
            ("Magazine", "Rounds in the magazine", 1f, ""),
            ("magazine size", "Rounds in the magazine", 1f, ""),
            ("Reload start (ms)", "Reload: start", 1000f, " s"),
            ("Reload per round (ms)", "Reload: each round", 1000f, " s"),
            ("Reload end (ms)", "Reload: end", 1000f, " s"),
            ("Tactical reload (ms)", "Reload time", 1000f, " s"),
            ("Empty reload (ms)", "Reload time when empty", 1000f, " s"),
            ("Equip (ms)", "Time to draw", 1000f, " s"),
            ("Holster (ms)", "Time to put away", 1000f, " s"),
            ("Hip spread (millideg)", "Spread from the hip", 1000f, " degrees"),
            ("ADS spread (millideg)", "Spread while aiming", 1000f, " degrees"),
            ("Moving spread (millideg per m/s)", "Spread while moving", 1000f, " degrees"),
            ("Crouch spread (permille)", "Spread while crouching", 10f, " %"),
            ("Bloom per shot (millideg)", "Spread added by each shot", 1000f, " degrees"),
            ("Bloom max (millideg)", "Most spread added by shots", 1000f, " degrees"),
            ("Pellet jitter (permille)", "Randomness of the pellets", 10f, " %"),
            ("Recovery per second", "Recoil: shots forgotten per second", 1f, ""),
            ("ADS recoil (permille)", "Recoil while aiming", 10f, " %"),
            ("Muzzle velocity (cm/s)", "Speed of the bullet", 100f, " m per second"),
            ("Gravity (permille)", "How much the bullet falls", 10f, " %"),
            ("Zero distance (cm)", "Distance where the bullet meets the crosshair", 100f, " m"),
            ("Max flight (ms)", "Longest flight", 1000f, " s"),
            ("Noise radius (cm)", "How far the noise carries", 100f, " m"),
            ("weight", "Weight", 1000f, " kg"),
        };

        /// <summary>The names in "(feel): name is value, it must be min to max.", as the tool calls them, what to multiply by, and the unit.</summary>
        private static readonly (string Name, string Plain, float Times, string Unit)[] Feels =
        {
            ("kick", "Jumps up", 1f, " degrees"),
            ("kick back", "Jumps back", 100f, " cm"),
            ("chest", "The chest gives way", 1f, " degrees"),
            ("chest turn", "The chest turns", 1f, " degrees"),
            ("settle time", "Back in place after", 1f, " s"),
            ("calmer crouched", "Calmer when crouched", 100f, " %"),
            ("time to look it over", "Looking it over", 1f, " s"),
            ("fold at a wall", "Turns down at a wall", 1f, " degrees"),
            ("camera distance", "The camera behind the shoulder", 1f, " m"),
            ("field of view", "Field of view while aiming", 1f, " degrees"),
            ("camera beside", "The camera beside the head", 100f, " cm"),
            ("camera above", "The camera above the eyes", 100f, " cm"),
            ("time to aim", "Time to aim", 1f, " s"),
            ("widening at a shot", "The picture widens", 1f, " degrees"),
            ("push at a shot", "The camera moves back", 100f, " cm"),
            ("roll at a shot", "The picture tilts", 1f, " degrees"),
        };

        private static string Feel(Match match)
        {
            var known = Feels.FirstOrDefault(f => f.Name == match.Groups[1].Value);
            return known.Name == null
                ? match.Value
                : $"How it feels - {known.Plain}: {Value(2)} is not possible. It must be {Value(3)} to {Value(4)}{known.Unit}.";

            string Value(int group) => (float.Parse(match.Groups[group].Value) * known.Times).ToString("0.##"); // written on this computer, too
        }

        private static readonly Regex Range = new Regex(@"^(?<name>.+) (?<value>-?\d+) must be (?<min>-?\d+)\.\.(?<max>-?\d+)\.$");

        private static readonly (Regex Says, Func<Match, string> Plain)[] Rules =
        {
            (new Regex(@"^Torso TTK at 10 m is (\d+) ms, below the floor of (\d+) ms"),
                m => $"It kills too fast: {Seconds(Int(m, 1))} at 10 m. The game allows {Seconds(Int(m, 2))} or more. Lower the damage or the shots per minute."),
            (new Regex(@"^At (.+) m \(within the effective range of (.+) m\) a torso kill needs (\w+) shots, more than the magazine of (\d+)"),
                m => $"At {m.Groups[1].Value} m one magazine is not enough to kill: it takes {(m.Groups[3].Value == "infinite" ? "endless" : m.Groups[3].Value)} " +
                     $"shots and the magazine holds {m.Groups[4].Value}. Raise the damage or the magazine, or make the good range (now {m.Groups[2].Value} m) shorter."),
            (new Regex(@"^The bullet flies only (.+) m, less than the effective range of (.+) m"),
                m => $"The bullet is gone after {m.Groups[1].Value} m, before the good range of {m.Groups[2].Value} m. " +
                     "Make the bullet faster or the good range shorter."),
            (new Regex(@"^Holster \+ equip"),
                m => "Putting it away and drawing it again is faster than the pause between two shots, so changing weapons would be a trick to shoot faster. " +
                     "Make drawing or putting away longer, or raise the shots per minute."),
            (new Regex(@"^switching away and back would fire faster"),
                m => "With one of its parts on it, changing weapons would be a trick to shoot faster than its shots per minute. " +
                     "Make drawing or putting away longer, or raise the shots per minute."),
            (new Regex(@"^RPM \d+ of a semi-only weapon is above the semi cap (\d+)"),
                m => $"A weapon with single shots only fires at most {m.Groups[1].Value} shots per minute. Lower it, or add automatic fire."),
            (new Regex(@"^Display name is empty"), m => "The weapon has no name."),
            (new Regex(@"^Fire modes: at least one"), m => "Choose at least one way to fire: single, burst or automatic."),
            (new Regex(@"^Default fire mode"), m => "It starts with a way to fire that it does not have. Choose another one."),
            (new Regex(@"^(Ammo id|Ammo ')|is not an ammo item"), m => "Choose the ammo it uses."),
            (new Regex(@"^Pellet pattern has"), m => "The pattern of the pellets has another number of pellets than the weapon. Set the number of pellets again."),
            (new Regex(@"^Pellet \d+ .* lies outside"), m => "A pellet lies outside the circle. See \"Pellet Pattern\" under All values."),
            (new Regex(@"^Falloff: key \d+ at"), m => "The distances of the damage must go up from line to line."),
            (new Regex(@"^Falloff: key \d+ multiplier"), m => "The damage at a distance must be more than 0 % and at most 100 %."),
            (new Regex(@"^Recoil loop start"), m => "The recoil repeats from a kick that is not there. See \"Recoil Loop Start\" under All values."),
            (new Regex(@"^Recoil kick"), m => "A kick of the recoil is larger than 20 degrees. Make the recoil weaker."),
            (new Regex(@"^A headshot kills in one shot"), m => "One hit on the head kills. Only sniper rifles may do that."),
            (new Regex(@"^(A melee weapon belongs|Only melee weapons go)"),
                m => "Where it is carried does not fit the type. Choose \"Where it is carried\" again on the tab Basics."),
            (new Regex(@"^\S* ?\(feel\): (.+) is (\S+), it must be (\S+) to (\S+)\.$"), Feel),
            (new Regex(@"^\S* ?\(feel\): listed twice"), m => "How it feels is written down twice. Take one of them out of the file WeaponVisuals."),
            (new Regex(@"^Shoulder offset (\S+) m.* is beyond the hitbox definition's parallax radius \((\S+) m\)"),
                m => $"The camera goes too far from the head while aiming or changing the shoulder: {m.Groups[1].Value} m, and the game allows {m.Groups[2].Value} m. " +
                     "Shots at things close by would not count. Make \"Beside the head\" or \"Above the eyes\" smaller on the tab Handling."),
            (new Regex(@"is listed twice|^listed twice"), m => "It is in the list of weapons twice."),
            (new Regex(@"no weapon with this id"), m => "There is an item for a weapon that does not exist any more."),
        };

        /// <summary>A message of the weapon or item checks in plain words; one nobody translated stays as it is.</summary>
        public static string Plain(string problem)
        {
            foreach (var (says, plain) in Rules)
            {
                var match = says.Match(problem);
                if (match.Success)
                {
                    return plain(match);
                }
            }

            var range = Range.Match(problem);
            if (!range.Success)
            {
                return problem;
            }

            var known = Ranges.FirstOrDefault(r => r.Name == range.Groups["name"].Value);
            return known.Name == null
                ? problem
                : $"{known.Plain}: {Value("value")} is not possible. It must be {Value("min")} to {Value("max")}{known.Unit}.";

            string Value(string group) =>
                (long.Parse(range.Groups[group].Value, CultureInfo.InvariantCulture) / known.Per).ToString("0.##");
        }

        private static readonly Regex Prefixed = new Regex(@"^(?<id>weapon\.[a-z0-9_.]*[a-z0-9_]):? (?<rest>.+)$");
        private static readonly Regex WithPart = new Regex(@"^\S+ on (?<id>weapon\.[a-z0-9_.]*[a-z0-9_]): (?<rest>.+)$");
        private static readonly Regex InKit = new Regex(@"^starter kit: (?<slot>\w+): (?<id>weapon\.[a-z0-9_.]*[a-z0-9_]) is a \w+ weapon\.$");

        /// <summary>A message of the checks in plain words, with the weapon it is about.</summary>
        public static WeaponProblem Plain(string problem, WeaponCatalog weapons)
        {
            var inKit = InKit.Match(problem);
            var starter = inKit.Success ? weapons.FindWeapon(inKit.Groups["id"].Value) : null;
            if (starter != null && Enum.TryParse(inKit.Groups["slot"].Value, out WeaponSlot slot))
            {
                return new WeaponProblem(starter, $"New players start with it as: {Carried(slot)}. Set \"Where it is carried\" back to that.");
            }

            var match = Prefixed.Match(problem);
            match = match.Success ? match : WithPart.Match(problem);
            var weapon = match.Success ? weapons.FindWeapon(match.Groups["id"].Value) : null;
            return weapon != null ? new WeaponProblem(weapon, Plain(match.Groups["rest"].Value)) : new WeaponProblem(null, Plain(problem));
        }

        private static int Int(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }
}
