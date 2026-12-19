using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Участок heightmap террейна, который меняется в игре (борозды за плугом, котлован). TerrainData — это
    /// АССЕТ: правка в Play Mode переживает выход из него и попадает на диск при ближайшем SaveAssets. Поэтому
    /// участок запоминает исходные высоты при захвате и возвращает их в OnDestroy владельца, при выходе из игры
    /// и при выходе из Play Mode (страховка на случай, если владелец не успел).
    /// Индексы: столбец i = (x − x₀) / sizeX · (res − 1), строка j = (z − z₀) / sizeZ · (res − 1);
    /// высота в массиве нормирована: h = y / sizeY.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class TerrainPatch
    {
        static readonly List<TerrainPatch> live = new();
        static bool hooked;

        public readonly Terrain terrain;
        public readonly TerrainData data;
        public readonly int x0, z0, width, depth;
        /// <summary>Исходные (нормированные) высоты участка [строка z, столбец x].</summary>
        public readonly float[,] original;
        /// <summary>Рабочая копия: меняем её и отправляем в террейн кусками.</summary>
        public readonly float[,] current;

        bool restored, dirtyLod;

        TerrainPatch(Terrain terrain, int x0, int z0, int width, int depth)
        {
            this.terrain = terrain;
            data = terrain.terrainData;
            this.x0 = x0;
            this.z0 = z0;
            this.width = width;
            this.depth = depth;
            original = data.GetHeights(x0, z0, width, depth);
            current = (float[,])original.Clone();
        }

        /// <summary>Шаг сетки высот в метрах (1536 м / 1024 = 1,5 м).</summary>
        public float CellX => data.size.x / (data.heightmapResolution - 1);
        public float CellZ => data.size.z / (data.heightmapResolution - 1);
        public float HeightScale => data.size.y;

        /// <summary>Захватывает прямоугольник мира [min, max] по XZ (с запасом в одну ячейку).</summary>
        public static TerrainPatch Capture(Terrain terrain, Vector3 worldMin, Vector3 worldMax)
        {
            if (terrain == null) return null;
            var d = terrain.terrainData;
            int res = d.heightmapResolution;
            Vector3 o = terrain.GetPosition();
            int ix0 = Mathf.Clamp(Mathf.FloorToInt((worldMin.x - o.x) / d.size.x * (res - 1)) - 1, 0, res - 1);
            int iz0 = Mathf.Clamp(Mathf.FloorToInt((worldMin.z - o.z) / d.size.z * (res - 1)) - 1, 0, res - 1);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt((worldMax.x - o.x) / d.size.x * (res - 1)) + 1, 0, res - 1);
            int iz1 = Mathf.Clamp(Mathf.CeilToInt((worldMax.z - o.z) / d.size.z * (res - 1)) + 1, 0, res - 1);
            var patch = new TerrainPatch(terrain, ix0, iz0, ix1 - ix0 + 1, iz1 - iz0 + 1);
            live.Add(patch);
            Hook();
            return patch;
        }

        /// <summary>Мировая точка узла сетки (i, j) участка (без высоты).</summary>
        public Vector3 NodeWorld(int i, int j)
        {
            Vector3 o = terrain.GetPosition();
            return new Vector3(o.x + (x0 + i) * CellX, 0f, o.z + (z0 + j) * CellZ);
        }

        /// <summary>Индексы участка, ближайшие к мировой точке (могут выйти за участок — проверяй).</summary>
        public Vector2Int NodeIndex(Vector3 world)
        {
            Vector3 o = terrain.GetPosition();
            return new Vector2Int(Mathf.RoundToInt((world.x - o.x) / CellX) - x0, Mathf.RoundToInt((world.z - o.z) / CellZ) - z0);
        }

        public bool Contains(int i, int j) => i >= 0 && j >= 0 && i < width && j < depth;

        /// <summary>
        /// Отправляет в террейн прямоугольник [i0..i1]×[j0..j1] рабочей копии. delayLod — без пересчёта LOD
        /// и коллайдера (дёшево, для частых мелких правок); тогда позже нужен Flush().
        /// </summary>
        public void Push(int i0, int j0, int i1, int j1, bool delayLod)
        {
            if (restored) return;
            i0 = Mathf.Clamp(i0, 0, width - 1); i1 = Mathf.Clamp(i1, 0, width - 1);
            j0 = Mathf.Clamp(j0, 0, depth - 1); j1 = Mathf.Clamp(j1, 0, depth - 1);
            if (i1 < i0 || j1 < j0) return;
            var block = new float[j1 - j0 + 1, i1 - i0 + 1];
            for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
                block[j - j0, i - i0] = current[j, i];
            if (delayLod)
            {
                data.SetHeightsDelayLOD(x0 + i0, z0 + j0, block);
                dirtyLod = true;
            }
            else data.SetHeights(x0 + i0, z0 + j0, block);
        }

        /// <summary>Применяет отложенные правки: LOD террейна и коллайдер.</summary>
        public void Flush()
        {
            if (!dirtyLod || restored) return;
            dirtyLod = false;
            data.SyncHeightmap();
        }

        /// <summary>Возвращает исходные высоты (повторный вызов ничего не делает).</summary>
        public void Restore()
        {
            if (restored) return;
            restored = true;
            live.Remove(this);
            if (data == null) return;
            data.SetHeights(x0, z0, original);
        }

        /// <summary>Откат всех живых участков в обратном порядке захвата (у перекрытий побеждает самый ранний оригинал).</summary>
        public static void RestoreAll()
        {
            for (int i = live.Count - 1; i >= 0; i--)
                if (i < live.Count) live[i].Restore();
            live.Clear();
        }

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            Application.quitting += RestoreAll;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) RestoreAll();
            };
#endif
        }
    }
}
