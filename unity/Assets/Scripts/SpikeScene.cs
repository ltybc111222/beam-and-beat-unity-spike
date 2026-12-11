using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Unity-половина сравнения фазы 0: та же мини-сцена, что в web/, собранная кодом из room.json
    /// на штатном URP. Ничего самописного в рендере: Lit, точечные источники с тенями, Bloom, ParticleSystem.
    ///
    /// Параметры запуска (как у веб-стенда):
    ///   adb shell am start -n org.beambeat.unityspike/АКТИВНОСТЬ --es params "scale=0.7&amp;mult=1"
    ///   (имя активности: adb shell cmd package resolve-activity --brief org.beambeat.unityspike)
    ///   scale=0.7        доля родного разрешения (у веба «Среднее» — 0.7)
    ///   particles=16384  число пылинок
    ///   mult=N           рисует сцену N раз за кадр (лишние камеры в текстуру, до 64): загружает GPU до упора;
    ///                    в STAT поле camsPerFrame показывает, сколько камер конвейер отрисовал на самом деле
    ///   off=a,b          выключает: particles, mirror, water, hero, bloom, shadows
    ///   hud=0            без надписей
    /// Статистика раз в 5 секунд уходит в logcat строкой «BEAMBEAT STAT {json}».
    /// </summary>
    public sealed class SpikeScene : MonoBehaviour
    {
        private const float StatPeriod = 5f;

        private readonly Dictionary<string, string> args = new Dictionary<string, string>();
        private readonly HashSet<string> off = new HashSet<string>();
        private readonly FrameTiming[] timings = new FrameTiming[1];
        private Camera mainCamera;
        private RenderTexture loadTarget;
        private int camerasRendered;
        private Light torch;
        private float torchBase;
        private float renderScale = 0.7f;
        private int mult = 1;
        private int particleCount = 16384;
        private bool hud = true;

        private float statT;
        private int frames;
        private double cpuSum;
        private double mainSum;
        private double waitSum;
        private double renderSum;
        private double gpuSum;
        private int gpuSamples;
        private float worstMs;
        private string hudText = "Загрузка…";
        private GUIStyle style;

        private void Awake()
        {
            ReadArgs();
            Application.targetFrameRate = 60;
            QualitySettings.vSyncCount = 0;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            UniversalRenderPipelineAsset urp = UniversalRenderPipeline.asset;
            if (urp != null) urp.renderScale = renderScale;
            else Debug.LogError("BEAMBEAT ERROR URP не назначен: сцена пойдёт на встроенном конвейере, цифры несравнимы");

            TextAsset json = Resources.Load<TextAsset>("Spike/room");
            if (json == null)
            {
                Debug.LogError("BEAMBEAT ERROR нет Resources/Spike/room.json");
                hudText = "Нет room.json";
                return;
            }
            SpikeData data = JsonUtility.FromJson<SpikeData>(json.text);
            Build(data);
        }

        private void OnEnable()
        {
            RenderPipelineManager.endCameraRendering += CountCamera;
        }

        private void OnDisable()
        {
            RenderPipelineManager.endCameraRendering -= CountCamera;
        }

        /// <summary>сколько камер конвейер действительно отрисовал: проверка, что mult добавляет работу</summary>
        private void CountCamera(ScriptableRenderContext context, Camera camera)
        {
            camerasRendered++;
        }

        // ---- параметры ----

        private void ReadArgs()
        {
            string raw = "";
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    raw = intent.Call<string>("getStringExtra", "params") ?? "";
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("BEAMBEAT параметры запуска не прочитаны: " + e.Message);
            }
#endif
            foreach (string pair in raw.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) args[pair.Substring(0, eq)] = pair.Substring(eq + 1);
            }
            renderScale = Mathf.Clamp(ArgFloat("scale", 0.7f), 0.25f, 1f);
            mult = Mathf.Clamp((int)ArgFloat("mult", 1f), 1, 64);
            particleCount = Mathf.Clamp((int)ArgFloat("particles", 16384f), 0, 262144);
            hud = ArgFloat("hud", 1f) > 0.5f;
            if (args.TryGetValue("off", out string list))
            {
                foreach (string name in list.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) off.Add(name.Trim());
            }
        }

        private float ArgFloat(string key, float fallback)
        {
            return args.TryGetValue(key, out string s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
        }

        // ---- сцена ----

        /// <summary>точка из правой системы стенда в левую систему Unity: зеркалим Z</summary>
        private static Vector3 P(float[] v)
        {
            return new Vector3(v[0], v[1], -v[2]);
        }

        private static Color C(float[] v, float a = 1f)
        {
            return new Color(v[0], v[1], v[2], a);
        }

        private static Material Mat(string name)
        {
            Material m = Resources.Load<Material>("Spike/" + name);
            if (m == null) Debug.LogError("BEAMBEAT ERROR нет материала Resources/Spike/" + name);
            return m;
        }

        private void Build(SpikeData data)
        {
            Material lit = Mat("Lit");
            Material emissive = Mat("Emissive");
            Material glass = Mat("Transparent");
            Material unlit = Mat("Unlit");
            Material dust = Mat("Particle");
            bool shadows = !off.Contains("shadows");

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.035f, 0.035f, 0.045f);

            // камера сверху с наклоном: комната 8×12 м целиком в портретном кадре
            var camGo = new GameObject("Camera");
            mainCamera = camGo.AddComponent<Camera>();
            mainCamera.clearFlags = CameraClearFlags.SolidColor;
            mainCamera.backgroundColor = Color.black;
            mainCamera.fieldOfView = 45f;
            mainCamera.nearClipPlane = 0.3f;
            mainCamera.farClipPlane = 60f;
            mainCamera.allowHDR = true;
            // высота по самой тесной стороне: в портрете это ширина комнаты (9 м со стенами), в альбоме — глубина (13,5 м)
            float tan = Mathf.Tan(mainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 0.45f;
            float height = Mathf.Max(13.5f / (2f * tan), 9.2f / (2f * tan * aspect));
            mainCamera.farClipPlane = height + 20f;
            camGo.transform.position = new Vector3(0f, height, -height * 0.17f);
            camGo.transform.LookAt(new Vector3(0f, 0.5f, 0f), Vector3.forward);
            UniversalAdditionalCameraData camData = mainCamera.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            camData.renderShadows = shadows;

            Transform mirror = null;
            foreach (PrimData p in data.prims)
            {
                if (p.hidden) continue;
                bool isEmissive = p.mat == 1 || (p.mat == 4 && data.lit);
                bool isGlass = p.mat == 3;
                Material src = isEmissive ? emissive : isGlass ? glass : lit;
                GameObject go = Box(string.IsNullOrEmpty(p.name) ? "box" : p.name, P(p.c), P(p.az), P(p.ay), p.h, src);
                Material m = go.GetComponent<MeshRenderer>().material;
                m.SetColor("_BaseColor", C(p.alb, isGlass ? 0.25f : 1f));
                if (isEmissive) m.SetColor("_EmissionColor", new Color(0.7f, 1.6f, 2.0f) * 2f);
                if (p.mat == 2)
                {
                    m.SetFloat("_Metallic", 1f);
                    m.SetFloat("_Smoothness", 0.95f);
                    mirror = go.transform;
                }
                MeshRenderer r = go.GetComponent<MeshRenderer>();
                r.shadowCastingMode = shadows && !p.shell && !isEmissive ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }

            // источники: факел и зажжённый кристалл, оба точечные с мягкими тенями
            for (int i = 0; i < data.lights.Length && i < 2; i++)
            {
                LightData l = data.lights[i];
                var go = new GameObject(i == 0 ? "Torch" : "CrystalLight");
                go.transform.position = P(l.pos);
                Light light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = C(l.color);
                light.intensity = l.power * 0.2f;
                light.range = 16f;
                light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
                light.shadowBias = 0.05f;
                light.shadowNormalBias = 0.4f;
                light.shadowNearPlane = 0.05f;
                if (i == 0)
                {
                    torch = light;
                    torchBase = light.intensity;
                }
            }

            if (!off.Contains("hero")) BuildHero(data, lit, emissive, shadows);
            if (!off.Contains("water")) BuildWater(data.pool, glass);
            if (!off.Contains("particles") && particleCount > 0) BuildDust(dust);
            if (!off.Contains("mirror") && mirror != null) BuildMirror(mirror, unlit);
            if (!off.Contains("bloom")) BuildPost();
            else camData.renderPostProcessing = false;
            for (int i = 1; i < mult; i++) BuildLoadCamera(i);
        }

        private static GameObject Box(string name, Vector3 c, Vector3 forward, Vector3 up, float[] h, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetPositionAndRotation(c, Quaternion.LookRotation(forward, up));
            go.transform.localScale = new Vector3(h[0], h[1], h[2]) * 2f;
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        private void BuildHero(SpikeData data, Material lit, Material emissive, bool shadows)
        {
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            body.name = "Hero";
            Destroy(body.GetComponent<Collider>());
            body.transform.position = P(data.hero.c);
            body.transform.localScale = new Vector3(data.hero.h[0], data.hero.h[1], data.hero.h[2]) * 2f;
            MeshRenderer r = body.GetComponent<MeshRenderer>();
            r.sharedMaterial = lit;
            r.material.SetColor("_BaseColor", new Color(0.86f, 0.5f, 0.16f));
            r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;

            if (data.lights.Length == 0) return;
            GameObject flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flame.name = "Flame";
            Destroy(flame.GetComponent<Collider>());
            flame.transform.position = P(data.lights[0].pos);
            flame.transform.localScale = new Vector3(0.12f, 0.18f, 0.12f);
            MeshRenderer fr = flame.GetComponent<MeshRenderer>();
            fr.sharedMaterial = emissive;
            fr.material.SetColor("_BaseColor", new Color(1f, 0.62f, 0.25f));
            fr.material.SetColor("_EmissionColor", new Color(1f, 0.62f, 0.25f) * 6f);
            fr.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildWater(PoolData pool, Material glass)
        {
            // плоская полупрозрачная вода: волн Герстнера и преломления в штатном URP без своего шейдера нет
            GameObject water = GameObject.CreatePrimitive(PrimitiveType.Quad);
            water.name = "Water";
            Destroy(water.GetComponent<Collider>());
            water.transform.position = new Vector3((pool.minX + pool.maxX) * 0.5f, pool.level, -(pool.minZ + pool.maxZ) * 0.5f);
            water.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            water.transform.localScale = new Vector3(pool.maxX - pool.minX, pool.maxZ - pool.minZ, 1f);
            MeshRenderer r = water.GetComponent<MeshRenderer>();
            r.sharedMaterial = glass;
            r.material.SetColor("_BaseColor", new Color(0.1f, 0.45f, 0.4f, 0.6f));
            r.material.SetFloat("_Smoothness", 0.9f);
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        private void BuildDust(Material dust)
        {
            // пыль: в вебе частицы считает GPU (compute), здесь штатный ParticleSystem на CPU
            var go = new GameObject("Dust");
            go.transform.position = new Vector3(0f, 1.5f, 0f);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.prewarm = true;
            main.duration = 20f;
            main.startLifetime = 20f;
            main.startSpeed = 0.02f;
            main.startSize = 0.014f;
            main.startColor = new Color(1f, 0.85f, 0.6f, 0.12f);
            main.maxParticles = particleCount;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = particleCount / 20f;
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(8f, 3f, 12f);
            ParticleSystem.NoiseModule noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.05f;
            noise.frequency = 0.4f;
            ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = dust;
            r.shadowCastingMode = ShadowCastingMode.Off;
            ps.Play(true);
        }

        private void BuildMirror(Transform mirror, Material unlit)
        {
            // отражение: вторая камера из-за зеркала рисует сцену в текстуру половинного размера, как mirror: 0.5 в вебе.
            // Проекция упрощённая (без косой отсечки), задача — та же нагрузка: ещё один проход сцены.
            Vector3 n = mirror.forward;
            if (Vector3.Dot(n, mainCamera.transform.position - mirror.position) < 0f) n = -n;
            var go = new GameObject("MirrorCamera");
            Camera cam = go.AddComponent<Camera>();
            cam.CopyFrom(mainCamera);
            Vector3 eye = mainCamera.transform.position;
            Vector3 reflected = eye - 2f * Vector3.Dot(eye - mirror.position, n) * n;
            go.transform.position = reflected;
            go.transform.LookAt(mirror.position, Vector3.up);
            cam.fieldOfView = 30f;
            cam.depth = mainCamera.depth - 2;
            int w = Mathf.Max(64, (int)(Screen.width * renderScale * 0.5f));
            int h = Mathf.Max(64, (int)(Screen.height * renderScale * 0.5f));
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { name = "MirrorRT" };
            cam.targetTexture = rt;
            cam.GetUniversalAdditionalCameraData().renderPostProcessing = false;

            GameObject face = GameObject.CreatePrimitive(PrimitiveType.Quad);
            face.name = "MirrorFace";
            Destroy(face.GetComponent<Collider>());
            face.transform.SetParent(mirror, false);
            float side = Vector3.Dot(mirror.forward, n) > 0f ? 1f : -1f;
            face.transform.localPosition = new Vector3(0f, 0f, 0.52f * side);
            face.transform.localRotation = Quaternion.LookRotation(Vector3.forward * -side, Vector3.up);
            face.transform.localScale = new Vector3(0.94f, 0.94f, 1f);
            MeshRenderer r = face.GetComponent<MeshRenderer>();
            r.sharedMaterial = unlit;
            r.material.SetTexture("_BaseMap", rt);
            r.material.SetColor("_BaseColor", new Color(0.85f, 0.85f, 0.9f));
            r.shadowCastingMode = ShadowCastingMode.Off;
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
            volume.profile = profile;
        }

        private void BuildLoadCamera(int index)
        {
            // mult: та же сцена ещё раз в текстуру того же размера, чтобы GPU работал до упора (как mult=N в вебе)
            var go = new GameObject("LoadCamera" + index);
            Camera cam = go.AddComponent<Camera>();
            cam.CopyFrom(mainCamera);
            cam.depth = mainCamera.depth - 1;
            int w = Mathf.Max(64, (int)(Screen.width * renderScale));
            int h = Mathf.Max(64, (int)(Screen.height * renderScale));
            // одна текстура на все лишние камеры: они рисуют по очереди, а память не растёт с mult
            if (loadTarget == null) loadTarget = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { name = "LoadRT" };
            cam.targetTexture = loadTarget;
            UniversalAdditionalCameraData d = cam.GetUniversalAdditionalCameraData();
            d.renderPostProcessing = !off.Contains("bloom");
            d.renderShadows = !off.Contains("shadows");
        }

        // ---- кадр и статистика ----

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (torch != null)
            {
                float t = Time.time;
                torch.intensity = torchBase * (0.92f + 0.05f * Mathf.Sin(t * 11f) + 0.03f * Mathf.Sin(t * 23.7f));
            }

            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, timings) > 0)
            {
                cpuSum += timings[0].cpuFrameTime;
                // cpuFrameTime включает ожидание vsync, поэтому работу потоков считаем отдельно.
                // Ожидание показа из главного потока не вычитаем: на Adreno оно больше самого времени потока, пишем его рядом.
                mainSum += timings[0].cpuMainThreadFrameTime;
                waitSum += timings[0].cpuMainThreadPresentWaitTime;
                renderSum += timings[0].cpuRenderThreadFrameTime;
                if (timings[0].gpuFrameTime > 0.0)
                {
                    gpuSum += timings[0].gpuFrameTime;
                    gpuSamples++;
                }
            }
            frames++;
            worstMs = Mathf.Max(worstMs, dt * 1000f);
            statT += dt;
            if (statT < StatPeriod) return;

            float fps = frames / statT;
            float frameMs = statT * 1000f / frames;
            double cpu = cpuSum / frames;
            double cpuMain = mainSum / frames;
            double cpuRender = renderSum / frames;
            double gpu = gpuSamples > 0 ? gpuSum / gpuSamples : -1.0;
            int w = (int)(Screen.width * renderScale);
            int h = (int)(Screen.height * renderScale);
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"engine\":\"unity\",\"t\":{0:F0},\"fps\":{1:F1},\"frameMs\":{2:F2},\"worstMs\":{3:F1},\"cpuMs\":{4:F2},\"gpuMs\":{5:F2},\"w\":{6},\"h\":{7},\"mult\":{8},\"particles\":{9},\"off\":\"{10}\",\"gpu\":\"{11}\",\"api\":\"{12}\",\"cpuMainMs\":{13:F2},\"cpuRenderMs\":{14:F2},\"camsPerFrame\":{15:F1},\"presentWaitMs\":{16:F2},\"v\":3 }}",
                Time.realtimeSinceStartup, fps, frameMs, worstMs, cpu, gpu, w, h, mult,
                off.Contains("particles") ? 0 : particleCount, string.Join(",", off), SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceType, cpuMain, cpuRender, (float)camerasRendered / frames, waitSum / frames);
            Debug.Log("BEAMBEAT STAT " + json);
            hudText = string.Format(CultureInfo.InvariantCulture,
                "Unity URP · {0}×{1} · кадр ×{2}\n{3:F1} fps · кадр {4:F2} мс · худший {5:F1}\nCPU главный {6:F2} мс, рендер {10:F2} мс · GPU {7}\nпыли {8}K · выключено: {9}",
                w, h, mult, fps, frameMs, worstMs, cpuMain, gpu >= 0 ? gpu.ToString("F2", CultureInfo.InvariantCulture) + " мс" : "нет данных",
                (off.Contains("particles") ? 0 : particleCount) >> 10, off.Count > 0 ? string.Join(", ", off) : "ничего", cpuRender);
            statT = 0f;
            frames = 0;
            cpuSum = 0.0;
            camerasRendered = 0;
            mainSum = 0.0;
            waitSum = 0.0;
            renderSum = 0.0;
            gpuSum = 0.0;
            gpuSamples = 0;
            worstMs = 0f;
        }

        private void OnGUI()
        {
            if (!hud) return;
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(18, Screen.width / 34), richText = false };
                style.normal.textColor = Color.white;
            }
            GUI.Label(new Rect(24f, 96f, Screen.width - 48f, Screen.height * 0.3f), hudText, style);
        }
    }
}
