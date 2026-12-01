using System;
using UnityEditor;
using UnityEngine;

namespace FPVR.Diagnostics.EditorTools
{
    public static class PerformanceModelChecks
    {
        [MenuItem("FPVR/Diagnostics/Run Performance Model Checks")]
        public static void Run()
        {
            CheckStatistics();
            CheckTimedWindow();
            var settings = ScriptableObject.CreateInstance<PerformanceSettings>();
            try
            {
                CheckReferenceEnvironment(settings);
                CheckSrsInputBoundary(settings);
                settings.requiredFlightSeconds = 2;
                settings.targetRenderedFps = 2;
                settings.requiredInputEvents = 2;
                CheckFrameAcceptance(settings);
                CheckInputAcceptance(settings);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
            Debug.Log("FPVR performance model checks passed (frame metrics, rolling window, acceptance guards, event correlation, reference cohorts, and exact SRS latency boundary).");
        }

        static void CheckStatistics()
        {
            RequireNear(PerformanceStatistics.Fps(12.5), 80, "Frame interval conversion");
            Require(double.IsNaN(PerformanceStatistics.Fps(0)), "A zero interval should be unavailable.");
            var values = new double[101];
            for (int i = 0; i < values.Length; i++) values[i] = values.Length - i;
            var stats = new PerformanceDistribution(values, values.Length, 100, 50);
            RequireNear(stats.Mean, 51, "Mean interval");
            RequireNear(PerformanceStatistics.Fps(stats.Mean), 1000d / 51, "Average FPS");
            RequireNear(PerformanceStatistics.Fps(stats.Maximum), 1000d / 101, "Minimum FPS");
            RequireNear(PerformanceStatistics.Fps(stats.Minimum), 1000, "Maximum FPS");
            RequireNear(stats.P95, 96, "Nearest-rank P95");
            RequireNear(stats.OnePercentLowFps, 1000d / 100.5, "One percent low FPS uses two slowest intervals for 101 frames");
            RequireNear(stats.WithinTarget, 10000d / 101, "Inclusive SRS threshold");
            RequireNear(stats.WithinHazard, 5000d / 101, "Independent hazard threshold");
            var empty = new PerformanceDistribution(Array.Empty<double>(), 0);
            Require(double.IsNaN(empty.Mean) && double.IsNaN(empty.P95) && double.IsNaN(empty.OnePercentLowFps),
                "Empty percentiles and averages should be unavailable.");
        }

        static void CheckTimedWindow()
        {
            var samples = new TimedPerformanceSamples(3);
            samples.Add(0, 10);
            samples.Add(1, 20);
            samples.Add(20, 30);
            samples.Add(31, 40);
            PerformanceDistribution full = samples.Read(0);
            Require(full.Count == 3 && full.Minimum == 20, "A full sample buffer should discard only the oldest sample.");
            Require(samples.Read(1).Count == 3, "The cutoff is inclusive.");
            PerformanceDistribution recent = samples.Read(1.01);
            Require(recent.Count == 2 && recent.Mean == 35, "The rolling window should exclude expired samples.");
            Require(samples.Read(32).Count == 0, "A window without new data should become empty.");
            samples.Clear();
            Require(samples.Read(0).Count == 0, "Clearing the buffer should discard all previous data.");
            samples.Add(35, 12);
            Require(samples.Read(0).Count == 1 && samples.Read(0).Mean == 12, "The buffer should be reusable.");
        }

        static void CheckReferenceEnvironment(PerformanceSettings settings)
        {
            Require(settings.IsRequiredEnvironment("meadow") && settings.IsRequiredEnvironment("Practice Hangar"),
                "The default required environments should match runtime identifiers.");
            Require(!settings.IsRequiredEnvironment("Canyon") && !settings.IsRequiredEnvironment(null),
                "Unknown and missing environments are unqualified.");
            Require(settings.IsInputReference("FPVR_Tutorials", "free-flight") &&
                !settings.IsInputReference("FPVR_Tutorials", "tutorial-straight") &&
                !settings.IsInputReference("FPVR_Demo", "free-flight"), "The latency reference must match both scene and course.");
        }

        static void CheckFrameAcceptance(PerformanceSettings settings)
        {
            var qualified = CreateRun(settings);
            AddFrame(qualified, .5, 10, 10);
            AddFrame(qualified, 1, 15, -1);
            AddFrame(qualified, 1.5, 20, 20);
            AddFrame(qualified, 2, 25, 30);
            AddFrame(qualified, 2.5, 30, -1);
            BenchmarkSummary summary = qualified.CalculateSummary();
            RequireStatus(summary.FrameAssessment, "PASS", "Qualified standalone normal flight meets the threshold at equality");
            RequireNear(summary.AssessedFps, 2, "Only frames in the required interval count towards acceptance");
            Require(summary.Frame.Count == 5 && summary.MemoryMinimum == 10 && summary.MemoryMean == 20 && summary.MemoryMaximum == 30,
                "Session statistics should retain later frames and ignore unavailable memory.");

            var tooSlow = CreateRun(settings);
            AddFrame(tooSlow, .5);
            AddFrame(tooSlow, 1.5);
            AddFrame(tooSlow, 2);
            RequireStatus(tooSlow.CalculateSummary().FrameAssessment, "FAIL", "A complete but too-slow run fails");

            var shortRun = CreateRun(settings);
            AddFrame(shortRun, 1.99);
            RequireStatus(shortRun.CalculateSummary().FrameAssessment, "INSUFFICIENT DATA", "Duration must reach the requirement");

            var invalidRuns = new[]
            {
                CreateRun(settings, standalone: false, pcvr: true),
                CreateRun(settings, requiredEnvironment: false),
                CreateRun(settings, scenario: BenchmarkScenario.StationaryDrone),
                CreateRun(settings, frameCapacity: 3),
                CreateRun(settings),
                CreateRun(settings)
            };
            invalidRuns[4].MarkInterrupted("Runtime focus changed.");
            invalidRuns[5].MarkFlightInterrupted("Flight suspended.");
            for (int i = 0; i < invalidRuns.Length; i++)
            {
                BenchmarkRun run = invalidRuns[i];
                for (int frame = 1; frame <= 4; frame++) AddFrame(run, frame * .5);
                RequireStatus(run.CalculateSummary().FrameAssessment, "INSUFFICIENT DATA", "FPS guard case " + (i + 1));
            }
            Require(invalidRuns[3].FrameOverflow && invalidRuns[3].FrameCount == 3, "Frame overflow should preserve a bounded prefix.");
        }

        static void CheckInputAcceptance(PerformanceSettings settings)
        {
            var cohort = CreateRun(settings);
            AddFrame(cohort, 1);
            AddInput(cohort, 1, 1, expectedMask: 3); // Missing pitch is an incomplete event.
            AddInput(cohort, 4, 10);
            AddInput(cohort, 3, 100);
            AddInput(cohort, 2, 45, expectedMask: 3);
            AddInput(cohort, 2, 110, axis: FlightInputAxis.Pitch, expectedMask: 3);
            AddInput(cohort, 5, 5, source: FlightInputSource.Keyboard);
            AddInput(cohort, 6, 20, elapsed: 1.01); // Consumption outside the benchmark window.
            BenchmarkSummary summary = cohort.CalculateSummary();
            RequireStatus(summary.InputAssessment, "FAIL", "A later input cannot improve the first eligible N events");
            Require(summary.Input.Count == 4 && summary.IncompleteInputEvents == 1, "Use complete input events once across all supported sources.");
            RequireNear(summary.Input.Maximum, 110, "Use a multi-axis event's worst response");
            Require(summary.AssessedInputCount == 2 && summary.AssessedInputPercent == 50, "Cohort should use receipt ID order and an inclusive threshold.");

            var pcvr = CreateRun(settings, standalone: false, pcvr: true);
            AddFrame(pcvr, 1);
            AddInput(pcvr, 1, 1, source: FlightInputSource.XR);
            AddInput(pcvr, 2, 90, source: FlightInputSource.Gamepad);
            AddInput(pcvr, 3, 100, source: FlightInputSource.Gamepad);
            RequireStatus(pcvr.CalculateSummary().InputAssessment, "PASS", "PCVR uses its gamepad reference configuration");

            var invalidRuns = new[]
            {
                CreateRun(settings, standalone: false),
                CreateRun(settings, referenceEnvironment: false),
                CreateRun(settings, inputCapacity: 1),
                CreateRun(settings),
                CreateRun(settings),
                CreateRun(settings),
                CreateRun(settings)
            };
            invalidRuns[3].MarkInterrupted("Runtime focus changed.");
            invalidRuns[4].MarkFlightInterrupted("Flight suspended.");
            for (int i = 0; i < invalidRuns.Length; i++)
            {
                BenchmarkRun run = invalidRuns[i];
                AddFrame(run, 1);
                AddInput(run, 1, 10);
                AddInput(run, 2, 10, source: i == 5 ? FlightInputSource.Gamepad : FlightInputSource.XR,
                    expectedMask: i == 6 ? 3 : 1);
                RequireStatus(run.CalculateSummary().InputAssessment, "INSUFFICIENT DATA", "Input guard case " + (i + 1));
            }
            Require(invalidRuns[2].InputOverflow && invalidRuns[2].InputCount == 1, "Input overflow should preserve a bounded prefix.");
        }

        static void CheckSrsInputBoundary(PerformanceSettings settings)
        {
            for (int passingEvents = 94; passingEvents <= 95; passingEvents++)
            {
                var run = CreateRun(settings, inputCapacity: 100);
                AddFrame(run, 1);
                for (int i = 0; i < 100; i++) AddInput(run, i + 1, i < passingEvents ? 100 : 100.1);
                BenchmarkSummary summary = run.CalculateSummary();
                RequireStatus(summary.InputAssessment, passingEvents == 95 ? "PASS" : "FAIL", "Default 95 of 100 SRS boundary");
                RequireNear(summary.AssessedInputPercent, passingEvents, "SRS cohort percentage");
                RequireNear(summary.Input.WithinHazard, 0, "Passing the SRS threshold need not meet the hazard target");
            }
        }

        static BenchmarkRun CreateRun(PerformanceSettings settings, bool standalone = true, bool pcvr = false,
            bool requiredEnvironment = true, bool referenceEnvironment = true, int frameCapacity = 10, int inputCapacity = 10,
            BenchmarkScenario scenario = BenchmarkScenario.NormalFreeFlight) => new BenchmarkRun(settings, scenario,
                settings.defaultDurationSeconds, 0, DateTimeOffset.UnixEpoch, "FPVR_Tutorials", "Meadow", "free-flight",
                standalone ? "Standalone XR" : pcvr ? "PCVR" : "Desktop", "Test configuration", standalone, pcvr,
                requiredEnvironment, referenceEnvironment, frameCapacity, inputCapacity);

        static void AddFrame(BenchmarkRun run, double elapsed, double ms = 12.5, long memory = -1) =>
            run.AddFrame(new BenchmarkFrameRow(elapsed, ms, double.NaN, double.NaN, memory, float.NaN));

        static void AddInput(BenchmarkRun run, long id, double ms, FlightInputAxis axis = FlightInputAxis.Throttle,
            FlightInputSource source = FlightInputSource.XR, int expectedMask = 1, double elapsed = .5) =>
            run.AddInput(new BenchmarkInputRow(elapsed, elapsed - ms / 1000, id, axis, source, expectedMask, ms, 1));

        static void RequireStatus(BenchmarkAssessment assessment, string expected, string message) =>
            Require(assessment.Status == expected, message + " (expected " + expected + ", observed " + assessment.Status +
                " because " + assessment.Reason + ").");

        static void RequireNear(double actual, double expected, string message) =>
            Require(Math.Abs(actual - expected) < .0001, message + " (expected " + expected + ", observed " + actual + ").");

        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException("FPVR performance model check failed: " + message);
        }
    }
}
