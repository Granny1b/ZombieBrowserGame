namespace Game.Zombies
{
    public enum ZombieCombo { Grab, Clutch, Double, Heavy, Lunge, Frenzy }

    /// <summary>Deterministic clip choices. Use the same ordinal on each observer.</summary>
    public static class ZombiePerformance
    {
        public static string Combo(LimbLoss loss, ZombieCombo combo, bool alternate)
        {
            if (ZombieAnatomy.Headless(loss) || ZombieAnatomy.Crawling(loss) ||
                ZombieAnatomy.Missing(loss, ZombiePart.HandL) || ZombieAnatomy.Missing(loss, ZombiePart.HandR) ||
                (uint)combo > (uint)ZombieCombo.Frenzy) return null;
            bool paired = combo != ZombieCombo.Clutch && combo != ZombieCombo.Frenzy;
            return "Zombie_Attack_" + combo + (alternate && paired ? "_B" : "");
        }

        public static string Attack(LimbLoss loss, bool preferLeft, uint ordinal)
        {
            string primary = ZombieAnatomy.Attack(loss, preferLeft);
            if (primary == null) return null;
            bool prone = ZombieAnatomy.Crawling(loss);
            bool left = !ZombieAnatomy.Missing(loss, ZombiePart.HandL);
            bool right = !ZombieAnatomy.Missing(loss, ZombiePart.HandR);
            string side = left && (preferLeft || !right) ? "Left" : "Right";
            if (!left && !right)
                return ordinal % 3 == 0 ? primary : primary + (ordinal % 3 == 1 ? "_B" : "_Snap");
            if (prone)
            {
                switch (ordinal % 4)
                {
                    case 1: return "Zombie_Crawl_Sweep" + side;
                    case 2: return primary + "_B";
                    case 3: return "Zombie_Crawl_Snatch" + side;
                    default: return primary;
                }
            }
            switch (ordinal % 6)
            {
                case 1: return "Zombie_Attack_Hook" + side;
                case 2: return "Zombie_Attack_Rake" + side;
                case 3: return primary + "_B";
                case 4: return "Zombie_Attack_Overhand" + side;
                case 5: return "Zombie_Attack_Feint" + side;
                default: return primary;
            }
        }

        public static string Locomotion(LimbLoss loss, bool moving, bool running, bool alternate)
        {
            string clip = ZombieAnatomy.Locomotion(loss, moving, running);
            if (moving && running && ZombieAnatomy.Crawling(loss) && ZombieAnatomy.CanMove(loss))
                return clip.EndsWith("Only", System.StringComparison.Ordinal) ? clip + "_Burst" : clip + "_Surge";
            return alternate ? clip + "_B" : clip;
        }

        public static string Pivot(LimbLoss loss, bool left, int degrees, bool alternate)
        {
            if (!ZombieAnatomy.CanMove(loss) || (degrees != 45 && degrees != 90 && degrees != 180)) return null;
            string side = left ? "Left" : "Right";
            if (ZombieAnatomy.Crawling(loss))
                return degrees == 45 ? "Zombie_Crawl_Pivot" + side : null;
            return "Zombie_Pivot_" + side + degrees + (alternate ? "_B" : "");
        }

        // Matches the planted-foot solver in perform.py. Unity yaw is negative on a left turn.
        public static float TurnFraction(float normalizedTime)
        {
            float t = System.Math.Clamp((normalizedTime - .12f) / .76f, 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}
