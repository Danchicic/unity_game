using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>Ветроуказатель («колдун»): Kinematic Rigidbody поворачивается по ветру и обвисает в штиль.</summary>
    [RequireComponent(typeof(Rigidbody))]
    [AutoStaticsCleanup]
    public sealed partial class Windsock : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Windsock");
        Rigidbody body;

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
        }

        void FixedUpdate()
        {
            using var _ = Marker.Auto();
            Vector3 dir = Wind.Direction;
            float droop = Mathf.Lerp(55f, 4f, Mathf.InverseLerp(1f, 7f, Wind.Speed));
            float sway = Mathf.Sin(Time.time * 2.3f) * 4f;
            var target = Quaternion.LookRotation(dir) * Quaternion.Euler(droop, sway, 0f);
            body.MoveRotation(Quaternion.Slerp(body.rotation, target, 1f - Mathf.Exp(-2f * Time.fixedDeltaTime)));
        }
    }
}
