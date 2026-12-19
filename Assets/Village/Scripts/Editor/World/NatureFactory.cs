using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.AI;
using Village.Characters;
using Village.Life;
using Village.Transforms;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>Деревья (префабы для деревьев террейна, с LOD и Capsule Collider ствола) и житель-манекен.</summary>
    [NoAutoStaticsCleanup]
    public static class NatureFactory
    {
        public enum TreeKind { Birch, Spruce, Pine, Apple }

        public static GameObject TreePrefab(TreeKind kind)
        {
            var lod0 = new MeshBuilder();
            var lod1 = new MeshBuilder();
            Material trunk = kind == TreeKind.Birch ? M.BirchBark : M.Bark;
            Material leaves = M.Leaves((int)kind);
            float trunkRadius;
            switch (kind)
            {
                case TreeKind.Birch:
                    trunkRadius = 0.16f;
                    lod0.Cylinder(0, Vector3.zero, trunkRadius, 9f, 8, default, false, 1f, 0.06f);
                    var rnd = new System.Random(7);
                    for (int i = 0; i < 6; i++)
                    {
                        var c = new Vector3(((float)rnd.NextDouble() - 0.5f) * 2.2f, 6.2f + i * 0.75f, ((float)rnd.NextDouble() - 0.5f) * 2.2f);
                        lod0.Ellipsoid(1, c, new Vector3(1.7f, 1.4f, 1.7f) * (1.1f - i * 0.08f), 5, 8);
                    }
                    lod1.Cylinder(0, Vector3.zero, trunkRadius, 7f, 5, default, false, 1f, 0.06f);
                    lod1.Ellipsoid(1, new Vector3(0, 8f, 0), new Vector3(2.4f, 2.8f, 2.4f), 4, 6);
                    break;
                case TreeKind.Spruce:
                    trunkRadius = 0.22f;
                    lod0.Cylinder(0, Vector3.zero, trunkRadius, 3f, 6, default, false);
                    for (int i = 0; i < 6; i++)
                    {
                        float y = 1.2f + i * 2.1f, r = 3.0f - i * 0.45f;
                        lod0.Cone(1, new Vector3(0, y, 0), r, 3.4f - i * 0.2f, 9);
                    }
                    lod1.Cylinder(0, Vector3.zero, trunkRadius, 2f, 4, default, false);
                    lod1.Cone(1, new Vector3(0, 1.2f, 0), 3.0f, 13.5f, 6);
                    break;
                case TreeKind.Pine:
                    trunkRadius = 0.25f;
                    lod0.Cylinder(0, Vector3.zero, trunkRadius, 13f, 7, default, false, 1f, 0.12f);
                    lod0.Ellipsoid(1, new Vector3(0.4f, 12.5f, 0), new Vector3(2.6f, 1.5f, 2.4f), 5, 8);
                    lod0.Ellipsoid(1, new Vector3(-0.8f, 11.2f, 0.6f), new Vector3(2f, 1.1f, 1.8f), 5, 8);
                    lod0.Ellipsoid(1, new Vector3(0.2f, 14f, -0.4f), new Vector3(1.8f, 1.1f, 1.7f), 5, 8);
                    lod1.Cylinder(0, Vector3.zero, trunkRadius, 12f, 4, default, false);
                    lod1.Ellipsoid(1, new Vector3(0, 12.6f, 0), new Vector3(2.8f, 2f, 2.6f), 4, 6);
                    break;
                default:
                    trunkRadius = 0.14f;
                    lod0.Cylinder(0, Vector3.zero, trunkRadius, 2.2f, 7, default, false, 1f, 0.1f);
                    lod0.Ellipsoid(1, new Vector3(0, 3.2f, 0), new Vector3(2.1f, 1.7f, 2.1f), 6, 9);
                    lod0.Ellipsoid(1, new Vector3(0.9f, 2.7f, 0.5f), new Vector3(1.3f, 1.1f, 1.3f), 5, 8);
                    lod0.Ellipsoid(1, new Vector3(-0.8f, 2.8f, -0.6f), new Vector3(1.3f, 1.1f, 1.3f), 5, 8);
                    lod1.Cylinder(0, Vector3.zero, trunkRadius, 2f, 4, default, false);
                    lod1.Ellipsoid(1, new Vector3(0, 3.1f, 0), new Vector3(2.4f, 1.9f, 2.4f), 4, 6);
                    break;
            }

            string name = $"Tree_{kind}";
            var go = BuildingFactory.Assemble(name, new[] { trunk, leaves }, lod0, lod1, 0.2f, 0.012f);
            // Дальний LOD — один материал вместо двух: ствол и крона берут цвет из палитры по UV.
            var far = go.transform.Find("LOD1").GetComponent<MeshRenderer>();
            far.GetComponent<MeshFilter>().sharedMesh = M.SaveMesh(FarTreeMesh(lod1, name + "_LOD1", trunk, leaves), name + "_LOD1");
            far.sharedMaterials = new[] { M.TreeFar };
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.radius = trunkRadius + 0.05f;
            capsule.height = 4f;
            capsule.center = new Vector3(0, 2f, 0);
            return M.SavePrefab(go, name);
        }

        /// <summary>
        /// Дальний LOD дерева одним сабмешем. Деревья террейна не попадают в GPU Resident Drawer и рисуются
        /// по экземпляру: 2 материала × (глубина + цвет + тень) ≈ 5 draw calls на дерево, на улице ~45 деревьев →
        /// ~260 вызовов. Дальше ~65 м (экранная высота &lt; 0,2 с lodBias 1,5) текстура коры неразличима, поэтому
        /// ствол и крону красим палитрой <see cref="VillageAssets.TreeFar"/>: UV каждой вершины — центр пикселя её цвета,
        /// u = (i + 0,5) / N. Вершины у ствола и кроны свои (MeshBuilder не делит их между деталями), так что
        /// перекрасить можно по принадлежности треугольников сабмешу.
        /// </summary>
        static Mesh FarTreeMesh(MeshBuilder lod1, string name, Material trunk, Material leaves)
        {
            var mesh = lod1.BuildCompact(name, new[] { trunk, leaves }, out var materials);
            var uv = new Vector2[mesh.vertexCount];
            var triangles = new System.Collections.Generic.List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var tris = mesh.GetTriangles(s);
                Vector2 cell = M.TreeFarUv(materials[s]);
                foreach (int i in tris) uv[i] = cell;
                triangles.AddRange(tris);
            }
            mesh.uv = uv;
            mesh.subMeshCount = 1;
            mesh.SetTriangles(triangles, 0, true);
            return mesh;
        }

        /// <summary>
        /// Житель-манекен из Starter Assets (гуманоид с ходьбой и бегом) — временная замена людям Rocketbox.
        /// Этап «Жизнь»: мозг <see cref="Villager"/> + NavMeshAgent (выключен — включает Population вблизи камеры),
        /// Kinematic Rigidbody + Capsule Collider (толкает калитки, ловит триггеры, по нему кликают мышью).
        /// CharacterController и VillagerController выключены: их включает только прямое управление (V).
        /// </summary>
        public static GameObject VillagerPrefab()
        {
            const string root = "Assets/SourceFiles/StarterAssets/ThirdPersonController/Character";
            var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{root}/Models/Armature.fbx");
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>($"{root}/Animations/StarterAssetsThirdPerson.controller");
            Avatar avatar = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath($"{root}/Models/Armature.fbx"))
                if (asset is Avatar a) avatar = a;

            var go = new GameObject("Villager");
            var visual = (GameObject)PrefabUtility.InstantiatePrefab(model);
            PrefabUtility.UnpackPrefabInstance(visual, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            visual.name = "Model";
            visual.transform.SetParent(go.transform, false);
            foreach (var a in visual.GetComponentsInChildren<Animator>()) Object.DestroyImmediate(a);
            foreach (var smr in visual.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (smr.sharedMesh != null && smr.sharedMesh.subMeshCount == 3) smr.sharedMesh = VillagerBodyMesh(smr.sharedMesh);
            foreach (var r in visual.GetComponentsInChildren<Renderer>())
            {
                int count = r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null ? skinned.sharedMesh.subMeshCount : r.sharedMaterials.Length;
                var mats = new Material[count];
                for (int i = 0; i < mats.Length; i++) mats[i] = M.Villager;
                r.sharedMaterials = mats;
            }

            // Animator на корне: события анимации (OnFootstep, OnLand) приходят в VillagerController.
            var animator = go.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.avatar = avatar;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

            // Агент NavMesh: радиус 0,3 м под тип агента Humanoid (калитка 1,2 м → проход 0,6 м после эрозии).
            var agent = go.AddComponent<NavMeshAgent>();
            agent.agentTypeID = 0;
            agent.radius = 0.3f;
            agent.height = 1.8f;
            agent.baseOffset = 0f;
            agent.speed = 1.6f;
            agent.angularSpeed = 400f;
            agent.acceleration = 8f;
            agent.stoppingDistance = 0.1f;
            agent.autoBraking = true;
            agent.autoRepath = true;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;
            agent.enabled = false;

            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
            body.collisionDetectionMode = CollisionDetectionMode.Discrete;

            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.radius = 0.28f;
            capsule.height = 1.8f;
            capsule.center = new Vector3(0, 0.9f, 0);

            var cc = go.AddComponent<CharacterController>();
            cc.height = 1.8f;
            cc.radius = 0.28f;
            cc.center = new Vector3(0, 0.93f, 0);
            cc.slopeLimit = 50f;
            cc.stepOffset = 0.35f;
            cc.enabled = false;

            var audio = go.AddComponent<AudioSource>();
            audio.spatialBlend = 1f;
            audio.maxDistance = 25f;
            audio.playOnAwake = false;

            var villager = go.AddComponent<VillagerController>();
            var steps = new System.Collections.Generic.List<AudioClip>();
            for (int i = 1; i <= 10; i++)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>($"Assets/SourceFiles/TimmyRobot/Sfx/Player_Footstep_{i:00}.wav");
                if (clip != null) steps.Add(clip);
            }
            villager.footsteps = steps.ToArray();
            villager.landing = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/SourceFiles/TimmyRobot/Sfx/Player_Land.wav");
            villager.enabled = false;
            go.AddComponent<Villager>();
            go.AddComponent<SelectableObject>().displayName = "Житель (манекен, V — управлять)";
            return M.SavePrefab(go, "Villager");
        }

        /// <summary>
        /// Меш манекена для толпы: исходные 47 884 треугольника × 3 сабмеша на каждого из 60 жителей давали
        /// 1,1–1,2 млн треугольников и ~70 draw calls в кадре. Сабмеши «корпус» и «руки» всегда в одном материале
        /// (верх одежды) — сливаем их: 2 сабмеша = 2 draw call на жителя и проход вместо 3. Затем Mesh LOD
        /// (Unity 6.2+): упрощённые уровни лежат в том же меше (общие вершины, свои диапазоны индексов),
        /// уровень выбирается по экранному размеру: каждый следующий ≈ вдвое проще (47,9k → 24,9k → 13k → … → ~1k).
        /// Работает и для SkinnedMeshRenderer, совместимо с GPU Resident Drawer.
        /// </summary>
        static Mesh VillagerBodyMesh(Mesh source)
        {
            var mesh = Object.Instantiate(source);   // вершины, веса костей, bindposes, blend shapes
            mesh.name = "Villager_Body";
            var top = new System.Collections.Generic.List<int>(source.GetTriangles(0));
            top.AddRange(source.GetTriangles(1));
            var legs = source.GetTriangles(2);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(top, 0, false);
            mesh.SetTriangles(legs, 1, true);
            MeshLodUtility.GenerateMeshLods(mesh, 6);
            return M.SaveMesh(mesh, "Villager_Body");
        }
    }
}
