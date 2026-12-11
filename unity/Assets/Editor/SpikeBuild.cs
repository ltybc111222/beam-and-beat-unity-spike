using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Сборка Unity-половины спайка без редактора: всё, что обычно настраивают мышкой (конвейер URP, материалы,
    /// сцена, настройки Android), создаётся здесь кодом. Запускает GitHub Actions (GameCI):
    ///   -executeMethod BeamBeat.Spike.EditorTools.SpikeBuild.Android -customBuildPath build/Android/Android.apk
    /// Проект писался без редактора под рукой, поэтому всё, в чём нет уверенности, сделано через поиск по имени
    /// с предупреждением в журнале, а не через прямой вызов: опечатка в имени не ломает компиляцию.
    /// </summary>
    public static class SpikeBuild
    {
        private const string SettingsDir = "Assets/Settings";
        private const string ResourcesDir = "Assets/Resources/Spike";
        private const string ScenePath = "Assets/Spike.unity";
        private const string UrpPackage = "Packages/com.unity.render-pipelines.universal";

        public static void Android()
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                Directory.CreateDirectory(ResourcesDir);
                AssetDatabase.Refresh();

                ConfigurePipeline();
                CreateMaterials();
                CreateScene();
                ConfigurePlayer();
                AssetDatabase.SaveAssets();

                string output = Arg("-customBuildPath") ?? "build/Android/Android.apk";
                if (!output.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) output += ".apk";
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));

                var options = new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = output,
                    target = BuildTarget.Android,
                    targetGroup = BuildTargetGroup.Android,
                    options = BuildOptions.None,
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                BuildSummary s = report.summary;
                Debug.Log($"BEAMBEAT BUILD {s.result}: {s.outputPath}, {s.totalSize / (1024 * 1024)} МБ, {s.totalTime.TotalSeconds:F0} с, ошибок {s.totalErrors}");
                if (s.result != BuildResult.Succeeded) EditorApplication.Exit(1);
            }
            catch (Exception e)
            {
                Debug.LogError("BEAMBEAT BUILD упала: " + e);
                EditorApplication.Exit(1);
            }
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

        private static void ConfigurePipeline()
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
            SetInt(so, "m_AdditionalLightsPerObjectLimit", 4);
            SetBool(so, "m_AdditionalLightShadowsSupported", true);
            SetInt(so, "m_AdditionalLightsShadowmapResolution", 2048); // 2 источника × 6 граней: около 512 на грань, как у веба
            SetBool(so, "m_SoftShadowsSupported", true);
            SetBool(so, "m_SupportsHDR", true);
            SetInt(so, "m_MSAA", 1);
            SetFloat(so, "m_RenderScale", 0.7f);
            SetFloat(so, "m_ShadowDistance", 40f);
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

        private static void CreateScene()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("Spike");
            go.AddComponent<SpikeScene>();
            if (!EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath))
            {
                throw new InvalidOperationException("Сцена не сохранилась: " + ScenePath);
            }
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        private static void ConfigurePlayer()
        {
            NamedBuildTarget android = NamedBuildTarget.Android;
            PlayerSettings.companyName = "BeamBeat";
            PlayerSettings.productName = "BeamBeat Unity Spike";
            PlayerSettings.SetApplicationIdentifier(android, "org.beambeat.unityspike");
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)26; // числом: имена уровней в перечислении меняются между версиями Unity
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            PlayerSettings.enableFrameTimingStats = true;
            PlayerSettings.SplashScreen.show = false;
            EditorUserBuildSettings.development = false;
            EditorUserBuildSettings.buildAppBundle = false;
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
