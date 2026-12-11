using System;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Свет фотонами для Unity-половины сравнения: перенос web/src/render/light.ts. Те же числа, что у веба:
    /// раскладка граней статики по атласу, фотоны от двух источников, накопление между кадрами, размытие.
    /// Результат — текстура, которую штатный URP/Lit читает как карту свечения (uv граней ведут в атлас).
    /// Считается в правой системе координат стенда: это отдельная симуляция, зеркалить её под Unity не нужно.
    /// </summary>
    public sealed class SpikePhotons : IDisposable
    {
        /// <summary>фиксированная точка для атомиков: мощность фотона хранится целым числом</summary>
        private const float K = 1e7f;
        private const int MaxLights = 2;
        private const float MovingAlpha = 0.2f;
        /// <summary>как у веба: 15 кадров карта догоняет сцену, 60 усредняется, потом трассировка стоит</summary>
        public const int FlushFrames = 15;
        public const int AverageFrames = 60;
        public const int SettleFrames = FlushFrames + AverageFrames;
        /// <summary>
        /// Экспозиция как у веба. Веб: цвет = альбедо × E / π, где E прямого света = мощность/4π × cos/d², и
        /// тонмаппер, который поднимает средние тона примерно в полтора раза; у Unity тонмаппер Neutral их не
        /// поднимает, поэтому полтора заложено сюда.
        /// </summary>
        private const float Exposure = 1.5f;
        /// <summary>яркость источника Unity на ватт мощности: URP считает цвет = альбедо × яркость × cos/d²</summary>
        public const float IntensityPerWatt = Exposure / (4f * Mathf.PI * Mathf.PI);
        /// <summary>множитель карты света (освещённость в единицах веба) для карты свечения</summary>
        private const float EmissionScale = Exposure / Mathf.PI;

        [StructLayout(LayoutKind.Sequential)]
        private struct FaceGpu
        {
            public int x, y, w, h;
            public float texelsPerM2, pad0, pad1, pad2;
            public float r, g, b, a;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PrimGpu
        {
            public Vector4 c, h, ax, ay, alb;
        }

        public int AtlasW { get; private set; }
        public int AtlasH { get; private set; }
        public RenderTexture LightTex { get; private set; }
        public int Photons { get; }
        public int Bounces { get; }
        /// <summary>карта света сошлась, трассировка стоит</summary>
        public bool Settled => settle && still >= SettleFrames;

        private readonly ComputeShader cs;
        private readonly int kTrace, kResolve, kBlur;
        private readonly bool settle;
        private readonly int blur;
        private readonly LightData[] lights;
        private int[] faceRect;
        private ComputeBuffer prims, faces, texFace, acc, accum;
        private PrimGpu[] packed;
        private int staticCount;
        private int texels;
        private int frame;
        private int still;
        private bool first = true;

        public SpikePhotons(ComputeShader shader, SpikeData data, int density, int photons, int bounces, int blurRadius, bool settleWhenStill)
        {
            cs = shader;
            Photons = photons;
            Bounces = bounces;
            blur = blurRadius;
            settle = settleWhenStill;
            lights = data.lights.Take(MaxLights).ToArray();
            kTrace = cs.FindKernel("Trace");
            kResolve = cs.FindKernel("Resolve");
            kBlur = cs.FindKernel("Blur");
            Pack(data, density);
            Upload(data);
        }

        /// <summary>оси развёртки грани с нормалью вдоль оси k: как в атласе света у веба</summary>
        public static int UAxis(int k) { return k == 0 ? 2 : 0; }

        public static int VAxis(int k) { return k == 1 ? 2 : 1; }

        /// <summary>вес очередного кадра в накоплении: still — сколько кадров подряд сцена не менялась</summary>
        public static float AccumAlpha(int still)
        {
            return still <= FlushFrames ? MovingAlpha : 1f / (1f / MovingAlpha + still - FlushFrames);
        }

        /// <summary>uv вершины грани в атласе: cu, cv — 0 или 1 вдоль осей развёртки</summary>
        public Vector2 FaceUv(int prim, int face, float cu, float cv)
        {
            int o = (prim * 6 + face) * 4;
            return new Vector2(
                (faceRect[o] + 0.5f + cu * (faceRect[o + 2] - 1)) / AtlasW,
                (faceRect[o + 1] + 0.5f + cv * (faceRect[o + 3] - 1)) / AtlasH);
        }

        /// <summary>раскладка граней статики по атласу (полочная упаковка), один к одному с LightEngine.pack</summary>
        private void Pack(SpikeData data, int density)
        {
            int nf = data.prims.Length * 6;
            var fw = new int[nf];
            var fh = new int[nf];
            var invArea = new float[nf];
            for (int f = 0; f < nf; f++)
            {
                PrimData b = data.prims[f / 6];
                int k = (f % 6) / 2;
                float du = 2f * b.h[UAxis(k)], dv = 2f * b.h[VAxis(k)];
                fw[f] = Mathf.Max(2, Mathf.Min(512, Mathf.CeilToInt(du * density)));
                fh[f] = Mathf.Max(2, Mathf.Min(512, Mathf.CeilToInt(dv * density)));
                invArea[f] = fw[f] * fh[f] / Mathf.Max(1e-6f, du * dv);
            }
            // устойчивая сортировка, как Array.prototype.sort: одинаковые по высоте грани остаются в исходном порядке
            int[] order = Enumerable.Range(0, nf).OrderByDescending(f => fh[f]).ToArray();
            faceRect = new int[nf * 4];
            int w = 128, h;
            for (; ; w *= 2)
            {
                int x = 0, y = 0, shelf = 0;
                foreach (int f in order)
                {
                    if (x + fw[f] > w) { y += shelf; x = 0; shelf = 0; }
                    faceRect[f * 4] = x;
                    faceRect[f * 4 + 1] = y;
                    faceRect[f * 4 + 2] = fw[f];
                    faceRect[f * 4 + 3] = fh[f];
                    x += fw[f];
                    shelf = Mathf.Max(shelf, fh[f]);
                }
                h = y + shelf;
                if (h <= w) break;
            }
            AtlasW = w;
            AtlasH = h;
            texels = w * h;

            var owner = new int[texels];
            for (int i = 0; i < texels; i++) owner[i] = -1;
            var faceData = new FaceGpu[nf];
            for (int f = 0; f < nf; f++)
            {
                int x0 = faceRect[f * 4], y0 = faceRect[f * 4 + 1], rw = faceRect[f * 4 + 2], rh = faceRect[f * 4 + 3];
                for (int yy = 0; yy < rh; yy++)
                {
                    for (int xx = 0; xx < rw; xx++) owner[(y0 + yy) * w + x0 + xx] = f;
                }
                float[] alb = data.prims[f / 6].alb;
                faceData[f] = new FaceGpu { x = x0, y = y0, w = rw, h = rh, texelsPerM2 = invArea[f], r = alb[0], g = alb[1], b = alb[2], a = 1f };
            }
            faces = new ComputeBuffer(nf, Marshal.SizeOf(typeof(FaceGpu)));
            faces.SetData(faceData);
            texFace = new ComputeBuffer(texels, sizeof(int));
            texFace.SetData(owner);
            acc = new ComputeBuffer(texels * 3, sizeof(uint));
            acc.SetData(new uint[texels * 3]);
            accum = new ComputeBuffer(texels, sizeof(float) * 4);
            accum.SetData(new Vector4[texels]);

            LightTex = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "PhotonLight",
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
            };
            LightTex.Create();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = LightTex;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = prev;
        }

        /// <summary>примитивы в том же порядке и формате, что у веба: статика, затем герой и факел</summary>
        private void Upload(SpikeData data)
        {
            DynData[] dyn = data.dynamics ?? new DynData[0];
            int total = data.prims.Length + dyn.Length;
            staticCount = data.prims.Length;
            packed = new PrimGpu[total];
            for (int i = 0; i < data.prims.Length; i++)
            {
                PrimData b = data.prims[i];
                packed[i] = PackPrim(b.c, b.focal, b.h, b.shell, b.ax, 0f, b.ay, b.alb, b.mat);
            }
            for (int i = 0; i < dyn.Length; i++)
            {
                DynData b = dyn[i];
                packed[data.prims.Length + i] = PackPrim(b.c, 0f, b.h, b.shell, b.ax, b.shape, b.ay, b.alb, b.mat);
            }
            prims = new ComputeBuffer(total, Marshal.SizeOf(typeof(PrimGpu)));
            prims.SetData(packed);

            cs.SetInt("_PrimCount", total);
            cs.SetInt("_StaticCount", data.prims.Length);
            cs.SetInt("_AtlasW", AtlasW);
            cs.SetInt("_AtlasH", AtlasH);
            cs.SetInt("_Texels", texels);
            cs.SetInt("_Bounces", Bounces);
            cs.SetInt("_BlurR", blur);
            cs.SetFloat("_InvK", 1f / K);
            cs.SetFloat("_EmissionScale", EmissionScale);

            cs.SetBuffer(kTrace, "_Prims", prims);
            cs.SetBuffer(kTrace, "_Faces", faces);
            cs.SetBuffer(kTrace, "_Acc", acc);
            cs.SetBuffer(kResolve, "_Faces", faces);
            cs.SetBuffer(kResolve, "_TexFace", texFace);
            cs.SetBuffer(kResolve, "_Acc", acc);
            cs.SetBuffer(kResolve, "_Accum", accum);
            cs.SetBuffer(kBlur, "_Faces", faces);
            cs.SetBuffer(kBlur, "_TexFace", texFace);
            cs.SetBuffer(kBlur, "_Accum", accum);
            cs.SetTexture(kBlur, "_Out", LightTex);
        }

        private static PrimGpu PackPrim(float[] c, float focal, float[] h, bool shell, float[] ax, float shape, float[] ay, float[] alb, float mat)
        {
            return new PrimGpu
            {
                c = new Vector4(c[0], c[1], c[2], focal),
                h = new Vector4(h[0], h[1], h[2], shell ? 1f : 0f),
                ax = new Vector4(ax[0], ax[1], ax[2], shape),
                ay = new Vector4(ay[0], ay[1], ay[2], 0f),
                alb = new Vector4(alb[0], alb[1], alb[2], mat),
            };
        }

        /// <summary>
        /// Свет на этот кадр: фотоны → накопление → размытие. repeats повторяет всю работу (нагрузка mult).
        /// В Unity-сцене ничего не движется, поэтому при settle карта сходится через SettleFrames кадров и дальше
        /// не считается; settle = false считает её каждый кадр, как веб при ходьбе героя.
        /// </summary>
        public void Run(int repeats)
        {
            if (settle && !first && still < SettleFrames) still++;
            if (Settled) return;
            for (int rep = 0; rep < repeats; rep++)
            {
                for (int li = 0; li < lights.Length; li++)
                {
                    LightData l = lights[li];
                    int n = li == 0 ? Photons : Photons >> 1;
                    if (n <= 0) continue;
                    float pp = l.power / n * K;
                    cs.SetVector("_LightPos", new Vector4(l.pos[0], l.pos[1], l.pos[2], 0f));
                    cs.SetVector("_LightPower", new Vector4(l.color[0] * pp, l.color[1] * pp, l.color[2] * pp, 0f));
                    cs.SetInt("_Photons", n);
                    cs.SetInt("_Seed", unchecked(frame * 7919 + 13 + li * 104729));
                    cs.Dispatch(kTrace, (n + 63) / 64, 1, 1);
                }
                cs.SetFloat("_Alpha", first ? 1f : settle ? AccumAlpha(still) : MovingAlpha);
                first = false;
                cs.Dispatch(kResolve, (texels + 63) / 64, 1, 1);
                cs.Dispatch(kBlur, (AtlasW + 7) / 8, (AtlasH + 7) / 8, 1);
                frame++;
            }
        }

        /// <summary>
        /// Подвижный примитив (герой, рукоять, пламя) переехал: координаты стенда (правая система, как у веба).
        /// Свет начинает сходиться заново.
        /// </summary>
        public void MoveDynamic(int index, Vector3 c, Vector3 ax, Vector3 ay)
        {
            int i = staticCount + index;
            if (packed == null || i >= packed.Length) return;
            PrimGpu p = packed[i];
            p.c = new Vector4(c.x, c.y, c.z, p.c.w);
            p.ax = new Vector4(ax.x, ax.y, ax.z, p.ax.w);
            p.ay = new Vector4(ay.x, ay.y, ay.z, p.ay.w);
            packed[i] = p;
            prims.SetData(packed, i, i, 1);
            still = 0;
        }

        /// <summary>источник переехал (координаты стенда): свет начинает сходиться заново</summary>
        public void MoveLight(int index, Vector3 pos)
        {
            if (index >= lights.Length) return;
            lights[index].pos = new[] { pos.x, pos.y, pos.z };
            still = 0;
        }

        public void Dispose()
        {
            prims?.Release();
            faces?.Release();
            texFace?.Release();
            acc?.Release();
            accum?.Release();
            if (LightTex != null) LightTex.Release();
        }
    }
}
