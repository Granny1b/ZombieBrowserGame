using Game.Weather;
using Game.Weather.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Tests.Weather
{
    /// <summary>Tools > Weather shows a mix in the open scene and must leave nothing behind, and take nothing away.</summary>
    public sealed class WeatherPreviewTests
    {
        private const string First = "Assets/WeatherPreviewTest.unity";

        private WeatherCatalog _catalog;
        private float[] _overcast;
        private Light _sun;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _catalog = WeatherCatalog.Load();
            _overcast = new float[_catalog.Kinds.Count];
            _overcast[1] = 1f;
            _sun = new GameObject("Sun").AddComponent<Light>();
            _sun.type = LightType.Directional;
            _sun.intensity = 1.2f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 27f;
            RenderSettings.fogEndDistance = 344f;
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(First);
        }

        [Test]
        public void WhatIsChangedBetweenTwoPreviews_Stays()
        {
            using var preview = new WeatherPreview();
            preview.Show(_catalog, _overcast);
            Assert.That(_sun.intensity, Is.Not.EqualTo(1.2f), "it shows something");
            preview.PutBack();
            Assert.That((_sun.intensity, RenderSettings.fogEndDistance), Is.EqualTo((1.2f, 344f)));

            _sun.intensity = 1.5f;
            RenderSettings.fogEndDistance = 300f;
            preview.Show(_catalog, _overcast);
            preview.PutBack();
            Assert.That((_sun.intensity, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance), Is.EqualTo((1.5f, 27f, 300f)));
        }

        [Test]
        public void WhatIsChangedWhileItShows_IsKept_AndTheRestIsPutBack()
        {
            using var preview = new WeatherPreview();
            preview.Show(_catalog, _overcast);
            _sun.intensity = 1.5f;
            preview.Show(_catalog, _overcast); // the slider again
            preview.PutBack();
            Assert.That((_sun.intensity, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance), Is.EqualTo((1.5f, 27f, 344f)));
        }

        [Test]
        public void AnotherActiveScene_KeepsItsOwnLight_AndTheFirstGetsItsBack()
        {
            var first = SceneManager.GetActiveScene();
            Assert.That(EditorSceneManager.SaveScene(first, First)); // a second one can only be opened beside a saved one
            using var preview = new WeatherPreview();
            preview.Show(_catalog, _overcast);
            var second = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(second);
            RenderSettings.fogEndDistance = 77f;
            preview.PutBack();
            Assert.That((SceneManager.GetActiveScene(), RenderSettings.fogEndDistance), Is.EqualTo((second, 77f)));
            SceneManager.SetActiveScene(first);
            Assert.That((_sun.intensity, RenderSettings.fogEndDistance), Is.EqualTo((1.2f, 344f)));
        }
    }
}
