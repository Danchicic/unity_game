using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Village.Core;

namespace Village.Debugging
{
    /// <summary>
    /// F9 — слой «отладка коллайдеров» (практика 4–5): каркасы коллайдеров вокруг камеры, цвет по типу
    /// (Box, Sphere, Capsule, Mesh), сводка по типам коллайдеров и Rigidbody (Static / Dynamic / Kinematic)
    /// и подсказка про объект под курсором.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class ColliderOverlay : MonoBehaviour
    {
        public Material lineMaterial;
        public float radius = 90f;
        public int maxColliders = 600;
        public bool visible;

        static readonly Color BoxColor = new(0.3f, 1f, 0.35f);
        static readonly Color SphereColor = new(0.35f, 0.65f, 1f);
        static readonly Color CapsuleColor = new(1f, 0.9f, 0.25f);
        static readonly Color MeshColor = new(1f, 0.35f, 0.9f);
        static readonly Color TriggerColor = new(1f, 1f, 1f, 0.6f);

        readonly Collider[] buffer = new Collider[2048];
        readonly List<Collider> shown = new();
        readonly Dictionary<string, int> colliderCounts = new();
        readonly Dictionary<string, int> bodyCounts = new();
        string hover;
        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle box;

        void OnEnable() => RenderPipelineManager.endCameraRendering += Draw;
        void OnDisable() => RenderPipelineManager.endCameraRendering -= Draw;

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f9Key.wasPressedThisFrame) visible = !visible;
            if (!visible || Camera.main == null) return;

            var cam = Camera.main;
            int count = Physics.OverlapSphereNonAlloc(cam.transform.position + cam.transform.forward * radius * 0.5f, radius, buffer,
                ~0, QueryTriggerInteraction.Collide);
            shown.Clear();
            colliderCounts.Clear();
            bodyCounts.Clear();
            for (int i = 0; i < count && shown.Count < maxColliders; i++)
            {
                var c = buffer[i];
                if (c is TerrainCollider) continue;
                shown.Add(c);
                Increment(colliderCounts, KindOf(c));
                Increment(bodyCounts, c.isTrigger ? "Trigger" : BodyOf(c));
            }

