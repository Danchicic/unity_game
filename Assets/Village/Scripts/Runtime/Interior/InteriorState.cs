using System;
using System.Collections.Generic;
using UnityEngine;
using Village.Core;

namespace Village.Interior
{
    /// <summary>
    /// Сохранение горницы (контракт ISaveable, ключ "house:interior"): положения и повороты предметов и мебели
    /// в локальных координатах комнаты, режим выключателя, скорость и поворот вентилятора, жалюзи, двери, печь.
    /// </summary>
    public sealed class InteriorState : MonoBehaviour, ISaveable
    {
        public Transform roomRoot;
        public Grabbable[] items;
        public HingedDoor[] doors;
        public LightSwitch lightSwitch;
        public FloorFan fan;
        public Blinds blinds;
        public StoveFire stove;

        [Serializable]
        struct ItemPose
        {
            public string id;
            public Vector3 position;
            public Quaternion rotation;
        }

        [Serializable]
        sealed class Data
        {
            public List<ItemPose> items = new();
            public List<bool> doors = new();
            public int light, fanSpeed, blinds;
            public bool fanSwing, stoveLit;
        }

        public string SaveKey => "house:interior";

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        public string Capture()
        {
            var d = new Data
            {
                light = lightSwitch != null ? lightSwitch.Mode : 0,
                fanSpeed = fan != null ? fan.speed : 0,
                fanSwing = fan != null && fan.swing,
                blinds = blinds != null ? blinds.state : 0,
                stoveLit = stove != null && stove.Lit,
            };
            if (items != null)
                foreach (var g in items)
                {
                    if (g == null) continue;
                    d.items.Add(new ItemPose
                    {
                        id = g.id,
                        position = roomRoot.InverseTransformPoint(g.transform.position),
                        rotation = Quaternion.Inverse(roomRoot.rotation) * g.transform.rotation,
                    });
                }
            if (doors != null) foreach (var door in doors) d.doors.Add(door != null && door.open);
            return JsonUtility.ToJson(d);
        }

        public void Restore(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            var d = JsonUtility.FromJson<Data>(json);
            if (d == null) return;
            if (HouseRoom.Instance != null && HouseRoom.Instance.interactor != null) HouseRoom.Instance.interactor.Drop();

            var byId = new Dictionary<string, ItemPose>();
            foreach (var p in d.items) if (!string.IsNullOrEmpty(p.id)) byId[p.id] = p;
            if (items != null)
                foreach (var g in items)
                {
                    if (g == null || string.IsNullOrEmpty(g.id) || !byId.TryGetValue(g.id, out var pose)) continue;
                    var body = g.Body;
                    Vector3 position = roomRoot.TransformPoint(pose.position);
                    Quaternion rotation = roomRoot.rotation * pose.rotation;
                    g.transform.SetPositionAndRotation(position, rotation);
                    body.position = position;
                    body.rotation = rotation;
                    if (!body.isKinematic)
                    {
                        body.linearVelocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                    }
                }
            if (doors != null)
                for (int i = 0; i < doors.Length && i < d.doors.Count; i++)
                    if (doors[i] != null) doors[i].Set(d.doors[i]);
            if (lightSwitch != null) lightSwitch.Mode = d.light;
            if (fan != null) fan.Restore(d.fanSpeed, d.fanSwing);
            if (blinds != null) blinds.Restore(d.blinds);
            if (stove != null) stove.Lit = d.stoveLit;
            Physics.SyncTransforms();
        }
    }
}
