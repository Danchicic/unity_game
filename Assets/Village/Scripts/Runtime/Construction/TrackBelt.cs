using System;
using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// Гусеничная лента из отдельных траков: каждый трак — точка на контуре-«стадионе» (ConstructionMath.TrackLoop).
    /// Лента сдвигается на путь, пройденный гусеницей относительно корпуса: s ← s + v·Δt, трак i стоит в s + i·P/N.
    /// Нижняя ветвь при этом неподвижна относительно земли — траки не «скользят».
    /// </summary>
    [Serializable]
    public sealed class TrackBelt
    {
        public Transform track;
        public Transform[] links;
        public float frontZ, rearZ, axleY, radius;

        [NonSerialized] float offset;

        public float Perimeter => 2f * (frontZ - rearZ) + 2f * Mathf.PI * radius;

        /// <summary>Сдвиг ленты на ds метров; place = false — только счётчик (машина далеко от камеры).</summary>
        public void Advance(float ds, bool place)
        {
            float p = Perimeter;
            if (p <= 0f) return;
            offset = Mathf.Repeat(offset + ds, p);
            if (place) Place();
        }

        public void Place()
        {
            if (links == null || links.Length == 0) return;
            float p = Perimeter, step = p / links.Length;
            for (int i = 0; i < links.Length; i++)
            {
                var link = links[i];
                if (link == null) continue;
                ConstructionMath.TrackLoop(offset + i * step, frontZ, rearZ, axleY, radius, out var pos, out var tan, out var n);
                link.localPosition = new Vector3(0f, pos.x, pos.y);
                link.localRotation = Quaternion.LookRotation(new Vector3(0f, tan.x, tan.y), new Vector3(0f, n.x, n.y));
            }
        }
    }
}
