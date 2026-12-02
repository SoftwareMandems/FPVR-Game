using System;
using System.Collections.Generic;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    public enum PhysicsExperimentKind { FreeFall, Thrust, Hover, Rotation, Momentum, Collision }

    [Serializable]
    public struct PhysicsExperimentSettings
    {
        public int Trials;
        public float AltitudeMetres, DurationSeconds, Gravity, AirDensity, Tolerance;
        public float LowInput, HighInput, LowSpeedMps, HighSpeedMps, WallDistanceMetres;

        public static PhysicsExperimentSettings Default(PhysicsExperimentKind kind, DroneFlight drone)
        {
            var settings = new PhysicsExperimentSettings
            {
                Trials = 5, AltitudeMetres = 4, DurationSeconds = 2.5f, Gravity = drone.gravity,
                AirDensity = drone.airDensity, Tolerance = .2f, LowInput = .25f, HighInput = .65f,
                LowSpeedMps = 2.5f, HighSpeedMps = 7, WallDistanceMetres = 2.5f
            };
            switch (kind)
            {
                case PhysicsExperimentKind.FreeFall:
                    settings.AltitudeMetres = 10;
                    settings.DurationSeconds = 4;
                    settings.Tolerance = .03f;
                    break;
                case PhysicsExperimentKind.Thrust:
                    settings.DurationSeconds = .24f;
                    settings.Tolerance = .08f;
                    settings.LowInput = -.7f;
                    settings.HighInput = .7f;
                    break;
                case PhysicsExperimentKind.Rotation:
                    settings.AltitudeMetres = 12;
                    settings.DurationSeconds = 1.25f;
                    settings.Tolerance = 14;
                    break;
                case PhysicsExperimentKind.Momentum:
                    settings.AltitudeMetres = 5;
                    settings.DurationSeconds = 1.8f;
                    settings.Tolerance = .5f;
                    break;
                case PhysicsExperimentKind.Collision:
                    settings.AltitudeMetres = 1.5f;
                    settings.DurationSeconds = 2.6f;
                    settings.Tolerance = .05f;
                    break;
            }
            return settings;
        }
    }

    public readonly struct PhysicsExperimentConfiguration
    {
        public readonly float MassKg, StepSeconds, MaxMotorThrust, MaxMotorRpm, MotorTimeConstant, PropellerTorqueRatio,
            RotorInertia, ArmLength, RateGain, RateIntegralGain, IntegralLimit, StickExpo, CrashSpeed, LinearDamping,
            AngularDamping, GroundHeight, WallFaceZ;
        public readonly Vector3 InertiaTensor, DragArea, AngularDrag, MaxRates;
        public readonly Quaternion InertiaTensorRotation;
        public readonly string CollisionDetectionMode;

        internal PhysicsExperimentConfiguration(DroneFlight drone, float groundHeight, float wallFaceZ)
        {
            Rigidbody body = drone.Body;
            MassKg = body.mass;
            StepSeconds = Time.fixedDeltaTime;
            MaxMotorThrust = drone.maxMotorThrust;
            MaxMotorRpm = drone.maxMotorRpm;
            MotorTimeConstant = drone.motorTimeConstant;
            PropellerTorqueRatio = drone.propellerTorqueRatio;
            RotorInertia = drone.rotorInertia;
            ArmLength = drone.armLength;
            RateGain = drone.rateGain;
            RateIntegralGain = drone.rateIntegralGain;
            IntegralLimit = drone.integralLimit;
            StickExpo = drone.stickExpo;
            CrashSpeed = drone.crashSpeed;
            LinearDamping = body.linearDamping;
            AngularDamping = body.angularDamping;
            GroundHeight = groundHeight;
            WallFaceZ = wallFaceZ;
            InertiaTensor = body.inertiaTensor;
            InertiaTensorRotation = body.inertiaTensorRotation;
            CollisionDetectionMode = body.collisionDetectionMode.ToString();
            DragArea = drone.dragArea;
            AngularDrag = drone.angularDrag;
            MaxRates = drone.maxRates;
        }
    }

    public readonly struct PhysicsExperimentSample
    {
        public readonly double TimeSeconds;
        public readonly FlightTelemetrySample Flight;
        public readonly double ReferencePosition, ReferenceVelocity, ReferenceAcceleration,
            ReferenceRateDegreesPerSecond, MeasuredRateDegreesPerSecond, OrientationDegrees;

        internal PhysicsExperimentSample(FlightTelemetrySample flight, double referencePosition = double.NaN,
            double referenceVelocity = double.NaN, double referenceAcceleration = double.NaN,
            double referenceRate = double.NaN, double measuredRate = double.NaN, double orientation = double.NaN)
        {
            TimeSeconds = flight.TimeSeconds;
            Flight = flight;
            ReferencePosition = referencePosition;
            ReferenceVelocity = referenceVelocity;
            ReferenceAcceleration = referenceAcceleration;
            ReferenceRateDegreesPerSecond = referenceRate;
            MeasuredRateDegreesPerSecond = measuredRate;
            OrientationDegrees = orientation;
        }
    }

    public readonly struct PhysicsExperimentCollision
    {
        public readonly long Sequence;
        public readonly double TimeSeconds;
        public readonly string OtherName;
        public readonly Vector3 RelativeVelocity, ContactPoint, Impulse;
        public readonly bool Crashed, TriggeredCrash, IsWall;

        internal PhysicsExperimentCollision(FlightCollisionSample collision, bool isWall)
        {
            Sequence = collision.Sequence;
            TimeSeconds = collision.TimeSeconds;
            OtherName = collision.Other ? collision.Other.name : string.Empty;
            RelativeVelocity = collision.RelativeVelocity;
            ContactPoint = collision.ContactPoint;
            Impulse = collision.Impulse;
            Crashed = collision.Crashed;
            TriggeredCrash = collision.TriggeredCrash;
            IsWall = isWall;
        }
    }

    public readonly struct PhysicsExperimentMetric
    {
        public readonly string Name, Unit;
        public readonly double Actual, Reference, AbsoluteError, PercentError, Rmse, Tolerance;

        internal PhysicsExperimentMetric(string name, string unit, double actual, double reference = double.NaN,
            double rmse = double.NaN, double tolerance = double.NaN)
        {
            Name = name;
            Unit = unit;
            Actual = actual;
            Reference = reference;
            AbsoluteError = Math.Abs(actual - reference);
            PercentError = unit == "boolean" ? double.NaN : PhysicsExperimentMath.PercentError(actual, reference);
            Rmse = rmse;
            Tolerance = tolerance;
        }
    }

    public sealed class PhysicsExperimentTrial
    {
        public int Number { get; internal set; }
        public int Repetition { get; internal set; }
        public string Condition { get; internal set; }
        public string Status { get; internal set; }
        public string Summary { get; internal set; }
        public Vector3 InitialPosition { get; internal set; }
        public Vector3 InitialVelocity { get; internal set; }
        public Quaternion InitialRotation { get; internal set; }
        public double GroundClearanceMetres { get; internal set; }
        public float AppliedAirDensity { get; internal set; }
        public IReadOnlyList<PhysicsExperimentSample> Samples { get; internal set; }
        public IReadOnlyList<PhysicsExperimentMetric> Metrics { get; internal set; }
        public IReadOnlyList<PhysicsExperimentCollision> Collisions { get; internal set; }
    }

    public sealed class PhysicsExperimentSeries
    {
        public string Label { get; }
        public bool IsReference { get; }
        public IReadOnlyList<Vector2> Points { get; }

        internal PhysicsExperimentSeries(string label, bool isReference, IReadOnlyList<Vector2> points)
        {
            Label = label;
            IsReference = isReference;
            Points = points;
        }
    }

    public sealed class PhysicsExperimentPlot
    {
        public string Title { get; }
        public string Horizontal { get; }
        public string Vertical { get; }
        public IReadOnlyList<PhysicsExperimentSeries> Series { get; }
        public IReadOnlyList<string> MetricNames { get; }

        internal PhysicsExperimentPlot(string title, string horizontal, string vertical, IReadOnlyList<PhysicsExperimentSeries> series,
            params string[] metricNames)
        {
            Title = title;
            Horizontal = horizontal;
            Vertical = vertical;
            Series = series;
            MetricNames = metricNames;
        }
    }

    public sealed class PhysicsExperimentResult
    {
        public PhysicsExperimentKind Kind { get; internal set; }
        public PhysicsExperimentSettings Settings { get; internal set; }
        public PhysicsExperimentConfiguration Configuration { get; internal set; }
        public string Summary { get; internal set; }
        public string Status { get; internal set; }
        public IReadOnlyList<PhysicsExperimentPlot> Plots { get; internal set; }
        public IReadOnlyList<PhysicsExperimentTrial> Trials { get; internal set; }
    }

    public static class PhysicsExperimentMath
    {
        public static double FallClearance(double initialHeight, double gravity, double time) => initialHeight - .5 * gravity * time * time;
        public static double FallVelocity(double gravity, double time) => -gravity * time;
        public static double FallTime(double distance, double gravity) => gravity > 0 && distance >= 0
            ? Math.Sqrt(2 * distance / gravity) : double.NaN;
        public static double VerticalAcceleration(double upwardForce, double mass, double gravity) => mass > 0
            ? upwardForce / mass - gravity : double.NaN;
        public static double PercentError(double measured, double reference) => Math.Abs(reference) > 1e-6
            ? 100 * Math.Abs((measured - reference) / reference) : double.NaN;
        public static double CrossingTime(double previousTime, double previousValue, double currentTime, double currentValue, double target) =>
            previousValue == currentValue ? currentTime : previousTime + (currentTime - previousTime) *
            Math.Max(0, Math.Min(1, (target - previousValue) / (currentValue - previousValue)));

        public static double Rmse(double squaredErrorSum, int sampleCount) => sampleCount > 0
            ? Math.Sqrt(squaredErrorSum / sampleCount) : double.NaN;
    }
}
