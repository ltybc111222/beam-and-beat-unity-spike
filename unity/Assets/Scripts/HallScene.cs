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
        /// получались ватными; фотонов вдвое больше, чтобы шум на тексель не вырос сильнее чем вдвое
        /// </summary>
        private const int PhotonDensity = 16;
        private const int PhotonCount = 131072;
        /// <summary>встроенный слой Water: вода не видит саму себя в отражении</summary>
        private const int WaterLayer = 4;
        private const float StatPeriod = 5f;
        private static readonly float[] HeroFracs = { 6f, 7f, 8f };
        private static readonly float[] CamHeights = { 1.6f, 2.2f, 3.0f };
        /// <summary>доля родного разрешения; ниже 1 кадр растягивает FSR 1.0 с повышением резкости</summary>
        private static readonly float[] Scales = { 0.7f, 0.85f, 1f };

        private readonly List<Renderer> ceiling = new List<Renderer>();
        private readonly List<Material> concrete = new List<Material>();
        private readonly FrameTiming[] timings = new FrameTiming[1];

        private SpikeData data;
        private SpikePhotons photons;
        private Camera mainCamera;
        private HallCamera cams;
        private PlanarReflection reflection;
        private Transform hero;
        private Transform flame;
        private CharacterController body;
        private Light torch;
        private float torchBase;
        private Vector3 torchOffset = new Vector3(-0.25f, 1.38f, 0.34f);
        /// <summary>поворот героя как у веба: смотрит в (sin yaw, 0, cos yaw) в системе стенда</summary>
        private float yaw;
        private bool moved = true;

        private int heroFrac = 1;
        private int camHeight = 1;
        private int scale = 1;
        private bool relief = true;
        private float ceilingAt = -1f;
        private bool ceilingShown = true;

        private int stickFinger = -1;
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
            }
            else
            {
                Debug.LogError("BEAMBEAT ERROR фотонов нет (нет Photons.compute или compute-шейдеров): ровная подсветка вместо них");
                RenderSettings.ambientLight = new Color(0.02f, 0.02f, 0.022f);
            }

            BuildPrims();
            BuildLights();
            BuildHero();
            Material water = BuildWater();
            BuildPost();

            // зал по оси x = 0, от дальнего конца до ближней стены; в плане видно весь зал без тамбура
            cams = new HallCamera(mainCamera, 0f, new Vector3(0f, 0f, 0f), 32f, 13.5f);
            if (water != null)
            {
                reflection = gameObject.AddComponent<PlanarReflection>();
                reflection.Init(mainCamera, data.pool.level, 0.5f, ~(1 << WaterLayer), water);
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
            Material slab = Mat("ConcreteSlab");
            Material monolith = Mat("ConcreteMonolith");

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

                bool sky = p.surface == 3;
                bool isEmissive = sky || p.mat == 1 || (p.mat == 4 && data.lit);
                bool isGlass = p.mat == 3;
                bool isConcrete = !isEmissive && !isGlass && p.mat == 0 && (p.surface == 5 || p.surface == 6);
                bool atlas = photons != null && !isEmissive && !isGlass;
                Material src = isEmissive ? emissive : isGlass ? glass : isConcrete ? (p.surface == 5 ? slab : monolith) : atlas ? litPhoton : lit;
                if (src == null) continue;

                GameObject go = atlas ? SpikeMesh.AtlasBox(name, pi, p, src, photons) : SpikeMesh.Box(name, p, src);
                MeshRenderer r = go.GetComponent<MeshRenderer>();
                Material m = r.material;
                m.SetColor("_BaseColor", Linear(C(p.alb, isGlass ? 0.25f : 1f)));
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
                if (isConcrete) concrete.Add(m);
                r.shadowCastingMode = !p.shell && !isEmissive ? ShadowCastingMode.On : ShadowCastingMode.Off;
                if (p.ceiling) ceiling.Add(r);
                if (blocks) go.AddComponent<BoxCollider>();
            }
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

            // герой пока эллипсоид приглушённого цвета, как прокси у веба; модель — отдельная задача
            GameObject shape = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            shape.name = "Body";
            Destroy(shape.GetComponent<Collider>());
            shape.transform.SetParent(hero, false);
            shape.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            shape.transform.localScale = new Vector3(0.4f, 1.7f, 0.32f);
            MeshRenderer r = shape.GetComponent<MeshRenderer>();
            r.sharedMaterial = Mat("Lit");
            r.material.SetColor("_BaseColor", Linear(new Color(0.3f, 0.24f, 0.19f)));
            r.shadowCastingMode = ShadowCastingMode.On;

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
            yaw = yawRad;
            moved = true;
            SyncHero();
        }

        /// <summary>поворот, факел и подвижные примитивы фотонов за героем; правила те же, что Game.stepOnce у веба</summary>
        private void SyncHero()
        {
            float px = hero.position.x, pz = -hero.position.z;
            float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
            hero.rotation = Quaternion.LookRotation(SpikeMesh.Flip(new Vector3(s, 0f, c)), Vector3.up);
            var torchWeb = new Vector3(px + c * torchOffset.x + s * torchOffset.z, torchOffset.y, pz - s * torchOffset.x + c * torchOffset.z);
            Vector3 torchUnity = SpikeMesh.Flip(torchWeb);
            if (torch != null) torch.transform.position = torchUnity;
            flame.position = torchUnity + new Vector3(0f, -0.02f, 0f);
            if (photons == null) return;
            var ax = new Vector3(c, 0f, -s);
            photons.MoveDynamic(0, new Vector3(px, 0.85f, pz), ax, Vector3.up);
            photons.MoveDynamic(1, torchWeb + new Vector3(0f, -0.3f, 0f), ax, Vector3.up);
            photons.MoveDynamic(2, torchWeb + new Vector3(0f, -0.02f, 0f), ax, Vector3.up);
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
            yaw = Mathf.Atan2(web.x, web.z);
            moved = true;
        }

        // ---- кадр ----

        private void Update()
        {
            if (data == null || cams == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);

            Walk(Stick(), dt);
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

            if (torch != null)
            {
                float t = Time.time;
                torch.intensity = torchBase * (0.92f + 0.05f * Mathf.Sin(t * 11f) + 0.03f * Mathf.Sin(t * 23.7f));
            }
            if (photons != null) photons.Run(1);
            Stats();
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
                    "BEAMBEAT HALL {{\"fps\":{0:F1},\"gpuMs\":{1:F2},\"plan\":{2},\"hero\":{3},\"camH\":{4},\"relief\":{5},\"refl\":{6},\"scale\":{7},\"lightSettled\":{8}}}",
                    fps, gpu, cams.Plan ? "true" : "false", HeroFracs[heroFrac], CamHeights[camHeight],
                    relief ? "true" : "false", reflection != null && reflection.On ? "true" : "false", Scales[scale],
                    photons != null && photons.Settled ? "true" : "false"));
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
            if (cams == null) return;

            float w = u * 5f, h = u * 1.3f, x = Screen.width - w - u * 0.5f, y = u * 0.4f, step = h + u * 0.25f;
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
            if (GUI.Button(new Rect(x, y, w, h), relief ? "Рельеф: да" : "Рельеф: нет", button))
            {
                relief = !relief;
                foreach (Material m in concrete) m.SetFloat("_BumpScale", relief ? 1f : 0f);
            }
            y += step;
            if (reflection != null && GUI.Button(new Rect(x, y, w, h), reflection.On ? "Отражение: да" : "Отражение: нет", button))
            {
                reflection.On = !reflection.On;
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
        }
    }
}
