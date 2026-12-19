using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Village.Field;
using Village.Life;
using Village.Transforms;
using F = Village.EditorTools.World.FieldMachineFactory;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Сборка этапа «Техника» (практики 12–16), полевая часть: два участка с циклом поля (северное и
    /// северо-восточное поле: подложка с шейдером Village/FieldSoil и маской, растения FieldCrop), ряд орудий на
    /// машинном дворе (плуги, культиватор, борона, сеялка, опрыскиватель) с готовыми манёврами подъезда задом,
    /// трактор-отвозчик МТЗ-82 №2 с прицепом 2ПТС-4 на WheelCollider и комбайн СК-5 «Нива». Тракторы МТЗ-82 и К-700
    /// создаёт RoadAirBuilder — здесь им назначаются поля. Все точки — в мировых координатах (runtime не знает VillageLayout).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class FieldBuilder
    {
        static LifeContext ctx;

        static Vector3 W(float x, float z) => L.ToWorld(new Vector2(x, z));
        static Vector3 W(Vector2 p) => L.ToWorld(p);
        static Vector3[] Ws(IEnumerable<Vector2> local) => local.Select(W).ToArray();

        // Ряд орудий: точки сцепки на z = 160, орудия смотрят на север; полоса подъезда — z = 175 (на восток).
        const float SlotZ = 160f, LaneZ = 175f;

        public static void Build(LifeContext context)
        {
            ctx = context;
            var group = ctx.Group("Поле");
            var traffic = ctx.Group("Техника");

            // Участок обработки — всё поле без поворотных полос по 6 м (на них техника разворачивается):
            // северное L.FieldNorth 230×180 м = 4,14 га → участок 218×168 м = 3,66 га (пшеница 3,2 т/га ≈ 11,7 т);
            // северо-восточное (L.FieldNorthEast, его режет дорога x = 400 до z = 330) — севернее конца дороги:
            // 178×128 м = 2,28 га (ячмень 2,8 т/га ≈ 6,4 т). Выгрузка комбайна — на южной поворотной полосе.
            var north = BuildField(group, "north", "северное поле", "пшеница", new Vector2(-144, 306), new Vector2(74, 474), -1,
                new Vector2(40, 300), new Vector2(18, 300), 270f, new Vector2(41.5f, 286));
            var northEast = BuildField(group, "northeast", "северо-восточное поле", "ячмень", new Vector2(336, 336), new Vector2(514, 464), 1,
                new Vector2(400, 330), new Vector2(440, 330), 90f, new Vector2(401.5f, 316));
            var fields = new[] { north, northEast };

            var mtz = FindTractor(traffic, "mtz-1");
            var k700 = FindTractor(traffic, "k700-1");
            foreach (var t in new[] { mtz, k700 })
            {
                if (t == null) continue;
                t.fields = fields;
                EditorUtility.SetDirty(t);
            }

            var tools = ctx.Group("Орудия (машинный двор)");
            // МТЗ-82: R разворота 6 м, навеска на 0,9 м позади задней оси. К-700: R 8 м, навеска 1,6 м.
            Implement(tools, F.MountedPlough("Plough_PLN4", 4, 0.35f, 1f), "Field_Plough_PLN4", "plough-mtz", "Плуг ПЛН-4-35",
                FieldOp.Plough, 1.4f, 2.2f, 0.75f, 750f, 0.35f, "mtz-1", false, 64f, 0.9f, 6f);
            Implement(tools, F.Cultivator("Cultivator_KPS4", 4f), "Field_Cultivator_KPS4", "cultivator-mtz", "Культиватор КПС-4",
                FieldOp.Cultivate, 4f, 2.8f, 0.55f, 950f, 0.35f, "mtz-1", true, 71f, 0.9f, 6f);
            Implement(tools, F.Seeder("Seeder_SPU4", 4f), "Field_Seeder_SPU4", "seeder-mtz", "Сеялка СПУ-4",
                FieldOp.Sow, 4f, 2.5f, 0.45f, 1300f, 0.35f, "mtz-1", true, 78f, 0.9f, 6f);
            Implement(tools, F.Sprayer("Sprayer_ON600", 18f), "Field_Sprayer_ON600", "sprayer-mtz", "Опрыскиватель ОН-600",
                FieldOp.Spray, 18f, 3.2f, 0.25f, 1100f, 0.4f, "mtz-1", true, 85f, 0.9f, 6f);
            Implement(tools, F.MountedPlough("Plough_PLN8", 8, 0.35f, 1.3f), "Field_Plough_PLN8", "plough-k700", "Плуг ПЛН-8-35",
                FieldOp.Plough, 2.8f, 2.5f, 0.8f, 2600f, 0.45f, "k700-1", true, 94f, 1.6f, 8f);
            Implement(tools, F.DiscHarrow("Harrow_BDM6", 6f), "Field_Harrow_BDM6", "harrow-k700", "Борона дисковая БДМ-6",
                FieldOp.Cultivate, 6f, 3f, 0.7f, 2800f, 0.45f, "k700-1", false, 106f, 1.6f, 8f);

            BuildHauler(traffic, fields);
            BuildCombine(traffic, fields);
            ctx = null;
        }

        static FieldTractor FindTractor(Transform traffic, string id) =>
            traffic.GetComponentsInChildren<FieldTractor>(true).FirstOrDefault(t => t.machineId == id);

        // ---------- Участок поля ----------

        static FieldCycle BuildField(Transform parent, string id, string title, string crop, Vector2 min, Vector2 max, int stepSign,
            Vector2 gate, Vector2 unload, float unloadYaw, Vector2 haulWait)
        {
            var go = new GameObject($"Поле: {title}");
            go.transform.SetParent(parent, false);
            var c = (min + max) * 0.5f;
            go.transform.position = ctx.World(c);

            var cycle = go.AddComponent<FieldCycle>();
            cycle.fieldId = id;
            cycle.displayName = title;
            cycle.cropName = crop;
            Vector3 wMin = W(min), wMax = W(max);
            cycle.plotMin = new Vector2(wMin.x, wMin.z);
            cycle.plotMax = new Vector2(wMax.x, wMax.z);
            cycle.cellSize = 0.5f;
            cycle.stepSign = stepSign;
            cycle.gate = W(gate);
            cycle.unloadPoint = W(unload);
            cycle.unloadYaw = unloadYaw;
            cycle.haulWaitPoint = W(haulWait);
            cycle.haulWaitYaw = 0f;
            if (id == "northeast") cycle.yieldPerHectare = 2.8f;   // ячмень

            // Подложка: сетка 2 м по террейну на 7 см выше (смещение глубины в шейдере прячет стык).
            var overlay = new GameObject("Подложка участка");
            overlay.transform.SetParent(go.transform, false);
            overlay.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            overlay.AddComponent<MeshFilter>().sharedMesh = OverlayMesh(id, wMin, wMax);
            var mr = overlay.AddComponent<MeshRenderer>();
            mr.sharedMaterial = SoilMaterial();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
            cycle.overlay = mr;

            var cropComp = go.AddComponent<FieldCrop>();
            cropComp.tuft = F.CropTuftMesh("Field_CropTuft");
            cropComp.young = CropMaterial("Field_Crop_Young", new Color(0.3f, 0.5f, 0.18f), new Color(0.36f, 0.56f, 0.2f));
            cropComp.ripening = CropMaterial("Field_Crop_Ripening", new Color(0.55f, 0.6f, 0.25f), new Color(0.72f, 0.66f, 0.3f));
            cropComp.ripe = CropMaterial("Field_Crop_Ripe", new Color(0.78f, 0.66f, 0.36f), new Color(0.88f, 0.72f, 0.36f));
            cycle.crop = cropComp;
            go.AddComponent<SelectableObject>().displayName = $"Участок: {title} ({crop})";
            EditorUtility.SetDirty(cycle);
            return cycle;
        }

        static Mesh OverlayMesh(string id, Vector3 wMin, Vector3 wMax)
        {
            const float step = 2f, lift = 0.07f;
            float w = wMax.x - wMin.x, h = wMax.z - wMin.z;
            int nx = Mathf.CeilToInt(w / step) + 1, nz = Mathf.CeilToInt(h / step) + 1;
            var verts = new Vector3[nx * nz];
            var uv0 = new Vector2[verts.Length];
            var uv1 = new Vector2[verts.Length];
            float ty = ctx.terrain.GetPosition().y;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                float x = Mathf.Min(wMin.x + i * step, wMax.x), z = Mathf.Min(wMin.z + j * step, wMax.z);
                var p = new Vector3(x, 0f, z);
                p.y = ctx.terrain.SampleHeight(p) + ty + lift;
                int k = j * nx + i;
                verts[k] = p;
                uv0[k] = new Vector2(x - wMin.x, z - wMin.z);
                uv1[k] = new Vector2((x - wMin.x) / w, (z - wMin.z) / h);
            }
            var tris = new List<int>();
            for (int j = 0; j < nz - 1; j++)
            for (int i = 0; i < nx - 1; i++)
            {
                int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                tris.AddRange(new[] { a, c, b, b, c, d });
            }
            var mesh = new Mesh { name = "Field_Overlay_" + id };
            mesh.vertices = verts;
            mesh.uv = uv0;
            mesh.uv2 = uv1;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return M.SaveMesh(mesh, "Field_Overlay_" + id);
        }

        static Material SoilMaterial()
        {
            string path = $"{M.MaterialsFolder}/Field_Soil.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            var shader = Shader.Find("Village/FieldSoil");
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.shader = shader;
            string Ph(string id, string kind) => $"{PolyHavenImportRules.Root}/{id}/{id}_{kind}_1k.jpg";
            mat.SetTexture("_SoilTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Ph("farm_soil", "diff")));
            mat.SetTexture("_SoilNormal", AssetDatabase.LoadAssetAtPath<Texture2D>(Ph("farm_soil", "nor_gl")));
            mat.SetTexture("_DryTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Ph("brown_mud_dry", "diff")));
            mat.SetFloat("_TileMeters", 4f);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>URP Lit для пучков: палитра 2×1 (стебель | колос), двусторонний, инстансинг.</summary>
        static Material CropMaterial(string name, Color stem, Color ear)
        {
            string texPath = $"{M.TexturesFolder}/{name}_Palette.asset";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex == null)
            {
                tex = new Texture2D(2, 1, TextureFormat.RGBA32, false);
                AssetDatabase.CreateAsset(tex, texPath);
            }
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.SetPixels(new[] { stem, ear });
            tex.Apply(false);
            EditorUtility.SetDirty(tex);
            var mat = M.WithTexture(name, tex, Vector2.one, Color.white, false, 0.15f);
            mat.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
            mat.doubleSidedGI = true;
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        // ---------- Орудия ----------

        static GameObject Place(GameObject prefab, Transform parent, Vector3 world, float yaw)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.SetPositionAndRotation(new Vector3(world.x, ctx.terrain.SampleHeight(world) + ctx.terrain.GetPosition().y, world.z),
                Quaternion.Euler(0f, yaw, 0f));
            return go;
        }

        static T Child<T>(GameObject go, string name) where T : Component => RoadAirBuilder.Child<T>(go, name);

        /// <summary>
        /// Навесное орудие на стоянке x = slotX (сцепка на z = 160, смотрит на север) и его манёвры:
        /// подъезд по полосе z = 175 до E, задний ход E → P по дуге R (FieldMath.ReverseApproach), P = точка сцепки + c на север
        /// (задняя ось трактора), отъезд: на север, влево вдоль z = 169,5 и по x = 56 к выезду (44, 206).
        /// </summary>
        static FieldImplement Implement(Transform parent, GameObject model, string prefabName, string id, string title, FieldOp op,
            float width, float speed, float load, float mass, float lift, string tractorId, bool preferred, float slotX, float hitchOffset, float radius)
        {
            var body = model.AddComponent<Rigidbody>();
            body.mass = mass;
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.solverIterations = 12;
            var imp = model.AddComponent<FieldImplement>();
            imp.implementId = id;
            imp.displayName = title;
            imp.op = op;
            imp.hitch = HitchKind.Mounted;
            imp.workWidth = width;
            imp.workSpeed = speed;
            imp.load = load;
            imp.liftHeight = lift;
            imp.hitchPoint = Child<Transform>(model, "HitchPoint");
            imp.workPoint = Child<Transform>(model, "WorkPoint");
            imp.workFx = model.GetComponentsInChildren<ParticleSystem>(true).Where(p => p.name != "GrainFx").ToArray();
            imp.fxRate = op == FieldOp.Spray ? 60f : 25f;
            imp.boomLeft = Child<Transform>(model, "Boom_L");
            imp.boomRight = Child<Transform>(model, "Boom_R");
            // Походное положение: крылья (8 м) сложены вперёд вдоль трактора, слегка разведены (6°) и приподняты (12°),
            // чтобы пройти над задними колёсами. Порядок Эйлера Unity — Z, X, Y: сначала подъём концов (Z), потом поворот (Y).
            imp.boomLeftFolded = FieldImplement.BoomLeftTransport;
            imp.boomRightFolded = FieldImplement.BoomRightTransport;
            model.AddComponent<SelectableObject>().displayName = title + " (Dynamic на сцепке)";
            var prefab = M.SavePrefab(model, prefabName);

            var go = Place(prefab, parent, W(slotX, SlotZ), 0f);
            go.name = title;
            NavCarve.Add(go, 0.4f);   // орудие на стоянке — вырез в NavMesh (запекание было раньше)
            imp = go.GetComponent<FieldImplement>();
            imp.tractorId = tractorId;
            imp.preferred = preferred;
            imp.homePosition = go.transform.position;
            imp.homeYaw = 0f;
            Vector3 p = W(slotX, SlotZ + hitchOffset);
            float straight = Mathf.Max(2f, LaneZ - radius - (SlotZ + hitchOffset));
            var reverse = FieldMath.ReverseApproach(p, Vector3.forward, Vector3.right, straight, radius, 3f);
            imp.reversePath = reverse.ToArray();
            imp.approachPath = new[] { reverse[0] };
            var depart = new List<Vector2> { new(slotX, SlotZ + hitchOffset + 4f), new(slotX - 2.5f, 168.5f) };
            if (slotX - 7f > 62f) depart.Add(new Vector2(slotX - 7f, 169.5f));
            depart.AddRange(new Vector2[] { new(60, 169.5f), new(56.5f, 172.5f), new(56, 181), new(56, 197), new(50, 203.5f), RoadAirBuilder.YardJoin });
            imp.departPath = Ws(depart);
            EditorUtility.SetDirty(imp);
            return imp;
        }

        // ---------- Отвозчик с прицепом ----------

        static void BuildHauler(Transform traffic, FieldCycle[] fields)
        {
            var mtzPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{M.PrefabsFolder}/Vehicle_MTZ82.prefab");
            if (mtzPrefab == null || mtzPrefab.GetComponent<FieldTractor>() == null)
            {
                Debug.LogWarning("FieldBuilder: префаб Vehicle_MTZ82 без FieldTractor — сначала RoadAirBuilder.Build; отвозчик не создан.");
                return;
            }
            var park = new Vector2(140, 184);
            var go = Place(mtzPrefab, traffic, W(park), 0f);
            go.name = "Трактор МТЗ-82 №2 (отвозка зерна)";
            go.GetComponent<Vehicle>().displayName = "Трактор МТЗ-82 №2";
            go.GetComponent<SelectableObject>().displayName = "Трактор МТЗ-82 №2 (Kinematic) + прицеп";
            var t = go.GetComponent<FieldTractor>();
            t.machineId = "mtz-2";
            t.fields = fields;
            t.parkPoint = W(park);
            t.parkYaw = 0f;
            t.yardJoin = W(RoadAirBuilder.YardJoin);
            t.parkExit = Ws(new Vector2[] { park, new(140, 196), new(134, 203), new(110, 205), new(70, 205), new(52, 206), RoadAirBuilder.YardJoin });
            t.entryPath = Ws(new Vector2[] { new(142, 150), new(143, 162), new(141, 172), park });
            t.dumpApproach = Ws(new Vector2[] { new(258, 195), new(247, 195) });
            t.roadSpeed = 6.5f;
            t.haulSpeed = 6f;
            t.turnRadius = 7f;
            t.workFrom = 8f;
            t.workTo = 20f;

            // Прицеп 2ПТС-4: Dynamic Rigidbody 1,7 т (+ до 4 т зерна), центр масс впереди тандемной оси, 4 WheelCollider.
            var model = F.GrainCart("Cart_2PTS4");
            var body = model.AddComponent<Rigidbody>();
            body.mass = 1700f;
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.solverIterations = 12;
            body.automaticCenterOfMass = false;
            body.centerOfMass = new Vector3(0f, 0.95f, -3.9f);
            var imp = model.AddComponent<FieldImplement>();
            imp.implementId = "cart-1";
            imp.displayName = "Прицеп 2ПТС-4";
            imp.op = FieldOp.Haul;
            imp.hitch = HitchKind.Trailed;
            imp.workWidth = 0f;
            imp.workSpeed = 6f;
            imp.load = 0.2f;
            imp.hitchPoint = Child<Transform>(model, "HitchPoint");
            imp.workPoint = Child<Transform>(model, "WorkPoint");
            imp.tractorId = "mtz-2";
            var cart = model.AddComponent<GrainCart>();
            cart.bed = Child<Transform>(model, "Bed");
            cart.grainLoad = Child<Transform>(model, "GrainLoad");
            cart.grainFx = Child<ParticleSystem>(model, "GrainFx");
            cart.tipAngle = -48f;
            var visuals = new[] { "Wheel_L1", "Wheel_R1", "Wheel_L2", "Wheel_R2" }.Select(n => Child<Transform>(model, n)).ToArray();
            cart.wheelVisuals = visuals;
            cart.wheels = visuals.Select(v => AddWheelCollider(model, v)).ToArray();
            model.AddComponent<SelectableObject>().displayName = "Прицеп 2ПТС-4 (Dynamic, WheelCollider)";
            var prefab = M.SavePrefab(model, "Field_Cart_2PTS4");

            var cartGo = Place(prefab, traffic, W(park.x, park.y - 1.25f), 0f);
            cartGo.name = "Прицеп 2ПТС-4";
            NavCarve.Add(cartGo, 0.4f);
            var cartImp = cartGo.GetComponent<FieldImplement>();
            cartImp.homePosition = cartGo.transform.position;
            t.cart = cartGo.GetComponent<GrainCart>();
            EditorUtility.SetDirty(t);
            EditorUtility.SetDirty(cartImp);
        }

        /// <summary>
        /// WheelCollider на месте визуального колеса: подвеска 0,2 м, жёсткость k = 90 кН/м (статический прогиб
        /// x = m·g/(4k) ≈ 0,15 м при полном кузове), демпфер 7 кН·с/м, боковое сцепление с запасом.
        /// </summary>
        static WheelCollider AddWheelCollider(GameObject root, Transform visual)
        {
            var go = new GameObject("WC_" + visual.name);
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = visual.localPosition + Vector3.up * 0.1f;
            var wc = go.AddComponent<WheelCollider>();
            wc.radius = visual.localPosition.y;
            wc.mass = 60f;
            wc.suspensionDistance = 0.2f;
            wc.forceAppPointDistance = 0.1f;
            wc.suspensionSpring = new JointSpring { spring = 90000f, damper = 7000f, targetPosition = 0.5f };
            var side = wc.sidewaysFriction;
            side.stiffness = 1.6f;
            wc.sidewaysFriction = side;
            return wc;
        }

        // ---------- Комбайн ----------

        static void BuildCombine(Transform traffic, FieldCycle[] fields)
        {
            var go = F.Combine("Combine_SK5");
            var v = RoadAirBuilder.SetupVehicle(go, "Комбайн СК-5 «Нива»", 5.5f, 0.6f, 1.2f, 6f, 28f, 26, 0.5f);
            go.GetComponent<Rigidbody>().mass = 7400f;
            v.rearSteer = true;
            v.frontOverhang = 3.2f;    // жатка (её коллайдер — на дочернем Header)
            v.halfWidth = 2.6f;
            v.maxSteerDegrees = 32f;
            v.tankCapacity = 300f;
            v.lookAheadMin = 5f;
            var c = go.AddComponent<CombineHarvester>();
            c.machineId = "combine-1";
            c.header = Child<Transform>(go, "Header");
            c.reel = Child<Transform>(go, "Reel");
            c.auger = Child<Transform>(go, "Auger");
            c.spout = Child<Transform>(go, "AugerSpout");
            c.grainHeap = Child<Transform>(go, "GrainHeap");
            c.grainFx = Child<ParticleSystem>(go, "GrainFx");
            c.strawFx = Child<ParticleSystem>(go, "StrawFx");
            c.headerRaisedEuler = new Vector3(-9f, 0f, 0f);
            c.augerFoldedEuler = new Vector3(0f, -90f, 0f);
            c.cutAhead = 3.0f;
            c.turnRadius = 7f;
            c.workFrom = 9f;
            c.workTo = 20f;
            c.roadSpeed = 5f;
            c.fieldSpeed = 2.5f;
            var prefab = M.SavePrefab(go, "Vehicle_Combine_SK5");

            var park = new Vector2(72, 192);
            var inst = Place(prefab, traffic, W(park), 0f);
            inst.name = "Комбайн СК-5 «Нива»";
            c = inst.GetComponent<CombineHarvester>();
            c.fields = fields;
            c.parkPoint = W(park);
            c.parkYaw = 0f;
            c.yardJoin = W(RoadAirBuilder.YardJoin);
            c.parkExit = Ws(new Vector2[] { park, new(72, 199), new(67, 204), new(56, 206), RoadAirBuilder.YardJoin });
            c.entryPath = Ws(new[] { RoadAirBuilder.YardJoin }.Concat(RoadAirBuilder.YardIn.Take(4))
                .Concat(new Vector2[] { new(62, 175), new(68, 177), new(71.5f, 182), park }));
            EditorUtility.SetDirty(c);
        }
    }
}
