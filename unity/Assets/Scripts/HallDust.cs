using UnityEngine;
using UnityEngine.Rendering;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Пыль зала (шейдер BeamBeat/Dust): один объём едет за героем и светится у факела, второй стоит в столбе света
    /// под щелью потолка. Сетка — N квадов с семенами, движение целиком в вершинном шейдере: ни compute, ни CPU
    /// за кадр, один вызов отрисовки на объём.
    /// </summary>
    public sealed class HallDust
    {
        private readonly Renderer renderer;
        private readonly Material material;
        private readonly float floorY;

        public bool On
        {
            get => renderer.enabled;
            set => renderer.enabled = value;
        }

        private HallDust(Renderer renderer, Material material, float floorY)
        {
            this.renderer = renderer;
            this.material = material;
            this.floorY = floorY;
        }

        /// <param name="source">материал Resources/Spike/Dust; копируется, у каждого объёма свои параметры</param>
        public static HallDust Create(string name, Material source, int count, int salt, Vector3 center, Vector3 size,
            float torchGain, float skyGain)
        {
            if (source == null || count <= 0) return null;
            // слой TransparentFX: отражение воды его не рисует (вторая отрисовка всех вершин пыли за кадр)
            var go = new GameObject(name) { layer = 1 };
            go.AddComponent<MeshFilter>().sharedMesh = BuildMesh(name, count, salt);
            var r = go.AddComponent<MeshRenderer>();
            var m = new Material(source) { name = name };
            m.SetVector("_DustCenter", center);
            m.SetVector("_DustSize", size);
            m.SetFloat("_TorchGain", torchGain);
            m.SetFloat("_SkyGain", skyGain);
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return new HallDust(r, m, center.y);
        }

        /// <summary>объём за героем: по высоте коробка стоит на месте, по полу едет за ним</summary>
        public void Follow(Vector3 hero)
        {
            material.SetVector("_DustCenter", new Vector3(hero.x, floorY, hero.z));
        }

        private static Mesh BuildMesh(string name, int count, int salt)
        {
            int verts = count * 4;
            var corners = new Vector2[verts];
            var seeds = new Vector4[verts];
            var positions = new Vector3[verts];
            var indices = new int[count * 6];
            var rng = new System.Random(salt);
            for (int i = 0; i < count; i++)
            {
                var seed = new Vector4((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(),
                    0.05f + 0.95f * (float)rng.NextDouble());
                int v = i * 4;
                corners[v] = new Vector2(-1f, -1f);
                corners[v + 1] = new Vector2(1f, -1f);
                corners[v + 2] = new Vector2(-1f, 1f);
                corners[v + 3] = new Vector2(1f, 1f);
                for (int k = 0; k < 4; k++) seeds[v + k] = seed;
                int t = i * 6;
                indices[t] = v;
                indices[t + 1] = v + 2;
                indices[t + 2] = v + 1;
                indices[t + 3] = v + 1;
                indices[t + 4] = v + 2;
                indices[t + 5] = v + 3;
            }
            var mesh = new Mesh { name = name, indexFormat = verts > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = positions;
            mesh.uv = corners;
            mesh.SetUVs(1, seeds);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            // вершины двигает шейдер: границы на весь зал, иначе Unity отсечёт сетку по нулевой коробке
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 200f);
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
