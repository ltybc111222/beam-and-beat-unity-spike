using System.Collections.Generic;
using UnityEngine;

namespace BeamBeat.Spike
{
    public enum BeamKind { Beam, EndSpot, Glint }

    /// <summary>
    /// отрезок луча для картинки: конус от a (радиус ra) до b (радиус rb), координаты стенда. Мягкий конец гаснет
    /// гауссом за собой, жёсткий стыкуется с соседом. Пятно и блик — точка (a == b) радиуса ra.
    /// </summary>
    public struct BeamSeg
    {
        public Vector3 a, b;
        public float ra, rb, gain;
        public bool softA, softB;
        public BeamKind kind;
    }

    /// <summary>
    /// Головоломка зала, перенос web/src/sim/optics.ts (solveOptics) и web/src/sim/puzzle.ts: факел светит в линзу,
    /// линза собирает пучок, зеркало ведёт его к кристаллу, кристалл заряжается, пока мощность на нём выше
    /// NeedE. Считается на CPU пучком 8×8 лучей: правило не зависит от качества картинки и от GPU.
    /// Координаты стенда (правая система, Y вверх). Гонга и поворота зеркала здесь нет: зеркало стоит,
    /// как его выгрузил веб-стенд.
    /// </summary>
    public sealed class HallPuzzle
    {
        /// <summary>мощность луча на кристалле, с которой он начинает заряжаться (как у веба)</summary>
        public const float NeedE = 0.045f;
        public const int BundleN = 8;
        private const int MaxSpecular = 6;
        private const float MinRadius = 0.02f;
        private const int Mirror = 2, Lens = 3;
        /// <summary>конус фонаря: внутри ConeInner° светит полностью, к ConeOuter° гаснет</summary>
        public const float ConeInner = 25f, ConeOuter = 40f;

        private struct BoxRule
        {
            public Vector3 c, h, ax, ay, az;
            public int mat;
            public float focal;
            public float albMean;
        }

        private readonly BoxRule[] boxes;
        private readonly int lens, crystal;
        private readonly float power, colorMean;
        private readonly List<BeamSeg> segments = new List<BeamSeg>();

        public float Charge { get; private set; }
        public bool Lit { get; private set; }
        /// <summary>мощность, дошедшая до кристалла в последнем шаге</summary>
        public float FocusE { get; private set; }
        public float HitFraction { get; private set; }
        /// <summary>главный луч дошёл до кристалла</summary>
        public bool EndsAtCrystal { get; private set; }
        public IReadOnlyList<BeamSeg> Segments => segments;
        public bool Valid => lens >= 0 && crystal >= 0;

        public HallPuzzle(SpikeData data)
        {
            var list = new List<BoxRule>();
            lens = crystal = -1;
            foreach (PrimData p in data.prims)
            {
                if (p.hidden) continue;
                if (p.name == "lens") lens = list.Count;
                if (p.name == "crystal") crystal = list.Count;
                list.Add(new BoxRule
                {
                    c = V(p.c), h = V(p.h), ax = V(p.ax), ay = V(p.ay), az = V(p.az),
                    mat = p.mat, focal = p.focal, albMean = (p.alb[0] + p.alb[1] + p.alb[2]) / 3f,
                });
            }
            boxes = list.ToArray();
            LightData torch = data.lights[0];
            power = torch.power;
            colorMean = (torch.color[0] + torch.color[1] + torch.color[2]) / 3f;
        }

        public void Reset()
        {
            Charge = 0f;
            Lit = false;
        }

        /// <summary>шаг правил: оптика от фонаря (положение и направление, координаты стенда), затем зарядка</summary>
        public void Step(Vector3 torchWeb, Vector3 torchDir, float dt)
        {
            Solve(torchWeb, torchDir.normalized);
            if (Lit) return;
            float rate = FocusE / NeedE;
            Charge = Mathf.Clamp01(Charge + dt * (rate - 1f) * 0.35f);
            if (Charge >= 1f) Lit = true;
        }

        private static Vector3 V(float[] v) => new Vector3(v[0], v[1], v[2]);

        /// <summary>доля света фонаря в направлении d: плавный спад от ConeInner до ConeOuter</summary>
        public static float Cone(Vector3 torchDir, Vector3 d)
        {
            float ang = Vector3.Angle(torchDir, d);
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(ConeInner, ConeOuter, ang));
        }

