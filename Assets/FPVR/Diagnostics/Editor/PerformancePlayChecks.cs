using System;
using System.Collections;
using System.IO;
using FPVR.Tutorials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace FPVR.Diagnostics.EditorTools
{
    [InitializeOnLoad]
    public static class PerformancePlayChecks
    {
        const string Prefix = "FPVR.PerformancePlayChecks.";
        static IEnumerator checks;

        static PerformancePlayChecks()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorApplication.update += Update;
        }

        [MenuItem("FPVR/Diagnostics/Run Desktop Play Mode Check")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Start the performance play check from Edit Mode.");
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/FPVR/Scenes/MainMenu.unity");
            Require(scene, "The FPVR main menu is missing.");
            SessionState.SetString(Prefix + "PreviousScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Prefix + "Active", true);
            SessionState.SetInt(Prefix + "Result", 1);
            EditorSceneManager.playModeStartScene = scene;
            EditorWindow.GetWindow(typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView")).Focus();
            EditorApplication.isPlaying = true;
        }

        public static void RunEditModeChecks()
        {
            PerformanceModelChecks.Run();
            InputLatencyChecks.Run();
            PerformanceExportChecks.Run();
        }

        static void OnPlayMode(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Prefix + "Active", false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode) checks = CheckFlight();
            if (state != PlayModeStateChange.EnteredEditMode) return;

            int result = SessionState.GetInt(Prefix + "Result", 1);
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(
                SessionState.GetString(Prefix + "PreviousScene", ""));
            SessionState.EraseString(Prefix + "PreviousScene");
            SessionState.EraseInt(Prefix + "Result");
            SessionState.EraseBool(Prefix + "Active");
            if (result == 0) Debug.Log("FPVR DESKTOP PERFORMANCE PLAY CHECK PASSED");
            if (Application.isBatchMode) EditorApplication.Exit(result);
        }

        static void Update()
        {
            if (checks == null) return;
            try
            {
                if (checks.MoveNext()) return;
                SessionState.SetInt(Prefix + "Result", 0);
            }
            catch (Exception error) { Debug.LogException(error); }
            (checks as IDisposable)?.Dispose();
            checks = null;
            EditorApplication.isPlaying = false;
        }

        static IEnumerator CheckFlight()
        {
            Require(SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                "Run the play check with graphics enabled.");
            var menu = UnityEngine.Object.FindAnyObjectByType<MainMenu>();
            Require(menu && !UnityEngine.Object.FindAnyObjectByType<PerformanceOverlay>(), "Diagnostics should stay out of the main menu.");
            menu.Play();
            var demoButton = menu.transform.Find("Level Selection/Demo Level")?.GetComponent<Button>();
            Require(demoButton && demoButton.IsInteractable(), "The level selector must offer Demo Level.");
            demoButton.onClick.Invoke();

            PerformanceMonitor monitor = null;
            TutorialHud briefing = null;
            double deadline = EditorApplication.timeSinceStartup + 45;
            while ((!monitor || !briefing) && EditorApplication.timeSinceStartup < deadline)
            {
                monitor = UnityEngine.Object.FindAnyObjectByType<PerformanceMonitor>();
                briefing = UnityEngine.Object.FindAnyObjectByType<TutorialHud>();
                if (!monitor || !briefing) yield return null;
            }
            var overlay = UnityEngine.Object.FindAnyObjectByType<PerformanceOverlay>();
            var drone = UnityEngine.Object.FindAnyObjectByType<DroneFlight>();
            Require(monitor && overlay && drone && !overlay.IsVisible, "Demo flight should start with diagnostics hidden.");
            Require(briefing && !briefing.Flying && drone.Body.isKinematic, "Demo Level must start with a flight briefing.");
            Require(monitor.ReadOverlaySnapshot().DurationSeconds == 120, "The default benchmark duration must be 120 seconds.");

            var previousKeyboard = Keyboard.current;
            var previousSettings = InputSystem.settings;
            var previousSettingsFlags = previousSettings.hideFlags;
            var settings = UnityEngine.Object.Instantiate(previousSettings);
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            previousSettings.hideFlags = HideFlags.None;
            InputSystem.settings = settings;
            var keyboard = InputSystem.AddDevice<Keyboard>();
            try
            {
                yield return null;
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Enter));
                deadline = EditorApplication.timeSinceStartup + 10;
                while (!briefing.Flying && EditorApplication.timeSinceStartup < deadline) yield return null;
                Require(briefing.Flying && drone.isActiveAndEnabled && !drone.Body.isKinematic,
                    "Confirming the briefing with neutral controls must enter flight.");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.F8));
                deadline = EditorApplication.timeSinceStartup + 10;
                while (!overlay.IsVisible && EditorApplication.timeSinceStartup < deadline) yield return null;
                Require(overlay.IsVisible, "The configured default overlay binding must display diagnostics.");

                monitor.StartOrStopBenchmark();
                deadline = EditorApplication.timeSinceStartup + 10;
                while (monitor.ReadOverlaySnapshot().ElapsedSeconds == 0 && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                Require(monitor.ReadOverlaySnapshot().ElapsedSeconds > 0, "A benchmark must start on rendered frames.");
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Space, Key.W));
                deadline = EditorApplication.timeSinceStartup + 10;
                while (monitor.ReadOverlaySnapshot().InputSamples == 0 && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                Require(drone.armed && drone.Thrust > 0, "Flight inputs should still drive the drone with the overlay visible.");
                Require(monitor.ReadOverlaySnapshot().InputSamples > 0, "The flight input should be measured.");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.F8, Key.Space));
                deadline = EditorApplication.timeSinceStartup + 10;
                while (overlay.IsVisible && EditorApplication.timeSinceStartup < deadline) yield return null;
                Require(!overlay.IsVisible && drone.armed, "Hiding diagnostics should leave the drone armed.");
                monitor.StartOrStopBenchmark();
                deadline = EditorApplication.timeSinceStartup + 10;
                while (!monitor.ReadOverlaySnapshot().HasSummary && EditorApplication.timeSinceStartup < deadline) yield return null;
                var summary = monitor.ReadOverlaySnapshot();
                Require(summary.HasSummary && summary.ElapsedSeconds > 0 && summary.AverageFps > 0,
                    "Stopping must preserve actual rendered frame measurements.");
                Require(summary.FrameAssessment == "INSUFFICIENT DATA" && summary.InputAssessment == "INSUFFICIENT DATA",
                    "A brief desktop run must leave the SRS assessments insufficient.");

                monitor.ExportBenchmark();
                const string saved = "CSV saved to ";
                deadline = EditorApplication.timeSinceStartup + 10;
                string status = monitor.ReadOverlaySnapshot().ExportStatus;
                while (!status.StartsWith(saved, StringComparison.Ordinal) && EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                    status = monitor.ReadOverlaySnapshot().ExportStatus;
                }
                Require(status.StartsWith(saved, StringComparison.Ordinal), "The benchmark export did not finish.");
                string directory = Path.Combine(Application.persistentDataPath, "FPVR-Benchmarks", status.Substring(saved.Length));
                Require(File.Exists(Path.Combine(directory, "summary.csv")) && File.ReadAllLines(Path.Combine(directory, "inputs.csv")).Length > 1 &&
                    File.ReadAllLines(Path.Combine(directory, "frames.csv")).Length > 1, "The exported capture is incomplete.");
                monitor.ResetBenchmark();
                Require(!monitor.ReadOverlaySnapshot().HasSummary && monitor.ReadOverlaySnapshot().ElapsedSeconds == 0,
                    "Reset must clear the completed run.");

                var performanceSettings = Resources.Load<PerformanceSettings>("PerformanceSettings");
                Require(performanceSettings, "The editable performance configuration is missing.");
                var previousPresets = performanceSettings.durationPresets;
                try
                {
                    performanceSettings.durationPresets = new[] { 1 };
                    monitor.CycleDuration();
                }
                finally { performanceSettings.durationPresets = previousPresets; }
                monitor.StartOrStopBenchmark();
                deadline = EditorApplication.timeSinceStartup + 10;
                while (!monitor.ReadOverlaySnapshot().HasSummary && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                var timedSummary = monitor.ReadOverlaySnapshot();
                Require(timedSummary.HasSummary && timedSummary.ElapsedSeconds >= 1 && !timedSummary.IsRecording,
                    "A timed benchmark should stop automatically at its configured duration.");
            }
            finally
            {
                if (keyboard.added) InputSystem.RemoveDevice(keyboard);
                if (previousKeyboard != null && previousKeyboard.added) previousKeyboard.MakeCurrent();
                InputSystem.settings = previousSettings;
                previousSettings.hideFlags = previousSettingsFlags;
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
