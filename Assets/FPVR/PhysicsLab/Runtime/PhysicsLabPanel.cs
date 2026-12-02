using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using UnityEngine.XR;
using static FPVR.PhysicsLab.PhysicsLabUi;

namespace FPVR.PhysicsLab
{
    [DisallowMultipleComponent]
    public sealed class PhysicsLabPanel : MonoBehaviour
    {
        const float ControlsWidth = 490, ResultsWidth = 620, RowHeight = 37;
        const float PlotX = 73, PlotY = 333, PlotWidth = 516, PlotHeight = 229;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        enum Field { Trials, Altitude, Duration, Gravity, AirDensity, Tolerance, LowInput, HighInput, LowSpeed, HighSpeed, WallDistance }

        sealed class Control
        {
            public Image Marker;
            public Action<int> Adjust;
            public Action Activate;
            public bool CanFocus = true;
        }

        sealed class Parameter
        {
            public Field Field;
            public Text Label, Value;
            public Control Control;
            public Button Lower, Higher;
        }

        static readonly string[] Titles =
        {
            "Gravity and free fall", "Thrust and acceleration", "Open-loop hover", "Pitch, roll and yaw",
            "Momentum and inertia", "Wall collision"
        };

        static readonly string[] Descriptions =
        {
            "Release the disarmed drone over level ground and compare its fall with the ideal gravity equations.",
            "Apply five throttle levels from rest and compare measured acceleration with the thrust and weight balance.",
            "Compare cold-start and initialized-rotor hover using the same open-loop throttle command.",
            "Apply positive and negative body-rate commands at two magnitudes on each axis.",
            "Apply a pitch pulse and observe velocity and displacement after command release.",
            "Test low- and high-speed contacts with the wall, including collision response and reset."
        };

        static readonly string[] ToleranceLabels =
        {
            "Fall-time tolerance", "Acceleration tolerance", "Altitude tolerance", "Rate tolerance", "Speed-jump tolerance", "Penetration tolerance"
        };

        static readonly string[] ToleranceUnits = { " s", " m/s²", " m", " °/s", " m/s", " m" };
        static readonly float[] ToleranceSteps = { .005f, .02f, .05f, 1, .05f, .01f };

        readonly List<Parameter> parameters = new List<Parameter>(11);
        readonly List<Control> focusOrder = new List<Control>(18);
        readonly List<string> summaryPages = new List<string>();
        readonly Text[] xTicks = new Text[5], yTicks = new Text[5], legend = new Text[8];
        PhysicsExperimentRunner runner;
        PhysicsExperimentKind experiment;
        PhysicsExperimentSettings settings;
        PhysicsExperimentResult shownResult;
        PhysicsTelemetryOverlay telemetry;
        FlightTelemetryRecorder recorder;
        Camera observationCamera, fpvCamera, activeCamera;
        PhysicsReferenceDrone reference;
        PhysicsLabUi ui;
        RectTransform controlsPanel, resultsPanel, actionsPanel;
        Button experimentPrev, experimentNext, runButton, exportButton, cameraButton, summaryPrevious, summaryNext, plotPrevious, plotNext, legendButton;
        Control experimentControl, runControl, resetControl, exportControl, cameraControl, summaryControl, plotControl, legendControl;
        Text description, experimentName, status, live, controlHint, resultStatus, resultTitle, summaryText, summaryPage;
        Text plotTitle, plotPage, xAxis, yAxis, chartMetric, legendPage;
        PhysicsResultChart chart;
        InputAction xrNext, xrLower, xrHigher, xrActivate;
        int selection, summaryIndex, graphIndex, legendIndex;
        bool cameraIsFpv;
        double nextRefresh;
        Task<string> exportTask;
        string exportStatus;

