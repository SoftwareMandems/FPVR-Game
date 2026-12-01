using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FPVR.PhysicsLab.EditorTools
{
    [InitializeOnLoad]
    public static class PhysicsLabPlayChecks
    {
        const string Active = "FPVR.PhysicsLab.PlayCheckActive";
        const string ExitCode = "FPVR.PhysicsLab.PlayCheckExitCode";
        static IEnumerator checks;

        static PhysicsLabPlayChecks()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update += AdvanceChecks;
        }

        [MenuItem("FPVR/Physics Lab/Run All Experiment Checks")]
        public static void Run()
        {
            SessionState.SetBool(Active, true);
            SessionState.SetInt(ExitCode, 1);
            try { PhysicsLabEditor.EnterLab(); }
            catch { SessionState.EraseBool(Active); SessionState.EraseInt(ExitCode); throw; }
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Active, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode) checks = CheckExperiments();
            if (state != PlayModeStateChange.EnteredEditMode) return;
            if (checks is IDisposable lifetime) lifetime.Dispose();
            checks = null;
            int result = SessionState.GetInt(ExitCode, 1);
            SessionState.EraseBool(Active);
            SessionState.EraseInt(ExitCode);
            if (result == 0) Debug.Log("FPVR PHYSICS LAB PLAY CHECKS PASSED");
            if (Application.isBatchMode) EditorApplication.Exit(result);
        }

        static void AdvanceChecks()
        {
            if (checks == null) return;
            try
            {
                if (checks.MoveNext()) return;
                SessionState.SetInt(ExitCode, 0);
            }
            catch (Exception error) { Debug.LogException(error); }
            if (checks is IDisposable lifetime) lifetime.Dispose();
            checks = null;
            EditorApplication.isPlaying = false;
        }

        static IEnumerator CheckExperiments()
        {
            var lab = UnityEngine.Object.FindAnyObjectByType<PhysicsLabSession>();
            Require(lab && lab.Drone && lab.Runner, "The saved PhysicsLab scene must create the shared drone and runner.");
            var drone = lab.Drone;
            var runner = lab.Runner;
            var recorder = drone.GetComponent<FlightTelemetryRecorder>();
            Require(recorder && !drone.Body.useGravity, "The lab drone must use the existing gravity path and recorder.");
            CheckGraphics(lab);
            float gravity = drone.gravity, airDensity = drone.airDensity, step = Time.fixedDeltaTime;
            float previousScale = Time.timeScale;
            string evidenceDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "PhysicsLabVerification"));
            var expectedTrials = new Dictionary<PhysicsExperimentKind, int>
            {
                [PhysicsExperimentKind.FreeFall] = 5, [PhysicsExperimentKind.Thrust] = 25,
                [PhysicsExperimentKind.Hover] = 10, [PhysicsExperimentKind.Rotation] = 60,
                [PhysicsExperimentKind.Momentum] = 5, [PhysicsExperimentKind.Collision] = 10
            };

            try
            {
                // Accelerate elapsed wall time while retaining the real solver timestep and force path.
                Time.timeScale = 12;

                var stopSettings = PhysicsExperimentSettings.Default(PhysicsExperimentKind.FreeFall, drone);
                stopSettings.Gravity = 6;
                Require(runner.StartRun(PhysicsExperimentKind.FreeFall, stopSettings) && drone.gravity == 6,
                    "Start must apply the requested trial conditions.");
                Require(!runner.StartRun(PhysicsExperimentKind.Hover, stopSettings), "A trial must have exclusive use of the drone.");
                runner.StopRun();
                Require(!runner.IsRunning && runner.Result?.Status == "NOT EVALUATED" && drone.gravity == gravity,
                    "Stop must preserve the partial run and restore overrides.");
                runner.ResetLab();
                Require(runner.Result == null && !drone.crashed && drone.Body.linearVelocity == Vector3.zero,
                    "Reset must return the drone and results to their initial state.");

                foreach (var kind in expectedTrials.Keys)
                {
                    var settings = PhysicsExperimentSettings.Default(kind, drone);
                    Require(runner.StartRun(kind, settings), runner.Status);
                    double deadline = EditorApplication.timeSinceStartup + 75;
                    while (runner.IsRunning && EditorApplication.timeSinceStartup < deadline) yield return null;
                    var result = runner.Result;
                    Require(!runner.IsRunning && result != null && result.Trials.Count == expectedTrials[kind],
                        $"{kind} did not finish all repetitions. {runner.Status}");
                    Require(result.Plots.Count > 0 && result.Trials.All(trial => trial.Samples.Count > 0 && trial.Metrics.Count > 0),
                        $"{kind} must publish measurements, metrics and charts.");
                    Require(drone.gravity == gravity && drone.airDensity == airDensity && Time.fixedDeltaTime == step,
                        $"{kind} must restore the lab conditions.");
                    CheckSamples(result, step);
                    if (kind == PhysicsExperimentKind.FreeFall) CheckFall(result);
                    if (kind == PhysicsExperimentKind.Collision) CheckWall(result, drone.crashSpeed);

                    var export = PhysicsDataExporter.ExportAsync(evidenceDirectory, result, lab.ReferenceDrone);
                    deadline = EditorApplication.timeSinceStartup + 20;
                    while (!export.IsCompleted && EditorApplication.timeSinceStartup < deadline) yield return null;
                    Require(export.IsCompleted, "CSV export timed out.");
                    string directory = export.GetAwaiter().GetResult();
                    foreach (string name in new[] { "summary.csv", "trials.csv", "telemetry.csv", "collisions.csv", "plots.csv" })
                        Require(File.Exists(Path.Combine(directory, name)), name + " is missing from the export.");
                    Require(File.ReadLines(Path.Combine(directory, "telemetry.csv")).Count() > result.Trials.Count,
                        "The telemetry export must include fixed-step samples.");
                    Debug.Log($"FPVR PhysicsLab {kind} | {result.Status} | {result.Trials.Count} trials | {directory}\n{result.Summary}");
                }
            }
            finally { Time.timeScale = previousScale; }
        }

        static void CheckGraphics(PhysicsLabSession lab)
        {
            var overlay = lab.GetComponent<PhysicsTelemetryOverlay>();
            Require(overlay && !overlay.IsVisible, "The flight overlay should start hidden.");
            overlay.SetVisible(true);
            var custom = lab.GetComponentsInChildren<UnityEngine.UI.Graphic>(true)
                .Where(graphic => graphic.GetType().Name is "PhysicsResultChart" or "PhysicsMotorDiagram").ToArray();
            Require(custom.Length == 2 && custom.All(graphic => graphic.TryGetComponent<CanvasRenderer>(out _)),
                "The result plot and motor diagram must each have a CanvasRenderer.");
            overlay.SetVisible(false);
        }

        static void CheckSamples(PhysicsExperimentResult result, float step)
        {
            foreach (var trial in result.Trials)
            {
                double previousTime = 0;
                Vector3 velocity = trial.InitialVelocity;
                foreach (var row in trial.Samples)
                {
                    var flight = row.Flight;
                    Require(Math.Abs(row.TimeSeconds - previousTime - step) < 1e-6 && flight.StepSeconds == step,
                        "Telemetry must contain one solved sample per configured step.");
                    Require((flight.Acceleration - (flight.Velocity - velocity) / step).sqrMagnitude < 1e-4f,
                        "Acceleration must use adjacent solved velocities.");
                    Require(Mathf.Abs(flight.WorldThrust.magnitude - flight.ThrustNewtons) < 1e-4f &&
                        flight.MassKg == result.Configuration.MassKg, "Telemetry must carry the applied force and configured mass.");
                    previousTime = row.TimeSeconds;
                    velocity = flight.Velocity;
                }
            }
        }

        static void CheckFall(PhysicsExperimentResult result)
        {
            var first = result.Trials[0].Samples;
            foreach (var trial in result.Trials)
            {
                Require(trial.Samples.Count == first.Count &&
                    Mathf.Abs(trial.Samples.Last().Flight.Position.y - first.Last().Flight.Position.y) < 1e-5f,
                    "Identical free-fall initial conditions should repeat within 10 µm on this solver.");
                Require(trial.Samples.All(sample => sample.Flight.ThrustNewtons == 0), "The ideal drop must have the motors off.");
            }
        }

        static void CheckWall(PhysicsExperimentResult result, float crashSpeed)
        {
            foreach (var trial in result.Trials)
            {
                Require(trial.Collisions.Any(collision => collision.IsWall), "Each wall approach must produce a real wall contact.");
                var hit = trial.Collisions.First(collision => collision.IsWall);
                Require(hit.TriggeredCrash == (hit.RelativeVelocity.magnitude > crashSpeed),
                    "The actual impact speed must determine whether a wall contact triggers a crash.");
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
