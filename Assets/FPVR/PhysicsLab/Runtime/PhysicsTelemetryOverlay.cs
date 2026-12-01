using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using static FPVR.PhysicsLab.PhysicsLabUi;

namespace FPVR.PhysicsLab
{
    [DisallowMultipleComponent]
    public sealed class PhysicsTelemetryOverlay : MonoBehaviour
    {
        public const string KeyboardBinding = "<Keyboard>/f5";
        public const string QuestBinding = "<XRController>{RightHand}/{Primary2DAxisClick}";
        public const string GamepadBinding = "<Gamepad>/select";

        static readonly Vector2 Size = new Vector2(486, 419);
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly string[] MotorNames = { "Front left", "Front right", "Rear left", "Rear right" };

        readonly Text[] motorValues = new Text[4];
        readonly Text[] readouts = new Text[8];
        DroneFlight drone;
        FlightTelemetryRecorder recorder;
        Camera cameraView;
        InputAction toggle;
        PhysicsLabUi ui;
        RectTransform panel;
        Text state, orientation, angularVelocity;
        PhysicsMotorDiagram diagram;
        bool inLab;
        double refreshAt;

        public bool IsVisible => ui != null && ui.Canvas && ui.Canvas.gameObject.activeSelf;

        public void Attach(DroneFlight flight, Camera camera, string keyboard = KeyboardBinding,
            string quest = QuestBinding, string gamepad = GamepadBinding)
        {
            if (toggle != null || !flight) return;
            drone = flight;
            recorder = FlightTelemetryRecorder.Attach(flight);
            cameraView = camera;
            toggle = new InputAction("Toggle flight physics telemetry", InputActionType.Button);
            foreach (string binding in new[] { keyboard, quest, gamepad })
                if (!string.IsNullOrWhiteSpace(binding)) toggle.AddBinding(binding);
            if (isActiveAndEnabled) toggle.Enable();
        }

        public void SetCamera(Camera camera, bool labMode = false)
        {
            cameraView = camera;
            inLab = labMode;
            if (IsVisible) ApplyLayout();
        }

        public void SetVisible(bool visible)
        {
            if (visible && !recorder) return;
            if (visible && ui == null) Build();
            if (ui == null || !ui.Canvas) return;
            ui.Canvas.gameObject.SetActive(visible);
            if (!visible) return;
            ApplyLayout();
            refreshAt = 0;
        }

        void OnEnable() => toggle?.Enable();

        void OnDisable()
        {
            toggle?.Disable();
            SetVisible(false);
        }

        void OnDestroy()
        {
            toggle?.Dispose();
            ui?.Destroy();
        }

        void Update()
        {
            if (toggle == null || (!Application.isFocused && !Application.isBatchMode)) return;
            if (toggle.WasPressedThisFrame()) SetVisible(!IsVisible);
            if (!IsVisible) return;
            ApplyLayout();
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < refreshAt) return;
            refreshAt = now + .10;
            Refresh();
        }