        public void Attach(PhysicsExperimentRunner source, Camera fpv, Camera observation,
            PhysicsTelemetryOverlay overlay = null, PhysicsReferenceDrone referenceDrone = null)
        {
            if (runner || !source || !source.Drone) return;
            runner = source;
            recorder = FlightTelemetryRecorder.Attach(source.Drone);
            fpvCamera = fpv;
            observationCamera = observation;
            telemetry = overlay ? overlay : source.Drone.GetComponent<PhysicsTelemetryOverlay>();
            reference = referenceDrone ? referenceDrone : GetComponent<PhysicsLabSession>()?.ReferenceDrone;
            settings = PhysicsExperimentSettings.Default(experiment, source.Drone);

            Build();
            SetCamera(!observationCamera || (fpvCamera && fpvCamera.enabled && !observationCamera.enabled));
            xrNext = XrAction("Physics lab selection", "<XRController>{LeftHand}/{Primary2DAxisClick}");
            xrLower = XrAction("Physics lab decrease", "<XRController>{LeftHand}/triggerPressed");
            xrHigher = XrAction("Physics lab increase", "<XRController>{RightHand}/triggerPressed");
            xrActivate = XrAction("Physics lab activate", "<XRController>{RightHand}/primaryButton");
            if (isActiveAndEnabled) EnableActions();
            RefreshConfiguration();
        }

        static InputAction XrAction(string name, string path) => new InputAction(name, InputActionType.Button, path);

        void EnableActions()
        {
            xrNext?.Enable();
            xrLower?.Enable();
            xrHigher?.Enable();
            xrActivate?.Enable();
        }

        void OnEnable()
        {
            EnableActions();
            if (ui != null && ui.Canvas) ui.Canvas.gameObject.SetActive(true);
        }

        void OnDisable()
        {
            xrNext?.Disable();
            xrLower?.Disable();
            xrHigher?.Disable();
            xrActivate?.Disable();
            if (ui != null && ui.Canvas) ui.Canvas.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            xrNext?.Dispose();
            xrLower?.Dispose();
            xrHigher?.Dispose();
            xrActivate?.Dispose();
            ui?.Destroy();
        }

        void Update()
        {
            if (!runner) return;
            ui.Layout(activeCamera, ScreenSize, new Vector3(0, 0, 2.45f), .00146f);
            ReadExport();
            if (!FlightSettingsMenu.IsBlockingInput && (Application.isFocused || Application.isBatchMode))
                ReadControls();
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextRefresh) return;
            nextRefresh = now + .12;
            RefreshRun();
        }

        void ReadControls()
        {
            var keyboard = Keyboard.current;
            var gamepad = Gamepad.current;
            if (keyboard != null && keyboard.tabKey.wasPressedThisFrame)
                MoveFocus(keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed ? -1 : 1);
            else if ((gamepad != null && gamepad.dpad.down.wasPressedThisFrame) || xrNext.WasPressedThisFrame()) MoveFocus(1);
            else if (gamepad != null && gamepad.dpad.up.wasPressedThisFrame) MoveFocus(-1);

            if (focusOrder.Count == 0 || !focusOrder[selection].CanFocus) return;
            Control current = focusOrder[selection];
            if ((keyboard != null && keyboard.leftBracketKey.wasPressedThisFrame) ||
                (gamepad != null && gamepad.dpad.left.wasPressedThisFrame) || xrLower.WasPressedThisFrame()) current.Adjust?.Invoke(-1);
            if ((keyboard != null && keyboard.rightBracketKey.wasPressedThisFrame) ||
                (gamepad != null && gamepad.dpad.right.wasPressedThisFrame) || xrHigher.WasPressedThisFrame()) current.Adjust?.Invoke(1);
            if ((keyboard != null && keyboard.enterKey.wasPressedThisFrame) ||
                (gamepad != null && gamepad.buttonSouth.wasPressedThisFrame) || xrActivate.WasPressedThisFrame()) current.Activate?.Invoke();
        }

        void MoveFocus(int direction)
        {
            int count = focusOrder.Count;
            if (count == 0) return;
            do { selection = (selection + direction + count) % count; }
            while (!focusOrder[selection].CanFocus);
            HighlightSelection();
        }

        void HighlightSelection()
        {
            for (int i = 0; i < focusOrder.Count; i++)
                focusOrder[i].Marker.color = (i == selection && focusOrder[i].CanFocus) ? Cyan : Border;
        }

