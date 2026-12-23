using Game.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// Client only: the particles of every shot in the scene (one set for all players, so the cost has a lid): flash, glow,
    /// smoke, sparks, dust and cases, plus one real light for the local player's shots. Built in code from
    /// <see cref="GameFeel"/>; nothing allocates per shot. Purely visual.
    /// </summary>
    public sealed class CombatFx : MonoBehaviour
    {
        /// <summary>Beyond this nobody sees sparks and smoke, metres.</summary>
        private const float DetailDistance = 45f;

        private static CombatFx _instance;
        private static bool _tried;

        private GameFeel _feel;
        /// <summary>From this magnification on (<see cref="CameraZoom"/>) the player looks through a scope.</summary>
        private const float ScopeZoom = 2f;

        private ParticleSystem _flash, _glow, _smoke, _sparks, _cases;
        private Material _tracer;
        private Light _light;
        private float _lightUntil, _lightSeconds;
        private float _lightPower;
        private Camera _camera;

        /// <summary>Null on servers, in batch mode and without the effect materials.</summary>
        public static CombatFx Instance
        {
            get
            {
                if (_instance == null && !_tried)
                {
                    _tried = true;
                    var feel = GameFeel.Active;
                    if (!GameInfo.IsDedicatedServer && !Application.isBatchMode && Application.isPlaying && feel.Glow != null && feel.Smoke != null)
                    {
                        var go = new GameObject("Combat effects");
                        DontDestroyOnLoad(go);
                        _instance = go.AddComponent<CombatFx>();
                        _instance.Build(feel);
                    }
                }

                return _instance;
            }
        }

        /// <summary>The material of the tracers' streaks.</summary>
        public Material TracerMaterial => _tracer;

        private void Build(GameFeel feel)
        {
            _feel = feel;
            _flash = System("Flash", Textured(feel.Glow, FxTextures.Star, 3.5f), 48, ParticleSystemRenderMode.Billboard, 0f);
            Over(_flash, 0.7f, 1.15f, 1f, 0.5f);
            _glow = System("Glow", Textured(feel.Glow, FxTextures.Soft, 1.2f), 48, ParticleSystemRenderMode.Billboard, 0f);
            Over(_glow, 1f, 0.8f, 1f, 0f);
            _smoke = System("Smoke", Textured(feel.Smoke, FxTextures.Smoke, 1f), 160, ParticleSystemRenderMode.Billboard, -0.03f);
            Over(_smoke, 0.35f, 1f, 1f, 0f);
            var drag = _smoke.limitVelocityOverLifetime;
            drag.enabled = true;
            drag.dampen = 0.16f;
            drag.limit = 0.4f;
            _sparks = System("Sparks", Textured(feel.Glow, FxTextures.Soft, 4f), 200, ParticleSystemRenderMode.Stretch, 1.4f);
            Over(_sparks, 1f, 0.3f, 1f, 0.6f);
            var stretch = _sparks.GetComponent<ParticleSystemRenderer>();
            stretch.velocityScale = 0.035f;
            stretch.lengthScale = 1.5f;
            _cases = System("Cases", new Material(feel.Smoke), 48, ParticleSystemRenderMode.Mesh, 1.2f);
            _cases.GetComponent<ParticleSystemRenderer>().mesh = ShotFx.CubeMesh();
            _tracer = Textured(feel.Glow, FxTextures.Streak, 3f);

            var light = new GameObject("Flash light");
            light.transform.SetParent(transform, false);
            _light = light.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = feel.FlashColour;
            _light.range = feel.LightRange;
            _light.shadows = LightShadows.None;
            _light.renderMode = LightRenderMode.ForcePixel;
            _light.enabled = false;
        }

        private static Material Textured(Material from, Texture texture, float bright)
        {
            var material = new Material(from) { mainTexture = texture, hideFlags = HideFlags.HideAndDontSave };
            material.SetColor("_BaseColor", new Color(bright, bright, bright, 1f));
            return material;
        }

        private ParticleSystem System(string name, Material material, int most, ParticleSystemRenderMode mode, float gravity)
        {
            var go = new GameObject(name);
            go.SetActive(false); // configured before it can play
            go.transform.SetParent(transform, false);
            var system = go.AddComponent<ParticleSystem>();
            var main = system.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = most;
            main.gravityModifier = gravity;
            main.startSpeed = 0f;
            main.startRotation3D = mode == ParticleSystemRenderMode.Mesh;
            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = false;
            if (mode == ParticleSystemRenderMode.Mesh)
            {
                var spin = system.rotationOverLifetime;
                spin.enabled = true;
                spin.separateAxes = true;
                spin.x = new ParticleSystem.MinMaxCurve(-18f, 18f);
                spin.y = new ParticleSystem.MinMaxCurve(-12f, 12f);
                spin.z = new ParticleSystem.MinMaxCurve(-18f, 18f);
            }

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = mode;
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            r.maxParticleSize = 1.5f;
            go.SetActive(true);
            return system;
        }

        private static void Over(ParticleSystem system, float sizeFrom, float sizeTo, float alphaFrom, float alphaTo)
        {
            var size = system.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, sizeFrom, 1f, sizeTo));
            var colour = system.colorOverLifetime;
            colour.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(alphaFrom, 0f), new GradientAlphaKey(Mathf.Lerp(alphaFrom, alphaTo, 0.35f), 0.4f), new GradientAlphaKey(alphaTo, 1f) });
            colour.color = gradient;
        }

        private float Distance(Vector3 at)
        {
            if (_camera == null || !_camera.isActiveAndEnabled)
            {
                _camera = Camera.main;
            }

            return _camera != null ? Vector3.Distance(_camera.transform.position, at) : 0f;
        }

        /// <param name="strength">About 0.5 for a light pistol to 1.6 for a sniper rifle.</param>
        /// <param name="own">The local player's shot: it also lights up what is around.</param>
        public void Flash(Vector3 muzzle, Vector3 forward, float strength, bool own)
        {
            var size = _feel.FlashSize * Mathf.Lerp(0.6f, 1.5f, Mathf.InverseLerp(0.4f, 1.6f, strength));
            var particle = new ParticleSystem.EmitParams
            {
                position = muzzle + forward * (size * 0.22f), startColor = _feel.FlashColour,
                startSize = size * Random.Range(0.85f, 1.2f), startLifetime = _feel.FlashSeconds, rotation = Random.Range(0f, 360f),
            };
            var scoped = own && CameraZoom.Factor >= ScopeZoom;
            if (!scoped)
            {
                _flash.Emit(particle, 1);
                particle.startSize = size * 2.6f;
                particle.startLifetime = _feel.FlashSeconds * 1.5f;
                particle.startColor = new Color(_feel.FlashColour.r, _feel.FlashColour.g * 0.75f, _feel.FlashColour.b * 0.5f, 0.4f);
                _glow.Emit(particle, 1);
            }

            if (own)
            {
                _light.transform.position = muzzle + forward * 0.4f + Vector3.up * 0.15f;
                _lightSeconds = _feel.FlashSeconds * 1.4f;
                _lightUntil = Time.time + _lightSeconds;
                _lightPower = _feel.LightIntensity * strength;
                _light.range = _feel.LightRange;
                _light.intensity = _lightPower;
                _light.enabled = _lightPower > 0f;
            }

            // Through the scope the own smoke fills the whole lens, just when the player wants to see the hit.
            if (scoped || Distance(muzzle) > DetailDistance)
            {
                return;
            }

            var puffs = Mathf.RoundToInt(_feel.SmokePuffs * Mathf.Clamp(strength, 0.6f, 2f));
            for (var i = 0; i < puffs; i++)
            {
                _smoke.Emit(new ParticleSystem.EmitParams
                {
                    position = muzzle + forward * (0.05f + 0.12f * i),
                    velocity = forward * Random.Range(1.2f, 3.2f) + Random.insideUnitSphere * 0.4f + Vector3.up * 0.3f,
                    startColor = new Color(0.75f, 0.74f, 0.72f, Random.Range(0.16f, 0.3f)),
                    startSize = size * Random.Range(0.6f, 1.05f), startLifetime = Random.Range(0.35f, 0.8f), rotation = Random.Range(0f, 360f),
                }, 1);
            }
        }

        /// <summary>A shot met the level.</summary>
        public void Impact(Vector3 point, Vector3 normal, float strength)
        {
            if (CameraZoom.Apparent(Distance(point)) > DetailDistance * 1.6f) // through a scope one sees where a miss went
            {
                return;
            }

            _glow.Emit(new ParticleSystem.EmitParams
            {
                position = point + normal * 0.04f, startColor = _feel.FlashColour, startSize = 0.22f * strength + 0.12f, startLifetime = 0.06f,
            }, 1);
            for (var i = 0; i < _feel.Sparks; i++)
            {
                _sparks.Emit(new ParticleSystem.EmitParams
                {
                    position = point + normal * 0.03f,
                    velocity = (normal + Random.insideUnitSphere * 0.85f).normalized * (Random.Range(2.5f, 8f) * (0.7f + 0.3f * strength)),
                    startColor = Color.Lerp(_feel.FlashColour, Color.white, Random.value * 0.5f),
                    startSize = Random.Range(0.018f, 0.035f), startLifetime = Random.Range(0.12f, 0.35f),
                }, 1);
            }

            for (var i = 0; i < _feel.DustPuffs; i++)
            {
                _smoke.Emit(new ParticleSystem.EmitParams
                {
                    position = point + normal * 0.08f + Random.insideUnitSphere * 0.05f,
                    velocity = normal * Random.Range(0.8f, 2.4f) + Random.insideUnitSphere * 0.7f,
                    startColor = _feel.DustColour, startSize = Random.Range(0.25f, 0.55f) * (0.7f + 0.3f * strength),
                    startLifetime = Random.Range(0.35f, 0.75f), rotation = Random.Range(0f, 360f),
                }, 1);
            }
        }

        /// <summary>An empty case flies out to the right of the weapon and falls to the ground.</summary>
        public void Case(Vector3 from, Vector3 forward, Vector3 right, float groundY, float size)
        {
            if (Distance(from) > DetailDistance * 0.5f)
            {
                return;
            }

            var up = Random.Range(1.4f, 2.3f);
            var gravity = 9.81f * 1.2f;
            var fall = Mathf.Max(0.05f, from.y - groundY);
            _cases.Emit(new ParticleSystem.EmitParams
            {
                position = from, velocity = right * Random.Range(1.6f, 2.8f) + Vector3.up * up - forward * Random.Range(0f, 0.7f),
                startColor = _feel.CaseColour, startSize3D = new Vector3(0.014f, 0.014f, 0.042f) * size,
                rotation3D = new Vector3(Random.Range(0f, 360f), Random.Range(0f, 360f), 0f),
                startLifetime = (up + Mathf.Sqrt(up * up + 2f * gravity * fall)) / gravity,
            }, 1);
        }

        private void Update()
        {
            if (!_light.enabled)
            {
                return;
            }

            var left = _lightUntil - Time.time;
            _light.enabled = left > 0f;
            _light.intensity = _lightPower * Mathf.Clamp01(left / _lightSeconds);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _instance = null;
            _tried = false;
        }
    }
}
