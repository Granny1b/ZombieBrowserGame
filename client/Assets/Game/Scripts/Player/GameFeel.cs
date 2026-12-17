using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// How shots, hits and steps look and feel (client only, never part of the simulation or its hashes). Edit the asset
    /// <c>Content/Feel/Resources/GameFeel.asset</c> in play mode; a shot's strength comes from the weapon's own recoil.
    /// </summary>
    public sealed class GameFeel : ScriptableObject
    {
        public const string ResourceName = "GameFeel";

        [Header("Materials (Game/FX Sprite)")]
        public Material Glow;
        public Material Smoke;
        [Tooltip("The beam and ring over loot.")] public Material Beam;

        [Tooltip("The post-processing on top of the map's own: glow, contrast, the dark edge.")] public VolumeProfile Look;

        [Header("Muzzle flash (at strength 1)")]
        public Color FlashColour = new Color(1f, 0.78f, 0.42f, 1f);
        [Min(0f)] public float FlashSize = 0.62f;
        [Min(0f)] public float FlashSeconds = 0.05f;
        [Tooltip("The real light of the local player's shots.")] [Min(0f)] public float LightIntensity = 5f;
        [Min(0f)] public float LightRange = 9f;
        [Range(0, 6)] public int SmokePuffs = 2;

        [Header("Impacts on the level")]
        [Range(0, 16)] public int Sparks = 7;
        [Range(0, 8)] public int DustPuffs = 3;
        public Color DustColour = new Color(0.62f, 0.57f, 0.5f, 0.5f);

        [Header("Cases and tracers")]
        public Color CaseColour = new Color(0.95f, 0.72f, 0.3f, 1f);
        public Color TracerColour = new Color(1f, 0.82f, 0.5f, 1f);
        [Tooltip("Metres per second of the streak.")] [Min(50f)] public float TracerSpeed = 420f;

        [Header("Hits")]
        [Tooltip("How far a zombie is knocked back by a shot, degrees.")] [Range(0f, 25f)] public float FlinchDegrees = 9f;
        [Tooltip("The camera's kick when the axe bites, as the strength of a shot.")] [Range(0f, 2f)] public float MeleeKick = 1.1f;
        [Tooltip("The same for a kill.")] [Range(0f, 2f)] public float KillKick = 0.5f;
        [Tooltip("Damage that shakes the camera in full, HP.")] [Min(1f)] public float HurtFullHp = 30f;

        private static GameFeel _active;

        /// <summary>The committed asset, or code defaults without materials (then no particles).</summary>
        public static GameFeel Active
        {
            get
            {
                if (_active == null)
                {
                    _active = Resources.Load<GameFeel>(ResourceName);
                    if (_active == null) _active = CreateInstance<GameFeel>();
                }

                return _active;
            }
        }
    }
}