        private Vector3 Axis(in BoxRule b, int k) => k == 0 ? b.ax : k == 1 ? b.ay : b.az;

        private static float Comp(Vector3 v, int k) => k == 0 ? v.x : k == 1 ? v.y : v.z;

        /// <summary>ближайшее попадание в коробки: номер, t, ось грани k, знак и нормаль (traceBoxes веба)</summary>
        private int Trace(Vector3 o, Vector3 d, out float t, out int k, out int sg, out Vector3 n)
        {
            float best = 1e9f;
            int hit = -1;
            t = 0f; k = 0; sg = 1; n = Vector3.zero;
            for (int i = 0; i < boxes.Length; i++)
            {
                ref BoxRule b = ref boxes[i];
                float tn = -1e9f, tf = 1e9f;
                int kn = 0, sn = 1;
                bool miss = false;
                for (int a = 0; a < 3 && !miss; a++)
                {
                    Vector3 ax = Axis(b, a);
                    float lo = Vector3.Dot(o - b.c, ax);
                    float ld = Vector3.Dot(d, ax);
                    float h = Comp(b.h, a);
                    if (Mathf.Abs(ld) < 1e-9f)
                    {
                        if (Mathf.Abs(lo) > h) miss = true;
                        continue;
                    }
                    float t1 = (-h - lo) / ld, t2 = (h - lo) / ld;
                    float lo1 = Mathf.Min(t1, t2), hi1 = Mathf.Max(t1, t2);
                    if (lo1 > tn) { tn = lo1; kn = a; sn = ld > 0f ? -1 : 1; }
                    tf = Mathf.Min(tf, hi1);
                }
                if (miss || tf < tn || tn <= 1e-4f || tn >= best) continue;
                best = tn;
                hit = i;
                t = tn; k = kn; sg = sn;
                n = Axis(b, kn) * sn;
            }
            return hit;
        }

        /// <summary>тонкая линза: наклон луча меняется на −r/f; новое направление и точка выхода</summary>
        private void ThinLens(in BoxRule l, Vector3 hp, ref Vector3 o, ref Vector3 d)
        {
            Vector3 p = hp - l.c;
            float qx = Vector3.Dot(p, l.ax), qy = Vector3.Dot(p, l.ay);
            float lx = Vector3.Dot(d, l.ax), ly = Vector3.Dot(d, l.ay), lz = Vector3.Dot(d, l.az);
            float sz = lz >= 0f ? 1f : -1f;
            float iz = 1f / Mathf.Max(Mathf.Abs(lz), 1e-4f);
            Vector3 nl = new Vector3(lx * iz - qx / l.focal, ly * iz - qy / l.focal, sz).normalized;
            d = l.ax * nl.x + l.ay * nl.y + l.az * nl.z;
            o = hp + d * ((2f * l.h.z + 2e-3f) / Mathf.Abs(nl.z));
        }

        /// <summary>луч по зеркалам и линзам до первой диффузной коробки: точки излома, где кончился, доля энергии</summary>
        private int FollowSpecular(Vector3 o, Vector3 d, List<Vector3> points, out float keep)
        {
            keep = 1f;
            for (int i = 0; i < MaxSpecular; i++)
            {
                int h = Trace(o, d, out float t, out int k, out int sg, out Vector3 n);
                if (h < 0) return -1;
                Vector3 hp = o + d * t;
                points?.Add(hp);
                ref BoxRule b = ref boxes[h];
                if (b.mat == Mirror && k == 2 && sg > 0)
                {
                    d = Vector3.Reflect(d, n);
                    o = hp + n * 1e-3f;
                    keep *= b.albMean;
                }
                else if (b.mat == Lens && k == 2)
                {
                    ThinLens(b, hp, ref o, ref d);
                    keep *= b.albMean;
                }
                else
                {
                    return h;
                }
            }
            return -1;
        }

