using System;

namespace Game.Contracts.Content
{
    /// <summary>One damage falloff key: from <see cref="distanceCm"/> on the damage is <see cref="multiplierPermille"/> (linear between keys).</summary>
    [Serializable]
    public class FalloffKeyDto
    {
        /// <summary>Distance, centimetres.</summary>
        public int distanceCm;

        /// <summary>Damage multiplier, permille (1000 = full damage).</summary>
        public int multiplierPermille;
    }

    /// <summary>One kick of the enforced recoil pattern (kick i turns shot i + 1).</summary>
    [Serializable]
    public class RecoilKickDto
    {
        /// <summary>Pitch kick, millidegrees (positive = up).</summary>
        public int pitchMillideg;

        /// <summary>Yaw kick, millidegrees (positive = right).</summary>
        public int yawMillideg;
    }

    /// <summary>One authored pellet direction, permille of the spread cone.</summary>
    [Serializable]
    public class PelletOffsetDto
    {
        /// <summary>Horizontal offset, permille of the cone radius.</summary>
        public int xPermille;

        /// <summary>Vertical offset, permille of the cone radius.</summary>
        public int yPermille;
    }
}
