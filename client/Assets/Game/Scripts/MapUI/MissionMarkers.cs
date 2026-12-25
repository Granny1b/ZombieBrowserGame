using System.Collections.Generic;
using Game.Missions;
using Game.UI;
using UnityEngine;

namespace Game.MapUI
{
    /// <summary>
    /// The missions as markers (ADR 018): the compass gets the one the mission panel shows (<see cref="MissionChoice"/>), the map
    /// all of them, each at its next step. One that cannot be done again yet has none.
    /// </summary>
    public sealed class MissionMarkers : IHudPart, IMarkerSource
    {
        public static readonly Color32 Amber = new Color32(0xFF, 0xBC, 0x53, 0xFF);
        public static readonly Color32 Pale = new Color32(0xD9, 0xC9, 0xA6, 0xFF);

        private readonly ClientMissions _missions;
        private bool _inGame;
        private Vector3 _feet;
        private float _now;

        public MissionMarkers(ClientMissions missions) => _missions = missions;

        public void Build(HudContext context) => HudMarkers.Add(this);

        public void Update(in HudFrame frame)
        {
            _now = frame.Now;
            _inGame = frame.Motor != null;
            _feet = _inGame ? frame.Motor.State.Position : Vector3.zero;
        }

        public void Dispose() => HudMarkers.Remove(this);

        public void AddMarkers(List<HudMarker> into)
        {
            var places = _missions.Places;
            if (!_inGame || places == null)
            {
                return;
            }

            var chosen = MissionChoice.Find(_missions, _feet);
            for (var i = 0; i < places.Count; i++)
            {
                if (!places.Has(i) || _missions.WaitSeconds(i, _now) > 0)
                {
                    continue;
                }

                into.Add(new HudMarker
                {
                    Place = _missions.CurrentPlace(i),
                    Shape = HudMarkerShape.Diamond,
                    Colour = i == chosen ? Amber : Pale,
                    Label = places.Catalog.Missions[i].Title,
                    OnCompass = i == chosen,
                    OnMap = true,
                });
            }
        }
    }
}
