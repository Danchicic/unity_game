using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Village.Core;

namespace Village.EditorTools
{
    /// <summary>
    /// Практика 1 и раздел PRD «Технологии и бюджет производительности»: настройки плеера, рендера и
    /// три пресета качества (Низкое / Среднее / Высокое). Повторный запуск перезаписывает настройки.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class ProjectSetup
    {
        const string SettingsFolder = "Assets/Village/Settings";
        const string SourceSettings = "Assets/SourceFiles/Settings";

        struct Preset
        {
            public string name;
            public string sourceRenderer;
            public bool ssao, ssaoHalfRes;
            public float renderScale;
            public bool fsr;
            public float shadowDistance;
            public int cascades, shadowRes;
            public bool softShadows, additionalShadows;
            public float lodBias, grassDistance, grassDensity;
        }

        static readonly Preset[] Presets =
        {
            new Preset { name = QualityPresets.Low, sourceRenderer = "Mobile_Renderer", ssao = false,
                renderScale = 0.67f, fsr = true, shadowDistance = 50, cascades = 2, shadowRes = 1024,
                softShadows = false, additionalShadows = false, lodBias = 1f, grassDistance = 35, grassDensity = 0.5f },
            new Preset { name = QualityPresets.Medium, sourceRenderer = "PC_Renderer", ssao = true, ssaoHalfRes = true,
                renderScale = 0.8f, fsr = true, shadowDistance = 80, cascades = 3, shadowRes = 2048,
                softShadows = true, additionalShadows = false, lodBias = 1.5f, grassDistance = 60, grassDensity = 0.8f },
            new Preset { name = QualityPresets.High, sourceRenderer = "PC_Renderer", ssao = true, ssaoHalfRes = false,
                renderScale = 1f, fsr = false, shadowDistance = 120, cascades = 3, shadowRes = 2048,
                softShadows = true, additionalShadows = true, lodBias = 2f, grassDistance = 100, grassDensity = 1f },
        };

        [MenuItem("Деревня/1. Настроить проект и пресеты качества", priority = 1)]
        public static void Run()
        {
            ConfigurePlayer();
            var pipelines = new UniversalRenderPipelineAsset[Presets.Length];
            for (int i = 0; i < Presets.Length; i++)
                pipelines[i] = CreatePipeline(Presets[i], i);
            ConfigureQualityLevels(pipelines);
            GraphicsSettings.defaultRenderPipeline = pipelines[1];
            AssetDatabase.SaveAssets();
            Debug.Log("[Village] Проект настроен: Деревня, URP Forward+ с GPU Resident Drawer, пресеты Низкое/Среднее/Высокое, DX11 + Vulkan, IL2CPP, Incremental GC.");
        }

        static void ConfigurePlayer()
        {
            PlayerSettings.productName = "Деревня";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.gcIncremental = true;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Vulkan });
            Time.fixedDeltaTime = 0.02f;
            // Static batching несовместим с GPU Resident Drawer; варианты BRG-шейдеров нельзя вырезать из сборки.
            foreach (var target in new[] { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneOSX, EditorUserBuildSettings.activeBuildTarget })
                PlayerSettings.SetStaticBatchingForPlatform(target, false);
            // Свойство только для чтения — пишем m_BrgStripping в GraphicsSettings.asset напрямую.
            var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
            Require(graphics, "m_BrgStripping").intValue = (int)BatchRendererGroupStrippingMode.KeepAll;
            graphics.ApplyModifiedPropertiesWithoutUndo();
        }

        static UniversalRenderPipelineAsset CreatePipeline(Preset p, int index)
        {
            string suffix = index switch { 0 => "Low", 1 => "Medium", _ => "High" };
            string rendererPath = $"{SettingsFolder}/Village_Renderer_{suffix}.asset";
            string pipelinePath = $"{SettingsFolder}/Village_URP_{suffix}.asset";

            if (AssetDatabase.LoadAssetAtPath<UniversalRendererData>(rendererPath) == null)
                AssetDatabase.CopyAsset($"{SourceSettings}/{p.sourceRenderer}.asset", rendererPath);
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(rendererPath);
            var rendererSo = new SerializedObject(renderer);
            // Forward+ — обязательное условие GPU Resident Drawer (и снимает лимит источников света на объект).
            rendererSo.FindProperty("m_RenderingMode").intValue = (int)RenderingMode.ForwardPlus;
            rendererSo.ApplyModifiedPropertiesWithoutUndo();

            foreach (var feature in renderer.rendererFeatures)
            {
                if (feature == null || feature.GetType().Name != "ScreenSpaceAmbientOcclusion") continue;
                feature.SetActive(p.ssao);
                var featureSo = new SerializedObject(feature);
                Require(featureSo, "m_Settings.Downsample").boolValue = p.ssaoHalfRes;
                featureSo.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(renderer);

            if (AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath) == null)
                AssetDatabase.CopyAsset($"{SourceSettings}/PC_RPAsset.asset", pipelinePath);
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath);

            var so = new SerializedObject(pipeline);
            var list = Require(so, "m_RendererDataList");
            list.arraySize = 1;
            list.GetArrayElementAtIndex(0).objectReferenceValue = renderer;
            Require(so, "m_DefaultRendererIndex").intValue = 0;
            Require(so, "m_RenderScale").floatValue = p.renderScale;
            SetUpscaler(so, p);
            Require(so, "m_ShadowDistance").floatValue = p.shadowDistance;
            Require(so, "m_ShadowCascadeCount").intValue = p.cascades;
            Require(so, "m_MainLightShadowmapResolution").intValue = p.shadowRes;
            Require(so, "m_SoftShadowsSupported").boolValue = p.softShadows;
            Require(so, "m_AdditionalLightShadowsSupported").boolValue = p.additionalShadows;
            Require(so, "m_AdditionalLightsRenderingMode").intValue = (int)LightRenderingMode.PerPixel;
            Require(so, "m_AdditionalLightsPerObjectLimit").intValue = 4;
            Require(so, "m_UseSRPBatcher").boolValue = true;
            Require(so, "m_MSAA").intValue = 1;
            so.ApplyModifiedPropertiesWithoutUndo();
            // GPU Resident Drawer: одинаковые дома, бани, сараи и фонари рисуются инстансами через BatchRendererGroup,
            // а GPU occlusion culling отбрасывает спрятанное за домами — вместо устаревших Occluder/Occludee Static.
            pipeline.gpuResidentDrawerMode = GPUResidentDrawerMode.InstancedDrawing;
            // На Low (UHD 620) лишний проход глубины для occlusion culling дороже, чем экономия.
            pipeline.gpuResidentDrawerEnableOcclusionCullingInCameras = index > 0;
            EditorUtility.SetDirty(pipeline);
            return pipeline;
        }

        // Unity 6.7: масштаб рендера действует только в режиме Upscaling, а апскейлер задаётся списком приоритетов
        // (идентификаторы — стабильные строки URP; запасной вариант — Auto, если FSR недоступен на устройстве).
        const string FsrId = "amd.fsr1", FsrName = "FidelityFX Super Resolution 1.0";
        const string AutoId = "unity.auto", AutoName = "Auto (Bilinear or Nearest-Neighbor)";
        const int ScalingNone = 0, ScalingUpscaling = 1;

        static void SetUpscaler(SerializedObject so, Preset p)
        {
            Require(so, "m_ScalingMode").intValue = p.renderScale < 1f ? ScalingUpscaling : ScalingNone;
            var priority = Require(so, "m_UpscalerPriority");
            priority.arraySize = p.fsr ? 2 : 1;
            int i = 0;
            if (p.fsr) SetEntry(priority.GetArrayElementAtIndex(i++), FsrId, FsrName);
            SetEntry(priority.GetArrayElementAtIndex(i), AutoId, AutoName);
        }

        static void SetEntry(SerializedProperty entry, string id, string name)
        {
            entry.FindPropertyRelative("upscalerId").stringValue = id;
            entry.FindPropertyRelative("upscalerName").stringValue = name;
        }

        static void ConfigureQualityLevels(UniversalRenderPipelineAsset[] pipelines)
        {
            var qualityAsset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")[0];
            var so = new SerializedObject(qualityAsset);
            var levels = Require(so, "m_QualitySettings");

            // Уровень «PC» из шаблона берём за основу для всех трёх пресетов.
            int templateIndex = levels.arraySize - 1;
            if (templateIndex > 0) levels.MoveArrayElement(templateIndex, 0);
            levels.arraySize = 1;
            while (levels.arraySize < Presets.Length) levels.InsertArrayElementAtIndex(0);

            for (int i = 0; i < Presets.Length; i++)
            {
                var p = Presets[i];
                var level = levels.GetArrayElementAtIndex(i);
                level.FindPropertyRelative("name").stringValue = p.name;
                level.FindPropertyRelative("customRenderPipeline").objectReferenceValue = pipelines[i];
                level.FindPropertyRelative("lodBias").floatValue = p.lodBias;
                level.FindPropertyRelative("vSyncCount").intValue = 0;
                level.FindPropertyRelative("streamingMipmapsActive").boolValue = true;
                level.FindPropertyRelative("excludedTargetPlatforms").arraySize = 0;
                level.FindPropertyRelative("terrainQualityOverrides").intValue =
                    (int)(TerrainQualityOverrides.DetailDistance | TerrainQualityOverrides.DetailDensity);
                level.FindPropertyRelative("terrainDetailDistance").floatValue = p.grassDistance;
                level.FindPropertyRelative("terrainDetailDensityScale").floatValue = p.grassDensity;
            }

            Require(so, "m_CurrentQuality").intValue = 1;
            var perPlatform = Require(so, "m_PerPlatformDefaultQuality");
            for (int i = 0; i < perPlatform.arraySize; i++)
            {
                var pair = perPlatform.GetArrayElementAtIndex(i);
                var value = pair.FindPropertyRelative("second");
                if (value != null) value.intValue = 0;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static SerializedProperty Require(SerializedObject so, string path)
        {
            var property = so.FindProperty(path);
            if (property == null)
                throw new System.InvalidOperationException($"[Village] В {so.targetObject.name} нет поля {path}: версия URP изменила формат.");
            return property;
        }
    }
}
