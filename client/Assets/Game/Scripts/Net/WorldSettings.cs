using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>What an admin can change about the world of a server (ADR 044 W8). On the wire as a byte: append only.</summary>
    public enum WorldSettingId : byte
    {
        Weather = 0,

        /// <summary>ADR 048, as are the next ones.</summary>
        TimeOfDay = 1,

        /// <summary>Which of the map's plans the server chooses the weather by.</summary>
        WeatherProfile = 2,

        /// <summary>How long the light part of a day lasts, and the rest.</summary>
        LightMinutes = 3,
        NightMinutes = 4,

        NightLight = 5,
    }

    /// <summary>One change that an admin asks for. What the value means belongs to the setting.</summary>
    public struct WorldSettingRequest
    {
        /// <summary>The longest change that can be asked for, seconds.</summary>
        public const int MaxSeconds = 600;

        public WorldSettingId Setting;

        /// <summary>True: the server decides again by itself. The other fields say nothing then, except <see cref="Seconds"/>.</summary>
        public bool Automatic;

        /// <summary>For a setting with <see cref="IWorldSetting.Choices"/>: the place in that list.</summary>
        public ushort Value;

        /// <summary>One of <see cref="IWorldSetting.Extras"/>; for the weather it is percent.</summary>
        public byte Strength;

        /// <summary>How long the change takes.</summary>
        public ushort Seconds;
    }

    public enum WorldSettingResult : byte
    {
        Done = 0,

        /// <summary>There is no such setting or value here.</summary>
        Wrong = 1,

        /// <summary>This server runs without it.</summary>
        Off = 2,

        /// <summary>It was changed a moment ago.</summary>
        TooSoon = 3,
    }

    /// <summary>Client: what the panel shows of a setting. It knows nothing else about it.</summary>
    public interface IWorldSetting
    {
        WorldSettingId Id { get; }
        string Name { get; }

        /// <summary>In the order of <see cref="WorldSettingRequest.Value"/>.</summary>
        IReadOnlyList<string> Choices { get; }

        /// <summary>The place in that list of what there is now, or the nearest to it.</summary>
        int Current { get; }

        /// <summary>A second choice, with what it means in <see cref="WorldSettingRequest.Strength"/>. Empty = there is none.</summary>
        IReadOnlyList<(string Name, byte Value)> Extras { get; }

        /// <summary>A change can be quick or slow. False = it is there at once.</summary>
        bool TakesTime { get; }

        /// <summary>One line in plain words: how it is now and where it goes.</summary>
        string Now { get; }

        /// <summary>One line: who decides, the server or an admin.</summary>
        string Decides { get; }

        /// <summary>One line: what a change does and does not do.</summary>
        string Note { get; }
    }

    /// <summary>Server: carries a change out. Who may ask was checked before.</summary>
    public interface IWorldControl
    {
        WorldSettingId Id { get; }

        /// <param name="what">For the log, when it was done.</param>
        WorldSettingResult Set(in WorldSettingRequest request, out string what);
    }

    /// <summary>
    /// Where a feature hands in its setting, and where the admin panel and its server find it. So the panel needs no change
    /// for a new one. Main thread only.
    /// </summary>
    public static class WorldSettings
    {
        private static readonly List<IWorldSetting> Shown = new List<IWorldSetting>();
        private static readonly List<IWorldControl> Controls = new List<IWorldControl>();

        /// <summary>In the order of their ids.</summary>
        public static IReadOnlyList<IWorldSetting> All => Shown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Shown.Clear();
            Controls.Clear();
        }

        /// <summary>Takes the place of an older one with the same id.</summary>
        public static void Add(IWorldSetting setting)
        {
            Shown.RemoveAll(one => one.Id == setting.Id);
            Shown.Add(setting);
            Shown.Sort((a, b) => a.Id.CompareTo(b.Id));
        }

        public static void Remove(IWorldSetting setting) => Shown.Remove(setting);

        public static void Add(IWorldControl control)
        {
            Controls.RemoveAll(one => one.Id == control.Id);
            Controls.Add(control);
        }

        public static void Remove(IWorldControl control) => Controls.Remove(control);

        /// <summary>Server.</summary>
        public static WorldSettingResult Set(in WorldSettingRequest request, out string what)
        {
            what = string.Empty;
            foreach (var control in Controls)
            {
                if (control.Id == request.Setting)
                {
                    return control.Set(request, out what);
                }
            }

            return WorldSettingResult.Wrong;
        }
    }
}
