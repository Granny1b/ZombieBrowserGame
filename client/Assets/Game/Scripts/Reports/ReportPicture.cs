using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Game.Chat.UI;
using Game.Contracts.Reports;
using Game.UI;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Game.Reports
{
    /// <summary>
    /// The picture of a bug report: what is on the screen, at most 1280 x 720 and <see cref="ReportRules.MaxPictureBytes"/>.
    /// What others write in the chat is not in it, because the chat is stored nowhere (ADR 016). The graphics card makes it
    /// small and hands it over some frames later, so the game does not stand still for it.
    /// </summary>
    internal static class ReportPicture
    {
        public const int Width = 1280;
        public const int Height = 720;

        private const float LongestWait = 5f;
        private static readonly int[] Qualities = { 75, 55, 35, 20 };

        /// <summary>The size of a picture of a screen: the same shape, never larger than the screen itself.</summary>
        public static Vector2Int SizeOf(int width, int height)
        {
            var scale = Mathf.Min(1f, Width / (float)width, Height / (float)height);
            return new Vector2Int(Mathf.Clamp(Mathf.RoundToInt(width * scale), 1, Width), Mathf.Clamp(Mathf.RoundToInt(height * scale), 1, Height));
        }

        public static bool Fits(byte[] jpg) => jpg != null && jpg.Length > 0 && jpg.Length <= ReportRules.MaxPictureBytes;

        /// <summary>The chat on the HUD, for <see cref="Hide"/>.</summary>
        public static GameObject[] Chat()
        {
            var found = new List<GameObject>();
            foreach (var hud in Object.FindObjectsByType<GameHud>(FindObjectsSortMode.None))
            {
                foreach (Transform layer in hud.transform)
                {
                    var chat = layer.Find(nameof(ChatPart)); // the HUD names a part's layers after it
                    if (chat != null)
                    {
                        found.Add(chat.gameObject);
                    }
                }
            }

            return found.ToArray();
        }

        /// <summary>Not to be seen, but still there: nothing notices that it was gone for a frame.</summary>
        public static void Hide(GameObject what, bool hide)
        {
            if (what == null)
            {
                return;
            }

            if (!what.TryGetComponent<CanvasGroup>(out var group))
            {
                group = what.AddComponent<CanvasGroup>();
            }

            group.alpha = hide ? 0f : 1f;
        }

        /// <param name="taken">The screen may change again.</param>
        /// <param name="ready">Some frames later: the JPG and the same picture to show, or twice null.</param>
        public static IEnumerator Take(Action taken, Action<byte[], Texture2D> ready)
        {
            yield return new WaitForEndOfFrame();
            var clock = Stopwatch.StartNew();
            RenderTexture small = null;
            try
            {
                small = Capture();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            var takeMs = clock.Elapsed.TotalMilliseconds;
            taken();
            if (small == null)
            {
                ready(null, null);
                yield break;
            }

            var picture = new Texture2D(small.width, small.height, TextureFormat.RGBA32, false);
            var isRead = false;
            double readMs;
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var request = AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32);
                var end = Time.realtimeSinceStartup + LongestWait;
                while (!request.done && Time.realtimeSinceStartup < end)
                {
                    yield return null;
                }

                clock.Restart();
                if (request.done && !request.hasError)
                {
                    picture.LoadRawTextureData(request.GetData<byte>());
                    isRead = true;
                }
            }
            else
            {
                clock.Restart();
                var before = RenderTexture.active;
                RenderTexture.active = small;
                picture.ReadPixels(new Rect(0, 0, small.width, small.height), 0, 0, false);
                RenderTexture.active = before;
                isRead = true;
            }

            RenderTexture.ReleaseTemporary(small);
            byte[] jpg = null;
            if (isRead)
            {
                picture.Apply(false);
            }

            readMs = clock.Elapsed.TotalMilliseconds;
            var packMs = 0d;
            var quality = 0;
            for (var i = 0; isRead && i < Qualities.Length && !Fits(jpg); i++)
            {
                yield return null; // each try is work for a frame of its own
                clock.Restart();
                jpg = picture.EncodeToJPG(quality = Qualities[i]);
                packMs = Math.Max(packMs, clock.Elapsed.TotalMilliseconds);
            }

            if (!Fits(jpg))
            {
                Object.Destroy(picture);
                Debug.LogWarning("[Report] no picture");
                ready(null, null);
                yield break;
            }

            Debug.Log(FormattableString.Invariant(
                $"[Report] picture {picture.width} x {picture.height}, {jpg.Length / 1024} KB, quality {quality}: taken in {takeMs:0.0} ms, read in {readMs:0.0} ms, packed in {packMs:0.0} ms"));
            ready(jpg, picture);
        }

        private static RenderTexture Capture()
        {
            var screen = RenderTexture.GetTemporary(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
            var size = SizeOf(screen.width, screen.height);
            var small = RenderTexture.GetTemporary(size.x, size.y, 0, RenderTextureFormat.ARGB32);
            ScreenCapture.CaptureScreenshotIntoRenderTexture(screen);
            screen.filterMode = FilterMode.Bilinear;
            var isUpsideDown = SystemInfo.graphicsUVStartsAtTop;
            Graphics.Blit(screen, small, new Vector2(1f, isUpsideDown ? -1f : 1f), new Vector2(0f, isUpsideDown ? 1f : 0f));
            RenderTexture.ReleaseTemporary(screen);
            return small;
        }
    }
}
