using Unity.Cinemachine;
using Unity.Cinemachine.TargetTracking;
using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Режиссёрская камера зала на Cinemachine: перенос web/src/app/zoneCam.ts по правилам дока «Камера в помещении».
    /// Зона: камера на оси зала, смотрит вдоль оси на дальний конец (источник), наклона нет, горизонт опущен сдвигом
    /// объектива (физическая камера, LensShift), расстояние до героя — из его роста в кадре (1/HeroFrac высоты).
    /// Поперёк оси камера смещается за героем вдвое слабее и не дальше 1/6 ширины кадра.
    /// План: вторая виртуальная камера высоко над залом с узким углом (почти ортографический вид), длинная ось зала
    /// по ширине экрана, дальний конец справа. Переход — штатный блендер Cinemachine, 0,6 с.
    /// Координаты здесь Unity: дальний конец зала в +Z.
    /// </summary>
    public sealed class HallCamera
    {
        public const float HeroHeight = 1.75f;
        private const float HFovDeg = 55f;
        private const float Horizon = 0.3f;
        private const float PlanHeight = 150f;
        private const float BlendSeconds = 0.6f;
        /// <summary>датчик условной физической камеры: 36×24 мм, кадр вписан по высоте</summary>
        private static readonly Vector2 Sensor = new Vector2(36f, 24f);

        private readonly Camera main;
        private readonly CinemachineCamera zone;
        private readonly CinemachineCamera plan;
        private readonly CinemachineFollow follow;
        private readonly Transform anchor;
        private readonly float axisX;
        private readonly Vector3 planCenter;
        private readonly float spanLong;
        private readonly float spanShort;
        private float aspect = -1f;

        /// <summary>доля высоты кадра на героя: 1/HeroFrac (правило 7: 6..8)</summary>
        public float HeroFrac { get; set; } = 7f;

        /// <summary>высота камеры над полом, м (правило 3)</summary>
        public float Height { get; set; } = 2.2f;

        public bool Plan => plan.gameObject.activeSelf;

        /// <summary>камера Unity, которую ведёт Cinemachine: по ней строятся направления джойстика</summary>
        public Camera Output => main;

        public HallCamera(Camera mainCamera, float hallAxisX, Vector3 hallCenter, float hallLength, float hallWidth)
        {
            main = mainCamera;
            axisX = hallAxisX;
            planCenter = hallCenter;
            spanLong = hallLength;
            spanShort = hallWidth;

            // физическая камера нужна ради сдвига объектива; без разрешения брейна режим объектива из
            // CinemachineCamera не применяется, поэтому включаем и то и другое
            main.usePhysicalProperties = true;
            main.sensorSize = Sensor;
            main.gateFit = Camera.GateFitMode.Vertical;
            CinemachineBrain brain = main.gameObject.AddComponent<CinemachineBrain>();
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, BlendSeconds);
            CinemachineBrain.LensModeOverrideSettings mode = brain.LensModeOverride;
            mode.Enabled = true;
            mode.DefaultMode = LensSettings.OverrideModes.Physical;
            brain.LensModeOverride = mode;

            anchor = new GameObject("ZoneAnchor").transform;

            var zoneGo = new GameObject("ZoneCamera");
            zone = zoneGo.AddComponent<CinemachineCamera>();
            zone.Follow = anchor;
            // без компонента поворота камера держит поворот своего объекта: строго вдоль оси зала
            zoneGo.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            follow = zoneGo.AddComponent<CinemachineFollow>();
            TrackerSettings tracker = follow.TrackerSettings;
            tracker.BindingMode = BindingMode.WorldSpace;
            // медленная камера (правило 9): догоняет героя примерно за 0,7 с, как у веба
            tracker.PositionDamping = new Vector3(0.7f, 0.3f, 0.7f);
            follow.TrackerSettings = tracker;

            var planGo = new GameObject("PlanCamera");
            plan = planGo.AddComponent<CinemachineCamera>();
            // смотрит вниз, верх экрана — к −X: длинная ось зала (Z) ложится по ширине, дальний конец справа
            planGo.transform.SetPositionAndRotation(new Vector3(planCenter.x, PlanHeight, planCenter.z),
                Quaternion.LookRotation(Vector3.down, Vector3.left));
            planGo.SetActive(false);

            Update(Vector3.zero, true);
        }

        public void SetPlan(bool on)
        {
            plan.gameObject.SetActive(on);
        }

        /// <summary>каждый кадр до LateUpdate: hero — ноги героя в координатах Unity</summary>
        public void Update(Vector3 hero, bool snap = false)
        {
            float a = main.aspect;
            if (!Mathf.Approximately(a, aspect))
            {
                aspect = a;
                ApplyLenses();
            }
            float vfov = VFov(aspect);
            float d = HeroFrac * HeroHeight / (2f * Mathf.Tan(vfov * 0.5f));
            float halfW = d * Mathf.Tan(HFovDeg * 0.5f * Mathf.Deg2Rad);
            float x = axisX + Mathf.Clamp((hero.x - axisX) * 0.5f, -halfW / 3f, halfW / 3f);
            anchor.position = new Vector3(x, Height, hero.z);
            follow.FollowOffset = new Vector3(0f, 0f, -d);
            if (snap) zone.ForceCameraPosition(anchor.position + follow.FollowOffset, zone.transform.rotation);
        }

        private static float VFov(float aspect)
        {
            return 2f * Mathf.Atan(Mathf.Tan(HFovDeg * 0.5f * Mathf.Deg2Rad) / aspect);
        }

        /// <summary>объективы зависят от соотношения сторон: пересчёт при повороте экрана</summary>
        private void ApplyLenses()
        {
            LensSettings z = LensSettings.Default;
            z.ModeOverride = LensSettings.OverrideModes.Physical;
            z.FieldOfView = VFov(aspect) * Mathf.Rad2Deg;
            z.NearClipPlane = 0.3f;
            z.FarClipPlane = 140f;
            LensSettings.PhysicalSettings zp = z.PhysicalProperties;
            zp.SensorSize = Sensor;
            zp.GateFit = Camera.GateFitMode.Vertical;
            // горизонт в 30 % от низа кадра: объектив сдвинут вверх на 0,5 − 0,3 высоты кадра
            zp.LensShift = new Vector2(0f, 0.5f - Horizon);
            z.PhysicalProperties = zp;
            zone.Lens = z;

            // план: тот же физический режим, чтобы блендер не переключал тип камеры посреди проезда
            float frameH = Mathf.Max(spanShort, spanLong / aspect) * 1.08f;
            LensSettings p = z;
            p.FieldOfView = 2f * Mathf.Atan(frameH * 0.5f / PlanHeight) * Mathf.Rad2Deg;
            p.NearClipPlane = PlanHeight - 40f;
            p.FarClipPlane = PlanHeight + 20f;
            LensSettings.PhysicalSettings pp = p.PhysicalProperties;
            pp.LensShift = Vector2.zero;
            p.PhysicalProperties = pp;
            plan.Lens = p;
        }
    }
}
