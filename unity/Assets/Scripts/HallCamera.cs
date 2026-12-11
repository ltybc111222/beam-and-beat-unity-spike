using System;
using System.Collections.Generic;
using Unity.Cinemachine;
using Unity.Cinemachine.TargetTracking;
using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Зона режиссёрской камеры: прямоугольник на полу с осью, вдоль которой смотрит камера (к источнику).
    /// Center — середина зоны на уровне пола; Axis — горизонтальное направление на дальний конец;
    /// Length — вдоль оси, Width — поперёк; NaveHalf — насколько камера может отойти от оси вбок.
    /// </summary>
    public readonly struct CameraZone
    {
        public readonly string Name;
        public readonly Vector3 Center;
        public readonly Vector3 Axis;
        public readonly float Length;
        public readonly float Width;
        public readonly float NaveHalf;

        public CameraZone(string name, Vector3 center, Vector3 axis, float length, float width, float naveHalf)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("у зоны нет имени", nameof(name));
            axis.y = 0f;
            if (axis.sqrMagnitude < 1e-6f) throw new ArgumentException("ось зоны не горизонтальна", nameof(axis));
            if (length <= 0f || width <= 0f) throw new ArgumentException("размеры зоны должны быть > 0");
            Name = name;
            Center = center;
            Axis = axis.normalized;
            Length = length;
            Width = width;
            NaveHalf = Mathf.Max(0f, naveHalf);
        }

        public Quaternion Rotation => Quaternion.LookRotation(Axis, Vector3.up);

        /// <summary>точка в осях зоны: x — поперёк оси, z — вдоль оси от центра</summary>
        public Vector3 ToLocal(Vector3 world) => Quaternion.Inverse(Rotation) * (world - Center);

        public Vector3 ToWorld(Vector3 local) => Center + Rotation * local;

        public bool Contains(Vector3 world, float margin)
        {
            Vector3 l = ToLocal(world);
            return Mathf.Abs(l.x) <= Width * 0.5f + margin && Mathf.Abs(l.z) <= Length * 0.5f + margin;
        }
    }

    /// <summary>
    /// Режиссёрская камера на Cinemachine: перенос web/src/app/zoneCam.ts по правилам дока «Камера в помещении».
    /// Зона: камера на оси, смотрит вдоль оси на дальний конец (источник), наклона нет, горизонт опущен сдвигом
    /// объектива (физическая камера, LensShift), расстояние до героя — из его роста в кадре (1/HeroFrac высоты).
    /// Поперёк оси камера смещается за героем вдвое слабее и не дальше 1/6 ширины кадра и границы нефа.
    /// Несколько зон: у каждой своя виртуальная камера; активна та, в которой стоит герой (с гистерезисом, чтобы
    /// на пороге не дёргалось). Между зонами по умолчанию склейка (правило «склейка на пороге»), по желанию бленд.
    /// План: виртуальная камера высоко над текущей зоной с узким углом (почти орто), длинная ось зоны по ширине
    /// экрана, дальний конец справа. Переход в план и обратно — EaseInOut 0,6 с.
    /// </summary>
    public sealed class HallCamera
    {
        public const float HeroHeight = 1.75f;
        private const float HFovDeg = 55f;
        private const float Horizon = 0.3f;
        private const float PlanHeight = 150f;
        private const float PlanBlendSeconds = 0.6f;
        /// <summary>герой остаётся в текущей зоне, пока не вышел за её край больше чем на столько, м</summary>
        private const float Hysteresis = 0.5f;
        /// <summary>метка «любая камера» в CustomBlends: в Cinemachine 3.1.8 своя константа internal</summary>
        private const string AnyCamera = "**ANY CAMERA**";
        /// <summary>датчик условной физической камеры: 36×24 мм, кадр вписан по высоте</summary>
        private static readonly Vector2 Sensor = new Vector2(36f, 24f);

        private sealed class Rig
        {
            public CameraZone Zone;
            public CinemachineCamera Cam;
            public CinemachineFollow Follow;
            public Transform Anchor;
        }

        private readonly Camera main;
        private readonly Rig[] rigs;
        private readonly CinemachineCamera plan;
        private int current = -1;
        private float aspect = -1f;
        private float distance;

        /// <summary>доля высоты кадра на героя: 1/HeroFrac (правило 7: 6..8)</summary>
        public float HeroFrac { get; set; } = 7f;

        /// <summary>высота камеры над полом зоны, м (правило 3)</summary>
        public float Height { get; set; } = 2.2f;

        public bool Plan => plan.gameObject.activeSelf;

        /// <summary>камера Unity, которую ведёт Cinemachine: по ней строятся направления джойстика</summary>
        public Camera Output => main;

        public CameraZone CurrentZone => rigs[current].Zone;

        public int CurrentZoneIndex => current;

        /// <summary>смена зоны: индекс новой зоны (вызывается до кадра, в котором она становится живой)</summary>
        public event Action<int> ZoneChanged;

        /// <summary>одна зона по оси +Z (зал)</summary>
        public HallCamera(Camera mainCamera, float hallAxisX, Vector3 hallCenter, float hallLength, float hallWidth, float naveHalfWidth)
            : this(mainCamera, new[]
            {
                new CameraZone("Hall", new Vector3(hallAxisX, hallCenter.y, hallCenter.z), Vector3.forward,
                    hallLength, hallWidth, naveHalfWidth),
            }, Vector3.zero)
        {
        }

        /// <param name="zones">зоны уровня; порядок важен только там, где зоны перекрываются (берётся первая)</param>
        /// <param name="heroStart">где герой в начале: по нему выбирается первая зона</param>
        /// <param name="zoneBlendSeconds">0 — склейка между зонами (правило), больше 0 — бленд EaseInOut</param>
        public HallCamera(Camera mainCamera, IReadOnlyList<CameraZone> zones, Vector3 heroStart, float zoneBlendSeconds = 0f)
        {
            if (mainCamera == null) throw new ArgumentNullException(nameof(mainCamera));
            if (zones == null || zones.Count == 0) throw new ArgumentException("нужна хотя бы одна зона", nameof(zones));
            main = mainCamera;

            // физическая камера нужна ради сдвига объектива; без разрешения брейна режим объектива из
            // CinemachineCamera не применяется, поэтому включаем и то и другое. Брейн один на камеру Unity.
            main.usePhysicalProperties = true;
            main.sensorSize = Sensor;
            main.gateFit = Camera.GateFitMode.Vertical;
            CinemachineBrain brain = main.GetComponent<CinemachineBrain>();
            if (brain == null) brain = main.gameObject.AddComponent<CinemachineBrain>();
            brain.DefaultBlend = zoneBlendSeconds > 0f
                ? new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, zoneBlendSeconds)
                : new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);
            CinemachineBrain.LensModeOverrideSettings mode = brain.LensModeOverride;
            mode.Enabled = true;
            mode.DefaultMode = LensSettings.OverrideModes.Physical;
            brain.LensModeOverride = mode;

            var names = new HashSet<string>();
            rigs = new Rig[zones.Count];
            for (int i = 0; i < zones.Count; i++)
            {
                CameraZone z = zones[i];
                if (!names.Add(z.Name)) throw new ArgumentException("имя зоны повторяется: " + z.Name, nameof(zones));
                rigs[i] = MakeRig(z);
            }

            var planGo = new GameObject("PlanCamera");
            plan = planGo.AddComponent<CinemachineCamera>();
            // план всегда поверх зон, даже если зона сменится, пока он открыт
            plan.Priority = 10;
            planGo.SetActive(false);

            // в план и из плана — всегда плавно, между зонами — как задано выше
            var blends = ScriptableObject.CreateInstance<CinemachineBlenderSettings>();
            var planBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, PlanBlendSeconds);
            blends.CustomBlends = new[]
            {
                new CinemachineBlenderSettings.CustomBlend
                {
                    From = AnyCamera, To = planGo.name, Blend = planBlend,
                },
                new CinemachineBlenderSettings.CustomBlend
                {
                    From = planGo.name, To = AnyCamera, Blend = planBlend,
                },
            };
            brain.CustomBlends = blends;

            Activate(Pick(heroStart));
            Update(heroStart, true);
        }

        private static Rig MakeRig(CameraZone z)
        {
            var anchor = new GameObject("ZoneAnchor " + z.Name).transform;
            var go = new GameObject("ZoneCamera " + z.Name);
            var cam = go.AddComponent<CinemachineCamera>();
            cam.Follow = anchor;
            // без компонента поворота камера держит поворот своего объекта: строго вдоль оси зоны
            go.transform.rotation = z.Rotation;
            var follow = go.AddComponent<CinemachineFollow>();
            TrackerSettings tracker = follow.TrackerSettings;
            tracker.BindingMode = BindingMode.WorldSpace;
            // медленная камера (правило 9): догоняет героя примерно за 0,7 с, как у веба
            tracker.PositionDamping = new Vector3(0.7f, 0.3f, 0.7f);
            follow.TrackerSettings = tracker;
            go.SetActive(false);
            return new Rig { Zone = z, Cam = cam, Follow = follow, Anchor = anchor };
        }

        public void SetPlan(bool on)
        {
            plan.gameObject.SetActive(on);
        }

        /// <summary>каждый кадр до LateUpdate: hero — ноги героя в координатах Unity</summary>
        public void Update(Vector3 hero, bool snap = false)
        {
            int next = Pick(hero);
            bool switched = next != current;
            if (switched) Activate(next);

            float a = main.aspect;
            if (switched || !Mathf.Approximately(a, aspect))
            {
                aspect = a;
                ApplyLenses();
            }

            Rig r = rigs[current];
            CameraZone z = r.Zone;
            float vfov = VFov(aspect);
            distance = HeroFrac * HeroHeight / (2f * Mathf.Tan(vfov * 0.5f));
            float halfW = distance * Mathf.Tan(HFovDeg * 0.5f * Mathf.Deg2Rad);
            float lim = Mathf.Min(halfW / 3f, z.NaveHalf);
            Vector3 l = z.ToLocal(hero);
            float x = Mathf.Clamp(l.x * 0.5f, -lim, lim);
            r.Anchor.position = z.ToWorld(new Vector3(x, Height, l.z));
            // BindingMode.WorldSpace: смещение в мировых осях, поэтому поворачиваем его на ось зоны
            r.Follow.FollowOffset = z.Rotation * new Vector3(0f, 0f, -distance);
            // при склейке камера встаёт на место сразу, без догоняния из старой зоны
            if (snap || switched) r.Cam.ForceCameraPosition(r.Anchor.position + r.Follow.FollowOffset, z.Rotation);
        }

        /// <summary>
        /// Плоскость среза геометрии перед камерой (правило 17): если камера стоит за ближним краем зоны, всё, что
        /// ближе к камере, чем герой минус margin, прятать. Нормаль смотрит от камеры (вперёд по оси):
        /// GetSide(p) == false — точка перед плоскостью, со стороны камеры. Нет среза, если камера внутри зоны.
        /// Плоскость считается по целевой позиции камеры, без учёта демпфирования.
        /// </summary>
        public bool TryGetNearCut(Vector3 hero, float margin, out Plane cut)
        {
            CameraZone z = rigs[current].Zone;
            float heroAlong = z.ToLocal(hero).z;
            float camAlong = heroAlong - distance;
            if (Plan || camAlong >= -z.Length * 0.5f)
            {
                cut = default;
                return false;
            }
            cut = new Plane(z.Axis, z.ToWorld(new Vector3(0f, 0f, heroAlong - margin)));
            return true;
        }

        private int Pick(Vector3 hero)
        {
            // гистерезис: держимся за текущую зону, пока герой не ушёл за край дальше Hysteresis
            if (current >= 0 && rigs[current].Zone.Contains(hero, Hysteresis)) return current;
            for (int i = 0; i < rigs.Length; i++)
            {
                if (rigs[i].Zone.Contains(hero, 0f)) return i;
            }
            // в проходе между зонами ни одна не подходит: оставляем текущую, на старте — ближайшую
            if (current >= 0) return current;
            int best = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < rigs.Length; i++)
            {
                float d = (rigs[i].Zone.Center - hero).sqrMagnitude;
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
            return best;
        }

        private void Activate(int index)
        {
            if (current >= 0) rigs[current].Cam.gameObject.SetActive(false);
            current = index;
            rigs[current].Cam.gameObject.SetActive(true);
            ZoneChanged?.Invoke(index);
        }

        private static float VFov(float aspect)
        {
            return 2f * Mathf.Atan(Mathf.Tan(HFovDeg * 0.5f * Mathf.Deg2Rad) / aspect);
        }

        /// <summary>объективы зависят от соотношения сторон и зоны: пересчёт при повороте экрана и смене зоны</summary>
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
            foreach (Rig r in rigs) r.Cam.Lens = z;

            // план над текущей зоной: смотрит вниз, верх экрана — влево от оси, дальний конец справа.
            // Тот же физический режим, чтобы блендер не переключал тип камеры посреди проезда
            CameraZone zone = rigs[current].Zone;
            Vector3 left = Vector3.Cross(zone.Axis, Vector3.up);
            plan.transform.SetPositionAndRotation(zone.Center + Vector3.up * PlanHeight,
                Quaternion.LookRotation(Vector3.down, left));
            float frameH = Mathf.Max(zone.Width, zone.Length / aspect) * 1.08f;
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
