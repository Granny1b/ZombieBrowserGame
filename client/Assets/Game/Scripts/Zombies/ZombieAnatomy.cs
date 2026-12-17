using System;

namespace Game.Zombies
{
    // Stable ordering for the part library and compact appearance code. Append only.
    public enum ZombiePart : byte
    {
        Torso, Head, UpperArmL, ForearmL, HandL, UpperArmR, ForearmR, HandR,
        ThighL, ShinL, FootL, ThighR, ShinR, FootR
    }

    public enum ZombieStyle : byte { Breakwater, Cinder, Triage, Static }

    [Flags]
    public enum LimbLoss : ushort
    {
        None = 0, Head = 2,
        UpperArmL = 4, ForearmL = 8, HandL = 16,
        UpperArmR = 32, ForearmR = 64, HandR = 128,
        ThighL = 256, ShinL = 512, FootL = 1024,
        ThighR = 2048, ShinR = 4096, FootR = 8192
    }

    /// <summary>Pure anatomy rules. Gameplay authority can run these without an Animator.</summary>
    public static class ZombieAnatomy
    {
        public const int Count = 14;
        public const int Styles = 4;

        /// <summary>Two arms and two legs.</summary>
        public const int Limbs = 4;
        public const LimbLoss All = (LimbLoss)0x3ffe;
        public static LimbLoss Bit(ZombiePart part) =>
            (int)part < Count && part != ZombiePart.Torso ? (LimbLoss)(1 << (int)part) : LimbLoss.None;

        // A proximal cut also takes everything below it. Removing a hand never removes the arm.
        public static LimbLoss Normalize(LimbLoss loss)
        {
            int bits = (int)(loss & All);
            for (int i = 2; i < Count; i += 3)
            {
                if ((bits & (1 << i)) != 0) bits |= 7 << i;
                if ((bits & (2 << i)) != 0) bits |= 6 << i;
            }
            return (LimbLoss)bits;
        }

        /// <summary>Which arm or leg a part belongs to: 0 and 1 the arms, 2 and 3 the legs, -1 for the torso and the head.</summary>
        public static int Limb(ZombiePart part) =>
            part < ZombiePart.UpperArmL || (int)part >= Count ? -1 : ((int)part - (int)ZombiePart.UpperArmL) / 3;

        public static LimbLoss Sever(LimbLoss current, ZombiePart part) => Normalize(current | Bit(part));
        public static bool Missing(LimbLoss loss, ZombiePart part) => (Normalize(loss) & Bit(part)) != 0;
        public static bool Headless(LimbLoss loss) => (loss & LimbLoss.Head) != 0;
        public static bool Crawling(LimbLoss loss) => ((int)loss & 0x3f00) != 0;
        public static bool CanMove(LimbLoss loss) => !Headless(loss) &&
            (Normalize(loss) & (LimbLoss.HandL | LimbLoss.HandR | LimbLoss.FootL | LimbLoss.FootR))
            != (LimbLoss.HandL | LimbLoss.HandR | LimbLoss.FootL | LimbLoss.FootR);

        // A left or right suffix names the usable hand, never the lost side.
        public static string Attack(LimbLoss loss, bool preferLeft)
        {
            if (Headless(loss)) return null;
            bool left = !Missing(loss, ZombiePart.HandL), right = !Missing(loss, ZombiePart.HandR);
            bool useLeft = left && (preferLeft || !right);
            if (Crawling(loss))
                return !left && !right ? "Zombie_Crawl_Bite" :
                    useLeft ? "Zombie_Crawl_AttackLeft" : "Zombie_Crawl_AttackRight";
            if (!left && !right) return "Zombie_Standing_Bite";
            if (left && right) return preferLeft ? "Zombie_Attack_Left" : "Zombie_Attack_Right";
            return left ? "Zombie_Standing_LeftOnly" : "Zombie_Standing_RightOnly";
        }

        public static string Locomotion(LimbLoss loss, bool moving, bool running)
        {
            if (Headless(loss)) return Death(loss);
            if (!Crawling(loss))
                return !moving ? "Zombie_Idle_01" : running ? "Zombie_Run_Forward" : "Zombie_Walk_Forward";
            if (!moving || !CanMove(loss)) return "Zombie_Crawl_Idle";
            bool left = !Missing(loss, ZombiePart.HandL), right = !Missing(loss, ZombiePart.HandR);
            if (left && right) return "Zombie_Crawl";
            if (!left && !right) return "Zombie_Crawl_Drag";
            return left ? "Zombie_Crawl_LeftOnly" : "Zombie_Crawl_RightOnly";
        }

        public static string Death(LimbLoss loss) => Crawling(loss) ? "Zombie_Crawl_Death" : "Zombie_Death_Forward";
        public static uint Preset(ZombieStyle style) => 0x05555555u * ((uint)style & 3u);
        public static bool TryParseOutfit(string text, out uint code)
        {
            code = 0;
            return text != null && text.Length == 7 &&
                uint.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture, out code);
        }
        public static ZombieStyle Style(uint code, ZombiePart part) => (ZombieStyle)((code >> (2 * (int)part)) & 3u);
        public static uint WithStyle(uint code, ZombiePart part, ZombieStyle style)
        {
            if ((int)part >= Count || (int)style >= Styles) throw new ArgumentOutOfRangeException();
            int shift = 2 * (int)part;
            return (code & ~(3u << shift)) | ((uint)style << shift);
        }
    }
}
