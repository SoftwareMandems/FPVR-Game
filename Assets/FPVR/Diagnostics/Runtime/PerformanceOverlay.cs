using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace FPVR.Diagnostics
{
    public interface IPerformanceOverlaySource
    {
        PerformanceOverlaySnapshot ReadOverlaySnapshot();
        void CycleScenario();
        void CycleDuration();
        void StartOrStopBenchmark();
        void ResetBenchmark();
        void ExportBenchmark();
    }

    // Use NaN for measurements without a valid runtime sample.
    public struct PerformanceOverlaySnapshot
    {
        public double CurrentFps, AverageFps, MinimumFps, MaximumFps, OnePercentLowFps;
        public double CurrentFrameMs, AverageFrameMs, P95FrameMs, CpuFrameMs, GpuFrameMs;
        public double MemoryMiB, MemoryAverageMiB, MemoryMinimumMiB, MemoryMaximumMiB;
        public double LatestInputMs, AverageInputMs, MinimumInputMs, P95InputMs, MaximumInputMs;
        public double InputWithinTargetPercent, InputWithinHazardPercent;
        public double ElapsedSeconds, DurationSeconds, CompletedDurationSeconds, TargetFps, InputTargetMs, HazardTargetMs, HeadsetHz;
        public int InputSamples, InputAxisSamples;
        public bool IsRecording, HasSummary;
        public string ExecutionMode, Scenario, CompletedScenario, Environment, Hardware;
        public string FrameAssessment, InputAssessment, FrameAssessmentDetail, InputAssessmentDetail, ExportStatus;
    }

    [DisallowMultipleComponent]
    public sealed class PerformanceOverlay : MonoBehaviour
    {
        public const string DefaultKeyboardBinding = "<Keyboard>/f8";
        public const string DefaultControllerBinding = "<XRController>{LeftHand}/secondaryButton";
        public const string DefaultGamepadBinding = "<Gamepad>/rightStickPress";
        const float Width = 610, Height = 839;
        const double RefreshInterval = .25;
        const string Unavailable = "N/A";

        static readonly Color32 Background = new Color32(13, 23, 34, 235);
        static readonly Color32 Surface = new Color32(20, 37, 51, 212);
        static readonly Color32 Divider = new Color32(52, 83, 103, 210);
        static readonly Color32 Accent = new Color32(98, 224, 245, 255);
        static readonly Color32 Primary = new Color32(238, 246, 251, 255);
        static readonly Color32 Secondary = new Color32(171, 197, 216, 255);
        static readonly Color32 Muted = new Color32(139, 163, 181, 255);
        static readonly Color32 Green = new Color32(102, 237, 173, 255);
        static readonly Color32 Amber = new Color32(255, 201, 120, 255);
        static readonly Color32 Red = new Color32(255, 133, 149, 255);

        enum Command { Scenario, Duration, Run, Reset, Export, Count }

        sealed class Readout
        {
            public Text Label, Text;
            double last = double.NegativeInfinity;

            public void Show(double value, string units = "", Color32? color = null)
            {
                double rounded = value > 0 && value < .05 ? .01 : Math.Round(value, 1);
                if (!rounded.Equals(last))
                {
                    Text.text = Format(rounded, units);
                    last = rounded;
                }
                Text.color = Finite(value) ? color ?? Primary : Muted;
            }
        }

        readonly PerformanceGraphHistory history = new PerformanceGraphHistory();
        readonly RollingPerformanceGraph[] graphs = new RollingPerformanceGraph[3];
        readonly Text[] graphMaximum = new Text[3], graphTargets = new Text[3];
        readonly Readout[] graphCurrent = { new Readout(), new Readout(), new Readout() };
        readonly Text[] commandLabels = new Text[(int)Command.Count];
        readonly Image[] commandBackgrounds = new Image[(int)Command.Count];
        readonly string[] commandKeys = { "F7", "F6", "F9", "F10", "F11" };
        Readout currentFps, averageFps, minFps, maxFps, lowFps, headset, frame, frameAverage, frameP95, cpu, gpu, memory;
        Readout latestInput, averageInput, minInput, p95Input, maxInput, srsRate, hazardRate;
        Text environment, mode, memorySummary, inputTitle;
        Readout inputSamples;
        Text frameTitle, benchmarkState, benchmarkElapsed, frameVerdict, inputVerdict, exportStatus, commandHint;
        IPerformanceOverlaySource source;
        Camera view;
        Canvas canvas;
        RectTransform panel;
        Font font;
        Material headsetMaterial;
        InputAction toggle, select, execute;
        Command selection = Command.Run;
        bool headsetLayout;
        bool xrConfigured;
        double refreshAt;

        public bool IsVisible => canvas && canvas.gameObject.activeSelf;

        public void Initialize(Camera camera, IPerformanceOverlaySource data,
            string keyboardBinding = DefaultKeyboardBinding, string controllerBinding = DefaultControllerBinding,
            string gamepadBinding = DefaultGamepadBinding)
        {
            if (source != null) return;
            source = data ?? throw new ArgumentNullException(nameof(data));
            view = camera;
            toggle = Action("Toggle diagnostics", keyboardBinding, controllerBinding, gamepadBinding);
            select = Action("Select benchmark command", "<XRController>{LeftHand}/gripPressed", "<Gamepad>/leftShoulder");
            execute = Action("Execute benchmark command", "<XRController>{RightHand}/gripPressed", "<Gamepad>/rightShoulder");
            if (isActiveAndEnabled) EnableActions();
        }

        static InputAction Action(string name, params string[] bindings)
        {
            var action = new InputAction(name, InputActionType.Button);
            foreach (var binding in bindings)
                if (!string.IsNullOrWhiteSpace(binding)) action.AddBinding(binding);
            return action;
        }

        void OnEnable()
        {
            if (toggle != null) EnableActions();
        }

        void EnableActions()
        {
            toggle.Enable();
            select.Enable();
            execute.Enable();
        }

        void OnDisable()
        {
            toggle?.Disable();
            select?.Disable();
            execute?.Disable();
            SetVisible(false);
        }

        void OnDestroy()
        {
            toggle?.Dispose();
            select?.Dispose();
            execute?.Dispose();
            if (canvas) Destroy(canvas.gameObject);
            if (headsetMaterial) Destroy(headsetMaterial);
        }

        public void PushFrame(double clockSeconds, double frameMs) => history.AddFrame(clockSeconds, frameMs);
        public void PushInput(double clockSeconds, double latencyMs) => history.AddInput(clockSeconds, latencyMs);
        public void ResetGraphs() => history.Clear();

        public void SetVisible(bool visible)
        {
            if (visible && source == null) return;
            if (visible && !canvas) Build();
            if (!canvas || IsVisible == visible) return;
            canvas.gameObject.SetActive(visible);
            if (visible)
            {
                SetLayout();
                refreshAt = 0;
            }
        }

        void Update()
        {
            if (source == null || (!Application.isFocused && !Application.isBatchMode)) return;
            if (toggle.WasPressedThisFrame()) SetVisible(!IsVisible);

            var keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.f7Key.wasPressedThisFrame) Run(Command.Scenario);
                if (keyboard.f6Key.wasPressedThisFrame) Run(Command.Duration);
                if (keyboard.f9Key.wasPressedThisFrame) Run(Command.Run);
                if (keyboard.f10Key.wasPressedThisFrame) Run(Command.Reset);
                if (keyboard.f11Key.wasPressedThisFrame) Run(Command.Export);
            }
            if (!IsVisible) return;
            if (select.WasPressedThisFrame())
            {
                selection = (Command)(((int)selection + 1) % (int)Command.Count);
                refreshAt = 0;
            }
            if (execute.WasPressedThisFrame()) Run(selection);
            SetLayout();
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < refreshAt) return;
            refreshAt = now + RefreshInterval;
            Refresh(source.ReadOverlaySnapshot());
        }

        void Run(Command command)
        {
            switch (command)
            {
                case Command.Scenario: source.CycleScenario(); break;
                case Command.Duration: source.CycleDuration(); break;
                case Command.Run: source.StartOrStopBenchmark(); break;
                case Command.Reset: source.ResetBenchmark(); break;
                case Command.Export: source.ExportBenchmark(); break;
            }
            refreshAt = 0;
        }

        void SetLayout()
        {
            bool headset = XRSettings.isDeviceActive && view;
            if (xrConfigured && headset == headsetLayout) return;
            xrConfigured = true;
            headsetLayout = headset;
            var canvasRect = (RectTransform)canvas.transform;
            if (headset)
            {
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = view;
                canvasRect.SetParent(view.transform, false);
                canvasRect.anchorMin = canvasRect.anchorMax = canvasRect.pivot = Vector2.one * .5f;
                canvasRect.sizeDelta = new Vector2(Width, Height);
                canvasRect.SetLocalPositionAndRotation(new Vector3(1.05f, .28f, 2.25f), Quaternion.identity);
                canvasRect.localScale = Vector3.one * .00155f;
                panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one;
                panel.anchoredPosition = Vector2.zero;
            }
            else
            {
                canvasRect.SetParent(transform, false);
                canvasRect.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                canvasRect.localScale = Vector3.one;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
                panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one;
                panel.anchoredPosition = new Vector2(-20, -20);
            }
            refreshAt = 0;
        }

        void Build()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            // Reuse the FPVR stereo UI shader so a nearby wall cannot cover the panel.
            var shader = Resources.Load<Shader>("TutorialOverlay");
            if (shader) headsetMaterial = new Material(shader) { name = "Diagnostics overlay" };
            var root = new GameObject("FPVR performance overlay", typeof(RectTransform));
            root.SetActive(false);
            root.transform.SetParent(transform, false);
            canvas = root.AddComponent<Canvas>();
            canvas.sortingOrder = 450;
            var canvasScaler = root.AddComponent<CanvasScaler>();
            canvasScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            canvasScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            canvasScaler.referenceResolution = new Vector2(1760, 990);
            canvasScaler.dynamicPixelsPerUnit = 1.5f;

            panel = Shape(root.transform, "Performance panel", 0, 0, Width, Height, Background).rectTransform;
            Shape(panel, "Cyan edge", 0, 0, Width, 3, Accent);
            Label(panel, "FPVR / PERFORMANCE", 18, 11, 363, 29, 25, Accent, FontStyle.Bold);
            mode = Label(panel, "", 369, 16, 223, 22, 15, Primary, FontStyle.Bold, TextAnchor.MiddleRight);
            environment = Label(panel, "", 18, 41, 574, 20, 14, Secondary);

            frameTitle = Section("APPLICATION", 66);
            currentFps = Row("Current application FPS", 18, 91);
            averageFps = Row("Average FPS", 315, 91);
            minFps = Row("Minimum FPS", 18, 115);
            maxFps = Row("Maximum FPS", 315, 115);
            lowFps = Row("1% low FPS", 18, 139);
            headset = Row("Headset refresh rate", 315, 139);
            frame = Row("Current frame time", 18, 163);
            frameAverage = Row("Average frame time", 315, 163);
            cpu = Row("CPU frame time", 18, 187);
            gpu = Row("GPU frame time", 315, 187);
            memory = Row("Unity allocated memory", 18, 211);
            frameP95 = Row("P95 frame time", 315, 211);
            memorySummary = Label(panel, "", 18, 236, 574, 20, 14, Secondary);

            inputTitle = Section("SOFTWARE INPUT TO PHYSICS", 261);
            latestInput = Row("Latest latency", 18, 286);
            averageInput = Row("Average latency", 315, 286);
            minInput = Row("Minimum latency", 18, 310);
            p95Input = Row("P95 latency", 315, 310);
            maxInput = Row("Maximum latency", 18, 334);
            inputSamples = Row("Axis samples", 315, 334);
            srsRate = Row("Within SRS target", 18, 358);
            hazardRate = Row("Within hazard target", 315, 358);

            BuildGraph(PerformanceGraphMetric.Fps, "Application FPS", 386);
            BuildGraph(PerformanceGraphMetric.FrameTime, "Frame time peak (ms)", 457);
            BuildGraph(PerformanceGraphMetric.Latency, "Input latency peak (ms)", 528);

            Section("BENCHMARK", 603);
            benchmarkState = Label(panel, "", 18, 627, 348, 23, 17, Primary, FontStyle.Bold);
            benchmarkElapsed = Label(panel, "", 362, 627, 230, 23, 17, Primary, FontStyle.Bold, TextAnchor.MiddleRight);
            for (int i = 0; i < commandLabels.Length; i++)
            {
                var command = Shape(panel, ((Command)i).ToString(), 18 + i * 116, 655, 110, 25, Surface);
                commandBackgrounds[i] = command;
                commandLabels[i] = Label(command.transform, "", 0, 0, 110, 25, 14, Primary, FontStyle.Bold, TextAnchor.MiddleCenter);
            }
            commandHint = Label(panel, "", 18, 682, 574, 19, 13, Secondary);
            frameVerdict = Label(panel, "", 18, 706, 574, 36, 14, Secondary, alignment: TextAnchor.UpperLeft);
            inputVerdict = Label(panel, "", 18, 745, 574, 36, 14, Secondary, alignment: TextAnchor.UpperLeft);
            exportStatus = Label(panel, "", 18, 785, 574, 44, 13, Secondary, alignment: TextAnchor.UpperLeft);
        }

        Text Section(string name, float y)
        {
            Shape(panel, name + " section", 18, y, 574, 21, Surface);
            Shape(panel, name + " accent", 18, y, 2, 21, Accent);
            return Label(panel, name, 28, y, 554, 21, 14, Accent, FontStyle.Bold);
        }

        Readout Row(string caption, float x, float y)
        {
            var label = Label(panel, caption, x, y, 177, 23, 16, Secondary);
            var value = Label(panel, "", x + 171, y, 106, 23, 17, Primary, FontStyle.Bold, TextAnchor.MiddleRight);
            return new Readout { Label = label, Text = value };
        }

        void BuildGraph(PerformanceGraphMetric metric, string title, float y)
        {
            int index = (int)metric;
            var card = Shape(panel, title + " card", 18, y, 574, 67, Surface).transform;
            Label(card, title, 9, 2, 219, 17, 14, Primary, FontStyle.Bold);
            graphTargets[index] = Label(card, "", 216, 2, 256, 17, 13, Amber, FontStyle.Normal, TextAnchor.MiddleRight);
            graphTargets[index].supportRichText = metric == PerformanceGraphMetric.Latency;
            graphCurrent[index].Text = Label(card, "", 470, 2, 96, 17, 15, Primary, FontStyle.Bold, TextAnchor.MiddleRight);
            graphMaximum[index] = Label(card, "", 5, 20, 39, 14, 12, Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            Label(card, "0", 5, 42, 39, 13, 12, Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            Label(card, "-30 s", 50, 49, 64, 17, 12, Secondary);
            Label(card, "Now", 502, 49, 64, 17, 12, Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            var graph = Position(card, title + " plot", 50, 23, 515, 26).gameObject.AddComponent<RollingPerformanceGraph>();
            graph.material = headsetMaterial;
            graph.Bind(history, metric);
            graphs[index] = graph;
        }

        Text Label(Transform parent, string content, float x, float y, float width, float height, int size, Color32 color,
            FontStyle style = FontStyle.Normal, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var text = Position(parent, string.IsNullOrEmpty(content) ? "Readout" : content, x, y, width, height).gameObject.AddComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = alignment;
            text.text = content;
            text.color = color;
            text.material = headsetMaterial;
            text.supportRichText = false;
            text.raycastTarget = false;
            return text;
        }

        Image Shape(Transform parent, string name, float x, float y, float width, float height, Color32 color)
        {
            var image = Position(parent, name, x, y, width, height).gameObject.AddComponent<Image>();
            image.color = color;
            image.material = headsetMaterial;
            image.raycastTarget = false;
            return image;
        }

        static RectTransform Position(Transform parent, string name, float x, float y, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        void Refresh(PerformanceOverlaySnapshot data)
        {
            mode.text = data.ExecutionMode;
            environment.text = string.IsNullOrWhiteSpace(data.Hardware) ? data.Environment : data.Environment + "  /  " + data.Hardware;
            string scope = data.HasSummary ? "  /  BENCHMARK SUMMARY" : "  /  ROLLING 30 S";
            frameTitle.text = "APPLICATION" + scope;
            inputTitle.text = "SOFTWARE INPUT TO PHYSICS" + scope;

            double frameTarget = data.TargetFps > 0 ? 1000 / data.TargetFps : double.NaN;
            currentFps.Show(data.CurrentFps, "", HighIsGood(data.CurrentFps, data.TargetFps));
            averageFps.Show(data.AverageFps, "", HighIsGood(data.AverageFps, data.TargetFps));
            minFps.Show(data.MinimumFps);
            maxFps.Show(data.MaximumFps);
            lowFps.Show(data.OnePercentLowFps);
            headset.Show(data.HeadsetHz, " Hz");
            frame.Show(data.CurrentFrameMs, " ms", LowIsGood(data.CurrentFrameMs, frameTarget, frameTarget / .9));
            frameAverage.Show(data.AverageFrameMs, " ms");
            frameP95.Show(data.P95FrameMs, " ms");
            cpu.Show(data.CpuFrameMs, " ms");
            gpu.Show(data.GpuFrameMs, " ms");
            memory.Show(data.MemoryMiB, " MiB");
            memorySummary.text = data.HasSummary
                ? $"Memory (min / avg / max)  {Format(data.MemoryMinimumMiB)} / {Format(data.MemoryAverageMiB)} / {Format(data.MemoryMaximumMiB, " MiB")}"
                : "";

            Color32 latencyColor = LowIsGood(data.LatestInputMs, data.HazardTargetMs, data.InputTargetMs);
            latestInput.Show(data.LatestInputMs, " ms", latencyColor);
            averageInput.Show(data.AverageInputMs, " ms");
            minInput.Show(data.MinimumInputMs, " ms");
            p95Input.Show(data.P95InputMs, " ms", LowIsGood(data.P95InputMs, data.HazardTargetMs, data.InputTargetMs));
            maxInput.Show(data.MaximumInputMs, " ms");
            inputSamples.Label.text = data.HasSummary ? "Valid events / axis rows" : "Axis samples";
            inputSamples.Text.text = data.HasSummary ? $"{data.InputSamples} / {data.InputAxisSamples}" : data.InputAxisSamples.ToString();
            srsRate.Label.text = "Within SRS " + Format(data.InputTargetMs, " ms");
            hazardRate.Label.text = "Within hazard " + Format(data.HazardTargetMs, " ms");
            srsRate.Show(data.InputWithinTargetPercent, "%");
            hazardRate.Show(data.InputWithinHazardPercent, "%");

            graphCurrent[0].Show(data.CurrentFps, "", HighIsGood(data.CurrentFps, data.TargetFps));
            graphCurrent[1].Show(data.CurrentFrameMs, " ms", LowIsGood(data.CurrentFrameMs, frameTarget, frameTarget / .9));
            graphCurrent[2].Show(data.LatestInputMs, " ms", latencyColor);
            graphTargets[0].text = "Target " + Format(data.TargetFps, " FPS");
            graphTargets[1].text = "Budget " + Format(frameTarget, " ms");
            graphTargets[2].text = $"SRS {Format(data.InputTargetMs, " ms")}  /  <color=#66EDAD>Hazard {Format(data.HazardTargetMs, " ms")}</color>";
            graphMaximum[0].text = graphs[0].Refresh(data.TargetFps).ToString("0", CultureInfo.InvariantCulture);
            graphMaximum[1].text = graphs[1].Refresh(frameTarget).ToString("0", CultureInfo.InvariantCulture);
            graphMaximum[2].text = graphs[2].Refresh(data.InputTargetMs, data.HazardTargetMs).ToString("0", CultureInfo.InvariantCulture);

            string scenario = data.HasSummary ? data.CompletedScenario : data.Scenario;
            double duration = data.HasSummary ? data.CompletedDurationSeconds : data.DurationSeconds;
            benchmarkState.text = (data.IsRecording ? "Recording  /  " : data.HasSummary ? "Complete  /  " : "Ready  /  ") + scenario;
            benchmarkState.color = data.IsRecording ? Green : Primary;
            benchmarkElapsed.text = Format(data.ElapsedSeconds, " s") + " / " + Format(duration, " s");
            for (int i = 0; i < commandLabels.Length; i++)
            {
                string name = i == (int)Command.Run ? (data.IsRecording ? "Stop" : "Start") : ((Command)i).ToString();
                commandLabels[i].text = headsetLayout ? name : commandKeys[i] + "  " + name;
                commandLabels[i].color = i == (int)selection ? Background : Primary;
                commandBackgrounds[i].color = i == (int)selection ? Accent : Surface;
            }
            string controllerHint = headsetLayout ? "Left grip selects, right grip runs" : "Left shoulder selects, right shoulder runs";
            bool nextChanged = data.HasSummary && (scenario != data.Scenario || duration != data.DurationSeconds);
            commandHint.text = nextChanged ? $"Next {data.Scenario} / {Format(data.DurationSeconds, " s")}   |   {controllerHint}" : controllerHint;
            SetVerdict(frameVerdict, "NFR-PERF-01", data.FrameAssessment, data.FrameAssessmentDetail, data.HasSummary);
            SetVerdict(inputVerdict, "NFR-PERF-02", data.InputAssessment, data.InputAssessmentDetail, data.HasSummary);
            bool hasMessage = !string.IsNullOrEmpty(data.ExportStatus);
            exportStatus.text = data.ExportStatus;
            exportStatus.rectTransform.anchoredPosition = new Vector2(18, data.HasSummary ? -785 : -706);
            panel.sizeDelta = new Vector2(Width, data.HasSummary ? Height : hasMessage ? 760 : 711);
        }

        static void SetVerdict(Text text, string requirement, string status, string detail, bool hasSummary)
        {
            text.text = hasSummary ? requirement + "  " + status + "  /  " + detail : "";
            text.color = status == "PASS" ? Green : status == "FAIL" ? Red : Amber;
        }

        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        static string Format(double value, string units = "") => !Finite(value) ? Unavailable :
            value > 0 && value < .05 ? "<0.1" + units : value.ToString("0.#", CultureInfo.InvariantCulture) + units;

        static Color32 HighIsGood(double value, double target) => !Finite(target) || target <= 0
            ? Primary : value >= target ? Green : value >= target * .9 ? Amber : Red;

        static Color32 LowIsGood(double value, double good, double acceptable) => !Finite(good) || !Finite(acceptable)
            ? Primary : value <= good ? Green : value <= acceptable ? Amber : Red;
    }
}
