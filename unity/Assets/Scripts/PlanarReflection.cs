using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Плоское отражение для воды: вторая камера рисует сцену, отражённую относительно горизонтальной плоскости,
    /// в текстуру пониженного разрешения. Ближняя плоскость проекции косая (Camera.CalculateObliqueMatrix): всё,
    /// что под водой, отсекается самой проекцией, без discard в шейдерах, как у веба после 7227941.
    /// Матрицы ставятся в beginCameraRendering самой камеры отражения: к этому моменту Cinemachine уже поставил
    /// основную камеру на этот кадр. Камера отражения рисуется раньше основной (меньше depth).
    /// </summary>
    public sealed class PlanarReflection : MonoBehaviour
    {
        /// <summary>небольшой зазор над водой: иначе кромка бассейна мерцает</summary>
        private const float ClipOffset = 0.02f;
        private static readonly int GlobalId = Shader.PropertyToID("_BB_PlanarRefl");

        private Camera main;
        private Camera refl;
        private RenderTexture target;
        private Material water;
        private float planeY;
        private float resolution = 0.5f;
        private bool inverted;

        public RenderTexture Target => target;

        /// <summary>отражение рисуется; выключенное не стоит ничего, вода остаётся тёмной</summary>
        public bool On
        {
            get => refl != null && refl.enabled;
            set
            {
                if (refl != null) refl.enabled = value;
                if (water != null && !value) water.SetTexture("_ReflTex", Texture2D.blackTexture);
                else if (water != null) water.SetTexture("_ReflTex", target);
                // то же отражение для луж на полу (Concrete, класс Floor)
                Shader.SetGlobalTexture(GlobalId, value && target != null ? (Texture)target : Texture2D.blackTexture);
            }
        }

        /// <summary>
        /// main — основная камера, y — уровень воды, scale — доля разрешения основной камеры,
        /// cullingMask — что видно в отражении (без самой воды), waterMaterial получает текстуру в _ReflTex.
        /// </summary>
        public void Init(Camera mainCamera, float y, float scale, int cullingMask, Material waterMaterial)
        {
            main = mainCamera;
            planeY = y;
            resolution = scale;
            water = waterMaterial;

            var go = new GameObject("ReflectionCamera");
            go.transform.SetParent(transform, false);
            refl = go.AddComponent<Camera>();
            refl.CopyFrom(main);
            refl.cullingMask = cullingMask;
            refl.depth = main.depth - 1;
            refl.clearFlags = CameraClearFlags.SolidColor;
            refl.backgroundColor = Color.black;
            refl.allowMSAA = false;
            UniversalAdditionalCameraData d = refl.GetUniversalAdditionalCameraData();
            d.renderPostProcessing = false;
            // карты теней URP считает на каждую камеру: в отражении без теней, иначе второй раз вся их цена
            d.renderShadows = false;
            d.requiresDepthTexture = false;
            d.requiresColorTexture = false;
            EnsureTarget();
            On = true;
        }

        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += Begin;
            RenderPipelineManager.endCameraRendering += End;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= End;
            if (inverted) GL.invertCulling = false;
            inverted = false;
        }

        private void OnDestroy()
        {
            if (target != null) target.Release();
        }

        private void EnsureTarget()
        {
            float rs = UniversalRenderPipeline.asset != null ? UniversalRenderPipeline.asset.renderScale : 1f;
            int w = Mathf.Max(64, (int)(Screen.width * rs * resolution));
            int h = Mathf.Max(64, (int)(Screen.height * rs * resolution));
            if (target != null && target.width == w && target.height == h) return;
            if (target != null) target.Release();
            target = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { name = "WaterReflection" };
            refl.targetTexture = target;
            if (water != null && On) water.SetTexture("_ReflTex", target);
            if (On) Shader.SetGlobalTexture(GlobalId, target);
        }

        private void Begin(ScriptableRenderContext context, Camera cam)
        {
            if (cam != refl || main == null) return;
            EnsureTarget();

            // отражение относительно плоскости y = planeY
            var plane = new Vector4(0f, 1f, 0f, -planeY);
            Matrix4x4 mirror = Reflection(plane);
            refl.worldToCameraMatrix = main.worldToCameraMatrix * mirror;
            refl.transform.position = mirror.MultiplyPoint(main.transform.position);

            // плоскость воды в пространстве камеры отражения: всё под ней срезает ближняя плоскость
            Matrix4x4 view = refl.worldToCameraMatrix;
            Vector3 p = new Vector3(0f, planeY + ClipOffset, 0f);
            Vector3 cp = view.MultiplyPoint(p);
            Vector3 cn = view.MultiplyVector(Vector3.up).normalized;
            refl.projectionMatrix = main.projectionMatrix;
            refl.projectionMatrix = refl.CalculateObliqueMatrix(new Vector4(cn.x, cn.y, cn.z, -Vector3.Dot(cp, cn)));

            // зеркальная матрица меняет обход треугольников: иначе вместо лицевых граней рисуются задние
            GL.invertCulling = true;
            inverted = true;
        }

        private void End(ScriptableRenderContext context, Camera cam)
        {
            if (cam != refl || !inverted) return;
            GL.invertCulling = false;
            inverted = false;
        }

        private static Matrix4x4 Reflection(Vector4 p)
        {
            var m = Matrix4x4.identity;
            m.m00 = 1f - 2f * p.x * p.x;
            m.m01 = -2f * p.x * p.y;
            m.m02 = -2f * p.x * p.z;
            m.m03 = -2f * p.w * p.x;
            m.m10 = -2f * p.y * p.x;
            m.m11 = 1f - 2f * p.y * p.y;
            m.m12 = -2f * p.y * p.z;
            m.m13 = -2f * p.w * p.y;
            m.m20 = -2f * p.z * p.x;
            m.m21 = -2f * p.z * p.y;
            m.m22 = 1f - 2f * p.z * p.z;
            m.m23 = -2f * p.w * p.z;
            return m;
        }
    }
}
