using System;

namespace BeamBeat.Spike
{
    /// <summary>Сцена стенда из web/tools/export-room.ts. Правая система координат, Y вверх.</summary>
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