        private void Solve(Vector3 light, Vector3 torchDir)
        {
            FocusE = 0f;
            HitFraction = 0f;
            EndsAtCrystal = false;
            segments.Clear();
            if (!Valid) return;
            ref BoxRule l = ref boxes[lens];
            float axisDist = Mathf.Abs(Vector3.Dot(l.c - light, l.az));
            if (axisDist < 0.05f) return;

            // пучок по апертуре: каждая ячейка несёт свой телесный угол
            float energy = 0f;
            int hits = 0;
            float cell = (2f * l.h.x / BundleN) * (2f * l.h.y / BundleN);
            for (int j = 0; j < BundleN; j++)
            {
                for (int i = 0; i < BundleN; i++)
                {
                    float u = ((i + 0.5f) / BundleN * 2f - 1f) * l.h.x, v = ((j + 0.5f) / BundleN * 2f - 1f) * l.h.y;
                    Vector3 to = l.c + l.ax * u + l.ay * v - light;
                    float r2 = to.sqrMagnitude;
                    Vector3 d = to / Mathf.Sqrt(r2);
                    int first = Trace(light, d, out _, out int k, out _, out _);
                    if (first != lens || k != 2) continue;
                    float cone = Cone(torchDir, d);
                    if (cone <= 0f) continue;
                    int end = FollowSpecular(light, d, null, out float keep);
                    if (end != crystal) continue;
                    float solid = cell * Mathf.Abs(Vector3.Dot(d, l.az)) / r2;
                    energy += solid / (4f * Mathf.PI) * keep * cone;
                    hits++;
                }
            }
            FocusE = power * colorMean * energy;
            HitFraction = hits / (float)(BundleN * BundleN);
            BuildSegments(light, torchDir, axisDist);
        }

        /// <summary>
        /// главный луч с радиусом пучка: до линзы расходится от источника, после — по кривизне линзы (сходится
        /// к фокусу или расходится). Яркость до линзы — по конусу фонаря. Блики на линзе и зеркалах, пятно на конце.
        /// </summary>
        private void BuildSegments(Vector3 light, Vector3 torchDir, float axisDist)
        {
            ref BoxRule l = ref boxes[lens];
            Vector3 d0 = (l.c - light).normalized;
            float cone = Cone(torchDir, d0);
            if (cone < 0.02f) return;
            if (Trace(light, d0, out _, out _, out _, out _) != lens) return;
            var points = new List<Vector3>(8);
            int end = FollowSpecular(light, d0, points, out _);
            if (points.Count < 2) return;
            EndsAtCrystal = end == crystal;

            float r0 = Mathf.Min(l.h.x, l.h.y) * 0.9f;
            segments.Add(new BeamSeg { a = light, ra = 0.04f, b = points[0], rb = r0, gain = 0.35f * cone, softA = true });
            float kappa = 1f / l.focal - 1f / axisDist;
            float focusS = kappa > 1e-6f ? 1f / kappa : float.PositiveInfinity;
            float Radius(float s) => Mathf.Max(MinRadius, r0 * Mathf.Abs(1f - s * kappa));
            float sAcc = 0f;
            for (int i = 1; i < points.Count; i++)
            {
                Vector3 a = points[i - 1], b = points[i];
                float len = Vector3.Distance(a, b);
                bool last = i == points.Count - 1;
                if (focusS > sAcc + 1e-3f && focusS < sAcc + len - 1e-3f)
                {
                    Vector3 mid = Vector3.Lerp(a, b, (focusS - sAcc) / len);
                    segments.Add(new BeamSeg { a = a, ra = Radius(sAcc), b = mid, rb = MinRadius, gain = cone });
                    segments.Add(new BeamSeg { a = mid, ra = MinRadius, b = b, rb = Radius(sAcc + len), gain = cone, softB = last });
                }
                else
                {
                    segments.Add(new BeamSeg { a = a, ra = Radius(sAcc), b = b, rb = Radius(sAcc + len), gain = cone, softB = last });
                }
                sAcc += len;
            }
            // блики: линза и зеркала, на которых луч ломается; пятно — куда пришёл
            for (int i = 0; i < points.Count - 1; i++)
            {
                segments.Add(Spot(points[i], 0.16f, 0.25f * cone, BeamKind.Glint));
            }
            float rEnd = Radius(sAcc);
            segments.Add(Spot(points[points.Count - 1], Mathf.Clamp(rEnd * 0.8f, 0.12f, 0.6f), 0.6f * cone, BeamKind.EndSpot));
        }

        private static BeamSeg Spot(Vector3 p, float r, float gain, BeamKind kind) =>
            new BeamSeg { a = p, b = p, ra = r, rb = r, gain = gain, softA = true, softB = true, kind = kind };
    }
}
