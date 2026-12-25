using System;
using System.Collections.Generic;
using Game.Core;
using Game.Missions;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.MapUI.Tests
{
    internal sealed class FakeMotor : IPlayerMotorView
    {
        public MotorState State { get; set; }
        public PlayerMotorSettings Settings => PlayerMotorSettings.Default;
        public WeaponLoadout Loadout => default;
    }

    internal sealed class FakeMarkers : IMarkerSource
    {
        public readonly List<HudMarker> Markers = new List<HudMarker>();

        public void AddMarkers(List<HudMarker> into)
        {
            for (var i = 0; i < Markers.Count; i++)
            {
                into.Add(Markers[i]);
            }
        }

        public void Add(Vector3 place, bool onCompass = true, HudMarkerShape shape = HudMarkerShape.Diamond) => Markers.Add(new HudMarker
        {
            Place = place, Shape = shape, Colour = new Color32(255, 0, 0, 255), Label = "here", OnCompass = onCompass, OnMap = true,
        });
    }

    /// <summary>A HUD of 1920 x 1080 units whose units are the pixels of the pointer, a player, a camera and a small map.</summary>
    internal sealed class MapFixture : IDisposable
    {
        private readonly GameObject _hud, _camera, _map;

        public readonly FakeMotor Motor = new FakeMotor();
        public readonly HudContext Context;
        public readonly MapPictures Pictures = ScriptableObject.CreateInstance<MapPictures>();
        public readonly ClientMissions Missions = new ClientMissions();
        public readonly FakeMarkers Markers = new FakeMarkers();
        public readonly MapInfo Map;
        public bool KeysAreFree = true, HasMotor = true;

        /// <summary>The clock of the frames, which the missions run on too.</summary>
        public float Now;

        public MapFixture()
        {
            GameScreens.Clear();
            HudMarkers.Clear();
            MapActions.Clear();
            CompassStrip.Clear();
            _hud = new GameObject("Hud", typeof(RectTransform));
            _hud.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            Size(1920f, 1080f);
            Context = new HudContext
            {
                Under = HudPartList.Layer("Under", (RectTransform)_hud.transform),
                Over = HudPartList.Layer("Over", (RectTransform)_hud.transform),
                Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"),
                Icon = _ => null,
            };
            _camera = new GameObject("Camera", typeof(Camera));
            _map = new GameObject("Map of the test");
            Map = _map.AddComponent<MapInfo>();
            Map.MapId = "test";
            Map.Zones = new[] { Zone("town", -300f, 200f, 3), Zone("camp", 100f, -100f, 0, true), Zone("fort", 350f, 350f, 5) };
            MapInfo.Active = Map;
            Pictures.Maps = new[]
            {
                new MapPicture
                {
                    MapId = "test", Title = "Test", WidthM = 1000f,
                    Places = new[] { new MapPlace { ZoneId = "town", Name = "Old Town", Icon = "Home" } },
                },
            };
            HudMarkers.Add(Markers);
        }

        public Transform Camera => _camera.transform;

        public static MapZone Zone(string id, float x, float z, int tier, bool safe = false) => new MapZone
        {
            Id = id, Name = "Zone " + id, Centre = new Vector3(x, 5f, z), Radius = 50f, Tier = tier, IsSafe = safe,
        };

        public void Size(float width, float height) => ((RectTransform)_hud.transform).sizeDelta = new Vector2(width, height);

        public HudFrame Frame() => new HudFrame(HasMotor ? Motor : null, _camera.GetComponent<Camera>(), HasMotor,
            KeysAreFree && GameScreens.Current == null, Now += 0.02f);

        public void Put(Vector3 feet, float yaw = 0f)
        {
            Motor.State = new MotorState { Position = feet, Yaw = yaw };
            Camera.SetPositionAndRotation(feet + Vector3.up * 1.7f, Quaternion.Euler(10f, yaw, 0f));
        }

        public MapScreen Screen(AssetRegistry art = null)
        {
            var screen = new MapScreen(Missions, Pictures, art);
            screen.Build(Context);
            return screen;
        }

        public Transform Find(string name)
        {
            foreach (var child in _hud.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == name)
                {
                    return child;
                }
            }

            return null;
        }

        public void Dispose()
        {
            GameScreens.Close(GameScreens.Current, false);
            MapInfo.Active = null;
            HudMarkers.Clear();
            MapActions.Clear();
            CompassStrip.Clear();
            Object.DestroyImmediate(_hud);
            Object.DestroyImmediate(_camera);
            Object.DestroyImmediate(_map);
            Object.DestroyImmediate(Pictures);
        }
    }
}
