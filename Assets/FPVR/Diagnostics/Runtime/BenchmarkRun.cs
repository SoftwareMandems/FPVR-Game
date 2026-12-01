using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace FPVR.Diagnostics
{
    public readonly struct BenchmarkAssessment
    {
        public readonly string Status, Reason;

        BenchmarkAssessment(string status, string reason)
        {
            Status = status;
            Reason = reason;
        }

        public static BenchmarkAssessment Insufficient(string reason) => new BenchmarkAssessment("INSUFFICIENT DATA", reason);
        public static BenchmarkAssessment Evaluate(bool passed, string reason) => new BenchmarkAssessment(passed ? "PASS" : "FAIL", reason);
    }

    public sealed class BenchmarkRun
    {
        public DateTimeOffset StartedUtc { get; private set; }
        public long StartedTicks { get; private set; }
        public readonly string Scene, Environment, Course, Mode, Hardware;
        public readonly BenchmarkScenario Scenario;
        public readonly int Duration;
        public readonly BenchmarkFrameRow[] Frames;
        public readonly BenchmarkInputRow[] Inputs;
        public readonly List<KeyValuePair<string, string>> Metadata = new List<KeyValuePair<string, string>>();
        public readonly double TargetFps, RequiredSeconds, InputTargetMs, HazardMs, RequiredInputPercent;
        public readonly int RequiredInputEvents;

        public int FrameCount { get; private set; }
        public int InputCount { get; private set; }
        public double Elapsed { get; private set; }
        public bool FrameOverflow { get; private set; }
        public bool InputOverflow { get; private set; }
        public string Interruption { get; private set; }
        public string FlightInterruption { get; private set; }
        public string StopReason { get; private set; }

        readonly bool standaloneTarget, requiredEnvironment, referenceEnvironment;
        readonly FlightInputSource? referenceSource;

        public BenchmarkRun(PerformanceSettings settings, BenchmarkScenario scenario, int duration, long startedTicks,
            DateTimeOffset startedUtc, string scene, string environment, string course, string mode, string hardware,
            bool standaloneTarget, bool referencePcvr, bool requiredEnvironment, bool referenceEnvironment,
            int frameCapacity, int inputCapacity)
        {
            StartedTicks = startedTicks;
            StartedUtc = startedUtc;
            Scenario = scenario;
            Duration = duration;
            Scene = scene;
            Environment = environment;
            Course = course;
            Mode = mode;
            Hardware = hardware;
            this.standaloneTarget = standaloneTarget;
            this.requiredEnvironment = requiredEnvironment;
            this.referenceEnvironment = referenceEnvironment;
            if (standaloneTarget) referenceSource = FlightInputSource.XR;
            else if (referencePcvr) referenceSource = FlightInputSource.Gamepad;
            TargetFps = Math.Max(1, settings.targetRenderedFps);
            RequiredSeconds = Math.Max(1, settings.requiredFlightSeconds);
            InputTargetMs = Math.Max(1, settings.inputTargetMs);
            HazardMs = Math.Max(1, settings.hazardInputTargetMs);
            RequiredInputPercent = Math.Max(0, Math.Min(100, settings.requiredInputPercent));
            RequiredInputEvents = Math.Max(1, settings.requiredInputEvents);
            Frames = new BenchmarkFrameRow[frameCapacity];
            Inputs = new BenchmarkInputRow[inputCapacity];
        }

        public void AddFrame(BenchmarkFrameRow row)
        {
            Elapsed = row.ElapsedSeconds;
            if (FrameCount < Frames.Length) Frames[FrameCount++] = row;
            else FrameOverflow = true;
        }

        public void AddInput(BenchmarkInputRow row)
        {
            if (InputCount < Inputs.Length) Inputs[InputCount++] = row;
            else InputOverflow = true;
        }

        public void MarkInterrupted(string reason) => Interruption ??= reason;
        public void MarkFlightInterrupted(string reason) => FlightInterruption ??= reason;
        public void BeginAt(long ticks, DateTimeOffset utc)
        {
            StartedTicks = ticks;
            StartedUtc = utc;
        }

        public void Complete(string reason)
        {
            StopReason = reason;
            while (InputCount > 0 && Inputs[InputCount - 1].ElapsedSeconds > Elapsed) InputCount--;
        }
        public double ElapsedAt(long ticks) => (double)(ticks - StartedTicks) / Stopwatch.Frequency;

        readonly struct InputEvent
        {
            public readonly long Id;
            public readonly FlightInputSource Source;
            public readonly int Expected, Observed;
            public readonly double WorstMs;

            public InputEvent(BenchmarkInputRow row, InputEvent previous)
            {
                Id = row.EventId;
                Source = row.Source;
                Expected = previous.Expected | row.EventAxisMask;
                Observed = previous.Observed | (1 << (int)row.Axis);
                WorstMs = Math.Max(previous.WorstMs, row.LatencyMs);
            }
        }

        public BenchmarkSummary CalculateSummary()
        {
            var frameTimes = new double[FrameCount];
            long minMemory = long.MaxValue, maxMemory = -1;
            double memorySum = 0;
            int memoryCount = 0, framesInRequirementWindow = 0;
            for (int i = 0; i < FrameCount; i++)
            {
                BenchmarkFrameRow row = Frames[i];
                frameTimes[i] = row.FrameTimeMs;
                if (row.ElapsedSeconds <= RequiredSeconds) framesInRequirementWindow++;
                if (row.MemoryBytes < 0) continue;
                minMemory = Math.Min(minMemory, row.MemoryBytes);
                maxMemory = Math.Max(maxMemory, row.MemoryBytes);
                memorySum += row.MemoryBytes;
                memoryCount++;
            }

            var eventsById = new Dictionary<long, InputEvent>();
            for (int i = 0; i < InputCount; i++)
            {
                BenchmarkInputRow row = Inputs[i];
                if (row.ElapsedSeconds > Elapsed) continue;
                eventsById.TryGetValue(row.EventId, out InputEvent previous);
                eventsById[row.EventId] = new InputEvent(row, previous);
            }

            var completeEvents = new List<InputEvent>(eventsById.Count);
            foreach (InputEvent inputEvent in eventsById.Values)
                if (inputEvent.Observed == inputEvent.Expected) completeEvents.Add(inputEvent);
            completeEvents.Sort((a, b) => a.Id.CompareTo(b.Id));
            var inputTimes = new double[completeEvents.Count];
            int cohortCount = 0, cohortWithinLimit = 0;
            for (int i = 0; i < completeEvents.Count; i++)
            {
                InputEvent inputEvent = completeEvents[i];
                inputTimes[i] = inputEvent.WorstMs;
                if (inputEvent.Source != referenceSource || cohortCount >= RequiredInputEvents) continue;
                cohortCount++;
                if (inputEvent.WorstMs <= InputTargetMs) cohortWithinLimit++;
            }

            double assessedFps = Elapsed >= RequiredSeconds ? framesInRequirementWindow / RequiredSeconds : double.NaN;
            double assessedInputPercent = PerformanceStatistics.Percentage(cohortWithinLimit, cohortCount);
            return new BenchmarkSummary(new PerformanceDistribution(frameTimes, FrameCount),
                new PerformanceDistribution(inputTimes, inputTimes.Length, InputTargetMs, HazardMs),
                memoryCount > 0 ? minMemory : -1, memoryCount > 0 ? memorySum / memoryCount : double.NaN,
                maxMemory, assessedFps, cohortCount, assessedInputPercent, AssessFps(assessedFps),
                AssessInput(cohortCount, cohortWithinLimit, assessedInputPercent), eventsById.Count - completeEvents.Count);
        }

        BenchmarkAssessment AssessFps(double measuredFps)
        {
            if (!standaloneTarget) return BenchmarkAssessment.Insufficient("Target headset standalone required.");
            if (!requiredEnvironment) return BenchmarkAssessment.Insufficient("Required environment needed.");
            if (Scenario != BenchmarkScenario.NormalFreeFlight) return BenchmarkAssessment.Insufficient("Select Normal free flight.");
            if (Interruption != null || FlightInterruption != null)
                return BenchmarkAssessment.Insufficient(Interruption ?? FlightInterruption);
            if (FrameOverflow) return BenchmarkAssessment.Insufficient("Frame buffer capacity reached.");
            if (double.IsNaN(measuredFps)) return BenchmarkAssessment.Insufficient("Continuous test duration not reached.");
            return BenchmarkAssessment.Evaluate(measuredFps >= TargetFps,
                FormattableString.Invariant($"{measuredFps:0.###} FPS over {RequiredSeconds:g} s in this environment."));
        }

        BenchmarkAssessment AssessInput(int count, int withinLimit, double measuredPercent)
        {
            if (!referenceSource.HasValue) return BenchmarkAssessment.Insufficient("Reference headset and execution mode required.");
            if (!referenceEnvironment) return BenchmarkAssessment.Insufficient("Reference input environment required.");
            if (Scenario == BenchmarkScenario.StationaryDrone) return BenchmarkAssessment.Insufficient("An active flight scenario is required.");
            if (Interruption != null || FlightInterruption != null)
                return BenchmarkAssessment.Insufficient(Interruption ?? FlightInterruption);
            if (InputOverflow) return BenchmarkAssessment.Insufficient("Input buffer capacity reached.");
            if (count < RequiredInputEvents)
                return BenchmarkAssessment.Insufficient($"{count}/{RequiredInputEvents} reference-controller events.");
            return BenchmarkAssessment.Evaluate(measuredPercent >= RequiredInputPercent,
                FormattableString.Invariant($"{withinLimit}/{count} reference events within {InputTargetMs:g} ms."));
        }

        public void AddMetadata(string key, string value) => Metadata.Add(new KeyValuePair<string, string>(key, value));
        public void AddMetric(string key, double value) => AddMetadata(key,
            double.IsNaN(value) || double.IsInfinity(value) ? "" : value.ToString("R", CultureInfo.InvariantCulture));
    }

    public readonly struct BenchmarkSummary
    {
        public readonly PerformanceDistribution Frame, Input;
        public readonly long MemoryMinimum, MemoryMaximum;
        public readonly double MemoryMean, AssessedFps, AssessedInputPercent;
        public readonly int AssessedInputCount, IncompleteInputEvents;
        public readonly BenchmarkAssessment FrameAssessment, InputAssessment;

        public BenchmarkSummary(PerformanceDistribution frame, PerformanceDistribution input, long memoryMinimum,
            double memoryMean, long memoryMaximum, double assessedFps, int assessedInputCount, double assessedInputPercent,
            BenchmarkAssessment frameAssessment, BenchmarkAssessment inputAssessment, int incompleteInputEvents)
        {
            Frame = frame;
            Input = input;
            MemoryMinimum = memoryMinimum;
            MemoryMean = memoryMean;
            MemoryMaximum = memoryMaximum;
            AssessedFps = assessedFps;
            AssessedInputCount = assessedInputCount;
            AssessedInputPercent = assessedInputPercent;
            FrameAssessment = frameAssessment;
            InputAssessment = inputAssessment;
            IncompleteInputEvents = incompleteInputEvents;
        }
    }
}