        void SetCamera(bool fpv)
        {
            cameraIsFpv = fpv && fpvCamera;
            activeCamera = cameraIsFpv ? fpvCamera : observationCamera;
            if (!activeCamera) activeCamera = fpvCamera;
            SetCameraEnabled(fpvCamera, activeCamera == fpvCamera);
            SetCameraEnabled(observationCamera, activeCamera == observationCamera);
            if (telemetry) telemetry.SetCamera(activeCamera, true);
            if (cameraButton) Label(cameraButton).text = cameraIsFpv ? "View  FPV" : "View  Observation";
            ui.Layout(activeCamera, ScreenSize, new Vector3(0, 0, 2.45f), .00146f);
        }

        static void SetCameraEnabled(Camera camera, bool value)
        {
            if (!camera) return;
            camera.enabled = value;
            if (camera.TryGetComponent<AudioListener>(out var listener)) listener.enabled = value;
        }

        void SelectExperiment(int direction)
        {
            if (runner.IsRunning) return;
            int count = Titles.Length;
            experiment = (PhysicsExperimentKind)(((int)experiment + direction + count) % count);
            settings = PhysicsExperimentSettings.Default(experiment, runner.Drone);
            RefreshConfiguration();
        }

        void ToggleRun()
        {
            exportStatus = null;
            if (runner.IsRunning) runner.StopRun();
            else runner.StartRun(experiment, settings);
            RefreshRun();
        }

        void ResetLab()
        {
            exportStatus = null;
            runner.ResetLab();
            RefreshRun();
        }

        void Export()
        {
            if (exportTask != null || runner.IsRunning || runner.Result == null) return;
            try
            {
                exportTask = PhysicsDataExporter.ExportAsync(Application.persistentDataPath, runner.Result, reference);
                exportStatus = "Writing CSV files…";
            }
            catch (Exception error)
            {
                exportStatus = "CSV export failed. See the Unity log.";
                Debug.LogException(error, this);
            }
            RefreshRun();
        }

        void ReadExport()
        {
            if (exportTask == null || !exportTask.IsCompleted) return;
            if (exportTask.IsCompletedSuccessfully)
            {
                exportStatus = "CSV folder  " + System.IO.Path.GetFileName(exportTask.Result);
                Debug.Log("FPVR PhysicsLab CSV saved to " + exportTask.Result, this);
            }
            else
            {
                exportStatus = "CSV export failed. See the Unity log.";
                Debug.LogException(exportTask.Exception, this);
            }
            exportTask = null;
            nextRefresh = 0;
        }

        void RefreshRun()
        {
            bool running = runner.IsRunning;
            bool canExport = !running && runner.Result != null && exportTask == null;
            foreach (var parameter in parameters)
            {
                parameter.Lower.interactable = parameter.Higher.interactable = !running;
                parameter.Control.CanFocus = !running;
            }
            experimentPrev.interactable = experimentNext.interactable = !running;
            experimentControl.CanFocus = !running;
            exportButton.interactable = exportControl.CanFocus = canExport;
            Label(runButton).text = running ? "Stop" : "Start run";
            status.text = running ? $"{runner.Status}   /   Trial {runner.TrialNumber} of {runner.TotalTrials}" : exportStatus ?? runner.Status;
            status.color = running ? Green : Secondary;
            if (recorder && recorder.HasSample)
            {
                var sample = recorder.Latest;
                live.text = FormattableString.Invariant($"{sample.Position.y:0.00} m altitude   /   {sample.Velocity.magnitude:0.00} m/s   /   {sample.ThrustNewtons:0.00} N");
            }
            controlHint.text = XRSettings.isDeviceActive
                ? "Left stick click selects · Triggers adjust · A activates\nRight stick click shows flight telemetry"
                : "Tab selects · [ / ] adjust · Enter activates\nGamepad D-pad / A · F5 shows flight telemetry";

            if (shownResult != runner.Result) SetResult(runner.Result);
            if (focusOrder.Count > 0 && !focusOrder[selection].CanFocus) MoveFocus(1);
            HighlightSelection();
        }

