using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Зал из веб-стенда (room=hall) в Unity: колоннада, бассейн-зеркало, щель верхнего света над дальним концом.
    /// Сцена собирается кодом из Resources/Spike/hall.json (web: npm run export:unity -- hall).
    ///
    /// Что перенесено из веба:
    ///  - режиссёрская камера зоны и план сверху (HallCamera, Cinemachine);
    ///  - плоское отражение в воде с косой ближней плоскостью (PlanarReflection, шейдер BeamBeat/Water);
    ///  - бетон с крупным тоном и процедурным рельефом (шейдер BeamBeat/Concrete);
    ///  - свет фотонами (SpikePhotons) от факела и кристалла, факел ходит вместе с героем;
    ///  - торец, залитый светом щели, как светящаяся плоскость: в URP нет площадных источников в реальном времени,
    ///    поэтому это точечный источник без теней в нескольких метрах перед стеной.
    ///
    /// Управление только с экрана (на телефоне без adb параметров запуска нет): левая половина — джойстик,
    /// справа кнопки. На настольной сборке — WASD или стрелки и мышь.
    /// Статистика раз в 5 секунд уходит в журнал строкой «BEAMBEAT HALL {json}».
    /// </summary>
    public sealed class HallScene : MonoBehaviour
    {
        private const float Speed = 1.6f;
        /// <summary>
        /// текселей атласа света на метр: вдвое плотнее «Среднего» у веба. При 8 пятна света в зале 30 м
        /// получались ватными. Фотонов столько же, сколько у «Среднего»: в покое карта всё равно копит их 75 кадров,
        /// а при ходьбе 131072 фотона каждый кадр стоили 60 fps (3cd1ea6: GPU 17–18 мс, 51–57 fps)
        /// </summary>
        private const int PhotonDensity = 16;
        private const int PhotonCount = 65536;
        /// <summary>встроенный слой Water: вода не видит саму себя в отражении</summary>
        private const int WaterLayer = 4;
        /// <summary>встроенный слой TransparentFX: пыль и столб света, их нет в отражении</summary>
        private const int FxLayer = 1;
        private const float StatPeriod = 2f;
        private static readonly int TorchPosId = Shader.PropertyToID("_BB_TorchPos");
        private static readonly int TorchColorId = Shader.PropertyToID("_BB_TorchColor");
        private static readonly int SkySlitId = Shader.PropertyToID("_BB_SkySlit");
        private static readonly int SkyDirId = Shader.PropertyToID("_BB_SkyDir");
        private static readonly int SkyColorId = Shader.PropertyToID("_BB_SkyColor");
        private static readonly float[] HeroFracs = { 6f, 7f, 8f };
        private static readonly float[] CamHeights = { 1.6f, 2.2f, 3.0f };
        /// <summary>доля родного разрешения; ниже 1 кадр растягивает FSR 1.0 с повышением резкости</summary>
        private static readonly float[] Scales = { 0.7f, 0.85f, 1f };

        private readonly List<Renderer> ceiling = new List<Renderer>();
        /// <summary>бетонные материалы коробок и их класс: кнопка «Рельеф» ставит силу по умолчанию класса или 0</summary>
        private readonly List<KeyValuePair<Material, string>> concrete = new List<KeyValuePair<Material, string>>();
        /// <summary>колонны для замера цены камня: рендер, материал камня, материал монолита</summary>
        private readonly List<(MeshRenderer r, Material stone, Material mono)> columns = new List<(MeshRenderer, Material, Material)>();
        /// <summary>0 — полированный камень, 1 — монолит, 2 — камень с гладкостью 0,3 (кнопка «Колонны»)</summary>
        private int columnMode;
        private float stoneSmoothness;
        private static readonly string[] ColumnModes = { "камень", "монолит", "матовый" };
        private readonly FrameTiming[] timings = new FrameTiming[1];

        private SpikeData data;
        private SpikePhotons photons;
        private Camera mainCamera;
        private HallCamera cams;
        private PlanarReflection reflection;
        /// <summary>пыль у факела (едет за героем) и в столбе под щелью потолка</summary>
        private HallDust dust;
        private HallDust shaftDust;
        private Renderer shaft;
        private ReflectionProbe probe;
        private bool probeAfterSettle;
        /// <summary>проба отражений: 0 — 128², 1 — 64², 2 — выключена (кнопка «Проба», замер цены глянца)</summary>
        private int probeMode;
        /// <summary>фотоны на паузе (кнопка «Фотоны»): замер, сколько стоит их пересчёт в данной точке</summary>
        private bool photonsPaused;
        private static readonly string[] ProbeModes = { "128", "64", "нет" };
        private bool dustOn = true;
        private Transform hero;
        private Transform flame;
        private CharacterController body;
        private HeroRig rig;
        /// <summary>куда герой хочет смотреть (стик); сам поворачивается к этому плавно</summary>
        private float yawGoal;
        private Vector3 lastPos;
        private Light torch;
        // головоломка зала: факел → линза → зеркало → кристалл (HallPuzzle), картинка луча и кристалла
        private HallPuzzle puzzle;
        private HallBeam beam;
        private Material crystalMat, crystalCore;
        private Light crystalLight;
        private float crystalLightBase, crystalPower;
        private int crystalPrim = -1;
        private bool crystalShownLit;
        private Vector3 torchWebPos;
        /// <summary>куда светит фонарь (координаты стенда): поворот героя плюс поворот руки</summary>
        private Vector3 torchWebDir = Vector3.forward;
        private static readonly Color CrystalGlow = new Color(0.35f, 0.8f, 1f);
        private float torchBase;
        private SkylightData skySlit;
        private Vector3 torchOffset = new Vector3(-0.25f, 1.38f, 0.34f);
        /// <summary>поворот героя как у веба: смотрит в (sin yaw, 0, cos yaw) в системе стенда</summary>
        private float yaw;
        private bool moved = true;
        /// <summary>герой шёл в этом кадре: свет тогда считается через кадр</summary>
        private bool walking;
        private int walkFrames;
        private int frameIndex;

        private int heroFrac = 1;
        private int camHeight = 1;
        private int scale = 1;
        /// <summary>рельеф бетона: 0 запечённый, 1 процедурный, 2 нет</summary>
        private bool reliefOn = true;
        private float ceilingAt = -1f;
        private bool ceilingShown = true;

        private int stickFinger = -1;
        // поворот фонаря пальцем справа: смещение от взгляда героя, герой не поворачивается и не идёт;
        // палец снят — смещение плавно возвращается к нулю (решение автора)
        private const float AimMax = 60f * Mathf.Deg2Rad;
        /// <summary>доля ширины экрана, которую палец проходит на полный поворот AimMax</summary>
        private const float AimSwipe = 0.25f;
        private int aimFinger = -1;
        private bool aimMouse;
        private float aimOriginX;
        private float aimGoal;
        private float aim;
        private bool stickMouse;
        private Vector2 stickOrigin;
        private Vector2 stickNow;
        private Texture2D disc;

        private float statT;
        private int frames;
        private double gpuSum;
        private int gpuSamples;
        private string stat = "";
        private GUIStyle label;
        private GUIStyle button;

        private void Awake()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            ApplyScale();
            QualitySettings.vSyncCount = 0;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            TextAsset json = Resources.Load<TextAsset>("Spike/hall");
            if (json == null)
            {
                Debug.LogError("BEAMBEAT ERROR нет Resources/Spike/hall.json");
                stat = "Нет hall.json";
                return;
            }
            data = JsonUtility.FromJson<SpikeData>(json.text);
            Build();
        }

        /// <summary>
        /// Разрешение кадра. При 70 % без апскейлера картинка мылилась: растяжение билинейное. FSR 1.0 (EASU + RCAS)
        /// держит края и добавляет резкость, стоит доли миллисекунды.
        /// </summary>
        private void ApplyScale()
        {
            UniversalRenderPipelineAsset urp = UniversalRenderPipeline.asset;
            if (urp == null) return;
            urp.renderScale = Scales[scale];
            urp.upscalingFilter = UpscalingFilterSelection.FSR;
            urp.fsrOverrideSharpness = true;
            urp.fsrSharpness = 0.9f;
        }

        private static Material Mat(string name)
        {
            Material m = Resources.Load<Material>("Spike/" + name);
            if (m == null) Debug.LogError("BEAMBEAT ERROR нет материала Resources/Spike/" + name);
            return m;
        }

        private static Color C(float[] v, float a = 1f)
        {
            return new Color(v[0], v[1], v[2], a);
        }

        /// <summary>цвет стенда линейный, а Unity считает цвет материала и источника sRGB: .gamma возвращает тот же линейный</summary>
        private static Color Linear(Color c)
        {
            return c.gamma;
        }

        // ---- сцена ----

        private void Build()
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.black;
            // в закрытом зале неба нет: штатное отражение неба давало гладкому (лужи, мокрое) бело-голубую заливку.
            // Отражения — только планарное воды (и луж через _BB_PlanarRefl)
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = null;
            RenderSettings.reflectionIntensity = 0f;

            var camGo = new GameObject("Camera") { tag = "MainCamera" };
            mainCamera = camGo.AddComponent<Camera>();
            mainCamera.clearFlags = CameraClearFlags.SolidColor;
            mainCamera.backgroundColor = Color.black;
            mainCamera.allowHDR = true;
            mainCamera.depth = 0;
            UniversalAdditionalCameraData camData = mainCamera.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            camData.renderShadows = true;

            ComputeShader cs = Resources.Load<ComputeShader>("Spike/Photons");
            if (cs != null && SystemInfo.supportsComputeShaders)
            {
                photons = new SpikePhotons(cs, data, PhotonDensity, PhotonCount, 1, 1, true);
                photons.SplitStatic = true;
                photons.Converge = 2;
            }
            else
            {
                Debug.LogError("BEAMBEAT ERROR фотонов нет (нет Photons.compute или compute-шейдеров): ровная подсветка вместо них");
                RenderSettings.ambientLight = new Color(0.02f, 0.02f, 0.022f);
            }

            // без щели и факела пыль и вода не светятся: глобальные значения по умолчанию
            Shader.SetGlobalVector(SkyDirId, new Vector4(0f, -1f, 0f, -100f));
            Shader.SetGlobalVector(SkyColorId, Vector4.zero);
            Shader.SetGlobalVector(TorchColorId, Vector4.zero);

            puzzle = new HallPuzzle(data);
            BuildPrims();
            BuildLights();
            BuildPuzzle();
            BuildHero();
            Material water = BuildWater();
            BuildDust();
            BuildPost();
            BuildProbe();

            // зал по оси x = 0, от дальнего конца до ближней стены; в плане видно весь зал без тамбура
            // пилоны стоят на x = ±3,6 (полуширина 0,6): камера держится в центральном нефе, |x| ≤ 2,4
            cams = new HallCamera(mainCamera, 0f, new Vector3(0f, 0f, 0f), 32f, 13.5f, 2.4f);
            if (water != null)
            {
                reflection = gameObject.AddComponent<PlanarReflection>();
                // пыль и столб в отражение не идут: это вторая отрисовка ~100 тыс. вершин за кадр
                reflection.Init(mainCamera, data.pool.level, 0.5f, ~((1 << WaterLayer) | (1 << FxLayer)), water);
            }

            if (data.start != null) Place(data.start.x, data.start.z, data.start.yaw);
            cams.Update(hero.position, true);
            disc = MakeDisc(96);
        }

        private void BuildPrims()
        {
            Material lit = Mat("Lit");
            Material litPhoton = Mat("LitPhoton");
            Material emissive = Mat("Emissive");
            Material glass = Mat("Transparent");

            for (int pi = 0; pi < data.prims.Length; pi++)
            {
                PrimData p = data.prims[pi];
                string name = string.IsNullOrEmpty(p.name) ? "box" : p.name;
                bool blocks = p.obstacle || name.StartsWith("wall");
                if (p.hidden)
                {
                    // невидимая ближняя стена держит героя: только коллайдер
                    if (blocks) Blocker(name, p);
                    continue;
                }

                if (name == "crystal" && puzzle != null && puzzle.Valid)
                {
                    BuildCrystal(pi, p);
                    continue;
                }

                bool sky = p.surface == 3;
                bool isEmissive = sky || p.mat == 1 || (p.mat == 4 && data.lit);
                bool isGlass = p.mat == 3;
                bool isConcrete = !isEmissive && !isGlass && p.mat == 0 && (p.surface == 5 || p.surface == 6);
                string cls = isConcrete ? ClassOf(p, name) : null;
                Weathering weather = isConcrete ? WeatherOf(cls) : default;
                bool atlas = photons != null && !isEmissive && !isGlass;
                Material src = isEmissive ? emissive : isGlass ? glass : cls != null ? SurfaceMaterials.Load(cls) : atlas ? litPhoton : lit;
                if (src == null) continue;

                GameObject go = atlas ? SpikeMesh.AtlasBox(name, pi, p, src, photons) : SpikeMesh.Box(name, p, src);
                MeshRenderer r = go.GetComponent<MeshRenderer>();
                Material m = r.material;
                // у классов материала цвет свой, у остального — из данных
                if (cls == null) m.SetColor("_BaseColor", Linear(C(p.alb, isGlass ? 0.25f : 1f)));
                if (atlas)
                {
                    m.SetTexture("_EmissionMap", photons.LightTex);
                    m.SetColor("_EmissionColor", Color.white);
                    m.EnableKeyword("_EMISSION");
                }
                if (sky) m.SetColor("_EmissionColor", new Color(0.55f, 0.62f, 0.7f) * 1.6f);
                else if (p.mat == 4 && data.lit) m.SetColor("_EmissionColor", new Color(0.45f, 1.2f, 1.5f));
                else if (p.mat == 1) m.SetColor("_EmissionColor", Linear(C(p.alb)) * 3f);
                if (p.mat == 2)
                {
                    m.SetFloat("_Metallic", 1f);
                    m.SetFloat("_Smoothness", 0.95f);
                }
                if (cls != null && SurfaceMaterials.IsConcrete(cls))
                {
                    SurfaceMaterials.Apply(m, weather);
                    concrete.Add(new KeyValuePair<Material, string>(m, cls));
                }
                if (cls == SurfaceMaterials.PolishedStone && !p.shell && p.h[1] >= 3f)
                {
                    var mono = new Material(SurfaceMaterials.Load(SurfaceMaterials.Pylon));
                    if (atlas)
                    {
                        mono.SetTexture("_EmissionMap", photons.LightTex);
                        mono.SetColor("_EmissionColor", Color.white);
                        mono.EnableKeyword("_EMISSION");
                    }
                    SurfaceMaterials.Apply(mono, WeatherOf(SurfaceMaterials.Pylon));
                    columns.Add((r, m, mono));
                    stoneSmoothness = m.GetFloat("_Smoothness");
                }
                r.shadowCastingMode = !p.shell && !isEmissive ? ShadowCastingMode.On : ShadowCastingMode.Off;
                if (p.ceiling) ceiling.Add(r);
                if (blocks) go.AddComponent<BoxCollider>();
            }
        }

        /// <summary>
        /// Класс материала коробки зала по её роли: пол, стены и потолок опалубки, пилоны колоннады — монолит,
        /// пара колонн у кристалла, борта бассейна и постамент — полированный камень
        /// </summary>
        private static string ClassOf(PrimData p, string name)
        {
            if (p.surface == 5 || name == "floor") return SurfaceMaterials.Floor;
            if (p.shell) return SurfaceMaterials.Formwork;
            // решение пользователя: все колонны — полированный камень, как и постамент и борта бассейна
            return SurfaceMaterials.PolishedStone;
        }

        /// <summary>выветривание зала: вода посередине, поэтому у пилонов мокрый низ выше, на полу лужи</summary>
        private static Weathering WeatherOf(string cls)
        {
            switch (cls)
            {
                case SurfaceMaterials.Floor: return new Weathering(0f, 0f, 0.3f);
                case SurfaceMaterials.Formwork: return new Weathering(0.35f, 0.15f, 0f);
                case SurfaceMaterials.Pylon: return new Weathering(0.55f, 0.25f, 0f);
                default: return default;
            }
        }

        /// <summary>кристалл из синего стекла: светится по мере зарядки, зажжённый — источник света</summary>
        private void BuildCrystal(int pi, PrimData p)
        {
            Material src = SurfaceMaterials.Load(SurfaceMaterials.GlassBlue) ?? Mat("Transparent");
            GameObject go = SpikeMesh.Box("crystal", p, src);
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            crystalMat = r.material;
            crystalMat.EnableKeyword("_EMISSION");
            crystalMat.SetColor("_EmissionColor", Color.black);
            r.shadowCastingMode = ShadowCastingMode.Off;
            // светящаяся сердцевина: прозрачное стекло умножает свою эмиссию на альфу, и заряд на нём почти не виден
            var core = new PrimData
            {
                name = "crystal_core", c = p.c, ax = p.ax, ay = p.ay, az = p.az, alb = p.alb, mat = 1,
                h = new[] { p.h[0] * 0.55f, p.h[1] * 0.7f, p.h[2] * 0.55f },
            };
            GameObject coreGo = SpikeMesh.Box("crystal_core", core, Mat("Emissive"));
            MeshRenderer coreR = coreGo.GetComponent<MeshRenderer>();
            crystalCore = coreR.material;
            coreR.shadowCastingMode = ShadowCastingMode.Off;
            crystalPrim = pi;
            go.AddComponent<BoxCollider>();
        }

        /// <summary>головоломка с начала: кристалл не заряжен, его свет выключен (и у фотонов тоже)</summary>
        private void BuildPuzzle()
        {
            if (puzzle == null || !puzzle.Valid) return;
            Material beamSrc = Mat("Beam");
            if (beamSrc != null && data.lights.Length > 0) beam = new HallBeam(beamSrc, Linear(C(data.lights[0].color)) * 0.6f, FxLayer);
            ResetPuzzle();
        }

        private void ResetPuzzle()
        {
            if (puzzle == null || !puzzle.Valid) return;
            puzzle.Reset();
            crystalShownLit = true;
            ShowCrystal(false);
        }

        private void ShowCrystal(bool lit)
        {
            if (lit == crystalShownLit) return;
            crystalShownLit = lit;
            if (crystalLight != null) crystalLight.enabled = lit;
            // зажжённый кристалл светится: фотоны сквозь него (материал 1), его свет — статичный источник
            photons?.SetStaticMat(crystalPrim, lit ? 1 : 4);
            photons?.SetLightPower(1, lit ? crystalPower : 0f);
        }

        /// <summary>шаг головоломки и её картинка: луч, свечение кристалла по заряду</summary>
        private void StepPuzzle(float dt, float flicker)
        {
            if (puzzle == null || !puzzle.Valid) return;
            puzzle.Step(torchWebPos, torchWebDir, dt);
            // ось пульсирует, а пятно синеет, когда кристалл заряжается (луч сильнее нужного)
            float hit = puzzle.Lit ? 0.5f : Mathf.Clamp01((puzzle.FocusE / HallPuzzle.NeedE - 1f) * 2f);
            beam?.Show(puzzle.Segments, flicker, hit, Linear(CrystalGlow));
            ShowCrystal(puzzle.Lit);
            float glow = puzzle.Lit ? 4f : 0.05f + 2.5f * puzzle.Charge * puzzle.Charge;
            crystalMat?.SetColor("_EmissionColor", Linear(CrystalGlow) * (glow * 0.5f));
            crystalCore?.SetColor("_EmissionColor", Linear(CrystalGlow) * glow);
            if (crystalLight != null && puzzle.Lit) crystalLight.intensity = crystalLightBase;
        }

        private static void Blocker(string name, PrimData p)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(SpikeMesh.P(p.c), Quaternion.LookRotation(SpikeMesh.P(p.az), SpikeMesh.P(p.ay)));
            go.transform.localScale = new Vector3(p.h[0], p.h[1], p.h[2]) * 2f;
            go.AddComponent<BoxCollider>();
        }

        private void BuildLights()
        {
            for (int i = 0; i < data.lights.Length && i < 2; i++)
            {
                LightData l = data.lights[i];
                Light light = Point(i == 0 ? "Torch" : "CrystalLight", SpikeMesh.P(l.pos), Linear(C(l.color)),
                    l.power * SpikePhotons.IntensityPerWatt, i == 0 ? 20f : 16f, true);
                if (i == 0)
                {
                    torch = light;
                    torchBase = light.intensity;
                }
                else
                {
                    crystalLight = light;
                    crystalLightBase = light.intensity;
                    crystalPower = l.power;
                }
            }

            SkylightData s = data.skylight;
            if (s != null && s.dir != null && s.dir.Length == 3)
            {
                // щель потолка: прожектор в проёме, светит вниз и к торцу; освещённость под щелью как у веба
                var go = new GameObject("Skylight");
                go.transform.SetPositionAndRotation(
                    new Vector3((s.minX + s.maxX) * 0.5f, s.y + 0.3f, -(s.minZ + s.maxZ) * 0.5f),
                    Quaternion.LookRotation(SpikeMesh.P(s.dir)));
                Light spot = go.AddComponent<Light>();
                spot.type = LightType.Spot;
                float peak = Mathf.Max(s.color[0], Mathf.Max(s.color[1], s.color[2]));
                spot.color = Linear(new Color(s.color[0] / peak, s.color[1] / peak, s.color[2] / peak));
                spot.intensity = peak * s.y * s.y;
                spot.range = 40f;
                spot.spotAngle = 100f;
                spot.innerSpotAngle = 55f;
                spot.shadows = LightShadows.Soft;
                spot.shadowBias = 0.05f;
                spot.shadowNormalBias = 0.4f;

                // столб пыли под щелью: тот же прямоугольник и то же направление, цвет линейный
                Vector3 dir = SpikeMesh.P(s.dir).normalized;
                Shader.SetGlobalVector(SkySlitId, new Vector4(s.minX, s.maxX, -s.maxZ, -s.minZ));
                Shader.SetGlobalVector(SkyDirId, new Vector4(dir.x, dir.y, dir.z, s.y));
                Shader.SetGlobalVector(SkyColorId, new Vector4(s.color[0], s.color[1], s.color[2], 0f));
                skySlit = s;
            }

            if (data.accents == null) return;
            foreach (AccentData a in data.accents)
            {
                float peak = Mathf.Max(a.color[0], Mathf.Max(a.color[1], a.color[2]));
                var col = Linear(new Color(a.color[0] / peak, a.color[1] / peak, a.color[2] / peak));
                if (a.area > 0f)
                {
                    // светящаяся плоскость (нормаль +z стенда, то есть −z Unity): точка в 5 м перед стеной даёт тот же
                    // спад, что A/(πd²+A) у веба, на расстояниях от середины зала до входа
                    Vector3 pos = SpikeMesh.P(a.pos) + new Vector3(0f, 0f, -5f);
                    float e10 = a.area / (Mathf.PI * 225f + a.area);
                    Point("EndWallBounce", pos, col, peak * e10 * 100f, 45f, false);
                }
                else
                {
                    Point("Lamp", SpikeMesh.P(a.pos), col, peak * 1.5f, Mathf.Max(1f, a.radius), false);
                }
            }
        }

        private static Light Point(string name, Vector3 pos, Color color, float intensity, float range, bool shadows)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            Light light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            light.shadowBias = 0.05f;
            light.shadowNormalBias = 0.4f;
            light.shadowNearPlane = 0.05f;
            return light;
        }

        private void BuildHero()
        {
            if (data.torchOffset != null && data.torchOffset.Length == 3)
            {
                torchOffset = new Vector3(data.torchOffset[0], data.torchOffset[1], data.torchOffset[2]);
            }
            var root = new GameObject("Hero");
            hero = root.transform;
            body = root.AddComponent<CharacterController>();
            body.center = new Vector3(0f, 0.9f, 0f);
            body.height = 1.7f;
            body.radius = 0.25f;
            body.stepOffset = 0.05f;
            body.skinWidth = 0.02f;
            body.minMoveDistance = 0f;

            // герой на скелете Mixamo: манекен из примитивов Java-версии, клипы Mixamo через Humanoid
            // модель со скином (Resources/Hero, не в git), без неё — манекен из примитивов на скелете Mixamo
            rig = HeroRig.BuildFromModel(hero, HeroRig.HeroHeight, 0f, Mat("Lit")) ?? HeroRig.Build(hero, Mat("Lit"));

            GameObject f = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            f.name = "Flame";
            Destroy(f.GetComponent<Collider>());
            flame = f.transform;
            flame.localScale = new Vector3(0.12f, 0.18f, 0.12f);
            MeshRenderer fr = f.GetComponent<MeshRenderer>();
            fr.sharedMaterial = Mat("Emissive");
            fr.material.SetColor("_BaseColor", new Color(1f, 0.62f, 0.25f));
            fr.material.SetColor("_EmissionColor", new Color(1f, 0.62f, 0.25f) * 3f);
            fr.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// <summary>
        /// Пыль как у веба («Среднее»: 16384 частицы): объём 9×3,6×9 м за героем светится у факела, второй стоит
        /// в столбе под щелью от пола до потолка. Яркость подобрана по снимкам с телефона.
        /// </summary>
        private void BuildDust()
        {
            Material src = Mat("Dust");
            if (src == null) return;
            dust = HallDust.Create("DustTorch", src, 16384, 11, new Vector3(0f, 1.9f, 0f), new Vector3(9f, 3.6f, 9f), 0.5f, 0f);
            if (skySlit == null) return;
            // столб наклонён по направлению света: внизу сдвинут к торцу
            Vector3 dir = SpikeMesh.P(skySlit.dir).normalized;
            float h = skySlit.y - 0.2f;
            float shift = h / Mathf.Max(-dir.y, 0.05f);
            Vector3 top = new Vector3((skySlit.minX + skySlit.maxX) * 0.5f, skySlit.y, -(skySlit.minZ + skySlit.maxZ) * 0.5f);
            Vector3 bottom = top + dir * shift;
            Vector3 c = (top + bottom) * 0.5f;
            var size = new Vector3(skySlit.maxX - skySlit.minX + Mathf.Abs(bottom.x - top.x) + 0.8f, h,
                skySlit.maxZ - skySlit.minZ + Mathf.Abs(bottom.z - top.z) + 0.8f);
            shaftDust = HallDust.Create("DustShaft", src, 12288, 23, c, size, 0.5f, 0.8f);

            // сам столб: без него пылинки в луче выглядят случайными искрами
            float wallZ = top.z + 50f;
            foreach (PrimData p in data.prims)
            {
                if (p.name == "wall_back") wallZ = -p.c[2] - p.h[2] - 0.05f;
            }
            shaft = LightShaft.Create(Mat("Shaft"), new Vector4(skySlit.minX, skySlit.maxX, -skySlit.maxZ, -skySlit.minZ),
                skySlit.y, dir, 0.05f, wallZ, 0.06f);
            if (shaft != null) shaft.gameObject.layer = FxLayer;
        }

        /// <summary>
        /// Проба отражений зала: снимается скриптом, когда сцена построена и свет фотонов сошёлся. Без неё гладкому
        /// (полированный камень, лужи, мокрое) нечего отражать, кроме бликов: неба в зале нет
        /// </summary>
        private void BuildProbe()
        {
            var go = new GameObject("HallProbe");
            go.transform.position = new Vector3(0f, 3f, 0f);
            probe = go.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.AllFacesAtOnce;
            probe.size = new Vector3(12.5f, 16f, 32f);
            probe.center = new Vector3(0f, 4f, 0f);
            probe.resolution = 128;
            probe.hdr = true;
            probe.boxProjection = true;
            probe.clearFlags = ReflectionProbeClearFlags.SolidColor;
            probe.backgroundColor = Color.black;
            probe.cullingMask = ~((1 << WaterLayer) | (1 << FxLayer));
            probe.RenderProbe();
            probeAfterSettle = true;
        }

        private Material BuildWater()
        {
            PoolData pool = data.pool;
            Material water = Mat("Water");
            if (pool == null || water == null) return null;
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "Water";
            go.layer = WaterLayer;
            Destroy(go.GetComponent<Collider>());
            go.transform.position = new Vector3((pool.minX + pool.maxX) * 0.5f, pool.level, -(pool.minZ + pool.maxZ) * 0.5f);
            go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            go.transform.localScale = new Vector3(pool.maxX - pool.minX, pool.maxZ - pool.minZ, 1f);
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = water;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r.material;
        }

        private static void BuildPost()
        {
            var go = new GameObject("PostVolume");
            Volume volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            Bloom bloom = profile.Add<Bloom>(true);
            bloom.threshold.value = 1.0f;
            bloom.intensity.value = 0.6f;
            bloom.scatter.value = 0.7f;
            Tonemapping tone = profile.Add<Tonemapping>(true);
            tone.mode.value = TonemappingMode.Neutral;
            Vignette vignette = profile.Add<Vignette>(true);
            vignette.intensity.value = 0.25f;
            vignette.smoothness.value = 0.5f;
            volume.profile = profile;
        }

        // ---- герой ----

        /// <summary>поставить героя в точку стенда (x, z) с поворотом yaw</summary>
        private void Place(float x, float z, float yawRad)
        {
            body.enabled = false;
            hero.position = new Vector3(x, 0.02f, -z);
            body.enabled = true;
            yaw = yawGoal = yawRad;
            lastPos = hero.position;
            moved = true;
            SyncHero();
        }

        /// <summary>поворот, факел и подвижные примитивы фотонов за героем; правила те же, что Game.stepOnce у веба</summary>
        private void SyncHero()
        {
            float px = hero.position.x, pz = -hero.position.z;
            float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
            hero.rotation = Quaternion.LookRotation(SpikeMesh.Flip(new Vector3(s, 0f, c)), Vector3.up);
            // плечо поворачивается с героем, рука с фонарём — ещё на aim: фонарь идёт по дуге и светит вдоль руки
            float ca = Mathf.Cos(yaw + aim), sa = Mathf.Sin(yaw + aim);
            var torchWeb = new Vector3(px + c * torchOffset.x + sa * torchOffset.z, torchOffset.y, pz - s * torchOffset.x + ca * torchOffset.z);
            torchWebPos = torchWeb;
            torchWebDir = new Vector3(sa, 0f, ca);
            Vector3 torchUnity = SpikeMesh.Flip(torchWeb);
            if (torch != null) torch.transform.position = torchUnity;
            flame.position = torchUnity + new Vector3(0f, -0.02f, 0f);
            if (photons == null) return;
            var ax = new Vector3(c, 0f, -s);
            photons.MoveDynamic(0, new Vector3(px, 0.85f, pz), ax, Vector3.up);
            var axHand = new Vector3(ca, 0f, -sa);
            photons.MoveDynamic(1, torchWeb + new Vector3(0f, -0.3f, 0f), axHand, Vector3.up);
            photons.MoveDynamic(2, torchWeb + new Vector3(0f, -0.02f, 0f), axHand, Vector3.up);
            photons.MoveLight(0, torchWeb);
        }

        private Vector2 Stick()
        {
            float radius = Screen.height * 0.12f;
            Vector2 v = Vector2.zero;
            if (Input.touchSupported && Input.touchCount > 0 || stickFinger >= 0)
            {
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch t = Input.GetTouch(i);
                    if (t.phase == TouchPhase.Began && stickFinger < 0 && t.position.x < Screen.width * 0.5f)
                    {
                        stickFinger = t.fingerId;
                        stickOrigin = stickNow = t.position;
                    }
                    if (t.fingerId != stickFinger) continue;
                    if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) stickFinger = -1;
                    else stickNow = t.position;
                }
                if (Input.touchCount == 0) stickFinger = -1;
                if (stickFinger >= 0) v = (stickNow - stickOrigin) / radius;
            }
            else if (!Input.touchSupported)
            {
                if (Input.GetMouseButtonDown(0) && Input.mousePosition.x < Screen.width * 0.5f)
                {
                    stickMouse = true;
                    stickOrigin = Input.mousePosition;
                }
                if (!Input.GetMouseButton(0)) stickMouse = false;
                if (stickMouse)
                {
                    stickNow = Input.mousePosition;
                    v = (stickNow - stickOrigin) / radius;
                }
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) v.y += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) v.y -= 1f;
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) v.x += 1f;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) v.x -= 1f;
                if (Input.GetKeyDown(KeyCode.T)) TogglePlan();
            }
            // мёртвая зона и потолок: стик держит направление, скорость до полной
            float m = v.magnitude;
            if (m < 0.12f) return Vector2.zero;
            return m > 1f ? v / m : v;
        }

        /// <summary>
        /// поворот фонаря: палец на правой половине экрана (не на столбце кнопок) ведёт смещение руки влево-вправо,
        /// без хода и без поворота героя. Палец снят — смещение плавно уходит в ноль. На Mac — мышь справа или Q/E.
        /// </summary>
        private void Aim(float dt)
        {
            float full = Screen.width * AimSwipe;
            float buttonsX = Screen.width - Screen.height / 20f * 6f;
            bool held = false;
            if (Input.touchSupported && Input.touchCount > 0 || aimFinger >= 0)
            {
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch t = Input.GetTouch(i);
                    if (t.phase == TouchPhase.Began && aimFinger < 0 && t.fingerId != stickFinger
                        && t.position.x >= Screen.width * 0.5f && t.position.x < buttonsX)
                    {
                        aimFinger = t.fingerId;
                        aimOriginX = t.position.x;
                    }
                    if (t.fingerId != aimFinger) continue;
                    if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
                    {
                        aimFinger = -1;
                        continue;
                    }
                    held = true;
                    aimGoal = Mathf.Clamp((t.position.x - aimOriginX) / full, -1f, 1f) * AimMax;
                }
                if (Input.touchCount == 0) aimFinger = -1;
            }
            else if (!Input.touchSupported)
            {
                Vector3 m = Input.mousePosition;
                if (Input.GetMouseButtonDown(0) && m.x >= Screen.width * 0.5f && m.x < buttonsX)
                {
                    aimMouse = true;
                    aimOriginX = m.x;
                }
                if (!Input.GetMouseButton(0)) aimMouse = false;
                if (aimMouse)
                {
                    held = true;
                    aimGoal = Mathf.Clamp((m.x - aimOriginX) / full, -1f, 1f) * AimMax;
                }
                float keys = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                if (keys != 0f)
                {
                    held = true;
                    aimGoal = keys * AimMax * 0.5f;
                }
            }
            if (!held) aimGoal = 0f;
            // палец ведёт руку быстро (~50 мс), возврат к нулю мягче (~100 мс), чтобы луч не дёргался;
            // последние 0,3° — сразу в ноль, иначе хвост возврата тянется и пучок 8×8 ловит не тот луч
            float rate = held ? 20f : 10f;
            float next = aim + (aimGoal - aim) * (1f - Mathf.Exp(-rate * dt));
            if (!held && Mathf.Abs(next) < 0.3f * Mathf.Deg2Rad) next = 0f;
            if (next == aim) return;
            aim = next;
            moved = true;
        }

        private void Walk(Vector2 stick, float dt)
        {
            if (stick == Vector2.zero) return;
            // направление «вверх по стику» — куда смотрит камера по полу; в плане (камера смотрит вниз) — верх экрана
            Transform ct = mainCamera.transform;
            Vector3 f = ct.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.09f)
            {
                f = ct.up;
                f.y = 0f;
            }
            f.Normalize();
            var right = new Vector3(f.z, 0f, -f.x);
            Vector3 dir = right * stick.x + f * stick.y;
            body.Move(dir * (Speed * dt));
            Vector3 web = SpikeMesh.Flip(dir);
            yawGoal = Mathf.Atan2(web.x, web.z);
            // разворот не мгновенный: ~540°/с, как у персонажей от третьего лица
            yaw += Mathf.Clamp(Mathf.DeltaAngle(yaw * Mathf.Rad2Deg, yawGoal * Mathf.Rad2Deg) * Mathf.Deg2Rad, -9.4f * dt, 9.4f * dt);
            moved = true;
        }

        // ---- кадр ----

        private void Update()
        {
            if (data == null || cams == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);

            Walk(Stick(), dt);
            Aim(dt);
            Vector3 p = hero.position;
            float speed = dt > 0f ? new Vector2(p.x - lastPos.x, p.z - lastPos.z).magnitude / dt : 0f;
            lastPos = p;
            rig?.Tick(speed, dt);
            walking = moved;
            if (walking) walkFrames++;
            if (moved)
            {
                SyncHero();
                moved = false;
            }
            cams.Update(hero.position);

            if (ceilingAt >= 0f && Time.time >= ceilingAt)
            {
                // потолок в плане не рисуется, но тень от него остаётся: иначе щель перестала бы быть щелью
                ceilingAt = -1f;
                foreach (Renderer r in ceiling) r.shadowCastingMode = ceilingShown ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly;
            }

            float flicker = 0.92f + 0.05f * Mathf.Sin(Time.time * 11f) + 0.03f * Mathf.Sin(Time.time * 23.7f);
            if (torch != null) torch.intensity = torchBase * flicker;
            StepPuzzle(dt, flicker);
            // при ходьбе карта света пересчитывается через кадр: глаз этого не видит (накопление и так тянет
            // свет за факелом с запаздыванием), а GPU экономит половину цены фотонов
            SetLightGlobals();
            dust?.Follow(hero.position);
            if (probeAfterSettle && photons != null && photons.Settled)
            {
                // проба снималась до того, как свет фотонов сошёлся: переснять один раз
                probeAfterSettle = false;
                probe?.RenderProbe();
            }
            frameIndex++;
            if (photons != null && !photonsPaused)
            {
                // при ходьбе кадр света раскладывается на два кадра игры: трассировка, затем накопление и размытие
                // и стоя тоже: пока свет сходится, полный кадр света с усилением в один кадр игры не влезал
                // (зажигание кристалла, «На старт» — 32–41 мс); сошёлся — работы нет вовсе
                photons.RunHalf((frameIndex & 1) == 0);
            }
            Stats();
        }

        private void SetLightGlobals()
        {
            if (torch == null) return;
            Shader.SetGlobalVector(TorchPosId, torch.transform.position);
            Color c = torch.color.linear * torch.intensity;
            Shader.SetGlobalVector(TorchColorId, new Vector4(c.r, c.g, c.b, 0f));
        }

        private void TogglePlan()
        {
            bool on = !cams.Plan;
            cams.SetPlan(on);
            ceilingShown = !on;
            // потолок прячется на середине проезда крана
            ceilingAt = Time.time + 0.3f;
        }

        private void Stats()
        {
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].gpuFrameTime > 0.0)
            {
                gpuSum += timings[0].gpuFrameTime;
                gpuSamples++;
            }
            frames++;
            statT += Time.unscaledDeltaTime;
            if (statT < 1f) return;
            float fps = frames / statT;
            double gpu = gpuSamples > 0 ? gpuSum / gpuSamples : -1.0;
            float rs = UniversalRenderPipeline.asset != null ? UniversalRenderPipeline.asset.renderScale : 1f;
            stat = string.Format(CultureInfo.InvariantCulture, "{0:F0} fps · GPU {1} · {2}×{3}{4}", fps,
                gpu >= 0 ? gpu.ToString("F1", CultureInfo.InvariantCulture) + " мс" : "—",
                (int)(Screen.width * rs), (int)(Screen.height * rs),
                photons != null && !photons.Settled ? " · свет сходится" : "");
            if (Time.realtimeSinceStartup % StatPeriod < statT)
            {
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "BEAMBEAT HALL {{\"fps\":{0:F1},\"gpuMs\":{1:F2},\"plan\":{2},\"hero\":{3},\"camH\":{4},\"relief\":{5},\"refl\":{6},\"scale\":{7},\"lightSettled\":{8},\"walkFrames\":{9},\"dust\":{10},\"denoise\":{11},\"columns\":\"{12}\",\"probe\":\"{13}\",\"photons\":{14},\"heroX\":{15},\"heroZ\":{16}}}",
                    fps, gpu, cams.Plan ? "true" : "false", HeroFracs[heroFrac], CamHeights[camHeight],
                    reliefOn ? "true" : "false", reflection != null && reflection.On ? "true" : "false", Scales[scale],
                    photons != null && photons.Settled ? "true" : "false", walkFrames, dust != null && dustOn ? "true" : "false",
                    photons != null && photons.Denoise ? "true" : "false", ColumnModes[columnMode], ProbeModes[probeMode],
                    photonsPaused ? "false" : "true", hero.position.x.ToString("F1", CultureInfo.InvariantCulture),
                    (-hero.position.z).ToString("F1", CultureInfo.InvariantCulture)));
                walkFrames = 0;
            }
            statT = 0f;
            frames = 0;
            gpuSum = 0.0;
            gpuSamples = 0;
        }

        // ---- экран ----

        private static Texture2D MakeDisc(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Disc" };
            float r = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    float a = Mathf.Clamp01(r - d) * (d > r - 3f ? 0.9f : 0.25f);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            tex.Apply();
            return tex;
        }

        private void OnGUI()
        {
            float u = Screen.height / 20f;
            if (label == null)
            {
                label = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(u * 0.5f) };
                label.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
                button = new GUIStyle(GUI.skin.button) { fontSize = Mathf.RoundToInt(u * 0.5f) };
            }
            GUI.Label(new Rect(u * 0.5f, u * 0.3f, Screen.width * 0.6f, u), stat, label);
            if (puzzle != null && puzzle.Valid)
            {
                string crystalText = puzzle.Lit ? "Кристалл зажжён" :
                    string.Format(CultureInfo.InvariantCulture, "Кристалл {0:F0} % · луч {1:F3} из {2:F3}", puzzle.Charge * 100f, puzzle.FocusE, HallPuzzle.NeedE);
                if (Mathf.Abs(aim) > 0.5f * Mathf.Deg2Rad)
                {
                    crystalText += string.Format(CultureInfo.InvariantCulture, " · фонарь {0:+0;−0}°", aim * Mathf.Rad2Deg);
                }
                GUI.Label(new Rect(u * 0.5f, u * 1.3f, Screen.width * 0.6f, u), crystalText, label);
            }
            if (cams == null) return;

            float w = u * 5f, h = u * 1.05f, x = Screen.width - w - u * 0.5f, y = u * 0.3f, step = h + u * 0.18f;
            if (GUI.Button(new Rect(x, y, w, h), cams.Plan ? "Зал" : "План", button)) TogglePlan();
            y += step;
            if (GUI.Button(new Rect(x, y, w, h), "Герой 1/" + HeroFracs[heroFrac].ToString("F0", CultureInfo.InvariantCulture), button))
            {
                heroFrac = (heroFrac + 1) % HeroFracs.Length;
                cams.HeroFrac = HeroFracs[heroFrac];
            }
            y += step;
            if (GUI.Button(new Rect(x, y, w, h), "Камера " + CamHeights[camHeight].ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " м", button))
            {
                camHeight = (camHeight + 1) % CamHeights.Length;
                cams.Height = CamHeights[camHeight];
            }
            y += step;
            if (GUI.Button(new Rect(x, y, w, h), reliefOn ? "Рельеф: да" : "Рельеф: нет", button))
            {
                reliefOn = !reliefOn;
                foreach (KeyValuePair<Material, string> c in concrete) SurfaceMaterials.SetRelief(c.Key, c.Value, reliefOn);
            }
            y += step;
            if (reflection != null && GUI.Button(new Rect(x, y, w, h), reflection.On ? "Отражение: да" : "Отражение: нет", button))
            {
                reflection.On = !reflection.On;
            }
            y += step;
            if (dust != null && GUI.Button(new Rect(x, y, w, h), dustOn ? "Пыль: да" : "Пыль: нет", button))
            {
                dustOn = !dustOn;
                dust.On = dustOn;
                if (shaftDust != null) shaftDust.On = dustOn;
                if (shaft != null) shaft.enabled = dustOn;
            }
            y += step;
            if (data != null && data.start != null && GUI.Button(new Rect(x, y, w, h), "На старт", button))
            {
                Place(data.start.x, data.start.z, data.start.yaw);
                ResetPuzzle();
            }
            y += step;
            if (data != null && data.heroAt != null && puzzle != null && puzzle.Valid && GUI.Button(new Rect(x, y, w, h), "К линзе", button))
            {
                // точка, где веб-стенд заряжал кристалл: факел смотрит в линзу, луч идёт по зеркалу к кристаллу
                Place(data.heroAt.x, data.heroAt.z, data.heroAt.yaw);
            }
            y += step;
            if (photons != null && GUI.Button(new Rect(x, y, w, h), photonsPaused ? "Фотоны: стоп" : "Фотоны: да", button))
            {
                photonsPaused = !photonsPaused;
            }
            y += step;
            if (probe != null && GUI.Button(new Rect(x, y, w, h), "Проба: " + ProbeModes[probeMode], button))
            {
                probeMode = (probeMode + 1) % ProbeModes.Length;
                probe.enabled = probeMode != 2;
                if (probe.enabled)
                {
                    probe.resolution = probeMode == 0 ? 128 : 64;
                    probe.RenderProbe();
                }
            }
            y += step;
            if (columns.Count > 0 && GUI.Button(new Rect(x, y, w, h), "Колонны: " + ColumnModes[columnMode], button))
            {
                columnMode = (columnMode + 1) % ColumnModes.Length;
                foreach ((MeshRenderer r, Material stone, Material mono) c in columns)
                {
                    c.stone.SetFloat("_Smoothness", columnMode == 2 ? 0.3f : stoneSmoothness);
                    c.r.sharedMaterial = columnMode == 1 ? c.mono : c.stone;
                }
            }
            y += step;
            if (photons != null && GUI.Button(new Rect(x, y, w, h), photons.Denoise ? "Шумодав: да" : "Шумодав: нет", button))
            {
                photons.Denoise = !photons.Denoise;
            }
            y += step;
            if (GUI.Button(new Rect(x, y, w, h), "Разрешение " + Mathf.RoundToInt(Scales[scale] * 100f) + " %", button))
            {
                scale = (scale + 1) % Scales.Length;
                ApplyScale();
            }

            if (disc != null && (stickFinger >= 0 || stickMouse))
            {
                float radius = Screen.height * 0.12f;
                Vector2 o = new Vector2(stickOrigin.x, Screen.height - stickOrigin.y);
                Vector2 d = stickNow - stickOrigin;
                if (d.magnitude > radius) d = d.normalized * radius;
                Vector2 k = o + new Vector2(d.x, -d.y);
                GUI.DrawTexture(new Rect(o.x - radius, o.y - radius, radius * 2f, radius * 2f), disc);
                GUI.DrawTexture(new Rect(k.x - radius * 0.4f, k.y - radius * 0.4f, radius * 0.8f, radius * 0.8f), disc);
            }
        }

        private void OnDestroy()
        {
            photons?.Dispose();
            rig?.Dispose();
        }
    }
}
