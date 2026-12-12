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
        public const int AverageFrames = 30;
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
        /// <summary>карта света сошлась, трассировка стоит: подвижный свет стоит и статичный заморожен</summary>
        public bool Settled => settle && still >= SettleFrames && !StaticActive;

        /// <summary>
        /// Статичный свет (источники, которые ни разу не двигались: кристалл) копится отдельно, только по статике,
        /// StaticFrames кадров подряд, потом размывается последний раз и замораживается: дальше фотоны гоняются
        /// только от подвижных. Герой статичный свет не заслоняет — его вклад в отражённый свет мал.
        /// </summary>
        public const int StaticFrames = 60;
        /// <summary>предел истории подвижного света при ходьбе, кадров; стоя — HMaxStill. Сброс по плиткам (TileResolve)</summary>
        public const int DynHMax = 32;
        public const int HMaxStill = 256;
        /// <summary>
        /// Во сколько раз больше фотонов, пока свет сходится: статичный копится вчетверо гуще (и вчетверо короче),
        /// подвижный — когда герой остановился. При ходьбе — обычная порция: там бюджет кадра уже занят.
        /// </summary>
        public const int StaticBoost = 4;
        public const int ConvergeBoost = 3;
        private int traceBoost = 1;
        /// <summary>во сколько раз гуще трассировать подвижный свет, пока герой стоит и свет сходится</summary>
        public int Converge { get; set; } = ConvergeBoost;
        /// <summary>
        /// пока статичный свет копится, статичный и подвижный свет трассируются через кадр, а не в одном кадре:
        /// иначе зажигание кристалла и сброс складывали обе трассировки с усилением — кадр до 40 мс
        /// </summary>
        public bool SplitStatic { get; set; }
        private bool staticTurn;
        /// <summary>на старте статичный свет копится гуще (кадр ещё не важен), при перезапуске в игре — мягче</summary>
        private int staticBoostNow = StaticBoost;
        private bool StaticActive => settle && staticLights > 0 && staticH < StaticFrames;

        private readonly ComputeShader cs;
        private readonly int kTrace, kTileResolve, kResolve, kBlur;
        /// <summary>фотонов на оценку без заметного шума: по нему растёт радиус усреднения (Photons.compute, Blur)</summary>
        public const float TargetCount = 24f;
        /// <summary>адаптивный шумодав; false — прежнее фиксированное размытие (для сравнения на телефоне)</summary>
        public bool Denoise = true;
        private readonly bool settle;
        private readonly int blur;
        private readonly LightData[] lights;
        private int[] faceRect;
        private ComputeBuffer prims, faces, texFace, acc, accumS, accumD, momS, momD, tiles, tileMom, staticOut;
        /// <summary>пирамида накопления (уровни 1–4) и сила сброса по плиткам: Photons.compute, Resolve и Blur</summary>
        private RenderTexture[] pyramid;
        private RenderTexture tileR;
        /// <summary>источник двигался хоть раз (MoveLight): его свет подвижный</summary>
        private readonly bool[] moving;
        private int staticLights;
        private int staticH;
        private bool resetStatic = true, resetDyn = true;
        private int tilesW, tilesH, tileCount;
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
            // без settle (стенд замеров) весь свет считается подвижным, как раньше
            moving = Enumerable.Repeat(!settle, lights.Length).ToArray();
            staticLights = moving.Count(m => !m);
            kTrace = cs.FindKernel("Trace");
            kTileResolve = cs.FindKernel("TileResolve");
            kResolve = cs.FindKernel("Resolve");
            kBlur = cs.FindKernel("Blur");
            Pack(data, density);
            Upload(data);
        }

        /// <summary>выравнивание граней в атласе, текселей: блок верхнего уровня пирамиды</summary>
        private const int Align = 16;
        /// <summary>статичный свет размывается раз в столько запусков (и в последний): он копится, а не движется</summary>
        private const int StaticFilterEvery = 16;

        /// <summary>оси развёртки грани с нормалью вдоль оси k: как в атласе света у веба</summary>
        public static int UAxis(int k) { return k == 0 ? 2 : 0; }

        public static int VAxis(int k) { return k == 1 ? 2 : 1; }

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
                // кратно 16: блок любого уровня пирамиды целиком внутри грани (полочная упаковка сама выровняет углы)
                fw[f] = Mathf.Min(512, Align * Mathf.Max(1, Mathf.CeilToInt(du * density / Align)));
                fh[f] = Mathf.Min(512, Align * Mathf.Max(1, Mathf.CeilToInt(dv * density / Align)));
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
            // на тексель: энергия rgb и число фотонов за кадр
            acc = new ComputeBuffer(texels * 4, sizeof(uint));
            acc.SetData(new uint[texels * 4]);
            var zero4 = new Vector4[texels];
            var zero2 = new Vector2[texels];
            accumS = new ComputeBuffer(texels, sizeof(float) * 4);
            accumS.SetData(zero4);
            accumD = new ComputeBuffer(texels, sizeof(float) * 4);
            accumD.SetData(zero4);
            staticOut = new ComputeBuffer(texels, sizeof(float) * 4);
            staticOut.SetData(zero4);
            momS = new ComputeBuffer(texels, sizeof(float) * 2);
            momS.SetData(zero2);
            momD = new ComputeBuffer(texels, sizeof(float) * 2);
            momD.SetData(zero2);
            tilesW = w / 8;
            tilesH = h / 8;
            tileCount = tilesW * tilesH;
            tiles = new ComputeBuffer(tileCount, sizeof(uint));
            tiles.SetData(new uint[tileCount]);
            tileMom = new ComputeBuffer(tileCount, sizeof(float) * 4);
            tileMom.SetData(new Vector4[tileCount]);
            tileR = NewRw("PhotonTileReset", tilesW, tilesH, RenderTextureFormat.RHalf);
            pyramid = new RenderTexture[4];
            for (int k = 0; k < 4; k++) pyramid[k] = NewRw("PhotonPyramid" + (k + 1), w >> (k + 1), h >> (k + 1), RenderTextureFormat.ARGBHalf);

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

        private static RenderTexture NewRw(string name, int w, int h, RenderTextureFormat format)
        {
            var rt = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
            };
            rt.Create();
            return rt;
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
            cs.SetBuffer(kTrace, "_Tiles", tiles);
            cs.SetInt("_TilesW", tilesW);
            cs.SetInt("_TilesH", tilesH);
            cs.SetInt("_TileCount", tileCount);
            cs.SetTexture(kTileResolve, "_TileRW", tileR);
            cs.SetTexture(kResolve, "_TileR", tileR);
            for (int k = 0; k < 4; k++)
            {
                cs.SetTexture(kResolve, "_W" + (k + 1), pyramid[k]);
                cs.SetTexture(kBlur, "_L" + (k + 1), pyramid[k]);
            }
            cs.SetBuffer(kTileResolve, "_Tiles", tiles);
            cs.SetBuffer(kTileResolve, "_TileMom", tileMom);
            cs.SetBuffer(kResolve, "_Faces", faces);
            cs.SetBuffer(kResolve, "_TexFace", texFace);
            cs.SetBuffer(kResolve, "_Acc", acc);
            cs.SetBuffer(kResolve, "_TileMom", tileMom);
            cs.SetBuffer(kBlur, "_TexFace", texFace);
            cs.SetBuffer(kBlur, "_Faces", faces);
            cs.SetBuffer(kBlur, "_StaticOut", staticOut);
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
        /// Статичный и подвижный свет копятся раздельно: статичный до StaticFrames кадров и замораживается,
        /// подвижный — с историей до DynHMax кадров (стоя HMaxStill) и сбросом там, где свет изменился. При settle
        /// трассировка встаёт, когда герой стоит SettleFrames кадров и статичный свет заморожен; settle = false
        /// считает весь свет подвижным с историей в 5 кадров, как веб при ходьбе героя.
        /// </summary>
        public void Run(int repeats)
        {
            // хвост раздельного кадра (RunHalf): фотоны уже в acc — сначала разобрать их
            if (pending) FinishPhase();
            if (!BeginFrame()) return;
            for (int rep = 0; rep < repeats; rep++)
            {
                TracePhase();
                FinishPhase();
            }
        }

        /// <summary>
        /// Тот же кадр света, разложенный на два кадра игры: в первом трассировка, во втором накопление и
        /// размытие. При ходьбе свет и так считается через кадр, но целиком: кадр с фотонами вылезал за vsync
        /// (19 мс, 40 fps), соседний пустовал. Так нагрузка ровная.
        /// </summary>
        public void RunHalf(bool traceFrame)
        {
            if (!traceFrame)
            {
                if (pending) FinishPhase();
                return;
            }
            if (pending) FinishPhase();
            if (!BeginFrame()) return;
            TracePhase();
        }

        private bool pending, phaseDyn, phaseStaticFiltered, phaseTiles;
        private float phaseHMax;

        private bool BeginFrame()
        {
            if (settle && !first && still < SettleFrames) still++;
            return !Settled;
        }

        /// <summary>фотоны в acc (статичный свет копится сразу: acc общий, его надо освободить до подвижного)</summary>
        private void TracePhase()
        {
            cs.SetFloat("_TargetCount", Denoise ? TargetCount : 0f);
            phaseDyn = !settle || still < SettleFrames || first;
            phaseStaticFiltered = false;
            bool doStatic = StaticActive;
            if (SplitStatic && doStatic && phaseDyn && !first)
            {
                staticTurn = !staticTurn;
                doStatic = staticTurn;
                phaseDyn = !staticTurn;
            }
            if (doStatic)
            {
                traceBoost = settle ? staticBoostNow : 1;
                TraceLights(false);
                Accumulate(accumS, momS, resetStatic, false, StaticFrames, false);
                resetStatic = false;
                staticH++;
                if (staticH % StaticFilterEvery == 1 || staticH >= StaticFrames)
                {
                    Filter(accumS, 0);
                    phaseStaticFiltered = true;
                }
            }
            if (phaseDyn)
            {
                phaseTiles = Denoise && settle;
                // стоя история длинная всегда; при ходьбе без сброса по плиткам — прежние 5 кадров (α = 0,2)
                phaseHMax = !settle ? 1f / MovingAlpha : still > FlushFrames ? HMaxStill : phaseTiles ? DynHMax : 1f / MovingAlpha;
                // герой стоит (still растёт только без движения), свет догоняет — фотонов гуще
                traceBoost = settle && still > 2 ? Converge : 1;
                TraceLights(true);
            }
            traceBoost = 1;
            pending = true;
        }

        /// <summary>накопление подвижного света, пирамида и размытие в текстуру</summary>
        private void FinishPhase()
        {
            pending = false;
            cs.SetFloat("_TargetCount", Denoise ? TargetCount : 0f);
            if (phaseDyn)
            {
                if (phaseTiles)
                {
                    cs.SetInt("_Reset", resetDyn ? 1 : 0);
                    cs.SetFloat("_HMax", phaseHMax);
                    cs.Dispatch(kTileResolve, (tileCount + 63) / 64, 1, 1);
                }
                Accumulate(accumD, momD, resetDyn, phaseTiles, phaseHMax, false);
                resetDyn = false;
            }
            else if (phaseStaticFiltered)
            {
                // пирамиду занимал статичный свет: собрать заново из готового подвижного накопления
                Accumulate(accumD, momD, false, false, 1f, true);
            }
            if (phaseDyn || phaseStaticFiltered) Filter(accumD, 1);
            first = false;
            frame++;
        }

        /// <summary>фотоны подвижных (dynamic) или статичных источников в acc</summary>
        private void TraceLights(bool dynamic)
        {
            cs.SetInt("_TraceCount", dynamic ? packed.Length : staticCount);
            // плитки считают только подвижный свет и только когда их потом разберёт TileResolve
            cs.SetInt("_UseTiles", dynamic && Denoise && settle ? 1 : 0);
            for (int li = 0; li < lights.Length; li++)
            {
                if (moving[li] != dynamic) continue;
                LightData l = lights[li];
                if (l.power <= 0f) continue;
                int n = (li == 0 ? Photons : Photons >> 1) * traceBoost;
                if (n <= 0) continue;
                float pp = l.power / n * K;
                cs.SetVector("_LightPos", new Vector4(l.pos[0], l.pos[1], l.pos[2], 0f));
                cs.SetVector("_LightPower", new Vector4(l.color[0] * pp, l.color[1] * pp, l.color[2] * pp, 0f));
                cs.SetInt("_Photons", n);
                cs.SetInt("_Seed", unchecked(frame * 7919 + 13 + li * 104729 + (dynamic ? 0 : 52361)));
                cs.Dispatch(kTrace, (n + 63) / 64, 1, 1);
            }
        }

        /// <summary>acc → накопление одного класса света</summary>
        private void Accumulate(ComputeBuffer accum, ComputeBuffer mom, bool reset, bool useTiles, float hMax, bool pyramidOnly)
        {
            cs.SetInt("_PyrOnly", pyramidOnly ? 1 : 0);
            cs.SetBuffer(kResolve, "_Accum", accum);
            cs.SetBuffer(kResolve, "_Mom", mom);
            cs.SetInt("_Reset", reset ? 1 : 0);
            cs.SetInt("_UseTiles", useTiles ? 1 : 0);
            cs.SetFloat("_HMax", hMax);
            // группа на блок 16×16 текселей: накопление и сразу пирамида
            cs.Dispatch(kResolve, AtlasW / Align, AtlasH / Align, 1);
        }

        /// <summary>адаптивное размытие: mode 0 — статичный свет в staticOut, 1 — подвижный + статичный в LightTex</summary>
        private void Filter(ComputeBuffer accum, int mode)
        {
            cs.SetBuffer(kBlur, "_Accum", accum);
            cs.SetInt("_BlurMode", mode);
            cs.Dispatch(kBlur, (AtlasW + 7) / 8, (AtlasH + 7) / 8, 1);
        }

        /// <summary>статика или статичные источники изменились (дверь, кристалл зажёгся): копить статичный свет заново</summary>
        public void InvalidateStatic()
        {
            InvalidateStatic(2);
        }

        /// <param name="boost">во сколько раз гуще копить статичный свет: в игре кадр важнее скорости</param>
        public void InvalidateStatic(int boost)
        {
            staticBoostNow = Mathf.Max(1, boost);
            staticH = 0;
            resetStatic = true;
            if (staticLights == 0) staticOut.SetData(new Vector4[texels]);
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

        /// <summary>
        /// Мощность источника изменилась (кристалл зажёгся): свет считается заново. Статичный источник остаётся
        /// статичным — копится заново и замораживается.
        /// </summary>
        public void SetLightPower(int index, float power)
        {
            if (index >= lights.Length || Mathf.Approximately(lights[index].power, power)) return;
            lights[index].power = power;
            still = 0;
            // историю подвижного света не сбрасываем: сброс разом по всему атласу растит радиус шумодава до
            // предела у каждого текселя — кадр до 37 мс; где свет и правда изменился, сбросят плитки
            if (!moving[index]) InvalidateStatic();
        }

        /// <summary>материал статичного примитива для фотонов (0 матовый, 1 светится — фотоны сквозь него, 4 кристалл)</summary>
        public void SetStaticMat(int prim, int mat)
        {
            if (packed == null || prim < 0 || prim >= staticCount) return;
            PrimGpu p = packed[prim];
            if (Mathf.Approximately(p.alb.w, mat)) return;
            p.alb.w = mat;
            packed[prim] = p;
            prims.SetData(packed, prim, prim, 1);
            still = 0;
            InvalidateStatic();
        }

        /// <summary>источник переехал (координаты стенда): свет начинает сходиться заново</summary>
        public void MoveLight(int index, Vector3 pos)
        {
            if (index >= lights.Length) return;
            lights[index].pos = new[] { pos.x, pos.y, pos.z };
            still = 0;
            if (!moving[index])
            {
                // источник впервые сдвинулся: его фотоны уже лежат в статичном накоплении — копить заново без него
                moving[index] = true;
                staticLights--;
                resetDyn = true;
                InvalidateStatic();
            }
        }

        public void Dispose()
        {
            prims?.Release();
            faces?.Release();
            texFace?.Release();
            acc?.Release();
            accumS?.Release();
            accumD?.Release();
            momS?.Release();
            momD?.Release();
            tiles?.Release();
            tileMom?.Release();
            staticOut?.Release();
            if (tileR != null) tileR.Release();
            if (pyramid != null) foreach (RenderTexture rt in pyramid) rt.Release();
            if (LightTex != null) LightTex.Release();
        }
    }
}