        void Build()
        {
            ui = new PhysicsLabUi(transform, "FPVR PhysicsLab dashboard", 465);
            ui.Canvas.gameObject.AddComponent<GraphicRaycaster>();
            if (!EventSystem.current)
            {
                var events = new GameObject("PhysicsLab mouse events");
                events.transform.SetParent(transform, false);
                events.AddComponent<EventSystem>();
                events.AddComponent<InputSystemUIInputModule>();
            }

            controlsPanel = ui.Box(ui.Root, "Experiment control panel", 20, 20, ControlsWidth, 720, Background).rectTransform;
            ui.Box(controlsPanel, "Accent", 0, 0, ControlsWidth, 3, Cyan);
            ui.Text(controlsPanel, "FPVR / PHYSICS LAB", 18, 12, 445, 33, 27, Cyan, FontStyle.Bold);
            live = ui.Text(controlsPanel, "Waiting for the first physics step", 18, 48, 454, 24, 17, Secondary);

            var selector = ui.Box(controlsPanel, "Experiment selector", 18, 83, 454, 41, Surface).rectTransform;
            experimentControl = NewControl(selector, 41, SelectExperiment, () => SelectExperiment(1));
            experimentPrev = ui.Button(selector, "‹", 7, 3, 39, 35, () => SelectExperiment(-1), 22);
            experimentNext = ui.Button(selector, "›", 408, 3, 39, 35, () => SelectExperiment(1), 22);
            experimentName = ui.Text(selector, "", 54, 1, 347, 39, 19, Primary, FontStyle.Bold, TextAnchor.MiddleCenter);
            description = ui.Text(controlsPanel, "", 18, 134, 454, 56, 17, Secondary, FontStyle.Normal, TextAnchor.UpperLeft);
            ui.Box(controlsPanel, "Configuration header", 18, 194, 454, 27, Surface);
            ui.Text(controlsPanel, "TRIAL CONFIGURATION", 26, 194, 260, 27, 16, Cyan, FontStyle.Bold);
            ui.Text(controlsPanel, "Provisional tolerance", 274, 194, 186, 27, 13, Amber, FontStyle.Normal, TextAnchor.MiddleRight);

            DefineParameter(Field.Trials, "Trials per condition");
            DefineParameter(Field.Altitude, "Initial clearance");
            DefineParameter(Field.Duration, "Duration");
            DefineParameter(Field.Gravity, "Gravity");
            DefineParameter(Field.AirDensity, "Air density");
            DefineParameter(Field.LowInput, "Low input");
            DefineParameter(Field.HighInput, "High input");
            DefineParameter(Field.LowSpeed, "Low impact speed");
            DefineParameter(Field.HighSpeed, "High impact speed");
            DefineParameter(Field.WallDistance, "Distance to wall");
            DefineParameter(Field.Tolerance, "Tolerance");

            actionsPanel = Rect(controlsPanel, "Run actions", 18, 596, 454, 126);
            runButton = ActionButton(actionsPanel, "Start run", 0, 0, 111, ToggleRun, out runControl);
            ActionButton(actionsPanel, "Reset", 118, 0, 72, ResetLab, out resetControl);
            exportButton = ActionButton(actionsPanel, "Export CSV", 197, 0, 104, Export, out exportControl);
            cameraButton = ActionButton(actionsPanel, "View  Observation", 308, 0, 146,
                () => SetCamera(!cameraIsFpv), out cameraControl, 14);
            status = ui.Text(actionsPanel, "", 0, 42, 451, 40, 16, Secondary, FontStyle.Normal, TextAnchor.UpperLeft);
            controlHint = ui.Text(actionsPanel, "", 0, 83, 451, 41, 14, Secondary, FontStyle.Normal, TextAnchor.UpperLeft);
            BuildResults();
        }

        Control NewControl(RectTransform row, float height, Action<int> adjust, Action activate)
        {
            var marker = ui.Box(row, "Selection marker", 0, 0, 3, height, Border);
            return new Control { Marker = marker, Adjust = adjust, Activate = activate };
        }

        Button ActionButton(Transform parent, string name, float x, float y, float width, Action run, out Control control, int size = 16)
        {
            var button = ui.Button(parent, name, x, y, width, 37, run.Invoke, size);
            control = NewControl((RectTransform)button.transform, 37, null, run);
            return button;
        }