            hover = null;
            var mouse = Mouse.current;
            if (mouse != null && Physics.Raycast(cam.ScreenPointToRay(mouse.position.ReadValue()), out var hit, 500f, ~0, QueryTriggerInteraction.Collide)
                && hit.collider is not TerrainCollider)
                hover = $"{hit.collider.name}: {KindOf(hit.collider)}, {(hit.collider.isTrigger ? "Trigger" : BodyOf(hit.collider))}";
        }

        static void Increment(Dictionary<string, int> dict, string key) => dict[key] = dict.TryGetValue(key, out int n) ? n + 1 : 1;

        public static string KindOf(Collider c) => c switch
        {
            BoxCollider => "Box",
            SphereCollider => "Sphere",
            CapsuleCollider => "Capsule",
            MeshCollider m => m.convex ? "Mesh (convex)" : "Mesh",
            CharacterController => "CharacterController",
            WheelCollider => "Wheel",
            _ => c.GetType().Name,
        };

        public static string BodyOf(Collider c)
        {
            var body = c.attachedRigidbody;
            if (body == null) return "Static";
            return body.isKinematic ? "Kinematic" : "Dynamic";
        }

        void Draw(ScriptableRenderContext context, Camera cam)
        {
            if (!visible || lineMaterial == null || cam != Camera.main) return;
            GL.PushMatrix();
            GL.LoadProjectionMatrix(cam.projectionMatrix);
            GL.modelview = cam.worldToCameraMatrix;
            lineMaterial.SetPass(0);
            GL.Begin(GL.LINES);
            foreach (var c in shown)
            {
                if (c == null) continue;
                GL.Color(c.isTrigger ? TriggerColor : ColorOf(c));
                switch (c)
                {
                    case BoxCollider b: DrawBox(b.transform.localToWorldMatrix, b.center, b.size); break;
                    case SphereCollider s: DrawSphere(s); break;
                    case CapsuleCollider cc: DrawCapsule(cc.transform, cc.center, cc.radius, cc.height, cc.direction); break;
                    case CharacterController ch: DrawCapsule(ch.transform, ch.center, ch.radius, ch.height, 1); break;
                    case MeshCollider m: DrawMesh(m); break;
                    default: DrawBounds(c.bounds); break;
                }
            }
            GL.End();
            GL.PopMatrix();
        }

        static Color ColorOf(Collider c) => c switch
        {
            BoxCollider => BoxColor,
            SphereCollider => SphereColor,
            CapsuleCollider or CharacterController => CapsuleColor,
            MeshCollider => MeshColor,
            _ => Color.white,
        };

        static void Line(Vector3 a, Vector3 b) { GL.Vertex(a); GL.Vertex(b); }

        static void DrawBox(Matrix4x4 m, Vector3 center, Vector3 size)
        {
            Vector3 h = size * 0.5f;
            var p = new Vector3[8];
            for (int i = 0; i < 8; i++)
                p[i] = m.MultiplyPoint3x4(center + new Vector3((i & 1) == 0 ? -h.x : h.x, (i & 2) == 0 ? -h.y : h.y, (i & 4) == 0 ? -h.z : h.z));
            int[] edges = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
            for (int i = 0; i < edges.Length; i += 2) Line(p[edges[i]], p[edges[i + 1]]);
        }

        static void DrawBounds(Bounds b) => DrawBox(Matrix4x4.identity, b.center, b.size);

        static void Circle(Vector3 center, Vector3 axisA, Vector3 axisB, float r, int segments = 24)
        {
            Vector3 prev = center + axisA * r;
            for (int i = 1; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                Vector3 next = center + (axisA * Mathf.Cos(a) + axisB * Mathf.Sin(a)) * r;
                Line(prev, next);
                prev = next;
            }
        }

        static void DrawSphere(SphereCollider s)
        {
            Vector3 c = s.transform.TransformPoint(s.center);
            Vector3 ls = s.transform.lossyScale;
            float r = s.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z));
            Circle(c, Vector3.right, Vector3.up, r);
            Circle(c, Vector3.forward, Vector3.up, r);
            Circle(c, Vector3.right, Vector3.forward, r);
        }

        static void DrawCapsule(Transform t, Vector3 center, float radius, float height, int direction)
        {
            Vector3 axis = direction == 0 ? t.right : direction == 2 ? t.forward : t.up;
            Vector3 ls = t.lossyScale;
            float axisScale = direction == 0 ? ls.x : direction == 2 ? ls.z : ls.y;
            float radialScale = direction == 0 ? Mathf.Max(ls.y, ls.z) : direction == 2 ? Mathf.Max(ls.x, ls.y) : Mathf.Max(ls.x, ls.z);
            float r = radius * Mathf.Abs(radialScale);
            float half = Mathf.Max(0f, height * Mathf.Abs(axisScale) * 0.5f - r);
            Vector3 c = t.TransformPoint(center);
            Vector3 a = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up).normalized;
            Vector3 b = Vector3.Cross(axis, a);
            Vector3 top = c + axis * half, bottom = c - axis * half;
            Circle(top, a, b, r);
            Circle(bottom, a, b, r);
            Line(top + a * r, bottom + a * r); Line(top - a * r, bottom - a * r);
            Line(top + b * r, bottom + b * r); Line(top - b * r, bottom - b * r);
            Circle(top, a, axis, r, 12); Circle(bottom, a, -axis, r, 12);
        }

        static void DrawMesh(MeshCollider m)
        {
            var mesh = m.sharedMesh;
            if (mesh == null || mesh.triangles.Length > 9000) { DrawBounds(m.bounds); return; }
            var v = mesh.vertices;
            var tris = mesh.triangles;
            var mat = m.transform.localToWorldMatrix;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = mat.MultiplyPoint3x4(v[tris[i]]), b = mat.MultiplyPoint3x4(v[tris[i + 1]]), c = mat.MultiplyPoint3x4(v[tris[i + 2]]);
                Line(a, b); Line(b, c); Line(c, a);
            }
        }

        void OnGUI()
        {
            if (!visible || PhotoMode.UiHidden) return;
            box ??= UiStyle.Panel(14);
            var sb = new System.Text.StringBuilder("Коллайдеры рядом с камерой (F9)\n");
            sb.Append("Цвет: Box — зелёный, Sphere — синий, Capsule — жёлтый, Mesh — розовый, триггер — белый\n");
            foreach (var kv in colliderCounts) sb.Append($"  {kv.Key}: {kv.Value}\n");
            sb.Append("Rigidbody: ");
            foreach (var kv in bodyCounts) sb.Append($"{kv.Key} {kv.Value}   ");
            if (hover != null) sb.Append($"\nПод курсором — {hover}");
            GUI.Box(new Rect(10, 10, 620, 170), sb.ToString(), box);
        }
    }
}
