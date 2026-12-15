namespace Game.Net.Combat
{
    /// <summary>
    /// Enforced aim recoil (ADR 005 W5): a shot's direction is the look plus <see cref="Offset"/> of the spray index it was
    /// fired at, a fixed, learnable pattern per weapon. One pure function, used by the owner's aim (camera and crosshair
    /// follow the bullets), the server's direction check and the Weapon Creator's plot, so they cannot disagree. The
    /// first shot of a spray has no offset; kick i turns shot i + 1. Past the pattern's end the kicks repeat from
    /// <see cref="WeaponSettings.RecoilLoopStart"/>.
    /// </summary>
    public static class RecoilModel
    {
        /// <summary>The pattern index of kick <paramref name="i"/> (looping past the end), or -1 without a pattern.</summary>
        public static int KickIndex(in WeaponSettings settings, int i)
        {
            var pattern = settings.RecoilPattern;
            var length = pattern != null ? pattern.Length : 0;
            if (length == 0 || i < 0)
            {
                return -1;
            }

            if (i < length)
            {
                return i;
            }

            var loopStart = settings.RecoilLoopStart < 0 || settings.RecoilLoopStart >= length ? 0 : settings.RecoilLoopStart;
            return loopStart + (i - length) % (length - loopStart);
        }

        /// <summary>
        /// The accumulated recoil of a shot fired at <paramref name="sprayIndex"/> (the sum of the kicks before it),
        /// millidegrees: pitch positive up, yaw positive right; scaled by <see cref="WeaponSettings.AdsRecoilPermille"/>
        /// while <paramref name="aiming"/>.
        /// </summary>
        public static void Offset(in WeaponSettings settings, int sprayIndex, bool aiming, out int pitchMillideg,
            out int yawMillideg)
        {
            long pitch = 0, yaw = 0;
            var pattern = settings.RecoilPattern;
            for (var i = 0; i < sprayIndex; i++)
            {
                var k = KickIndex(settings, i);
                if (k < 0)
                {
                    break;
                }

                pitch += pattern[k].PitchMillideg;
                yaw += pattern[k].YawMillideg;
            }

            if (aiming)
            {
                pitch = CombatUnits.MulPermille(pitch, settings.AdsRecoilPermille);
                yaw = CombatUnits.MulPermille(yaw, settings.AdsRecoilPermille);
            }

            pitchMillideg = (int)pitch;
            yawMillideg = (int)yaw;
        }

        /// <summary>
        /// The look turned by a recoil offset, degrees, in the input's convention (yaw around +Y, pitch positive down): a
        /// positive (upward) recoil pitch lowers the pitch value.
        /// </summary>
        public static void ApplyToLook(float yaw, float pitch, int pitchMillideg, int yawMillideg, out float shotYaw,
            out float shotPitch)
        {
            shotYaw = yaw + yawMillideg / 1000f;
            shotPitch = pitch - pitchMillideg / 1000f;
        }
    }
}