        void DefineParameter(Field field, string name)
        {
            var row = ui.Box(controlsPanel, name + " row", 18, 0, 454, 33, Surface).rectTransform;
            var control = NewControl(row, 33, sign => ChangeParameter(field, sign), () => ChangeParameter(field, 1));
            var parameter = new Parameter
            {
                Field = field,
                Control = control,
                Label = ui.Text(row, name, 10, 0, 212, 33, 16, Secondary),
                Lower = ui.Button(row, "−", 240, 1, 34, 31, () => ChangeParameter(field, -1), 21),
                Higher = ui.Button(row, "+", 412, 1, 34, 31, () => ChangeParameter(field, 1), 21),
                Value = ui.Text(row, "", 279, 0, 128, 33, 17, Primary, FontStyle.Bold, TextAnchor.MiddleCenter)
            };
            parameters.Add(parameter);
        }

        static Text Label(Button button) => button.GetComponentInChildren<Text>();

        void RefreshConfiguration()
        {
            description.text = Descriptions[(int)experiment];
            experimentName.text = Titles[(int)experiment];
            int visible = 0;
            foreach (var parameter in parameters)
            {
                var row = (RectTransform)parameter.Value.transform.parent;
                bool show = ShowParameter(parameter.Field);
                row.gameObject.SetActive(show);
                if (!show) continue;
                row.anchoredPosition = new Vector2(18, -230 - RowHeight * visible++);
                parameter.Value.text = FormatParameter(parameter.Field);
                if (parameter.Field == Field.Tolerance) parameter.Label.text = ToleranceLabels[(int)experiment];
            }

            float actionsY = 236 + RowHeight * visible;
            actionsPanel.anchoredPosition = new Vector2(18, -actionsY);
            controlsPanel.sizeDelta = new Vector2(ControlsWidth, actionsY + 131);
            RefreshFocusOrder();
            RefreshRun();
        }

        bool ShowParameter(Field field) => field switch
        {
            Field.LowInput => experiment == PhysicsExperimentKind.Thrust || experiment == PhysicsExperimentKind.Rotation || experiment == PhysicsExperimentKind.Momentum,
            Field.HighInput => experiment == PhysicsExperimentKind.Thrust || experiment == PhysicsExperimentKind.Rotation,
            Field.LowSpeed or Field.HighSpeed or Field.WallDistance => experiment == PhysicsExperimentKind.Collision,
            Field.AirDensity => experiment != PhysicsExperimentKind.FreeFall && experiment != PhysicsExperimentKind.Thrust,
            _ => true
        };

        void RefreshFocusOrder()
        {
            Control old = focusOrder.Count == 0 ? runControl : focusOrder[selection];
            focusOrder.Clear();
            focusOrder.Add(experimentControl);
            foreach (var parameter in parameters)
                if (ShowParameter(parameter.Field)) focusOrder.Add(parameter.Control);
            focusOrder.Add(runControl);
            focusOrder.Add(resetControl);
            focusOrder.Add(exportControl);
            focusOrder.Add(cameraControl);
            if (shownResult != null)
            {
                if (summaryPages.Count > 1) focusOrder.Add(summaryControl);
                if (shownResult.Plots.Count > 0)
                {
                    if (shownResult.Plots.Count > 1) focusOrder.Add(plotControl);
                    if (shownResult.Plots[graphIndex].Series.Count > legend.Length) focusOrder.Add(legendControl);
                }
            }
            selection = Math.Max(0, focusOrder.IndexOf(old));
            HighlightSelection();
        }

        void ChangeParameter(Field field, int sign)
        {
            if (runner.IsRunning) return;
            switch (field)
            {
                case Field.Trials: settings.Trials = Mathf.Clamp(settings.Trials + sign, 1, 20); break;
                case Field.Altitude: settings.AltitudeMetres = Step(settings.AltitudeMetres, sign, .5f, .5f, 30); break;
                case Field.Duration: settings.DurationSeconds = Step(settings.DurationSeconds, sign,
                    experiment == PhysicsExperimentKind.Thrust ? .04f : .5f, .04f, 20); break;
                case Field.Gravity: settings.Gravity = Step(settings.Gravity, sign, .1f,
                    experiment == PhysicsExperimentKind.FreeFall ? .1f : 0, 60); break;
                case Field.AirDensity: settings.AirDensity = Step(settings.AirDensity, sign, .1f, 0, 10); break;
                case Field.Tolerance: settings.Tolerance = Step(settings.Tolerance, sign, ToleranceSteps[(int)experiment], 0, 100); break;
                case Field.LowInput: settings.LowInput = Step(settings.LowInput, sign, .05f, experiment == PhysicsExperimentKind.Thrust ? -1 : .05f,
                    experiment == PhysicsExperimentKind.Momentum ? 1 : settings.HighInput - .05f); break;
                case Field.HighInput: settings.HighInput = Step(settings.HighInput, sign, .05f, settings.LowInput + .05f, 1); break;
                case Field.LowSpeed: settings.LowSpeedMps = Step(settings.LowSpeedMps, sign, .5f, .5f, settings.HighSpeedMps - .5f); break;
                case Field.HighSpeed: settings.HighSpeedMps = Step(settings.HighSpeedMps, sign, .5f, settings.LowSpeedMps + .5f, 20); break;
                case Field.WallDistance: settings.WallDistanceMetres = Step(settings.WallDistanceMetres, sign, .5f, 1, 12); break;
            }
            RefreshConfiguration();
        }