        void ApplyLayout()
        {
            bool xr = cameraView && XRSettings.isDeviceActive;
            Vector3 position = inLab ? new Vector3(0, -.74f, 2.4f) : new Vector3(-1.05f, -.07f, 2.4f);
            ui.Layout(cameraView, Size, position, .00142f);
            if (xr)
            {
                panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one * .5f;
                panel.anchoredPosition = Vector2.zero;
            }
            else if (inLab)
            {
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(.5f, 0);
                panel.anchoredPosition = new Vector2(0, 22);
            }
            else
            {
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0, .5f);
                panel.anchoredPosition = new Vector2(22, -40);
            }
        }

        void Build()
        {
            ui = new PhysicsLabUi(transform, "FPVR flight telemetry", 480);
            panel = ui.Box(ui.Root, "Flight telemetry", 0, 0, Size.x, Size.y, Background).rectTransform;
            ui.Box(panel, "Accent", 0, 0, Size.x, 3, Cyan);
            ui.Text(panel, "FPVR / FLIGHT TELEMETRY", 18, 10, 420, 31, 24, Cyan, FontStyle.Bold);
            state = ui.Text(panel, "Waiting for a physics step", 18, 43, 451, 20, 15, Secondary);

            Row(0, "Altitude", 18, 72);
            Row(1, "Mass", 248, 72);
            Row(2, "Speed", 18, 99);
            Row(3, "Vertical speed", 248, 99);
            Row(4, "Acceleration", 18, 126);
            Row(5, "Throttle command", 248, 126);
            Row(6, "Total thrust", 18, 153);
            Row(7, "Gravity", 248, 153);

            ui.Box(panel, "Attitude divider", 18, 186, 450, 1, Border);
            orientation = ui.Text(panel, "Pitch / Roll / Yaw     N/A", 18, 193, 451, 25, 17, Primary);
            angularVelocity = ui.Text(panel, "Body angular X / Y / Z     N/A", 18, 221, 451, 25, 17, Primary);
            ui.Box(panel, "Motor header", 18, 253, 450, 23, Surface);
            ui.Text(panel, "MOTOR OUTPUT / BODY-UP FORCE", 25, 253, 410, 23, 15, Cyan, FontStyle.Bold);

            diagram = Rect(panel, "Top-down motor layout", 19, 286, 159, 111).gameObject.AddComponent<PhysicsMotorDiagram>();
            diagram.material = ui.Material;
            diagram.raycastTarget = false;
            ui.Text(panel, "+Z", 26, 281, 42, 21, 14, Secondary);
            ui.Text(panel, "Horizontal thrust arrow", 20, 393, 166, 21, 13, Secondary);
            for (int i = 0; i < motorValues.Length; i++)
            {
                int y = 282 + 31 * i;
                ui.Text(panel, MotorNames[i], 195, y, 99, 26, 16, Secondary);
                motorValues[i] = ui.Text(panel, "N/A", 294, y, 172, 26, 17, Primary, FontStyle.Bold, TextAnchor.MiddleRight);
            }
        }

        void Row(int index, string label, float x, float y)
        {
            ui.Text(panel, label, x, y, 124, 24, 16, Secondary);
            readouts[index] = ui.Text(panel, "N/A", x + 120, y, 102, 24, 17, Primary,
                FontStyle.Bold, TextAnchor.MiddleRight);
        }

        void Refresh()
        {
            if (!recorder.HasSample) return;
            var sample = recorder.Latest;
            string mode = sample.IsCrashed ? "Crashed" : sample.IsArmed ? "Armed" : "Disarmed";
            state.text = mode + "   /   " + Number(sample.StepSeconds * 1000f, " ms physics step");
            state.color = sample.IsCrashed ? Red : sample.IsArmed ? Green : Secondary;
            readouts[0].text = Number(sample.Position.y, " m");
            readouts[1].text = Number(sample.MassKg, " kg", "0.00");
            readouts[2].text = Number(sample.Velocity.magnitude, " m/s");
            readouts[3].text = Number(sample.Velocity.y, " m/s");
            readouts[4].text = Number(sample.Acceleration.magnitude, " m/s²");
            readouts[5].text = Number(sample.Throttle * 100f, "%", "+0;-0;0");
            readouts[6].text = Number(sample.ThrustNewtons, " N");
            readouts[7].text = Number(sample.GravityMetresPerSecondSquared, " m/s²", "0.00");
            orientation.text = "Pitch / Roll / Yaw     " + Triple(sample.PitchRollYawDegrees, "°");
            angularVelocity.text = "Body angular X / Y / Z     " + Triple(sample.BodyAngularVelocityRadians * Mathf.Rad2Deg, "°/s");
            for (int i = 0; i < motorValues.Length; i++)
                motorValues[i].text = Number(sample.MotorForces[i], " N", "0.00") + "   /   " + Number(sample.MotorSpeedsRpm[i], " RPM", "0");
            diagram.SetFlight(sample, drone.maxMotorThrust);
        }

        static string Triple(Vector3 value, string units) => Number(value.x, units) + "  /  " + Number(value.y, units) + "  /  " + Number(value.z, units);

        static string Number(float value, string units, string format = "0.0") => float.IsNaN(value) || float.IsInfinity(value)
            ? "N/A" : value.ToString(format, Invariant) + units;
    }

    // Motor intensities use the configured per-motor limit. The arrow projects the applied
    // total thrust onto the world-horizontal plane in the drone's current heading frame.
    [RequireComponent(typeof(CanvasRenderer))]
    sealed class PhysicsMotorDiagram : Graphic
    {
        static readonly Vector2[] Arms = { new Vector2(-1, 1), new Vector2(1, 1), new Vector2(-1, -1), new Vector2(1, -1) };
        Vector4 fills;
        Vector2 projection;

        public void SetFlight(FlightTelemetrySample sample, float maxMotorThrust)
        {
            float limit = Mathf.Max(.01f, maxMotorThrust);
            for (int i = 0; i < Arms.Length; i++) fills[i] = Mathf.Clamp01(sample.MotorForces[i] / limit);
            Vector3 forward = sample.Rotation * Vector3.forward;
            forward.y = 0f;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            projection = new Vector2(Vector3.Dot(sample.WorldThrust, right), Vector3.Dot(sample.WorldThrust, forward));
            projection /= Mathf.Max(.01f, sample.ThrustNewtons);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            Vector2 centre = rectTransform.rect.center;
            for (int i = 0; i < Arms.Length; i++)
            {
                Vector2 p = centre + new Vector2(Arms[i].x * 49, Arms[i].y * 35);
                PhysicsLabGraphics.Segment(vertices, centre, p, 7, Border);
                PhysicsLabGraphics.Fill(vertices, new Rect(p.x - 15, p.y - 13, 30, 26), Surface);
                float intensity = fills[i];
                if (intensity > 0f)
                    PhysicsLabGraphics.Fill(vertices, new Rect(p.x - 12, p.y - 10, 24, 20 * intensity), Color32.Lerp(Cyan, Green, intensity));
            }
            PhysicsLabGraphics.Fill(vertices, new Rect(centre.x - 10, centre.y - 15, 20, 30), Border);
            PhysicsLabGraphics.Segment(vertices, centre + new Vector2(-6, 14), centre + new Vector2(0, 22), 2, Primary);
            PhysicsLabGraphics.Segment(vertices, centre + new Vector2(0, 22), centre + new Vector2(6, 14), 2, Primary);
            if (projection.sqrMagnitude < .0004f) return;
            Vector2 end = centre + Vector2.ClampMagnitude(projection, 1f) * 43f;
            Vector2 direction = (end - centre).normalized;
            Vector2 perpendicular = new Vector2(-direction.y, direction.x);
            PhysicsLabGraphics.Segment(vertices, centre, end, 2, Cyan);
            PhysicsLabGraphics.Segment(vertices, end, end - direction * 6f + perpendicular * 4f, 2, Cyan);
            PhysicsLabGraphics.Segment(vertices, end, end - direction * 6f - perpendicular * 4f, 2, Cyan);
        }
    }
}
