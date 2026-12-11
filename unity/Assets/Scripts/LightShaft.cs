using UnityEngine;
using UnityEngine.Rendering;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Видимый столб света под щелью верхнего света (шейдер BeamBeat/Shaft): наклонная призма от щели до пола
    /// по направлению света, яркость — аналитическая длина пути взгляда внутри неё. Щель, направление и цвет — те же
    /// глобальные _BB_SkySlit / _BB_SkyDir / _BB_SkyColor, что у пыли.
    /// </summary>
    public static class LightShaft
    {
        /// <param name="slit">minX, maxX, minZ, maxZ щели в координатах Unity</param>
        /// <param name="dir">направление света из щели (вниз)</param>
        /// <param name="wallZ">z стены торца: столб не заходит за неё</param>
        public static Renderer Create(Material source, Vector4 slit, float top, Vector3 dir, float bottom, float wallZ, float density)
        {
            if (source == null || dir.y > -0.05f) return null;
            float kx = dir.x / dir.y, kz = dir.z / dir.y;

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh src = cube.GetComponent<MeshFilter>().sharedMesh;
            Object.Destroy(cube);

            // единичный куб → коробка в сдвинутых координатах → мир: сдвиг линейный с определителем 1, обход граней
            // сохраняется, поэтому Cull Back рисует ближние грани
            Vector3[] v = src.vertices;
            var lo = new Vector3(slit.x, bottom, slit.z);
            var hi = new Vector3(slit.y, top, slit.w);
            for (int i = 0; i < v.Length; i++)
            {
                var q = new Vector3(Mathf.Lerp(lo.x, hi.x, v[i].x + 0.5f), Mathf.Lerp(lo.y, hi.y, v[i].y + 0.5f), Mathf.Lerp(lo.z, hi.z, v[i].z + 0.5f));
                v[i] = new Vector3(q.x + kx * (q.y - top), q.y, q.z + kz * (q.y - top));
            }
            var mesh = new Mesh { name = "LightShaft", vertices = v, triangles = src.triangles };
            mesh.RecalculateBounds();

            var go = new GameObject("LightShaft");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            var m = new Material(source) { name = "LightShaft" };
            m.SetFloat("_Density", density);
            m.SetVector("_ShaftLimits", new Vector4(bottom, wallZ, 0.8f, 0f));
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r;
        }
    }
}
