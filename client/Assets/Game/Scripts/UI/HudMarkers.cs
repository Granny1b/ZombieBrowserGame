using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.UI
{
    /// <summary>What a marker looks like: not everybody can tell colours apart.</summary>
    public enum HudMarkerShape : byte
    {
        Diamond = 0,
        Person = 1,

        /// <summary>Someone who is not a player, such as a quest giver: drawn like a person, never counted as the group.</summary>
        Npc = 2,
    }

    /// <summary>A place that the compass and the map show.</summary>
    public struct HudMarker
    {
        public Vector3 Place;
        public HudMarkerShape Shape;
        public Color32 Colour;
        public string Label;
        public bool OnCompass;
        public bool OnMap;
    }

    public interface IMarkerSource
    {
        /// <summary>Every frame while something shows them: adds its markers and nothing else. No allocation.</summary>
        void AddMarkers(List<HudMarker> into);
    }

    /// <summary>Everybody who has something to show on the compass and the map. One that throws is logged once and taken out.</summary>
    public static class HudMarkers
    {
        private static readonly List<IMarkerSource> Sources = new List<IMarkerSource>();

        public static void Add(IMarkerSource source)
        {
            if (!Sources.Contains(source))
            {
                Sources.Add(source);
            }
        }

        public static void Remove(IMarkerSource source) => Sources.Remove(source);

        /// <summary>Empties the list and fills it with what there is now.</summary>
        public static void Collect(List<HudMarker> into)
        {
            into.Clear();
            for (var i = 0; i < Sources.Count; i++)
            {
                var source = Sources[i];
                try
                {
                    source.AddMarkers(into);
                }
                catch (Exception e)
                {
                    Sources.RemoveAt(i--);
                    Debug.LogError($"[HUD] the markers of {source.GetType().Name} are switched off: {e}");
                }
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => Sources.Clear();
    }

    /// <summary>Something to do with a place on the map.</summary>
    public interface IMapAction
    {
        string Label { get; }

        /// <summary>False: it is not shown now.</summary>
        bool IsOffered { get; }

        void Run(float x, float z);
    }

    public static class MapActions
    {
        private static readonly List<IMapAction> Actions = new List<IMapAction>();

        public static IReadOnlyList<IMapAction> All => Actions;

        public static void Register(IMapAction action) => Actions.Add(action);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => Actions.Clear();
    }
}
