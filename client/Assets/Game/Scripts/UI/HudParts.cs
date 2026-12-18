using System;
using System.Collections.Generic;
using Game.Net;
using Game.Player;
using UnityEngine;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>What the HUD knows in this frame.</summary>
    public readonly struct HudFrame
    {
        /// <summary>The living player, else null.</summary>
        public readonly IPlayerMotorView Motor;

        /// <summary>Null when there is none.</summary>
        public readonly Camera Camera;

        /// <summary>In the world and not dead. Otherwise no screen may be open.</summary>
        public readonly bool IsAlive;

        /// <summary>
        /// A key pressed in this frame is meant for the game: alive, the mouse is captured, nobody types, and no screen was open
        /// when the frame began. So the key that closes a screen does not open the next one.
        /// </summary>
        public readonly bool KeysAreFree;

        /// <summary><see cref="Time.unscaledTime"/>.</summary>
        public readonly float Now;

        public HudFrame(IPlayerMotorView motor, Camera camera, bool isAlive, bool keysAreFree, float now)
        {
            Motor = motor;
            Camera = camera;
            IsAlive = isAlive;
            KeysAreFree = keysAreFree;
            Now = now;
        }
    }

    /// <summary>Where a part draws. All of it is on the HUD's canvas, which takes no clicks: see <see cref="UiKit.Canvas"/>.</summary>
    public sealed class HudContext
    {
        /// <summary>Below the inventory screen: what is there while playing.</summary>
        public RectTransform Under;

        /// <summary>Above the inventory screen, below the damage marks and the death screen.</summary>
        public RectTransform Over;

        public Font Font;

        /// <summary>The picture for an icon id (<c>icon.*</c>), null when this build has none.</summary>
        public Func<string, Sprite> Icon;
    }

    /// <summary>A feature's part of the HUD. One that throws is logged once, hidden and switched off; the HUD goes on.</summary>
    public interface IHudPart : IDisposable
    {
        /// <summary>Once. <see cref="HudContext.Under"/> and <see cref="HudContext.Over"/> are this part's own.</summary>
        void Build(HudContext context);

        /// <summary>
        /// Every frame, late, also without a living player. The place to open and close a <see cref="GameScreens">screen</see>.
        /// Nothing may be allocated when nothing changed.
        /// </summary>
        void Update(in HudFrame frame);
    }

    /// <summary>The features with something on the HUD. Register in <c>BeforeSceneLoad</c>: the HUD is built right after it.</summary>
    public static class HudParts
    {
        private static readonly List<Func<IHudPart>> Creators = new List<Func<IHudPart>>();

        internal static IReadOnlyList<Func<IHudPart>> All => Creators;

        public static void Register(Func<IHudPart> create) => Creators.Add(create);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => Creators.Clear();
    }

    /// <summary>The parts of one HUD.</summary>
    internal sealed class HudPartList : IDisposable
    {
        private struct Entry
        {
            public IHudPart Part;
            public GameObject Under;
            public GameObject Over;
        }

        private readonly List<Entry> _parts = new List<Entry>();

        public HudPartList(IReadOnlyList<Func<IHudPart>> creators, RectTransform under, RectTransform over, Font font, Func<string, Sprite> icon)
        {
            foreach (var create in creators)
            {
                var entry = default(Entry);
                try
                {
                    entry.Part = create();
                    var name = entry.Part.GetType().Name;
                    var context = new HudContext { Under = Layer(name, under), Over = Layer(name, over), Font = font, Icon = icon };
                    entry.Under = context.Under.gameObject;
                    entry.Over = context.Over.gameObject;
                    entry.Part.Build(context);
                    _parts.Add(entry);
                }
                catch (Exception e)
                {
                    SwitchOff(entry, e);
                }
            }
        }

        public int Count => _parts.Count;

        public void Update(in HudFrame frame)
        {
            for (var i = 0; i < _parts.Count; i++)
            {
                try
                {
                    _parts[i].Part.Update(frame);
                }
                catch (Exception e)
                {
                    var entry = _parts[i];
                    _parts.RemoveAt(i--);
                    SwitchOff(entry, e);
                }
            }
        }

        public void Dispose()
        {
            foreach (var entry in _parts)
            {
                Dispose(entry.Part);
            }

            _parts.Clear();
        }

        /// <summary>A layer over the whole canvas. It draws nothing and takes no clicks.</summary>
        internal static RectTransform Layer(string name, RectTransform parent)
        {
            var rect = Rect(name, parent, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(rect, 0f);
            return rect;
        }

        private static void SwitchOff(in Entry entry, Exception why)
        {
            Debug.LogError($"[HUD] {(entry.Part != null ? entry.Part.GetType().Name : "a part")} is switched off: {why}");
            GameScreens.Close(GameScreens.Current, false); // it may be the part's own, and nobody else would close that
            if (entry.Part != null)
            {
                Dispose(entry.Part);

                // What it registered must not stay behind it: a part that is off may not answer F or draw markers.
                if (entry.Part is IInteraction interaction)
                {
                    Interactions.Remove(interaction);
                }

                if (entry.Part is IMarkerSource markers)
                {
                    HudMarkers.Remove(markers);
                }
            }

            Hide(entry.Under);
            Hide(entry.Over);
        }

        private static void Dispose(IHudPart part)
        {
            try
            {
                part.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static void Hide(GameObject layer)
        {
            if (layer != null)
            {
                layer.SetActive(false);
            }
        }
    }
}
