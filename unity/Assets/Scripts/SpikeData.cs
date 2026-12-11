using System;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Сцена из web/tools/export-room.ts. Правая система координат, Y вверх. Поля после lit есть только у новых
    /// выгрузок (зал): у room.json их нет, JsonUtility оставляет значения по умолчанию.
    /// </summary>
    [Serializable]
    public class SpikeData
    {
        public PrimData[] prims;
        /// <summary>подвижные примитивы для трассировки фотонов: герой, рукоять и пламя факела</summary>
        public DynData[] dynamics;
        public PoolData pool;
        public HeroData hero;
        public LightData[] lights;
        public float focusE;
        public bool lit;
        /// <summary>раскладка: stand, kit, hall</summary>
        public string layout;
        /// <summary>где герой стоит в начале (x, z, поворот в радианах, как у веба)</summary>
        public PlaceData start;
        /// <summary>где стоял герой, когда снимали dynamics</summary>
        public PlaceData heroAt;
        /// <summary>факел относительно героя в его местной системе</summary>
        public float[] torchOffset;
        /// <summary>щель верхнего света: только картинка</summary>
        public SkylightData skylight;
        /// <summary>свободные источники: только картинка, без теней</summary>
        public AccentData[] accents;
    }

    [Serializable]
    public class PlaceData
    {
        public float x;
        public float z;
        public float yaw;
    }

    [Serializable]
    public class SkylightData
    {
        public float minX;
        public float maxX;
        public float minZ;
        public float maxZ;
        /// <summary>высота потолка, м</summary>
        public float y;
        public float[] dir;
        public float[] color;
    }

    [Serializable]
    public class AccentData
    {
        public float[] pos;
        public float[] color;
        public float radius;
        /// <summary>площадь светящейся плоскости, м²; 0 — точка</summary>
        public float area;
    }

    [Serializable]
    public class PrimData
    {
        public string name;
        public float[] c;
        public float[] h;
        public float[] ax;
        public float[] ay;
        public float[] az;
        public float[] alb;
        /// <summary>0 матовый, 1 светящийся, 2 зеркало, 3 линза, 4 кристалл</summary>
        public int mat;
        public bool hidden;
        public bool shell;
        /// <summary>фокус тонкой линзы, м</summary>
        public float focal;
        /// <summary>герой сквозь него не проходит</summary>
        public bool obstacle;
        /// <summary>потолок: в плане сверху не рисуется</summary>
        public bool ceiling;
        /// <summary>0 простая, 1 бетон, 2 камень, 3 небо, 4 стекло, 5 плита пола, 6 монолит</summary>
        public int surface;
    }

    [Serializable]
    public class DynData
    {
        public float[] c;
        public float[] h;
        public float[] ax;
        public float[] ay;
        public float[] az;
        public float[] alb;
        public int mat;
        /// <summary>0 коробка, 1 эллипсоид</summary>
        public int shape;
        public bool shell;
    }

    [Serializable]
    public class PoolData
    {
        public float minX;
        public float minZ;
        public float maxX;
        public float maxZ;
        public float level;
    }

    [Serializable]
    public class HeroData
    {
        public float[] c;
        public float[] h;
    }

    [Serializable]
    public class LightData
    {
        public float[] pos;
        public float[] color;
        public float power;
        /// <summary>не мерцает вместе с факелом</summary>
        public bool steady;
    }
}
