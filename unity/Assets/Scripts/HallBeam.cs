using System.Collections.Generic;
using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Картинка луча фокусировки: по отрезкам HallPuzzle (координаты стенда) строит оболочки отрезков, яркость —
    /// интеграл гауссовой плотности в шейдере BeamBeat/Beam. Отрезок, у которого радиус меняется больше чем вдвое,
    /// режется на куски с жёсткими стыками: оболочка каждого куска плотно облегает пучок, и шагов шейдера хватает
    /// и у фокуса. Правил не касается. Сетка пересобирается, только когда луч изменился.
    /// </summary>
    public sealed class HallBeam
    {
        /// <summary>оболочка шире пучка во столько раз: гауссов профиль к её краю гаснет до нуля (exp(−2·Hull²))</summary>
        private const float Hull = 1.8f;
        /// <summary>тоньше оболочка не бывает (шейдер ограничивает так же)</summary>
        private const float MinDrawRadius = 0.04f;
        /// <summary>во сколько раз может вырасти радиус на одном куске</summary>
        private const float MaxRadiusRatio = 2f;
        private const int MaxPieces = 8;
        /// <summary>грани коробки (вершины: бит 0 — ±u, бит 1 — ±w, бит 2 — начало/конец), обход наружу</summary>
        private static readonly int[] BoxTris =
        {
            0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4,
            2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5,
        };
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;
        private readonly List<Vector3> verts = new List<Vector3>();
        private readonly List<Vector4> uv0 = new List<Vector4>();
        private readonly List<Vector4> uv1 = new List<Vector4>();
        private readonly List<Vector2> uv2 = new List<Vector2>();
        private readonly List<Color> colors = new List<Color>();
        private readonly List<int> tris = new List<int>();
        private Vector4 lastKey;
        private int lastCount = -1;
        private readonly Material material;

        public HallBeam(Material source, Color color, int layer)
        {
            var go = new GameObject("FocusBeam") { layer = layer };
            mesh = new Mesh { name = "FocusBeam" };
            mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = go.AddComponent<MeshRenderer>();
            material = new Material(source) { name = "FocusBeam" };
            material.SetColor("_Color", color);
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        /// <param name="brightness">общая яркость (у фонаря мерцание)</param>
        /// <param name="hit">0…1: насколько луч на кристалле сильнее нужного — ось пульсирует, пятно синеет</param>
        public void Show(IReadOnlyList<BeamSeg> segs, float brightness, float hit, Color hitColor)
        {
            renderer.enabled = segs.Count > 0;
            if (segs.Count == 0) return;
            material.SetFloat("_Gain", brightness);
            material.SetFloat("_Hit", hit);
            material.SetColor("_HitColor", hitColor);
            Vector4 key = Vector4.zero;
            for (int i = 0; i < segs.Count; i++)
            {
                BeamSeg s = segs[i];
                Vector3 k = s.a + s.b * 3.1f;
                key += new Vector4(k.x, k.y, k.z, s.gain + s.ra * 7.3f + s.rb * 5.1f) * (i + 1);
            }
            if (segs.Count == lastCount && (key - lastKey).sqrMagnitude < 1e-8f) return;
            lastKey = key;
            lastCount = segs.Count;

            verts.Clear(); uv0.Clear(); uv1.Clear(); uv2.Clear(); colors.Clear(); tris.Clear();
            // путь вдоль луча от фонаря: по нему в шейдере бегут блики оси к цели
            float path = 0f;
            foreach (BeamSeg s in segs)
            {
                Vector3 a = SpikeMesh.Flip(s.a), b = SpikeMesh.Flip(s.b);
                float len = Vector3.Distance(a, b);
                if (s.kind != BeamKind.Beam || len < 1e-3f)
                {
                    float kind = s.kind == BeamKind.Beam ? 1f : s.kind == BeamKind.EndSpot ? 0.5f : 0f;
                    AddHull(a, a, s.ra, s.ra, true, true, kind, s.gain, 0f);
                    continue;
                }
                // куски с ростом радиуса не больше MaxRadiusRatio; стыки между ними жёсткие
                float ca = Mathf.Max(s.ra, MinDrawRadius), cb = Mathf.Max(s.rb, MinDrawRadius);
                float ratio = Mathf.Max(ca, cb) / Mathf.Min(ca, cb);
                int n = Mathf.Clamp(Mathf.CeilToInt(Mathf.Log(ratio) / Mathf.Log(MaxRadiusRatio) - 1e-4f), 1, MaxPieces);
                for (int k = 0; k < n; k++)
                {
                    float f0 = k / (float)n, f1 = (k + 1) / (float)n;
                    // радиус линейно по оси, поэтому куски равной длины в пространстве радиуса: делим по геометрической прогрессии
                    f0 = k == 0 ? 0f : Split(s.ra, s.rb, f0);
                    f1 = k == n - 1 ? 1f : Split(s.ra, s.rb, f1);
                    AddHull(Vector3.Lerp(a, b, f0), Vector3.Lerp(a, b, f1), Mathf.Lerp(s.ra, s.rb, f0), Mathf.Lerp(s.ra, s.rb, f1),
                        k == 0 && s.softA, k == n - 1 && s.softB, 1f, s.gain, path + len * f0);
                }
                path += len;
            }
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetUVs(2, uv2);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
        }

        /// <summary>доля длины, на которой отрисованный радиус (не тоньше MinDrawRadius) проходит долю f пути от ra до rb в логарифме</summary>
        private static float Split(float ra, float rb, float f)
        {
            float ca = Mathf.Max(ra, MinDrawRadius), cb = Mathf.Max(rb, MinDrawRadius);
            if (Mathf.Abs(ca - cb) < 1e-5f || Mathf.Abs(rb - ra) < 1e-5f) return f;
            float r = ca * Mathf.Pow(cb / ca, f);
            return Mathf.Clamp01((r - ra) / (rb - ra));
        }

        private void AddHull(Vector3 a, Vector3 b, float ra, float rb, bool softA, bool softB, float kind, float gain, float pathAtA)
        {
            Vector3 axis = b - a;
            float len = axis.magnitude;
            Vector3 dir = len > 1e-3f ? axis / len : Vector3.up;
            Vector3 u = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
            Vector3 w = Vector3.Cross(dir, u);
            // оболочка — коробка вокруг оси: поперёк с запасом на гауссов спад, вдоль — за мягкие концы
            float ca = Mathf.Max(ra, MinDrawRadius), cb = Mathf.Max(rb, MinDrawRadius);
            float pad = Hull * Mathf.Max(ca, cb);
            Vector3 p0 = a - dir * (softA ? Hull * ca : 0f), p1 = b + dir * (softB ? Hull * cb : 0f);
            int base0 = verts.Count;
            var ua = new Vector4(a.x, a.y, a.z, ra);
            var ub = new Vector4(b.x, b.y, b.z, rb);
            var c = new Color(softA ? 1f : 0f, softB ? 1f : 0f, kind, gain);
            for (int k = 0; k < 8; k++)
            {
                Vector3 end = (k & 4) != 0 ? p1 : p0;
                verts.Add(end + u * ((k & 1) != 0 ? pad : -pad) + w * ((k & 2) != 0 ? pad : -pad));
                uv0.Add(ua);
                uv1.Add(ub);
                uv2.Add(new Vector2(pathAtA, 0f));
                colors.Add(c);
            }
            foreach (int t in BoxTris) tris.Add(base0 + t);
        }
    }
}
