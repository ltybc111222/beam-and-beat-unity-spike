using UnityEngine;

namespace BeamBeat.Spike
{
    /// <summary>Сетки сцены из коробок стенда: общие для комнаты замеров (SpikeScene) и зала (HallScene).</summary>
    public static class SpikeMesh
    {
        /// <summary>точка из правой системы стенда в левую систему Unity: зеркалим Z</summary>
        public static Vector3 P(float[] v)
        {
            return new Vector3(v[0], v[1], -v[2]);
        }

        /// <summary>то же для вектора Unity в систему стенда и обратно: зеркало по Z само себе обратное</summary>
        public static Vector3 Flip(Vector3 v)
        {
            return new Vector3(v.x, v.y, -v.z);
        }

        /// <summary>
        /// Коробка с uv в атласе света: у каждой грани свой прямоугольник, как в сетке комнаты у веба (roomMesh.ts).
        /// Вершины в местных координатах куба со стороной 1. Местная ось X смотрит против оси ax стенда: так
        /// LookRotation достраивает правую тройку после зеркала по Z, поэтому первая координата со знаком минус.
        /// </summary>
        public static GameObject AtlasBox(string name, int prim, PrimData p, Material m, SpikePhotons photons)
        {
            var verts = new Vector3[24];
            var normals = new Vector3[24];
            var uvs = new Vector2[24];
            var tris = new int[36];
            var q = new float[3];
            var nl = new float[3];
            for (int f = 0; f < 6; f++)
            {
                int k = f >> 1, u = SpikePhotons.UAxis(k), v = SpikePhotons.VAxis(k);
                float sg = f % 2 == 0 ? 1f : -1f;
                nl[0] = nl[1] = nl[2] = 0f;
                nl[k] = sg;
                var normal = new Vector3(-nl[0], nl[1], nl[2]);
                for (int c = 0; c < 4; c++)
                {
                    float cu = c == 1 || c == 2 ? 1f : 0f, cv = c >= 2 ? 1f : 0f;
                    q[k] = sg * 0.5f;
                    q[u] = cu - 0.5f;
                    q[v] = cv - 0.5f;
                    verts[f * 4 + c] = new Vector3(-q[0], q[1], q[2]);
                    normals[f * 4 + c] = normal;
                    uvs[f * 4 + c] = photons.FaceUv(prim, f, cu, cv);
                }
                // лицевая сторона у Unity: (b − a) × (c − a) смотрит по нормали
                int a0 = f * 4;
                bool keep = Vector3.Dot(Vector3.Cross(verts[a0 + 1] - verts[a0], verts[a0 + 2] - verts[a0]), normal) > 0f;
                int[] order = keep ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 };
                for (int i = 0; i < 6; i++) tris[f * 6 + i] = a0 + order[i];
            }
            var mesh = new Mesh { name = name + "-atlas", vertices = verts, normals = normals, uv = uvs, triangles = tris };
            mesh.RecalculateBounds();

            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = m;
            go.transform.SetPositionAndRotation(P(p.c), Quaternion.LookRotation(P(p.az), P(p.ay)));
            go.transform.localScale = new Vector3(p.h[0], p.h[1], p.h[2]) * 2f;
            return go;
        }

        /// <summary>коробка без атласа света: штатный куб Unity с uv 0..1 на каждой грани</summary>
        public static GameObject Box(string name, PrimData p, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetPositionAndRotation(P(p.c), Quaternion.LookRotation(P(p.az), P(p.ay)));
            go.transform.localScale = new Vector3(p.h[0], p.h[1], p.h[2]) * 2f;
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }
    }
}
