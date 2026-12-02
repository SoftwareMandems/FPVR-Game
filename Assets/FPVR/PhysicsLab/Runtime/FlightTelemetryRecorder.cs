using System;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    public readonly struct FlightTelemetrySample
    {
        public readonly long Sequence;
        public readonly double TimeSeconds;
        public readonly float StepSeconds;
        public readonly Vector3 Position, Velocity, Acceleration;
        public readonly Quaternion Rotation;
        public readonly Vector3 PitchRollYawDegrees, BodyAngularVelocityRadians, CommandBodyRateRadians;
        public readonly float MassKg, ThrustNewtons, GravityMetresPerSecondSquared;
        public readonly float Throttle, PitchInput, RollInput, YawInput;
        public readonly Vector3 WorldThrust, BodyMotorTorque, BodyTorque;
        public readonly Vector4 MotorForces, MotorSpeedsRpm;
        public readonly bool IsArmed, IsCrashed;

        internal FlightTelemetrySample(DroneFlight source, double elapsed, Vector3 previousVelocity)
        {
            var body = source.Body;
            var inputs = source.AppliedInputs;
            Sequence = source.PhysicsStep;
            TimeSeconds = elapsed;
            StepSeconds = source.PhysicsStepSeconds;
            Position = body.position;
            Velocity = body.linearVelocity;
            Acceleration = (Velocity - previousVelocity) / StepSeconds;
            Rotation = body.rotation;
            Vector3 euler = Rotation.eulerAngles;
            PitchRollYawDegrees = new Vector3(Mathf.DeltaAngle(0, euler.x), Mathf.DeltaAngle(0, euler.z),
                Mathf.DeltaAngle(0, euler.y));
            BodyAngularVelocityRadians = Quaternion.Inverse(Rotation) * body.angularVelocity;
            CommandBodyRateRadians = source.AppliedBodyRate;
            MassKg = source.AppliedMassKg;
            GravityMetresPerSecondSquared = source.AppliedGravity;
            Throttle = inputs.Throttle;
            PitchInput = inputs.Pitch;
            RollInput = inputs.Roll;
            YawInput = inputs.Yaw;
            WorldThrust = source.AppliedWorldThrust;
            BodyMotorTorque = source.LocalTorque;
            BodyTorque = source.AppliedBodyTorque;
            MotorForces = new Vector4(source.GetMotorThrust(0), source.GetMotorThrust(1),
                source.GetMotorThrust(2), source.GetMotorThrust(3));
            MotorSpeedsRpm = new Vector4(source.GetMotorRpm(0), source.GetMotorRpm(1),
                source.GetMotorRpm(2), source.GetMotorRpm(3));
            ThrustNewtons = MotorForces.x + MotorForces.y + MotorForces.z + MotorForces.w;
            IsArmed = source.AppliedArmed;
            IsCrashed = source.crashed;
        }
    }

    public readonly struct FlightCollisionSample
    {
        public readonly Collider Other;
        public readonly Vector3 RelativeVelocity, ContactPoint, Impulse;
        public readonly bool Crashed, TriggeredCrash;
        public readonly long Sequence;
        public readonly double TimeSeconds;

        internal FlightCollisionSample(Collision collision, DroneFlight source, bool triggeredCrash, double elapsed)
        {
            Other = collision.collider;
            RelativeVelocity = collision.relativeVelocity;
            ContactPoint = collision.contactCount > 0 ? collision.GetContact(0).point : Vector3.one * float.NaN;
            Impulse = collision.impulse;
            Crashed = source.crashed;
            TriggeredCrash = triggeredCrash;
            Sequence = source.PhysicsStep;
            TimeSeconds = elapsed;
        }
    }

    // Start of the next fixed tick is after the previous solver step and before DroneFlight queues new forces.
    [DefaultExecutionOrder(-100)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(DroneFlight))]
    public sealed class FlightTelemetryRecorder : MonoBehaviour
    {
        public event Action<FlightTelemetrySample> Sampled;
        public event Action<FlightCollisionSample> CollisionObserved;
        public FlightTelemetrySample Latest { get; private set; }
        public bool HasSample { get; private set; }

        DroneFlight source;
        long sampledStep;
        double elapsed;
        Vector3 previousVelocity;

        public static FlightTelemetryRecorder Attach(DroneFlight drone) =>
            drone.TryGetComponent<FlightTelemetryRecorder>(out var recorder) ? recorder :
                drone.gameObject.AddComponent<FlightTelemetryRecorder>();

        void Awake() => source = GetComponent<DroneFlight>();

        void OnEnable()
        {
            source.PhysicsCollision += OnCollision;
            source.ResetCourse += ResetSamples;
            ResetSamples();
        }

        void OnDisable()
        {
            source.PhysicsCollision -= OnCollision;
            source.ResetCourse -= ResetSamples;
        }

        public void ResetSamples()
        {
            sampledStep = source.PhysicsStep;
            previousVelocity = source.Body ? source.Body.linearVelocity : Vector3.zero;
            elapsed = 0;
            Latest = default;
            HasSample = false;
        }

        void FixedUpdate()
        {
            if (source.PhysicsStep == sampledStep) return;
            sampledStep = source.PhysicsStep;
            elapsed += source.PhysicsStepSeconds;
            Latest = new FlightTelemetrySample(source, elapsed, previousVelocity);
            previousVelocity = Latest.Velocity;
            HasSample = true;
            Sampled?.Invoke(Latest);
        }

        void OnCollision(Collision collision, bool triggeredCrash)
        {
            double stepEnd = source.PhysicsStep == sampledStep ? elapsed : elapsed + source.PhysicsStepSeconds;
            CollisionObserved?.Invoke(new FlightCollisionSample(collision, source, triggeredCrash, stepEnd));
        }
    }
}
