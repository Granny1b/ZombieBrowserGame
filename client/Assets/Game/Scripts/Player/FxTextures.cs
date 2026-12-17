using UnityEngine;

namespace Game.Player
{
    /// <summary>The few small textures the effects need, drawn in code once (white, the shape in alpha).</summary>
    public static class FxTextures
    {
        private static Texture2D _soft, _star, _smoke, _streak;

        public static Texture2D Soft => _soft != null ? _soft : _soft = Make("Fx soft", 64, (x, y) =>
        {
            var d = Mathf.Clamp01(1f - Mathf.Sqrt(x * x + y * y));
            return d * d;
        });

        /// <summary>A burst of uneven spikes round a hot middle.</summary>
        public static Texture2D Star => _star != null ? _star : _star = Make("Fx star", 128, (x, y) =>
        {
            var r = Mathf.Sqrt(x * x + y * y);
            var a = Mathf.Atan2(y, x);
            var spikes = 0.34f + 0.3f * Mathf.Pow(Mathf.Abs(Mathf.Cos(a * 2.5f)), 3f) + 0.22f * Mathf.Pow(Mathf.Abs(Mathf.Cos(a * 3.5f + 0.7f)), 6f);
            var body = Mathf.Clamp01((spikes - r) / 0.2f);
            var middle = Mathf.Clamp01(1f - r / 0.5f);
            return Mathf.Clamp01(body * body + middle * middle) * Mathf.Clamp01((1f - r) * 5f);
        });

        public static Texture2D Smoke => _smoke != null ? _smoke : _smoke = Make("Fx smoke", 64, (x, y) =>
        {
            var edge = Mathf.Clamp01(1f - Mathf.Sqrt(x * x + y * y));
            var clouds = 0.55f + 0.45f * Mathf.PerlinNoise(x * 2.3f + 5f, y * 2.3f + 9f) + 0.25f * (Mathf.PerlinNoise(x * 5f + 31f, y * 5f + 17f) - 0.5f);
            return Mathf.Clamp01(Mathf.SmoothStep(0f, 1f, edge * 1.6f) * clouds);
        });

        /// <summary>Bright in front (u = 1), thinning out behind.</summary>
        public static Texture2D Streak => _streak != null ? _streak : _streak = Make("Fx streak", 64, (x, y) =>
        {
            var along = x * 0.5f + 0.5f;
            var across = Mathf.Clamp01(1f - Mathf.Abs(y));
            return along * along * across * Mathf.Clamp01((1f - along) * 12f);
        });

        private static Texture2D Make(string name, int size, System.Func<float, float, float> alpha)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = name, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var a = alpha((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
            }

            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }
}