        static float Step(float value, int sign, float increment, float minimum, float maximum) =>
            Mathf.Clamp(value + sign * increment, minimum, maximum);

        string FormatParameter(Field field) => field switch
        {
            Field.Trials => settings.Trials.ToString(Invariant),
            Field.Altitude => Format(settings.AltitudeMetres) + " m",
            Field.Duration => Format(settings.DurationSeconds) + " s",
            Field.Gravity => Format(settings.Gravity) + " m/s²",
            Field.AirDensity => Format(settings.AirDensity) + " kg/m³",
            Field.Tolerance => Format(settings.Tolerance) + ToleranceUnits[(int)experiment],
            Field.LowInput => Format(settings.LowInput * 100, "0.#") + "%",
            Field.HighInput => Format(settings.HighInput * 100, "0.#") + "%",
            Field.LowSpeed => Format(settings.LowSpeedMps) + " m/s",
            Field.HighSpeed => Format(settings.HighSpeedMps) + " m/s",
            _ => Format(settings.WallDistanceMetres) + " m"
        };

        void BuildResults()
        {
            resultsPanel = ui.Box(ui.Root, "PhysicsLab results", 0, 0, ResultsWidth, 769, Background).rectTransform;
            resultsPanel.anchorMin = resultsPanel.anchorMax = resultsPanel.pivot = Vector2.one;
            resultsPanel.anchoredPosition = new Vector2(-20, -20);
            ui.Box(resultsPanel, "Accent", 0, 0, ResultsWidth, 3, Cyan);
            resultTitle = ui.Text(resultsPanel, "", 18, 12, 582, 31, 24, Cyan, FontStyle.Bold);
            resultStatus = ui.Text(resultsPanel, "", 18, 47, 580, 29, 19, Amber, FontStyle.Bold);
            ui.Box(resultsPanel, "Summary background", 18, 81, 584, 181, Surface);
            summaryText = ui.Text(resultsPanel, "", 28, 89, 564, 164, 17, Primary, FontStyle.Normal, TextAnchor.UpperLeft);
            summaryText.resizeTextForBestFit = true;
            summaryText.resizeTextMinSize = 14;
            summaryText.resizeTextMaxSize = 17;

            var summaryRow = Rect(resultsPanel, "Summary page actions", 18, 266, 584, 26);
            summaryControl = NewControl(summaryRow, 26, ChangeSummaryPage, () => ChangeSummaryPage(1));
            summaryPage = ui.Text(summaryRow, "", 10, 0, 395, 26, 15, Secondary);
            summaryPrevious = ui.Button(summaryRow, "‹", 512, 0, 32, 26, () => ChangeSummaryPage(-1), 20);
            summaryNext = ui.Button(summaryRow, "›", 552, 0, 32, 26, () => ChangeSummaryPage(1), 20);

            var plotRow = ui.Box(resultsPanel, "Plot selection", 18, 298, 584, 31, Surface).rectTransform;
            plotControl = NewControl(plotRow, 31, ChangePlot, () => ChangePlot(1));
            plotTitle = ui.Text(plotRow, "", 10, 0, 412, 30, 17, Cyan, FontStyle.Bold);
            plotPage = ui.Text(plotRow, "", 417, 0, 89, 30, 15, Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            plotPrevious = ui.Button(plotRow, "‹", 512, 1, 31, 29, () => ChangePlot(-1), 20);
            plotNext = ui.Button(plotRow, "›", 551, 1, 31, 29, () => ChangePlot(1), 20);

            chart = Rect(resultsPanel, "Measured and reference plot", PlotX, PlotY, PlotWidth, PlotHeight).gameObject.AddComponent<PhysicsResultChart>();
            chart.material = ui.Material;
            chart.raycastTarget = false;
            yAxis = ui.Text(resultsPanel, "", 18, PlotY + PlotHeight + 29, 317, 22, 16, Secondary);
            xAxis = ui.Text(resultsPanel, "", 324, PlotY + PlotHeight + 29, 272, 22, 16, Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            for (int i = 0; i < xTicks.Length; i++)
            {
                xTicks[i] = ui.Text(resultsPanel, "", PlotX - 29 + PlotWidth * i / 4, PlotY + PlotHeight, 58, 28, 14,
                    Secondary, FontStyle.Normal, TextAnchor.MiddleCenter);
                yTicks[i] = ui.Text(resultsPanel, "", 19, PlotY + PlotHeight * (4 - i) / 4 - 10, 49, 20, 14,
                    Secondary, FontStyle.Normal, TextAnchor.MiddleRight);
            }

            chartMetric = ui.Text(resultsPanel, "", 18, 614, 579, 25, 15, Primary);
            ui.Box(resultsPanel, "Legend divider", 18, 641, 583, 1, Border);
            for (int i = 0; i < legend.Length; i++)
                legend[i] = ui.Text(resultsPanel, "", 20 + (i % 2) * 291, 647 + (i / 2) * 23, 282, 22, 14, Secondary);
            legendPage = ui.Text(resultsPanel, "", 20, 740, 478, 23, 15, Secondary);
            legendButton = ui.Button(resultsPanel, "Legend ›", 503, 740, 91, 23, ChangeLegend, 13);
            legendControl = NewControl((RectTransform)legendButton.transform, 23, _ => ChangeLegend(), ChangeLegend);
            resultsPanel.gameObject.SetActive(false);
        }

        void SetResult(PhysicsExperimentResult result)
        {
            shownResult = result;
            resultsPanel.gameObject.SetActive(result != null);
            summaryPages.Clear();
            summaryIndex = graphIndex = legendIndex = 0;
            if (result != null)
            {
                resultTitle.text = Titles[(int)result.Kind];
                resultStatus.text = result.Status + $"   /   {result.Trials.Count} recorded trials";
                resultStatus.color = result.Status == "PASS" ? Green : result.Status == "FAIL" ? Red : Amber;
                string tolerance = Format(result.Settings.Tolerance) + ToleranceUnits[(int)result.Kind];
                string configuration = FormattableString.Invariant($"Clearance {result.Settings.AltitudeMetres:0.###} m   /   g {result.Settings.Gravity:0.##} m/s²   /   step {result.Configuration.StepSeconds * 1000:0.##} ms");
                Paginate(configuration + "\nProvisional tolerance " + tolerance + "\n\n" + result.Summary);
                RefreshSummary();
                ShowPlot();
            }
            RefreshFocusOrder();
        }

        void Paginate(string value)
        {
            // The summary reports all conditions. Keep long result sets readable and retain
            // their line breaks across pages rather than truncating them to fit the card.
            if (string.IsNullOrEmpty(value)) return;
            const int charactersPerPage = 475;
            int start = 0;
            while (start < value.Length)
            {
                int end = Math.Min(start + charactersPerPage, value.Length);
                if (end < value.Length)
                {
                    int line = value.LastIndexOf('\n', end - 1, end - start);
                    int split = line > start + 160 ? line : value.LastIndexOf(' ', end - 1, end - start);
                    if (split > start) end = split + 1;
                }
                summaryPages.Add(value.Substring(start, end - start).Trim());
                start = end;
            }
        }

        void ChangeSummaryPage(int delta)
        {
            if (summaryPages.Count < 2) return;
            summaryIndex = (summaryIndex + delta + summaryPages.Count) % summaryPages.Count;
            RefreshSummary();
        }

        void RefreshSummary()
        {
            summaryText.text = summaryPages.Count > 0 ? summaryPages[summaryIndex] : "No results available.";
            summaryPage.text = summaryPages.Count > 1 ? $"Summary  {summaryIndex + 1} / {summaryPages.Count}" : "Summary";
            summaryPrevious.interactable = summaryNext.interactable = summaryPages.Count > 1;
        }

        void ChangePlot(int delta)
        {
            if (shownResult == null || shownResult.Plots.Count < 2) return;
            graphIndex = (graphIndex + delta + shownResult.Plots.Count) % shownResult.Plots.Count;
            legendIndex = 0;
            ShowPlot();
            RefreshFocusOrder();
        }

        void ShowPlot()
        {
            int count = shownResult.Plots.Count;
            bool present = count > 0;
            chart.enabled = present;
            plotPrevious.interactable = plotNext.interactable = count > 1;
            plotTitle.text = present ? shownResult.Plots[graphIndex].Title : "No plot data";
            plotPage.text = present ? $"{graphIndex + 1} / {count}" : "";
            xAxis.text = present ? "X   " + shownResult.Plots[graphIndex].Horizontal : "";
            yAxis.text = present ? "Y   " + shownResult.Plots[graphIndex].Vertical : "";
            if (present) chart.Bind(shownResult.Plots[graphIndex]);
            for (int i = 0; i < xTicks.Length; i++)
            {
                xTicks[i].text = present ? Tick(Mathf.Lerp(chart.Minimum.x, chart.Maximum.x, i / 4f)) : "";
                yTicks[i].text = present ? Tick(Mathf.Lerp(chart.Minimum.y, chart.Maximum.y, i / 4f)) : "";
            }
            chartMetric.text = present ? MetricForPlot(shownResult.Plots[graphIndex]) : "";
            ShowLegend();
        }

        string MetricForPlot(PhysicsExperimentPlot plot)
        {
            var plottedConditions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var series in plot.Series)
                if (!series.IsReference) plottedConditions.Add(series.Label);
            bool matchCondition = false;
            foreach (var trial in shownResult.Trials)
                if (plottedConditions.Contains(trial.Condition)) { matchCondition = true; break; }

            foreach (var name in plot.MetricNames)
            {
                foreach (var trial in shownResult.Trials)
                {
                    if (matchCondition && !plottedConditions.Contains(trial.Condition)) continue;
                    foreach (var metric in trial.Metrics)
                    {
                        if (metric.Name != name || double.IsNaN(metric.Actual) || double.IsInfinity(metric.Actual)) continue;
                        string value = metric.Actual.ToString("0.###", Invariant) + " " + metric.Unit;
                        string details = !double.IsNaN(metric.Rmse) ? "  /  RMSE " + metric.Rmse.ToString("0.###", Invariant) :
                            !double.IsNaN(metric.AbsoluteError) ? "  /  error " + metric.AbsoluteError.ToString("0.###", Invariant) : "";
                        return $"Trial {trial.Number}   /   {metric.Name} {value}" + details;
                    }
                }
            }
            return "";
        }

        void ChangeLegend()
        {
            if (shownResult == null || shownResult.Plots.Count == 0) return;
            int count = shownResult.Plots[graphIndex].Series.Count;
            if (count <= legend.Length) return;
            legendIndex = (legendIndex + 1) % ((count + legend.Length - 1) / legend.Length);
            ShowLegend();
        }

        void ShowLegend()
        {
            var series = shownResult.Plots.Count > 0 ? shownResult.Plots[graphIndex].Series : null;
            int count = series?.Count ?? 0;
            int first = legendIndex * legend.Length;
            for (int i = 0; i < legend.Length; i++)
            {
                int index = first + i;
                legend[i].text = index < count ? (series[index].IsReference ? "┄  " : "━  ") + series[index].Label : "";
                if (index < count) legend[i].color = PhysicsResultChart.SeriesColor(index);
            }
            legendPage.text = count > legend.Length ? $"Series {first + 1}–{Math.Min(first + legend.Length, count)} of {count}" : "";
            legendButton.gameObject.SetActive(count > legend.Length);
        }

        static string Tick(float value) => value != 0 && Mathf.Abs(value) < .001f ? value.ToString("0.0e+0", Invariant) : Format(value);
        static string Format(float value, string pattern = "0.###") => value.ToString(pattern, Invariant);
    }
}
