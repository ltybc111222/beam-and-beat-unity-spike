using UnityEditor;
using UnityEngine;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Запекание рельефа и мелкого зерна бетона в бесшовные текстуры (вместо 12–14 вычислений шума на пиксель
    /// в шейдере — одна выборка). Плитка 6 × 6 м, 1024² (≈6 мм на тексель), мипы и анизотропия 8: вдали рельеф
    /// сам гаснет через мипы, без затухания по расстоянию, поэтому вблизи и в середине зала он резче.
    /// Каналы (линейные): R, G — наклон нормали вдоль осей грани (t, b), 0,5 = ровно; B — множитель цвета
    /// (зерно), A = 1. Шум тот же, что в шейдере (Concrete.shader) и у веба, но решётка завёрнута по периоду плитки,
    /// а частоты округлены до целого числа ячеек на 6 м. Крупный тон (швы, потёки, тёмный низ) в плитку не входит:
    /// он больше плитки и остаётся в шейдере, иначе было бы видно повтор.
    /// </summary>
    public static class ConcreteBake
    {
        public const float Tile = 6f;
        /// <summary>сила рельефа: как у процедурного (0,08 · _BumpScale)</summary>
        private const float Strength = 0.08f;

        public static Texture2D Bake(string path, bool wall, int size)
        {
            var h = new float[size * size];
            var grain = new float[size * size];
            float texel = Tile / size;
            for (int y = 0; y < size; y++)
            {
                float v = y * texel;
                for (int x = 0; x < size; x++)
                {
                    float u = x * texel;
                    h[y * size + x] = wall ? WallHeight(u, v) : FloorHeight(u, v);
                    // мелкое зерно цвета: 37,5 и 13 циклов на метр (в шейдере было 38 и 13)
                    float fine = NoiseP(u * 37.5f, v * 37.5f, 225, 225, 7.1f, 3.3f);
                    float mid = NoiseP(u * 13f, v * 13f, 78, 78, 1.7f, 9.2f);
                    grain[y * size + x] = Mathf.Lerp(0.86f, 1.08f, fine) * Mathf.Lerp(0.92f, 1.05f, mid);
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = System.IO.Path.GetFileNameWithoutExtension(path),
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
            };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                int y0 = (y + size - 1) % size, y1 = (y + 1) % size;
                for (int x = 0; x < size; x++)
                {
                    int x0 = (x + size - 1) % size, x1 = (x + 1) % size;
                    float du = (h[y * size + x1] - h[y * size + x0]) / (2f * texel);
                    float dv = (h[y1 * size + x] - h[y0 * size + x]) / (2f * texel);
                    var n = new Vector3(-Strength * du, -Strength * dv, 1f).normalized;
                    float g = Mathf.Clamp01((grain[y * size + x] - 0.75f) / 0.4f);
                    // A — поправка гладкости (0,5 = без поправки): у процедурной плитки её нет
                    px[y * size + x] = new Color32(Byte(n.x * 0.5f + 0.5f), Byte(n.y * 0.5f + 0.5f), Byte(g), 128);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true, false);
            // ASTC 4×4 (8 бит на тексель): у нормалей блоки покрупнее дают заметные ступени
            EditorUtility.CompressTexture(tex, TextureFormat.ASTC_4x4, TextureCompressionQuality.Best);
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(tex, path);
            Debug.Log($"BEAMBEAT BUILD запекание {path}: {size}², плитка {Tile} м, формат {tex.format}");
            return tex;
        }

        private static byte Byte(float v)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
        }

        /// <summary>стены: зерно 4,5/м, вертикальные гряды опалубки 1,5 × 1/3 на метр, поры 16/м</summary>
        private static float WallHeight(float u, float v)
        {
            float grain = NoiseP(u * 4.5f, v * 4.5f, 27, 27, 0f, 0f);
            float ridge = NoiseP(u * 1.5f, v / 3f, 9, 2, 0f, 4f);
            float pores = NoiseP(u * 16f, v * 16f, 96, 96, 3.7f, 8.1f);
            return 0.45f * grain + 0.9f * ridge + 0.12f * pores;
        }

        /// <summary>пол: волна 2,5/м и 2/3 на метр, мелочь 16/м</summary>
        private static float FloorHeight(float u, float v)
        {
            return 0.55f * NoiseP(u * 2.5f, v * 2.5f, 15, 15, 0f, 0f)
                + 0.45f * NoiseP(u / 1.5f, v / 1.5f, 4, 4, 5.1f, 2.3f)
                + 0.1f * NoiseP(u * 16f, v * 16f, 96, 96, 0f, 0f);
        }

        private static float Hash(float x, float y)
        {
            float s = Mathf.Sin(x * 127.1f + y * 311.7f) * 43758.5453f;
            return s - Mathf.Floor(s);
        }

        /// <summary>шум значений с решёткой, завёрнутой по периоду px × py ячеек; ox, oy — сдвиг узлов решётки</summary>
        private static float NoiseP(float x, float y, int px, int py, float ox, float oy)
        {
            float fx = Mathf.Floor(x), fy = Mathf.Floor(y);
            float tx = x - fx, ty = y - fy;
            int ix = (int)fx, iy = (int)fy;
            float ux = tx * tx * (3f - 2f * tx), uy = ty * ty * (3f - 2f * ty);
            float a = Hash(Wrap(ix, px) + ox, Wrap(iy, py) + oy);
            float b = Hash(Wrap(ix + 1, px) + ox, Wrap(iy, py) + oy);
            float c = Hash(Wrap(ix, px) + ox, Wrap(iy + 1, py) + oy);
            float d = Hash(Wrap(ix + 1, px) + ox, Wrap(iy + 1, py) + oy);
            return Mathf.Lerp(Mathf.Lerp(a, b, ux), Mathf.Lerp(c, d, ux), uy);
        }

        private static int Wrap(int i, int p)
        {
            int m = i % p;
            return m < 0 ? m + p : m;
        }
    }
}
