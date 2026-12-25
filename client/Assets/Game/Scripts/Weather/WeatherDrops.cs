using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Weather
{
    /// <summary>
    /// Rain and snow (ADR 044 W5): one mesh each, which the graphics chip places around every camera and moves by itself. This
    /// only says how much there is and how far it has fallen. Everybody has the same amount, whatever the picture level.
    /// </summary>
    public sealed class WeatherDrops : MonoBehaviour
    {
        public const int Drops = 6000, Flakes = 6000;

        /// <summary>The space around the camera that is filled, metres; also in the shader.</summary>
        private static readonly Vector3 RainBox = new Vector3(26f, 16f, 26f), SnowBox = new Vector3(22f, 14f, 22f);

        private const float DropSpeed = 15f, FlakeSpeed = 1.7f; // metres a second

        /// <summary>Drops fall at speeds that are eighths of the usual one: after eight boxes all of them are where they began.</summary>
        private const float Boxes = 8f;

        private static readonly int AmountId = Shader.PropertyToID("_ZgzFalling"), RainId = Shader.PropertyToID("_ZgzRainMoved"), SnowId = Shader.PropertyToID("_ZgzSnowMoved"),
            WindId = Shader.PropertyToID("_ZgzWind"), ColourId = Shader.PropertyToID("_ZgzFallingColour"), RoofsId = Shader.PropertyToID("_ZgzRoofs"),
            AreaId = Shader.PropertyToID("_ZgzRoofArea"), HeightId = Shader.PropertyToID("_ZgzRoofHeight"), IsSnowId = Shader.PropertyToID("_IsSnow");

        private MeshRenderer _rain, _snow;
        private Mesh _mesh;
        private Material _snowMaterial;
        private Vector3 _rainMoved, _snowMoved;
        private int _warm = 3; // drawn empty for some pictures, so that the first rain is no hitch

        /// <summary>False when this map or this build cannot show anything that falls.</summary>
        public bool Begin(Material material, WeatherRoofs roofs)
        {
            Shader.SetGlobalVector(AmountId, Vector4.zero);
            if (material == null || roofs == null || roofs.Picture == null)
            {
                return false;
            }

            _mesh = MakeMesh(Mathf.Max(Drops, Flakes));
            _snowMaterial = new Material(material) { name = "Snow", hideFlags = HideFlags.HideAndDontSave };
            _snowMaterial.SetFloat(IsSnowId, 1f);
            _rain = Part("Rain", material);
            _snow = Part("Snow", _snowMaterial);
            Shader.SetGlobalTexture(RoofsId, roofs.Picture);
            Shader.SetGlobalVector(AreaId, roofs.Area);
            Shader.SetGlobalVector(HeightId, new Vector4(roofs.Lowest, roofs.Range));
            return true;
        }

        private MeshRenderer Part(string what, Material material)
        {
            var part = new GameObject(what);
            part.transform.SetParent(transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var shown = part.AddComponent<MeshRenderer>();
            shown.sharedMaterial = material;
            shown.shadowCastingMode = ShadowCastingMode.Off;
            shown.receiveShadows = false;
            shown.lightProbeUsage = LightProbeUsage.Off;
            shown.reflectionProbeUsage = ReflectionProbeUsage.Off;
            shown.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            return shown;
        }

        /// <summary>Each corner knows its drop's place in the box, a number of its own, and which corner it is.</summary>
        private static Mesh MakeMesh(int count)
        {
            var random = new System.Random(48);
            float Next() => (float)random.NextDouble();
            var places = new Vector3[count * 4];
            var corners = new Vector4[count * 4];
            var triangles = new int[count * 6];
            for (var i = 0; i < count; i++)
            {
                var place = new Vector3(Next(), Next(), Next());
                var (own, order) = (Next(), (i + 0.5f) / count);
                for (var corner = 0; corner < 4; corner++)
                {
                    places[i * 4 + corner] = place;
                    corners[i * 4 + corner] = new Vector4((corner & 1) * 2 - 1, (corner >> 1) * 2 - 1, own, order);
                }

                var (t, v) = (i * 6, i * 4);
                (triangles[t], triangles[t + 1], triangles[t + 2]) = (v, v + 1, v + 2);
                (triangles[t + 3], triangles[t + 4], triangles[t + 5]) = (v + 2, v + 1, v + 3);
            }

            var mesh = new Mesh { name = "Drops", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = places;
            mesh.SetUVs(0, corners);
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f); // it is wherever the camera is
            mesh.UploadMeshData(true);
            return mesh;
        }

        /// <summary>Every picture.</summary>
        /// <param name="wind">Metres a second.</param>
        /// <param name="colour">Of the drops: they have no light of their own.</param>
        public void Show(float rain, float snow, Vector2 wind, Color colour, float seconds)
        {
            if (_rain == null)
            {
                return;
            }

            _warm = Mathf.Max(0, _warm - 1);
            _rain.enabled = rain > 0f || _warm > 0;
            _snow.enabled = snow > 0f || _warm > 0;
            if (!_rain.enabled && !_snow.enabled)
            {
                return;
            }

            _rainMoved = Moved(_rainMoved, wind, DropSpeed, seconds, RainBox);
            _snowMoved = Moved(_snowMoved, wind * 0.6f, FlakeSpeed, seconds, SnowBox);
            // How many of the mesh's are shown.
            Shader.SetGlobalVector(AmountId, new Vector4(rain * Drops, snow * Flakes) / Mathf.Max(Drops, Flakes));
            Shader.SetGlobalVector(RainId, _rainMoved);
            Shader.SetGlobalVector(SnowId, _snowMoved);
            Shader.SetGlobalVector(WindId, new Vector4(wind.x, -DropSpeed, wind.y));
            Shader.SetGlobalVector(ColourId, colour.linear);
        }

        /// <summary>How far something has gone, in boxes. Never large, or the drops would begin to jerk after some hours.</summary>
        private static Vector3 Moved(Vector3 moved, Vector2 wind, float speed, float seconds, Vector3 box) => new Vector3(
            Mathf.Repeat(moved.x + wind.x * seconds / box.x, 1f), Mathf.Repeat(moved.y + speed * seconds / box.y, Boxes), Mathf.Repeat(moved.z + wind.y * seconds / box.z, 1f));

        private void OnDestroy()
        {
            Destroy(_mesh);
            Destroy(_snowMaterial);
            Shader.SetGlobalVector(AmountId, Vector4.zero);
        }
    }
}
