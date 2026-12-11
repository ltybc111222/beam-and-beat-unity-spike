using System;
using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>Выветривание коробки из данных уровня. Нули — сухо и чисто.</summary>
    [Serializable]
    public struct Weathering
    {
        /// <summary>высота мокрого низа стены от низа коробки, м (кромка волнистая ±15 %, над ней соль)</summary>
        public float wetHeight;
        /// <summary>потёки сверху вниз, 0..1; под щелью верхнего света они есть всегда</summary>
        public float streaks;
        /// <summary>лужи на полу (только Floor), доля 0..1: в луже зеркало воды, вокруг влажный ореол</summary>
        public float puddles;

        public Weathering(float wetHeight, float streaks, float puddles)
        {
            this.wetHeight = wetHeight;
            this.streaks = streaks;
            this.puddles = puddles;
        }
    }

    /// <summary>
    /// Материалы уровней: постоянные имена в Resources/Spike (их создаёт SpikeBuild.CreateMaterials) и выветривание
    /// по коробке. Бетонные классы — шейдер BeamBeat/Concrete; модуль щитов 1,8 × 0,9 м: пролёты уровня кратны 1,8,
    /// высоты кратны 0,9. Цвет бетонных классов задаёт материал, а не данные уровня.
    /// Карта света фотонов (если есть) подставляется в _EmissionMap у любого из них, как у LitPhoton.
    /// </summary>
    public static class SurfaceMaterials
    {
        /// <summary>пол: плиты 1,8 м с пропилами, лужи</summary>
        public const string Floor = "Floor";
        /// <summary>стены и потолок щитовой опалубки 1,8 × 0,9 м со стяжками</summary>
        public const string Formwork = "Formwork";
        /// <summary>гладкий литой монолит со швами заливки: пилоны, опоры</summary>
        public const string Pylon = "Pylon";
        /// <summary>полированный тёмный камень барабанами по 0,9 м: колонны, облицовка</summary>
        public const string PolishedStone = "PolishedStone";
        /// <summary>светлый гладкий бетон: плиты, двери</summary>
        public const string SmoothConcrete = "SmoothConcrete";
        /// <summary>полированный тёмный камень: цоколь, постамент, борт бассейна</summary>
        public const string Plinth = "Plinth";
        /// <summary>тёмный металл: рамы</summary>
        public const string DarkMetal = "DarkMetal";
        /// <summary>латунь приборов</summary>
        public const string Brass = "Brass";
        /// <summary>цветное стекло, полупрозрачное</summary>
        public const string GlassAmber = "GlassAmber";
        public const string GlassBlue = "GlassBlue";

        public static readonly string[] All =
            { Floor, Formwork, Pylon, PolishedStone, SmoothConcrete, Plinth, DarkMetal, Brass, GlassAmber, GlassBlue };

        /// <summary>бетонные классы (шейдер BeamBeat/Concrete): к ним применимо выветривание</summary>
        public static bool IsConcrete(string name)
        {
            return name == Floor || name == Formwork || name == Pylon || name == PolishedStone || name == SmoothConcrete;
        }

        private static readonly int WetHeightId = Shader.PropertyToID("_OcclusionStrength");
        private static readonly int StreaksId = Shader.PropertyToID("_ClearCoatMask");
        private static readonly int PuddlesId = Shader.PropertyToID("_ClearCoatSmoothness");
        private static readonly int ReliefId = Shader.PropertyToID("_BumpScale");

        /// <summary>Resources/Spike/&lt;name&gt;; null и ошибка в журнал, если такого нет</summary>
        public static Material Load(string name)
        {
            Material m = Resources.Load<Material>("Spike/" + name);
            if (m == null) Debug.LogError("BEAMBEAT ERROR нет материала Resources/Spike/" + name);
            return m;
        }

        /// <summary>
        /// Выветривание на материал коробки. Материал должен быть своим у коробки (renderer.material), иначе
        /// значения лягут на все коробки с этим материалом.
        /// </summary>
        public static void Apply(Material instance, Weathering w)
        {
            if (instance == null) return;
            instance.SetFloat(WetHeightId, Mathf.Max(0f, w.wetHeight));
            instance.SetFloat(StreaksId, Mathf.Clamp01(w.streaks));
            instance.SetFloat(PuddlesId, Mathf.Clamp01(w.puddles));
        }

        /// <summary>сила мелкого рельефа по умолчанию у класса (кнопка «Рельеф» включает и выключает её)</summary>
        public static float DefaultRelief(string name)
        {
            switch (name)
            {
                case Floor: return 0.5f;
                case Formwork: return 0.6f;
                case Pylon: return 0.25f;
                case SmoothConcrete: return 0.2f;
                default: return 0f;
            }
        }

        public static void SetRelief(Material instance, string name, bool on)
        {
            if (instance != null) instance.SetFloat(ReliefId, on ? DefaultRelief(name) : 0f);
        }
    }
}
