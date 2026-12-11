using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Сборка Unity-половины спайка без редактора: всё, что обычно настраивают мышкой (конвейер URP, материалы,
    /// сцена, настройки Android и macOS), создаётся здесь кодом. Запускает GitHub Actions (GameCI):
    ///   -executeMethod BeamBeat.Spike.EditorTools.SpikeBuild.Android -customBuildPath build/Android/Android.apk
    /// Проект писался без редактора под рукой, поэтому всё, в чём нет уверенности, сделано через поиск по имени
    /// с предупреждением в журнале, а не через прямой вызов: опечатка в имени не ломает компиляцию.
    /// </summary>
    public static class SpikeBuild
    {
        private const string SettingsDir = "Assets/Settings";
        private const string ResourcesDir = "Assets/Resources/Spike";
        private const string ScenePath = "Assets/Spike.unity";
        private const string HallScenePath = "Assets/Hall.unity";
        private static readonly string[] OwnShaders = { "BeamBeat/Concrete", "BeamBeat/Water" };
        private const string UrpPackage = "Packages/com.unity.render-pipelines.universal";
        private const string PhotonsPath = ResourcesDir + "/Photons.compute";

        public static void Android()
        {
            Build(BuildTarget.Android, BuildTargetGroup.Android, "build/Android/Android.apk", ".apk", ConfigureAndroid, ScenePath, typeof(SpikeScene), 4);
        }

        /// <summary>
        /// Зал (HallScene) отдельным приложением org.beambeat.hall: горизонтальный экран, управление с экрана.
        ///   -executeMethod BeamBeat.Spike.EditorTools.SpikeBuild.HallAndroid -customBuildPath build/Android/Hall.apk
        /// </summary>
        public static void HallAndroid()
        {
            Build(BuildTarget.Android, BuildTargetGroup.Android, "build/Android/Hall.apk", ".apk", ConfigureHallAndroid, HallScenePath, typeof(HallScene), 8);
        }

        /// <summary>
        /// Настольная сборка под macOS: посмотреть сцену и снять цифры на Mac без установки редактора.
        ///   -executeMethod BeamBeat.Spike.EditorTools.SpikeBuild.Mac -customBuildPath build/StandaloneOSX/StandaloneOSX.app
        /// </summary>
        public static void Mac()
        {
            Build(BuildTarget.StandaloneOSX, BuildTargetGroup.Standalone, "build/StandaloneOSX/StandaloneOSX.app", ".app", ConfigureMac, ScenePath, typeof(SpikeScene), 4);
        }

        /// <param name="lightsPerObject">предел источников на объект: в зале их пять, в комнате замеров — два</param>
        private static void Build(BuildTarget target, BuildTargetGroup group, string fallbackPath, string extension, Action configurePlayer,
            string scenePath, Type sceneComponent, int lightsPerObject)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                Directory.CreateDirectory(ResourcesDir);
                AssetDatabase.Refresh();

                ConfigurePipeline(lightsPerObject);
                CreateMaterials();
                CheckComputeShader("перед сборкой");
                CheckShaders("перед сборкой");
                CreateScene(scenePath, sceneComponent);
                ConfigureCommon();
                configurePlayer();
                AssetDatabase.SaveAssets();

                string output = Arg("-customBuildPath") ?? fallbackPath;
                if (!output.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) output += extension;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));

                var options = new BuildPlayerOptions
                {
                    scenes = new[] { scenePath },
                    locationPathName = output,
                    target = target,
                    targetGroup = group,
                    options = BuildOptions.None,
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                BuildSummary s = report.summary;
                Debug.Log($"BEAMBEAT BUILD {s.result}: {s.outputPath}, {s.totalSize / (1024 * 1024)} МБ, {s.totalTime.TotalSeconds:F0} с, ошибок {s.totalErrors}");
                // ошибки перевода шейдера под графический API цели появляются только при сборке
                bool shaderOk = CheckComputeShader("после сборки") & CheckShaders("после сборки");
                if (s.result != BuildResult.Succeeded || !shaderOk) EditorApplication.Exit(1);
            }
            catch (Exception e)
            {
                Debug.LogError("BEAMBEAT BUILD упала: " + e);
                EditorApplication.Exit(1);
            }
        }

        /// <summary>
        /// Сборка с неисправным compute-шейдером проходит молча, а на устройстве просто нет света: проверяем сами.
        /// Сообщения компилятора уходят в журнал строками «BEAMBEAT BUILD шейдер», ошибка роняет сборку.
        /// </summary>
        private static bool CheckComputeShader(string stage)
        {
            ComputeShader cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(PhotonsPath);
            if (cs == null) throw new InvalidOperationException("Нет compute-шейдера " + PhotonsPath);
            bool ok = true;
            if (InvokeStatic(typeof(ShaderUtil), "GetComputeShaderMessages", new object[] { cs }) is ShaderMessage[] messages)
            {
                foreach (ShaderMessage m in messages)
                {
                    bool error = m.severity == ShaderCompilerMessageSeverity.Error;
                    Debug.Log($"BEAMBEAT BUILD шейдер {stage}: {(error ? "ОШИБКА" : "предупреждение")} [{m.platform}] строка {m.line}: {m.message}");
                    if (error) ok = false;
                }
                Debug.Log($"BEAMBEAT BUILD шейдер {stage}: сообщений {messages.Length}, {(ok ? "ошибок нет" : "есть ошибки")}");
            }
            else Debug.LogWarning("BEAMBEAT BUILD сообщения compute-шейдера недоступны: проверка пропущена");
            return ok;
        }

        /// <summary>
        /// Свои шейдеры (бетон, вода) с ошибкой собираются молча и на устройстве рисуются розовым: проверяем сами.
        /// </summary>
        private static bool CheckShaders(string stage)
        {
            bool ok = true;
            foreach (string name in OwnShaders)
            {
                Shader shader = Shader.Find(name);
                if (shader == null)
                {
                    Debug.LogError($"BEAMBEAT BUILD шейдер {stage}: нет шейдера {name}");
                    ok = false;
                    continue;
                }
                ShaderMessage[] messages = ShaderUtil.GetShaderMessages(shader);
                foreach (ShaderMessage m in messages)
                {
                    bool error = m.severity == ShaderCompilerMessageSeverity.Error;
                    Debug.Log($"BEAMBEAT BUILD шейдер {name} {stage}: {(error ? "ОШИБКА" : "предупреждение")} [{m.platform}] строка {m.line}: {m.message}");
                    if (error) ok = false;
                }
                if (ShaderUtil.ShaderHasError(shader)) ok = false;
                Debug.Log($"BEAMBEAT BUILD шейдер {name} {stage}: сообщений {messages.Length}, {(ok ? "ошибок нет" : "есть ошибки")}");
            }
            return ok;
        }

        private static string Arg(string name)
        {
            string[] a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++)
            {
                if (a[i] == name) return a[i + 1];
            }
            return null;
        }

        // ---- конвейер URP ----

        private static void ConfigurePipeline(int lightsPerObject)
        {
            var rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(rendererData, SettingsDir + "/SpikeRenderer.asset");
            // у свежего рендерера пустые ссылки на шейдеры пакета: заполняем их тем же способом, что и редактор
            InvokeStatic("UnityEngine.Rendering.ResourceReloader", "ReloadAllNullIn", new object[] { rendererData, UrpPackage });
            if (rendererData.postProcessData == null)
            {
                rendererData.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>(UrpPackage + "/Runtime/Data/PostProcessData.asset");
            }
            if (rendererData.postProcessData == null) Debug.LogWarning("BEAMBEAT BUILD PostProcessData не найден: Bloom работать не будет");
            EditorUtility.SetDirty(rendererData);

            UniversalRenderPipelineAsset urp = InvokeStatic(typeof(UniversalRenderPipelineAsset), "Create", new object[] { rendererData }) as UniversalRenderPipelineAsset;
            if (urp == null)
            {
                Debug.LogWarning("BEAMBEAT BUILD UniversalRenderPipelineAsset.Create недоступен, создаю ассет напрямую");
                urp = ScriptableObject.CreateInstance<UniversalRenderPipelineAsset>();
            }
            AssetDatabase.CreateAsset(urp, SettingsDir + "/SpikeURP.asset");

            var so = new SerializedObject(urp);
            SerializedProperty list = so.FindProperty("m_RendererDataList");
            if (list != null)
            {
                if (list.arraySize == 0) list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = rendererData;
            }
            else Debug.LogWarning("BEAMBEAT BUILD нет поля m_RendererDataList");
            SetInt(so, "m_DefaultRendererIndex", 0);
            SetInt(so, "m_MainLightRenderingMode", 0);            // направленного света в сцене нет
            SetInt(so, "m_AdditionalLightsRenderingMode", 1);     // точечные источники попиксельно
            SetInt(so, "m_AdditionalLightsPerObjectLimit", lightsPerObject);
            SetBool(so, "m_AdditionalLightShadowsSupported", true);
            SetInt(so, "m_AdditionalLightsShadowmapResolution", 2048); // 2 источника × 6 граней: около 512 на грань, как у веба
            SetBool(so, "m_SoftShadowsSupported", true);
            SetBool(so, "m_SupportsHDR", true);
            SetInt(so, "m_MSAA", 1);
            SetFloat(so, "m_RenderScale", 0.7f);
            SetFloat(so, "m_ShadowDistance", lightsPerObject > 4 ? 60f : 40f);
            SetBool(so, "m_RequireDepthTexture", false);
            SetBool(so, "m_RequireOpaqueTexture", false);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);

            GraphicsSettings.defaultRenderPipeline = urp;
            QualitySettings.renderPipeline = urp;
            int levels = QualitySettings.names.Length;
            int current = QualitySettings.GetQualityLevel();
            for (int i = 0; i < levels; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = urp;
            }
            QualitySettings.SetQualityLevel(current, false);
            AssetDatabase.SaveAssets();
        }

        // ---- материалы: ассеты нужны, чтобы нужные варианты шейдеров попали в сборку ----

        private static void CreateMaterials()
        {
            Shader lit = FindShader("Universal Render Pipeline/Lit");
            Shader unlit = FindShader("Universal Render Pipeline/Unlit");
            Shader particle = FindShader("Universal Render Pipeline/Particles/Unlit");

            var opaque = new Material(lit) { name = "Lit" };
            opaque.SetFloat("_Smoothness", 0.15f);
            Save(opaque);

            // стены и предметы со светом фотонов: карту свечения (атлас света) сцена подставляет при запуске
            var photon = new Material(lit) { name = "LitPhoton" };
            photon.SetFloat("_Smoothness", 0.15f);
            photon.EnableKeyword("_EMISSION");
            photon.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            photon.SetColor("_EmissionColor", Color.white);
            Save(photon);

            var emissive = new Material(lit) { name = "Emissive" };
            emissive.EnableKeyword("_EMISSION");
            emissive.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            emissive.SetColor("_EmissionColor", Color.white * 2f);
            Save(emissive);

            var transparent = new Material(lit) { name = "Transparent" };
            MakeTransparent(transparent, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, 0f);
            transparent.SetFloat("_Smoothness", 0.9f);
            Save(transparent);

            var plain = new Material(unlit) { name = "Unlit" };
            Save(plain);

            var dust = new Material(particle) { name = "Particle" };
            MakeTransparent(dust, BlendMode.SrcAlpha, BlendMode.One, 2f);
            dust.SetColor("_BaseColor", Color.white);
            Save(dust);

            // зал: бетон с тоном и рельефом (плита пола и монолит стен) и вода-зеркало. Варианты шейдера попадают
            // в сборку по этим ассетам, поэтому ключевые слова ставятся здесь, а не при запуске
            Shader concrete = FindShader("BeamBeat/Concrete");
            foreach (string kind in new[] { "Slab", "Monolith" })
            {
                var m = new Material(concrete) { name = "Concrete" + kind };
                m.SetFloat("_Smoothness", 0.22f);
                m.SetFloat("_BumpScale", 1f);
                m.SetFloat("_Parallax", 40f);
                m.EnableKeyword("_EMISSION");
                m.EnableKeyword(kind == "Slab" ? "_TONE_SLAB" : "_TONE_MONOLITH");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                m.SetColor("_EmissionColor", Color.white);
                Save(m);
            }
            var water = new Material(FindShader("BeamBeat/Water")) { name = "Water" };
            Save(water);
        }

        private static Shader FindShader(string name)
        {
            Shader s = Shader.Find(name);
            if (s == null) throw new InvalidOperationException("Нет шейдера «" + name + "»: пакет URP не подключился");
            return s;
        }

        private static void MakeTransparent(Material m, BlendMode src, BlendMode dst, float blendPreset)
        {
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", blendPreset);
            m.SetFloat("_SrcBlend", (float)src);
            m.SetFloat("_DstBlend", (float)dst);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)dst);
            m.SetFloat("_ZWrite", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.SetShaderPassEnabled("DepthOnly", false);
            m.renderQueue = (int)RenderQueue.Transparent;
        }

        private static void Save(Material m)
        {
            AssetDatabase.CreateAsset(m, ResourcesDir + "/" + m.name + ".mat");
        }

        // ---- сцена и настройки сборки ----

        private static void CreateScene(string path, Type component)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject(component.Name);
            go.AddComponent(component);
            if (!EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), path))
            {
                throw new InvalidOperationException("Сцена не сохранилась: " + path);
            }
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(path, true) };
        }

        private static void ConfigureCommon()
        {
            PlayerSettings.companyName = "BeamBeat";
            PlayerSettings.productName = "BeamBeat Unity Spike";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.enableFrameTimingStats = true;
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.runInBackground = true;
            EditorUserBuildSettings.development = false;
        }

        private static void ConfigureAndroid()
        {
            NamedBuildTarget android = NamedBuildTarget.Android;
            PlayerSettings.SetApplicationIdentifier(android, "org.beambeat.unityspike");
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)26; // числом: имена уровней в перечислении меняются между версиями Unity
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            EditorUserBuildSettings.buildAppBundle = false;
        }

        /// <summary>
        /// Зал: своё приложение рядом со стендом замеров, горизонтальный экран в обе стороны. Ввод — старый
        /// Input Manager (джойстик и кнопки на IMGUI): проверяем, что он включён.
        /// </summary>
        private static void ConfigureHallAndroid()
        {
            ConfigureAndroid();
            PlayerSettings.productName = "BeamBeat Hall";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "org.beambeat.hall");
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;

            UnityEngine.Object[] settings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (settings.Length > 0)
            {
                var so = new SerializedObject(settings[0]);
                SerializedProperty input = so.FindProperty("activeInputHandler");
                if (input != null)
                {
                    Debug.Log("BEAMBEAT BUILD ввод: activeInputHandler = " + input.intValue + " (0 — старый Input Manager)");
                    if (input.intValue == 1)
                    {
                        input.intValue = 0;
                        so.ApplyModifiedPropertiesWithoutUndo();
                    }
                }
                else Debug.LogWarning("BEAMBEAT BUILD нет поля activeInputHandler");
            }
        }

        private static void ConfigureMac()
        {
            NamedBuildTarget standalone = NamedBuildTarget.Standalone;
            PlayerSettings.SetApplicationIdentifier(standalone, "org.beambeat.unityspike");
            // сборка под macOS на Linux умеет только Mono; для сравнения цены кадра на GPU это не важно
            PlayerSettings.SetScriptingBackend(standalone, ScriptingImplementation.Mono2x);
            // окно в пропорциях телефона и такое, чтобы влезло в экран ноутбука: 360×780 точек, на Retina это
            // 720×1560 пикселей, почти как 756×1689 у OnePlus при scale=0.7. Размер меняется и аргументами
            // -screen-width / -screen-height
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 360;
            PlayerSettings.defaultScreenHeight = 780;
            PlayerSettings.resizableWindow = true;
            SetMacArchitecture("x64ARM64");
        }

        /// <summary>
        /// Обе архитектуры, чтобы на Apple Silicon шёл родной код без Rosetta. Тип с настройкой живёт в модуле
        /// macOS, которого нет в образе для Android, поэтому ищем его по имени; запасной путь — та же настройка строкой.
        /// </summary>
        private static void SetMacArchitecture(string value)
        {
            EditorUserBuildSettings.SetPlatformSettings("OSXUniversal", "Architecture", value);
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = a.GetType("UnityEditor.OSXStandalone.UserBuildSettings", false);
                PropertyInfo p = t?.GetProperty("architecture", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (p == null || !p.CanWrite) continue;
                try
                {
                    p.SetValue(null, Enum.Parse(p.PropertyType, value, true));
                    Debug.Log($"BEAMBEAT BUILD архитектура macOS: {p.GetValue(null)}");
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("BEAMBEAT BUILD архитектура macOS не задана через модуль: " + (e.InnerException?.Message ?? e.Message));
                }
            }
            Debug.LogWarning("BEAMBEAT BUILD модуль macOS не найден, архитектура задана строкой: " + EditorUserBuildSettings.GetPlatformSettings("OSXUniversal", "Architecture"));
        }

        // ---- помощники: всё по имени, чтобы опечатка дала предупреждение, а не ошибку компиляции ----

        private static object InvokeStatic(string typeName, string method, object[] args)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = a.GetType(typeName, false);
                if (t != null) return InvokeStatic(t, method, args);
            }
            Debug.LogWarning("BEAMBEAT BUILD нет типа " + typeName);
            return null;
        }

        private static object InvokeStatic(Type type, string method, object[] args)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (MethodInfo m in type.GetMethods(flags))
            {
                if (m.Name != method) continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != args.Length) continue;
                bool fits = true;
                for (int i = 0; i < ps.Length && fits; i++)
                {
                    fits = args[i] == null || ps[i].ParameterType.IsInstanceOfType(args[i]);
                }
                if (!fits) continue;
                try
                {
                    return m.Invoke(null, args);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"BEAMBEAT BUILD {type.Name}.{method} упал: {e.InnerException?.Message ?? e.Message}");
                    return null;
                }
            }
            Debug.LogWarning($"BEAMBEAT BUILD нет метода {type.Name}.{method}");
            return null;
        }

        private static SerializedProperty Find(SerializedObject so, string name)
        {
            SerializedProperty p = so.FindProperty(name);
            if (p == null) Debug.LogWarning("BEAMBEAT BUILD у ассета URP нет поля " + name);
            return p;
        }

        private static void SetInt(SerializedObject so, string name, int value)
        {
            SerializedProperty p = Find(so, name);
            if (p != null) p.intValue = value;
        }

        private static void SetBool(SerializedObject so, string name, bool value)
        {
            SerializedProperty p = Find(so, name);
            if (p != null) p.boolValue = value;
        }

        private static void SetFloat(SerializedObject so, string name, float value)
        {
            SerializedProperty p = Find(so, name);
            if (p != null) p.floatValue = value;
        }
    }
}
