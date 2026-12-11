using System.IO;
using UnityEditor;
using UnityEngine;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Фотосканы CC0 (ambientCG, Poly Haven) в формат плитки бетона, тот же, что у ConcreteBake:
    /// R, G — наклон нормали вдоль осей грани (из NormalGL: x вправо, y вверх), B — зерно цвета (яркость скана,
    /// делённая на среднюю: оттенок задаёт класс материала, скан даёт только рисунок), A — поправка гладкости
    /// (1 − шероховатость относительно средней; 0,5 — без поправки).
    /// Сканы лежат вне Assets, в unity/Scans/&lt;класс&gt;/ (их качает tools/fetch-scans.sh, в git и в зеркало не идут:
    /// так проще соблюдать «арт-бинарники не в репо»). Нет скана — класс берёт процедурную плитку ConcreteBake.
    /// В каталоге класса ищутся файлы *_Color.*, *_NormalGL.*, *_Roughness.* (jpg или png); без цвета или нормали
    /// скан не берётся, без шероховатости A = 0,5. Размер плитки в метрах — файл tile.txt (число), иначе 2.
    /// </summary>
    public static class ScanPack
    {
        public const float DefaultTile = 2f;

        public static string ScansDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Scans"));

        /// <summary>плитка из скана класса или null, если скана нет; tile — размер плитки в метрах</summary>
        public static Texture2D TryPack(string cls, string assetPath, int size, out float tile)
        {
            tile = DefaultTile;
            string dir = Path.Combine(ScansDir, cls);
            if (!Directory.Exists(dir)) return null;
            string color = Find(dir, "_Color"), normal = Find(dir, "_NormalGL"), rough = Find(dir, "_Roughness");
            if (color == null || normal == null)
            {
                Debug.LogWarning($"BEAMBEAT BUILD скан {cls}: нет *_Color или *_NormalGL в {dir}, беру процедурную плитку");
                return null;
            }
            string tileFile = Path.Combine(dir, "tile.txt");
            if (File.Exists(tileFile) && float.TryParse(File.ReadAllText(tileFile).Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t) && t > 0.1f)
            {
                tile = t;
            }

            Texture2D c = Load(color, false), n = Load(normal, true), r = rough != null ? Load(rough, true) : null;
            float meanL = 0f, meanR = 0f;
            var lum = new float[size * size];
            var rgh = new float[size * size];
            var nrm = new Vector2[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    int i = y * size + x;
                    Color cc = c.GetPixelBilinear(u, v);
                    lum[i] = 0.2126f * cc.r + 0.7152f * cc.g + 0.0722f * cc.b;
                    meanL += lum[i];
                    Color nn = n.GetPixelBilinear(u, v);
                    nrm[i] = new Vector2(nn.r * 2f - 1f, nn.g * 2f - 1f);
                    rgh[i] = r != null ? r.GetPixelBilinear(u, v).r : 0.5f;
                    meanR += rgh[i];
                }
            }
            meanL = Mathf.Max(meanL / lum.Length, 1e-3f);
            meanR /= rgh.Length;

            var px = new Color32[size * size];
            for (int i = 0; i < px.Length; i++)
            {
                // множитель цвета в шейдере 0,75 + 0,4·B: B подбирается так, чтобы множитель шёл за яркостью скана
                float g = Mathf.Clamp01((lum[i] / meanL - 0.75f) / 0.4f);
                float s = r != null ? Mathf.Clamp01(0.5f - (rgh[i] - meanR)) : 0.5f;
                px[i] = new Color32(Byte(nrm[i].x * 0.5f + 0.5f), Byte(nrm[i].y * 0.5f + 0.5f), Byte(g), Byte(s));
            }
            Object.DestroyImmediate(c);
            Object.DestroyImmediate(n);
            if (r != null) Object.DestroyImmediate(r);

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = Path.GetFileNameWithoutExtension(assetPath),
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
            };
            tex.SetPixels32(px);
            tex.Apply(true, false);
            EditorUtility.CompressTexture(tex, TextureFormat.ASTC_4x4, TextureCompressionQuality.Best);
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(tex, assetPath);
            Debug.Log($"BEAMBEAT BUILD скан {cls}: {Path.GetFileName(color)}, {size}², плитка {tile} м, формат {tex.format}");
            return tex;
        }

        private static string Find(string dir, string suffix)
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if ((ext == ".jpg" || ext == ".jpeg" || ext == ".png") && name.EndsWith(suffix, System.StringComparison.OrdinalIgnoreCase)) return f;
            }
            return null;
        }

        private static Texture2D Load(string path, bool linear)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, linear) { wrapMode = TextureWrapMode.Repeat };
            if (!tex.LoadImage(File.ReadAllBytes(path), false)) throw new IOException("не читается изображение " + path);
            return tex;
        }

        private static byte Byte(float v)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
        }
    }
}
