using Unity.Profiling;
using UnityEngine;
using Village.Life;

namespace Village.Interior
{
    /// <summary>
    /// Горизонтальные жалюзи (практика 10–11). J (или E по жалюзи) по кругу: повернуть ламели → поднять →
    /// опустить → закрыть. Ламели вращаются вокруг своей длинной оси (угол φ от горизонтали), при подъёме
    /// нижняя планка собирает их в пачку: y_i = max(y_i⁰, y_планки + (n − i)·зазор).
    /// Пропускание света окном: T = u + (1 − u)·max(0, 1 − (w/s)·|sin φ|), где u — доля открытого окна,
    /// w — ширина ламели, s — шаг. Свет из окна (Spot) = базовая яркость · T · день(высота солнца);
    /// настоящие тени ламелей дают полосы на полу.
    /// </summary>
    public sealed class Blinds : Interactable
    {
        static readonly ProfilerMarker Marker = new("Interior.Blinds");
        public static readonly string[] StateNames = { "закрыты", "ламели повёрнуты", "подняты", "опущены" };
        static readonly float[] TiltByState = { 1f, 0f, 0f, 0f };     // доля закрытого угла
        static readonly float[] LiftByState = { 0f, 0f, 1f, 0f };

        [Tooltip("Ламели сверху вниз.")]
        public Transform[] slats;
        public Transform bottomRail;
        [Tooltip("Локальная высота верхней планки (карниза).")]
        public float topY;
        public float spacing = 0.045f;
        public float slatWidth = 0.05f;
        public float stackGap = 0.012f;
        public float closedAngle = 84f;
        public float tiltSpeed = 140f;
        public float liftSpeed = 0.45f;
        public Light windowLight;
        public float windowIntensity = 12f;
        [Range(0, 3)] public int state;

        [System.NonSerialized] float tilt, lift;      // tilt — доля закрытого угла 0..1, lift — доля подъёма 0..1
        [System.NonSerialized] float[] restY;
        [System.NonSerialized] float railRestY;

        public float Transmission { get; private set; } = 1f;

        static readonly string[] Actions = { "закрыть", "повернуть ламели", "поднять", "опустить" };

        public override string ActionText => Actions[(state + 1) % 4] + " (или J)";

        void Awake()
        {
            restY = new float[slats != null ? slats.Length : 0];
            for (int i = 0; i < restY.Length; i++) restY[i] = slats[i].localPosition.y;
            railRestY = bottomRail != null ? bottomRail.localPosition.y : topY - (restY.Length + 1) * spacing;
            Snap();
        }

        public override void Interact()
        {
            state = (state + 1) % 4;
            PlayOneShot(InteriorSounds.Click, 0.35f);
            InteriorProgress.BlindsUsed();
        }

        /// <summary>Для загрузки сохранения: сразу в состояние без анимации.</summary>
        public void Restore(int value)
        {
            state = Mathf.Clamp(value, 0, 3);
            Snap();
        }

        void Snap()
        {
            tilt = TiltByState[state];
            lift = LiftByState[state];
            Pose();
        }

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                float wantTilt = TiltByState[state], wantLift = LiftByState[state];
                // Сначала ламели поворачиваются, потом едут: поднимать закрытые жалюзи неудобно.
                tilt = Mathf.MoveTowards(tilt, wantTilt, tiltSpeed / closedAngle * dt);
                if (Mathf.Approximately(tilt, wantTilt) || wantLift < lift)
                    lift = Mathf.MoveTowards(lift, wantLift, liftSpeed * dt);
                Pose();
            }
        }

        void Pose()
        {
            int n = restY != null ? restY.Length : 0;
            if (n == 0) return;
            float stackedRail = topY - (n + 1) * stackGap;
            float railY = Mathf.Lerp(railRestY, stackedRail, lift);
            float angle = tilt * closedAngle;
            for (int i = 0; i < n; i++)
            {
                var p = slats[i].localPosition;
                p.y = Mathf.Max(restY[i], railY + (n - i) * stackGap);
                slats[i].localPosition = p;
                slats[i].localRotation = Quaternion.Euler(angle, 0f, 0f);
            }
            if (bottomRail != null)
            {
                var p = bottomRail.localPosition;
                p.y = railY;
                bottomRail.localPosition = p;
            }

            float open = Mathf.InverseLerp(railRestY, topY, railY);
            float louver = Mathf.Max(0f, 1f - slatWidth / spacing * Mathf.Abs(Mathf.Sin(angle * Mathf.Deg2Rad)));
            Transmission = open + (1f - open) * louver;
            if (windowLight != null)
            {
                float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-4f, 15f, GameClock.SunElevation));
                windowLight.intensity = windowIntensity * Transmission * day;
                windowLight.enabled = windowLight.intensity > 0.01f;
            }
        }
    }
}
