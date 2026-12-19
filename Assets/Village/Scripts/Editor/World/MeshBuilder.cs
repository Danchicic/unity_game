using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Сборка процедурных мешей из простых деталей (коробки, скаты крыш, цилиндры, конусы, эллипсоиды) с UV в метрах,
    /// чтобы тайловые материалы Poly Haven ложились без растяжения. Каждой детали задаётся подмеш (= материал),
    /// поэтому дом из десятка деталей рисуется несколькими draw call, а не десятками.
    /// </summary>
    public sealed class MeshBuilder
    {
        readonly List<Vector3> vertices = new();
        readonly List<Vector3> normals = new();
        readonly List<Vector2> uvs = new();
        readonly List<List<int>> submeshes = new();

        /// <summary>Преобразование, применяемое ко всем добавляемым деталям.</summary>
        public Matrix4x4 Matrix = Matrix4x4.identity;

        public int VertexCount => vertices.Count;

        List<int> Sub(int index)
        {
            while (submeshes.Count <= index) submeshes.Add(new List<int>());
            return submeshes[index];
        }

        // Quaternion.operator== сравнивает через скалярное произведение и для default (0,0,0,0) всегда false,
        // поэтому «нет поворота» проверяем по компонентам.
        static Quaternion OrIdentity(Quaternion q) =>
            q.x == 0f && q.y == 0f && q.z == 0f && q.w == 0f ? Quaternion.identity : q;

        int AddVertex(Vector3 p, Vector3 n, Vector2 uv)
        {
            vertices.Add(Matrix.MultiplyPoint3x4(p));
            normals.Add(Matrix.MultiplyVector(n).normalized);
            uvs.Add(uv);
            return vertices.Count - 1;
        }

        /// <summary>Четырёхугольник a-b-c-d по часовой стрелке, если смотреть с лицевой стороны (a — низ-лево, b — верх-лево).</summary>
        public void Quad(int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float uvScale = 1f, Vector2 uvOffset = default)
        {
            Vector3 n = Vector3.Cross(b - a, d - a).normalized;
            float w = (d - a).magnitude * uvScale, h = (b - a).magnitude * uvScale;
            int i0 = AddVertex(a, n, uvOffset);
            int i1 = AddVertex(b, n, uvOffset + new Vector2(0, h));
            int i2 = AddVertex(c, n, uvOffset + new Vector2(w, h));
            int i3 = AddVertex(d, n, uvOffset + new Vector2(w, 0));
            var t = Sub(sub);
            t.Add(i0); t.Add(i1); t.Add(i2);
            t.Add(i0); t.Add(i2); t.Add(i3);
        }

        public void DoubleQuad(int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float uvScale = 1f)
        {
            Quad(sub, a, b, c, d, uvScale);
            Quad(sub, d, c, b, a, uvScale);
        }

        /// <summary>Треугольник по часовой стрелке с планарной проекцией UV.</summary>
        public void Tri(int sub, Vector3 a, Vector3 b, Vector3 c, float uvScale = 1f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a).normalized;
            var t = Sub(sub);
            t.Add(AddVertex(a, n, Planar(a, n) * uvScale));
            t.Add(AddVertex(b, n, Planar(b, n) * uvScale));
            t.Add(AddVertex(c, n, Planar(c, n) * uvScale));
        }

        static Vector2 Planar(Vector3 p, Vector3 n)
        {
            Vector3 a = new(Mathf.Abs(n.x), Mathf.Abs(n.y), Mathf.Abs(n.z));
            if (a.y >= a.x && a.y >= a.z) return new Vector2(p.x, p.z);
            if (a.x >= a.z) return new Vector2(p.z, p.y);
            return new Vector2(p.x, p.y);
        }

        void Face(int sub, Vector3 center, Vector3 right, Vector3 up, float w, float h, float uvScale)
        {
            Vector3 r = right * (w * 0.5f), u = up * (h * 0.5f);
            Quad(sub, center - r - u, center - r + u, center + r + u, center + r - u, uvScale);
        }

        /// <summary>Коробка с центром center и размером size, повёрнутая на rotation (в локальных осях детали).</summary>
        public void Box(int sub, Vector3 center, Vector3 size, Quaternion rotation = default, float uvScale = 1f, bool bottom = false)
        {
            rotation = OrIdentity(rotation);
            Vector3 x = rotation * Vector3.right, y = rotation * Vector3.up, z = rotation * Vector3.forward;
            Vector3 h = size * 0.5f;
            Face(sub, center - z * h.z, x, y, size.x, size.y, uvScale);   // -Z
            Face(sub, center + z * h.z, -x, y, size.x, size.y, uvScale);  // +Z
            Face(sub, center + x * h.x, z, y, size.z, size.y, uvScale);   // +X
            Face(sub, center - x * h.x, -z, y, size.z, size.y, uvScale);  // -X
            Face(sub, center + y * h.y, x, z, size.x, size.z, uvScale);   // +Y
            if (bottom) Face(sub, center - y * h.y, x, -z, size.x, size.z, uvScale);
        }

        /// <summary>Двускатная крыша: конёк вдоль Z. base — центр на уровне карниза, span — ширина по X, length — длина по Z.</summary>
        public void GableRoof(int roofSub, int gableSub, Vector3 baseCenter, float span, float length, float rise, float overhang, float uvScale = 1f)
        {
            float hw = span * 0.5f, hl = length * 0.5f;
            float slope = rise / hw;
            float ex = hw + overhang, ey = -overhang * slope, el = hl + overhang * 0.6f;
            Vector3 ridgeF = baseCenter + new Vector3(0, rise, -el), ridgeB = baseCenter + new Vector3(0, rise, el);
            Vector3 leftF = baseCenter + new Vector3(-ex, ey, -el), leftB = baseCenter + new Vector3(-ex, ey, el);
            Vector3 rightF = baseCenter + new Vector3(ex, ey, -el), rightB = baseCenter + new Vector3(ex, ey, el);

            // Скаты сверху и снизу (видны под свесом).
            DoubleQuad(roofSub, leftF, ridgeF, ridgeB, leftB, uvScale);
            DoubleQuad(roofSub, rightB, ridgeB, ridgeF, rightF, uvScale);

            // Фронтоны в плоскости стен.
            Vector3 gl = baseCenter + new Vector3(-hw, 0, -hl), gr = baseCenter + new Vector3(hw, 0, -hl), gt = baseCenter + new Vector3(0, rise, -hl);
            Tri(gableSub, gl, gt, gr, uvScale);
            Vector3 bl = baseCenter + new Vector3(-hw, 0, hl), br = baseCenter + new Vector3(hw, 0, hl), bt = baseCenter + new Vector3(0, rise, hl);
            Tri(gableSub, br, bt, bl, uvScale);
        }

        /// <summary>Односкатный навес: высокий край по -X.</summary>
        public void ShedRoof(int sub, Vector3 baseCenter, float span, float length, float rise, float overhang, float uvScale = 1f)
        {
            float hw = span * 0.5f + overhang, hl = length * 0.5f + overhang;
            Vector3 a = baseCenter + new Vector3(hw, 0, -hl), b = baseCenter + new Vector3(-hw, rise, -hl);
            Vector3 c = baseCenter + new Vector3(-hw, rise, hl), d = baseCenter + new Vector3(hw, 0, hl);
            DoubleQuad(sub, a, b, c, d, uvScale);
        }

        /// <summary>Цилиндр (ось — локальная Y детали, повёрнутая rotation), основание в center.</summary>
        public void Cylinder(int sub, Vector3 baseCenter, float radius, float height, int segments, Quaternion rotation = default,
            bool caps = true, float uvScale = 1f, float topRadius = -1f)
        {
            rotation = OrIdentity(rotation);
            if (topRadius < 0f) topRadius = radius;
            Vector3 up = rotation * Vector3.up;
            Vector3 top = baseCenter + up * height;
            float circumference = 2f * Mathf.PI * radius;
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2f / segments, a1 = (i + 1) * Mathf.PI * 2f / segments;
                Vector3 d0 = rotation * new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0));
                Vector3 d1 = rotation * new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1));
                Vector3 b0 = baseCenter + d0 * radius, b1 = baseCenter + d1 * radius;
                Vector3 t0 = top + d0 * topRadius, t1 = top + d1 * topRadius;
                Vector3 n0 = d0, n1 = d1;
                float u0 = circumference * i / segments * uvScale, u1 = circumference * (i + 1) / segments * uvScale;
                var t = Sub(sub);
                int i0 = AddVertex(b0, n0, new Vector2(u0, 0));
                int i1 = AddVertex(t0, n0, new Vector2(u0, height * uvScale));
                int i2 = AddVertex(t1, n1, new Vector2(u1, height * uvScale));
                int i3 = AddVertex(b1, n1, new Vector2(u1, 0));
                // Порядок обхода: снаружи по часовой (нормаль наружу).
                t.Add(i0); t.Add(i1); t.Add(i2);
                t.Add(i0); t.Add(i2); t.Add(i3);
                if (caps)
                {
                    if (topRadius > 0.001f) Tri(sub, top, t1, t0, uvScale);
                    Tri(sub, baseCenter, b0, b1, uvScale);
                }
            }
        }

        public void Cone(int sub, Vector3 baseCenter, float radius, float height, int segments, float uvScale = 1f) =>
            Cylinder(sub, baseCenter, radius, height, segments, Quaternion.identity, true, uvScale, 0f);

        /// <summary>Низкополигональный эллипсоид с центром center и полуосями radii.</summary>
        public void Ellipsoid(int sub, Vector3 center, Vector3 radii, int rings = 6, int segments = 8, float uvScale = 1f)
        {
            var t = Sub(sub);
            int start = vertices.Count;
            for (int r = 0; r <= rings; r++)
            {
                float phi = Mathf.PI * r / rings;
                for (int s = 0; s <= segments; s++)
                {
                    float theta = 2f * Mathf.PI * s / segments;
                    var unit = new Vector3(Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta));
                    var p = center + Vector3.Scale(unit, radii);
                    var n = new Vector3(unit.x / radii.x, unit.y / radii.y, unit.z / radii.z).normalized;
                    AddVertex(p, n, new Vector2(theta * radii.x * uvScale, phi * radii.y * uvScale));
                }
            }
            int stride = segments + 1;
            for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = start + r * stride + s, b = a + stride, c = b + 1, d = a + 1;
                t.Add(a); t.Add(d); t.Add(c);
                t.Add(a); t.Add(c); t.Add(b);
            }
        }

        /// <summary>Добавляет готовый меш (все его подмеши со сдвигом индекса подмеша) с текущим Matrix.</summary>
        public void Append(Mesh mesh, int subOffset = 0)
        {
            var v = mesh.vertices;
            var n = mesh.normals;
            var uv = mesh.uv;
            int start = vertices.Count;
            for (int i = 0; i < v.Length; i++)
                AddVertex(v[i], n.Length > i ? n[i] : Vector3.up, uv.Length > i ? uv[i] : Vector2.zero);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var t = Sub(s + subOffset);
                foreach (int index in mesh.GetTriangles(s)) t.Add(start + index);
            }
        }

        public Mesh Build(string name)
        {
            var mesh = new Mesh { name = name };
            if (vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Count;
            for (int i = 0; i < submeshes.Count; i++) mesh.SetTriangles(submeshes[i], i, false);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            mesh.UploadMeshData(false);
            return mesh;
        }

        public int SubmeshCount => submeshes.Count;

        /// <summary>Собирает меш только из непустых подмешей и возвращает соответствующие им материалы из палитры.</summary>
        public Mesh BuildCompact(string name, Material[] palette, out Material[] materials)
        {
            var used = new List<int>();
            for (int i = 0; i < submeshes.Count; i++)
                if (submeshes[i].Count > 0) used.Add(i);

            var mesh = new Mesh { name = name };
            if (vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = used.Count;
            materials = new Material[used.Count];
            for (int i = 0; i < used.Count; i++)
            {
                mesh.SetTriangles(submeshes[used[i]], i, false);
                materials[i] = palette[used[i]];
            }
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }
    }
}
