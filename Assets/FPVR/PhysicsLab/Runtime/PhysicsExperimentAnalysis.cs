using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    internal static class PhysicsExperimentAnalysis
    {
        const string Pass = "PASS", Fail = "FAIL", NotEvaluated = "NOT EVALUATED";
        const string FallTime = "Fall time", AltitudeRmse = "Altitude RMSE", VerticalVelocityRmse = "Vertical velocity RMSE";
        const string InitialThrust = "Initial upward thrust", InitialAcceleration = "Initial vertical acceleration",
            AccelerationPeakError = "Maximum vertical acceleration error";
        const string AltitudeDeviation = "Maximum altitude deviation", AverageAltitudeDeviation = "Average altitude deviation",
            OrientationDeviation = "Maximum orientation deviation";
        const string SteadyRate = "Steady-state body rate", Rise = "10–90% rise time", Overshoot = "Overshoot", Settling = "5% settling time";
        const string SpeedJump = "Speed change across release", PeakAcceleration = "Peak horizontal speed increase",
            PeakDeceleration = "Minimum horizontal speed change rate", Distance = "Horizontal displacement";
        const string Penetration = "Maximum wall penetration", ImpactSpeed = "Wall impact speed",
            ContactDetected = "Wall contact detected", CrashTriggered = "Crash triggered", Recovery = "Reset recovered drone";

        public static double Clearance(PhysicsExperimentTrial trial, FlightTelemetrySample sample) =>
            trial.GroundClearanceMetres + sample.Position.y - trial.InitialPosition.y;

        static double HorizontalSpeed(FlightTelemetrySample sample) => new Vector2(sample.Velocity.x, sample.Velocity.z).magnitude;

        static double HorizontalDistance(PhysicsExperimentTrial trial, FlightTelemetrySample sample) =>
            new Vector2(sample.Position.x - trial.InitialPosition.x, sample.Position.z - trial.InitialPosition.z).magnitude;

        public static PhysicsExperimentTrial Incomplete(ExperimentTrialCapture capture, string reason)
        {
            capture.Trial.Samples = capture.Samples.AsReadOnly();
            capture.Trial.Collisions = capture.Collisions.AsReadOnly();
            capture.Trial.Metrics = Array.Empty<PhysicsExperimentMetric>();
            capture.Trial.Status = NotEvaluated;
            capture.Trial.Summary = reason ?? "No complete physics sample window.";
            return capture.Trial;
        }

        public static PhysicsExperimentTrial Evaluate(ExperimentTrialCapture capture, PhysicsExperimentKind kind,
            PhysicsExperimentSettings settings, PhysicsExperimentConfiguration configuration, bool resetVerified)
        {
            PhysicsExperimentTrial trial = Incomplete(capture, null);
            if (capture.Samples.Count == 0) return trial;
            switch (kind)
            {
                case PhysicsExperimentKind.FreeFall:
                    EvaluateFreeFall(capture, settings);
                    break;
                case PhysicsExperimentKind.Thrust:
                    EvaluateThrust(trial, settings);
                    break;
                case PhysicsExperimentKind.Hover:
                    EvaluateHover(trial, settings);
                    break;
                case PhysicsExperimentKind.Rotation:
                    EvaluateRotation(trial, settings);
                    break;
                case PhysicsExperimentKind.Momentum:
                    EvaluateMomentum(capture, settings);
                    break;
                case PhysicsExperimentKind.Collision:
                    EvaluateCollision(capture, settings, configuration, resetVerified);
                    break;
            }
            return trial;
        }

        static void EvaluateFreeFall(ExperimentTrialCapture capture, PhysicsExperimentSettings settings)
        {
            PhysicsExperimentTrial trial = capture.Trial;
            double theoretical = PhysicsExperimentMath.FallTime(trial.GroundClearanceMetres, settings.Gravity);
            double altitudeRmse = Rmse(trial.Samples, s => Clearance(trial, s.Flight) - s.ReferencePosition);
            double velocityRmse = Rmse(trial.Samples, s => s.Flight.Velocity.y - s.ReferenceVelocity);
            double measured = capture.GroundCrossingSeconds;
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(FallTime, "s", measured, theoretical, tolerance: settings.Tolerance),
                new PhysicsExperimentMetric(AltitudeRmse, "m", altitudeRmse, rmse: altitudeRmse),
                new PhysicsExperimentMetric(VerticalVelocityRmse, "m/s", velocityRmse, rmse: velocityRmse)
            });
            if (double.IsNaN(measured))
            {
                trial.Summary = "The collider-bottom reference was not reached within the trial.";
                return;
            }
            SetVerdict(trial, Math.Abs(measured - theoretical) <= settings.Tolerance,
                Invariant($"Measured {measured:0.0000} s, theory {theoretical:0.0000} s, altitude RMSE {altitudeRmse:0.0000} m."));
        }

        static void EvaluateThrust(PhysicsExperimentTrial trial, PhysicsExperimentSettings settings)
        {
            PhysicsExperimentSample initial = trial.Samples[0];
            double rmse = Rmse(trial.Samples, s => s.Flight.Acceleration.y - s.ReferenceAcceleration);
            double maximumError = trial.Samples.Max(s => Math.Abs(s.Flight.Acceleration.y - s.ReferenceAcceleration));
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(InitialThrust, "N", initial.Flight.WorldThrust.y),
                new PhysicsExperimentMetric(InitialAcceleration, "m/s²", initial.Flight.Acceleration.y, initial.ReferenceAcceleration, rmse),
                new PhysicsExperimentMetric(AccelerationPeakError, "m/s²", maximumError, 0, tolerance: settings.Tolerance)
            });
            SetVerdict(trial, maximumError <= settings.Tolerance, Invariant(
                $"{initial.Flight.WorldThrust.y:0.000} N upward, initial {initial.Flight.Acceleration.y:0.000} m/s² against {initial.ReferenceAcceleration:0.000} m/s² reference."));
        }

        static void EvaluateHover(PhysicsExperimentTrial trial, PhysicsExperimentSettings settings)
        {
            double maximum = trial.Samples.Max(s => Math.Abs(Clearance(trial, s.Flight) - s.ReferencePosition));
            double mean = trial.Samples.Average(s => Math.Abs(Clearance(trial, s.Flight) - s.ReferencePosition));
            double rmse = Rmse(trial.Samples, s => Clearance(trial, s.Flight) - s.ReferencePosition);
            double maxOrientation = trial.Samples.Max(s => Quaternion.Angle(trial.InitialRotation, s.Flight.Rotation));
            double meanThrust = trial.Samples.Average(s => s.Flight.WorldThrust.y);
            double weight = trial.Samples[0].Flight.MassKg * settings.Gravity;
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(AltitudeDeviation, "m", maximum, 0, rmse, settings.Tolerance),
                new PhysicsExperimentMetric(AverageAltitudeDeviation, "m", mean, 0),
                new PhysicsExperimentMetric(OrientationDeviation, "deg", maxOrientation, 0),
                new PhysicsExperimentMetric("Mean upward thrust", "N", meanThrust, weight)
            });
            SetVerdict(trial, maximum <= settings.Tolerance,
                Invariant($"Open-loop throttle. Max altitude deviation {maximum:0.000} m; max attitude deviation {maxOrientation:0.000}°."));
        }

        static void EvaluateRotation(PhysicsExperimentTrial trial, PhysicsExperimentSettings settings)
        {
            var samples = trial.Samples;
            double target = samples[0].ReferenceRateDegreesPerSecond;
            if (Math.Abs(target) < 1e-6)
            {
                trial.Summary = "The configured axis produced no nonzero rate target.";
                return;
            }
            double direction = Math.Sign(target), targetMagnitude = Math.Abs(target);
            double t10 = FirstRateCrossing(samples, direction, targetMagnitude * .1);
            double t90 = FirstRateCrossing(samples, direction, targetMagnitude * .9);
            double peak = samples.Max(s => direction * s.MeasuredRateDegreesPerSecond);
            int lastOutsideBand = -1;
            for (int i = 0; i < samples.Count; i++)
                if (Math.Abs(samples[i].MeasuredRateDegreesPerSecond - target) > targetMagnitude * .05) lastOutsideBand = i;
            double settling = lastOutsideBand + 1 < samples.Count ? samples[lastOutsideBand + 1].TimeSeconds : double.NaN;
            if (samples[samples.Count - 1].TimeSeconds - settling < .2) settling = double.NaN;
            double tail = samples.Skip((int)(samples.Count * .8)).Average(s => s.MeasuredRateDegreesPerSecond);
            double rmse = Rmse(samples, s => s.MeasuredRateDegreesPerSecond - s.ReferenceRateDegreesPerSecond);
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(SteadyRate, "deg/s", tail, target, rmse, settings.Tolerance),
                new PhysicsExperimentMetric(Rise, "s", t90 - t10),
                new PhysicsExperimentMetric(Overshoot, "%", 100 * Math.Max(0, peak - targetMagnitude) / targetMagnitude),
                new PhysicsExperimentMetric(Settling, "s", settling),
                new PhysicsExperimentMetric("Final relative angle", "deg", samples[samples.Count - 1].OrientationDegrees)
            });
            SetVerdict(trial, direction * tail > 0 && Math.Abs(tail - target) <= settings.Tolerance,
                Invariant($"Acro body-rate target {target:0.0}°/s, final-window mean {tail:0.0}°/s."));
        }

        static double FirstRateCrossing(IReadOnlyList<PhysicsExperimentSample> samples, double direction, double threshold)
        {
            double previousTime = 0, previousRate = 0;
            foreach (PhysicsExperimentSample sample in samples)
            {
                double rate = direction * sample.MeasuredRateDegreesPerSecond;
                if (rate >= threshold)
                    return PhysicsExperimentMath.CrossingTime(previousTime, previousRate, sample.TimeSeconds, rate, threshold);
                previousTime = sample.TimeSeconds;
                previousRate = rate;
            }
            return double.NaN;
        }

        static void EvaluateMomentum(ExperimentTrialCapture capture, PhysicsExperimentSettings settings)
        {
            PhysicsExperimentTrial trial = capture.Trial;
            var samples = trial.Samples;
            int lastBeforeRelease = capture.Samples.FindLastIndex(s => s.TimeSeconds <= capture.ReleaseTimeSeconds);
            if (lastBeforeRelease < 0 || lastBeforeRelease + 1 >= samples.Count)
            {
                trial.Summary = "A complete before-and-after release pair was unavailable.";
                return;
            }
            double before = HorizontalSpeed(samples[lastBeforeRelease].Flight);
            double after = HorizontalSpeed(samples[lastBeforeRelease + 1].Flight);
            double speedDifference = Math.Abs(after - before);
            double peakIncrease = double.NegativeInfinity, peakDecrease = double.PositiveInfinity;
            for (int i = 1; i < samples.Count; i++)
            {
                double acceleration = (HorizontalSpeed(samples[i].Flight) - HorizontalSpeed(samples[i - 1].Flight)) /
                    samples[i].Flight.StepSeconds;
                peakIncrease = Math.Max(peakIncrease, acceleration);
                peakDecrease = Math.Min(peakDecrease, acceleration);
            }
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(SpeedJump, "m/s", speedDifference, 0, tolerance: settings.Tolerance),
                new PhysicsExperimentMetric("Speed before release", "m/s", before),
                new PhysicsExperimentMetric("Speed after release", "m/s", after),
                new PhysicsExperimentMetric("Elapsed time at release", "s", capture.ReleaseTimeSeconds),
                new PhysicsExperimentMetric(PeakAcceleration, "m/s²", peakIncrease),
                new PhysicsExperimentMetric(PeakDeceleration, "m/s²", peakDecrease),
                new PhysicsExperimentMetric(Distance, "m", HorizontalDistance(trial, samples[samples.Count - 1].Flight))
            });
            if (before < .01)
            {
                trial.Summary = "The pulse did not establish a measurable horizontal speed before release.";
                return;
            }
            SetVerdict(trial, after > 0 && speedDifference <= settings.Tolerance,
                Invariant($"Pitch neutral at {capture.ReleaseTimeSeconds:0.000} s; horizontal speed {before:0.000} → {after:0.000} m/s."));
        }

        static void EvaluateCollision(ExperimentTrialCapture capture, PhysicsExperimentSettings settings,
            PhysicsExperimentConfiguration configuration, bool resetVerified)
        {
            PhysicsExperimentTrial trial = capture.Trial;
            PhysicsExperimentCollision contact = trial.Collisions.FirstOrDefault(c => c.IsWall);
            double impact = contact.IsWall ? contact.RelativeVelocity.magnitude : double.NaN;
            bool shouldCrash = contact.IsWall && impact > configuration.CrashSpeed;
            trial.Metrics = Array.AsReadOnly(new[]
            {
                new PhysicsExperimentMetric(ImpactSpeed, "m/s", impact),
                new PhysicsExperimentMetric(Penetration, "m", capture.MaximumPenetration, 0, tolerance: settings.Tolerance),
                new PhysicsExperimentMetric(ContactDetected, "boolean", contact.IsWall ? 1 : 0, 1),
                new PhysicsExperimentMetric(CrashTriggered, "boolean", contact.TriggeredCrash ? 1 : 0, shouldCrash ? 1 : 0),
                new PhysicsExperimentMetric(Recovery, "boolean", resetVerified ? 1 : 0, 1)
            });
            SetVerdict(trial, contact.IsWall && capture.MaximumPenetration <= settings.Tolerance &&
                contact.TriggeredCrash == shouldCrash && resetVerified, contact.IsWall
                    ? Invariant($"Wall impact {impact:0.000} m/s, penetration {capture.MaximumPenetration:0.0000} m, crash {contact.TriggeredCrash}, reset {resetVerified}.")
                    : "No wall collision was observed within the trial window.");
        }

        static void SetVerdict(PhysicsExperimentTrial trial, bool passed, string description)
        {
            trial.Status = passed ? Pass : Fail;
            trial.Summary = description;
        }

        static double Rmse(IReadOnlyList<PhysicsExperimentSample> samples, Func<PhysicsExperimentSample, double> residual) =>
            PhysicsExperimentMath.Rmse(samples.Sum(s => Math.Pow(residual(s), 2)), samples.Count);

        public static PhysicsExperimentResult Compile(PhysicsExperimentKind kind, PhysicsExperimentSettings settings,
            PhysicsExperimentConfiguration configuration, List<PhysicsExperimentTrial> trials, string interruption)
        {
            string status = interruption != null || trials.Count == 0 ? NotEvaluated : trials.Any(t => t.Status == Fail) ? Fail :
                trials.Any(t => t.Status == NotEvaluated) ? NotEvaluated : Pass;
            string primaryMetric = PrimaryMetric(kind);
            var summary = new StringBuilder(Invariant(
                $"{status}  •  {trials.Count} trials  •  {configuration.MassKg:0.###} kg  •  Δt {configuration.StepSeconds:0.000} s  •  g {settings.Gravity:0.###} m/s²\n"));
            summary.AppendLine(Invariant($"Provisional tolerance {settings.Tolerance:0.####} {ToleranceUnits(kind)}."));
            if (interruption != null) summary.AppendLine(interruption);
            var representatives = new List<PhysicsExperimentTrial>();
            foreach (var group in trials.GroupBy(t => t.Condition))
            {
                PhysicsExperimentTrial representative = group.FirstOrDefault(t => t.Samples.Count > 0);
                if (representative != null) representatives.Add(representative);
                var metrics = group.SelectMany(t => t.Metrics).Where(m => m.Name == primaryMetric && Finite(m.Actual)).ToArray();
                int successes = group.Count(t => t.Status == Pass);
                summary.Append(group.Key).Append("  ").Append(successes).Append('/').Append(group.Count()).Append(" pass");
                if (metrics.Length > 0)
                {
                    double mean = metrics.Average(m => m.Actual);
                    summary.Append(Invariant($"  |  {primaryMetric} {mean:0.####} {metrics[0].Unit}"));
                    if (metrics.Length > 1)
                    {
                        double deviation = Math.Sqrt(metrics.Sum(m => Math.Pow(m.Actual - mean, 2)) / (metrics.Length - 1));
                        summary.Append(Invariant($", SD {deviation:0.####}"));
                    }
                    if (Finite(metrics[0].Reference))
                    {
                        summary.Append(Invariant($", ref {metrics.Average(m => m.Reference):0.####}, mean |error| {metrics.Average(m => m.AbsoluteError):0.####}"));
                        var percentages = metrics.Where(m => Finite(m.PercentError)).ToArray();
                        if (percentages.Length > 0) summary.Append(Invariant($" ({percentages.Average(m => m.PercentError):0.##}%)"));
                    }
                    if (Finite(metrics[0].Rmse)) summary.Append(Invariant($", mean RMSE {metrics.Average(m => m.Rmse):0.####}"));
                }
                summary.AppendLine();
            }
            if (kind == PhysicsExperimentKind.Thrust)
            {
                double hover = EstimateHoverThrust(representatives);
                summary.AppendLine(Finite(hover) ? Invariant($"Estimated equilibrium thrust {hover:0.###} N; weight {configuration.MassKg * settings.Gravity:0.###} N.")
                    : "Estimated equilibrium thrust unavailable. The measured acceleration points do not bracket zero.");
            }
            return new PhysicsExperimentResult
            {
                Kind = kind, Settings = settings, Configuration = configuration, Summary = summary.ToString().TrimEnd(),
                Status = status, Trials = trials.AsReadOnly(), Plots = MakePlots(kind, representatives, configuration)
            };
        }

        static double EstimateHoverThrust(List<PhysicsExperimentTrial> trials)
        {
            var points = trials.Select(t => t.Samples[0]).OrderBy(s => s.Flight.WorldThrust.y).ToArray();
            for (int i = 0; i < points.Length; i++)
            {
                double acceleration = points[i].Flight.Acceleration.y;
                if (Math.Abs(acceleration) < 1e-6) return points[i].Flight.WorldThrust.y;
                if (i == 0 || acceleration < 0 || points[i - 1].Flight.Acceleration.y > 0) continue;
                return PhysicsExperimentMath.CrossingTime(points[i - 1].Flight.WorldThrust.y, points[i - 1].Flight.Acceleration.y,
                    points[i].Flight.WorldThrust.y, acceleration, 0);
            }
            return double.NaN;
        }

        static string ToleranceUnits(PhysicsExperimentKind kind) => kind switch
        {
            PhysicsExperimentKind.FreeFall => "s fall-time error",
            PhysicsExperimentKind.Thrust => "m/s² acceleration error",
            PhysicsExperimentKind.Hover => "m maximum altitude deviation",
            PhysicsExperimentKind.Rotation => "deg/s terminal rate error",
            PhysicsExperimentKind.Momentum => "m/s speed change across release",
            _ => "m wall penetration"
        };

        static string PrimaryMetric(PhysicsExperimentKind kind) => kind switch
        {
            PhysicsExperimentKind.FreeFall => FallTime,
            PhysicsExperimentKind.Thrust => InitialAcceleration,
            PhysicsExperimentKind.Hover => AltitudeDeviation,
            PhysicsExperimentKind.Rotation => SteadyRate,
            PhysicsExperimentKind.Momentum => SpeedJump,
            _ => Penetration
        };

        static IReadOnlyList<PhysicsExperimentPlot> MakePlots(PhysicsExperimentKind kind,
            IReadOnlyList<PhysicsExperimentTrial> trials, PhysicsExperimentConfiguration configuration)
        {
            var plots = new List<PhysicsExperimentPlot>();
            if (trials.Count == 0) return plots.AsReadOnly();
            switch (kind)
            {
                case PhysicsExperimentKind.FreeFall:
                    plots.Add(TimePlot("A · Free-fall altitude", "Ground clearance (m)", trials,
                        ClearanceAt, (_, s) => s.ReferencePosition, FallTime, AltitudeRmse));
                    plots.Add(TimePlot("A · Free-fall vertical velocity", "Vertical velocity (m/s)", trials,
                        (_, s) => s.Flight.Velocity.y, (_, s) => s.ReferenceVelocity, FallTime, VerticalVelocityRmse));
                    break;
                case PhysicsExperimentKind.Thrust:
                    var thrust = trials.Select(t => t.Samples[0]).OrderBy(s => s.Flight.WorldThrust.y).ToArray();
                    plots.Add(new PhysicsExperimentPlot("B · Thrust and initial acceleration", "Applied upward thrust (N)",
                        "Vertical acceleration (m/s²)", new[]
                        {
                            new PhysicsExperimentSeries("Simulated initial", false,
                                thrust.Select(s => new Vector2(s.Flight.WorldThrust.y, s.Flight.Acceleration.y)).ToArray()),
                            new PhysicsExperimentSeries("Newton reference", true,
                                thrust.Select(s => new Vector2(s.Flight.WorldThrust.y, (float)s.ReferenceAcceleration)).ToArray())
                        }, InitialAcceleration, AccelerationPeakError));
                    break;
                case PhysicsExperimentKind.Hover:
                    plots.Add(TimePlot("C · Open-loop hover altitude", "Ground clearance (m)", trials,
                        ClearanceAt, (_, s) => s.ReferencePosition, AltitudeDeviation, AverageAltitudeDeviation));
                    plots.Add(TimePlot("C · Open-loop hover vertical velocity", "Vertical velocity (m/s)", trials,
                        (_, s) => s.Flight.Velocity.y, (_, s) => s.ReferenceVelocity, AltitudeDeviation, OrientationDeviation));
                    break;
                case PhysicsExperimentKind.Rotation:
                    foreach (ExperimentAxis axis in new[] { ExperimentAxis.Pitch, ExperimentAxis.Roll, ExperimentAxis.Yaw })
                    {
                        var axisTrials = trials.Where(t => t.Condition.StartsWith(axis + " ", StringComparison.Ordinal)).ToArray();
                        if (axisTrials.Length == 0) continue;
                        plots.Add(TimePlot("D · " + axis + " body rate", "Body angular rate (deg/s)", axisTrials,
                            (_, s) => s.MeasuredRateDegreesPerSecond, (_, s) => s.ReferenceRateDegreesPerSecond,
                            SteadyRate, Rise, Overshoot, Settling));
                        plots.Add(TimePlot("D · " + axis + " relative angle", "Signed angle (deg)", axisTrials,
                            (_, s) => s.OrientationDegrees, null, SteadyRate));
                        plots.Add(TimePlot("D · " + axis + " step input", "Normalized input (%)", axisTrials,
                            (_, s) => 100 * (axis == ExperimentAxis.Pitch ? s.Flight.PitchInput :
                                axis == ExperimentAxis.Roll ? s.Flight.RollInput : s.Flight.YawInput), null, SteadyRate));
                    }
                    break;
                case PhysicsExperimentKind.Momentum:
                    plots.Add(TimePlot("E · Momentum across pitch release", "Horizontal speed (m/s)", trials,
                        (_, s) => HorizontalSpeed(s.Flight), null, SpeedJump, PeakAcceleration, PeakDeceleration));
                    plots.Add(TimePlot("E · Momentum displacement", "Horizontal displacement (m)", trials,
                        (t, s) => HorizontalDistance(t, s.Flight), null, Distance));
                    break;
                case PhysicsExperimentKind.Collision:
                    plots.Add(TimePlot("F · Wall approach and response", "Forward velocity (m/s)", trials,
                        (_, s) => s.Flight.Velocity.z, null, ImpactSpeed, ContactDetected, CrashTriggered));
                    plots.Add(TimePlot("F · Wall approach distance", "Body origin from wall plane (m)", trials,
                        (_, s) => s.Flight.Position.z - configuration.WallFaceZ, (_, s) => 0, Penetration, Recovery));
                    break;
            }
            return plots.AsReadOnly();
        }

        static double ClearanceAt(PhysicsExperimentTrial trial, PhysicsExperimentSample sample) => Clearance(trial, sample.Flight);

        static PhysicsExperimentPlot TimePlot(string title, string vertical, IReadOnlyList<PhysicsExperimentTrial> trials,
            Func<PhysicsExperimentTrial, PhysicsExperimentSample, double> measured,
            Func<PhysicsExperimentTrial, PhysicsExperimentSample, double> reference, params string[] metrics)
        {
            var series = new List<PhysicsExperimentSeries>();
            foreach (var trial in trials)
            {
                series.Add(TimeSeries(trial.Condition, false, trial, measured));
                if (reference == null) continue;
                // The free-fall, hover and wall references are common across these runs; show one.
                if (series.Count == 1 || title.StartsWith("D · ", StringComparison.Ordinal))
                    series.Add(TimeSeries(title.StartsWith("D · ", StringComparison.Ordinal) ? trial.Condition + " target" : "Reference", true, trial, reference));
            }
            return new PhysicsExperimentPlot(title, "Simulation time (s)", vertical, series.AsReadOnly(), metrics);
        }

        static PhysicsExperimentSeries TimeSeries(string label, bool reference, PhysicsExperimentTrial trial,
            Func<PhysicsExperimentTrial, PhysicsExperimentSample, double> value)
        {
            var points = new List<Vector2>(Math.Min(400, trial.Samples.Count));
            int step = Math.Max(1, (trial.Samples.Count + 398) / 399);
            for (int i = 0; i < trial.Samples.Count; i += step)
                AddPoint(points, trial.Samples[i], value(trial, trial.Samples[i]));
            if ((trial.Samples.Count - 1) % step != 0)
            {
                var last = trial.Samples[trial.Samples.Count - 1];
                AddPoint(points, last, value(trial, last));
            }
            return new PhysicsExperimentSeries(label, reference, points.AsReadOnly());
        }

        static void AddPoint(List<Vector2> points, PhysicsExperimentSample sample, double value)
        {
            if (Finite(value)) points.Add(new Vector2((float)sample.TimeSeconds, (float)value));
        }

        static bool Finite(double number) => !double.IsNaN(number) && !double.IsInfinity(number);
        static string Invariant(FormattableString value) => FormattableString.Invariant(value);
    }
}
