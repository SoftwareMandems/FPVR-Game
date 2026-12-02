using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    internal enum ExperimentAxis { Pitch, Roll, Yaw }

    internal readonly struct ExperimentCondition
    {
        public readonly string Label;
        public readonly ExperimentAxis Axis;
        public readonly float Command, Speed;
        public readonly bool TrimMotors;

        public ExperimentCondition(string label, float command = 0, ExperimentAxis axis = ExperimentAxis.Pitch,
            float speed = 0, bool trimMotors = true)
        {
            Label = label;
            Command = command;
            Axis = axis;
            Speed = speed;
            TrimMotors = trimMotors;
        }

        public static IReadOnlyList<ExperimentCondition> For(PhysicsExperimentKind kind, PhysicsExperimentSettings settings)
        {
            switch (kind)
            {
                case PhysicsExperimentKind.FreeFall:
                    return new[] { new ExperimentCondition("Ideal drop", trimMotors: false) };
                case PhysicsExperimentKind.Thrust:
                    var levels = new ExperimentCondition[5];
                    for (int i = 0; i < levels.Length; i++)
                    {
                        float throttle = Mathf.Lerp(settings.LowInput, settings.HighInput, i / (levels.Length - 1f));
                        levels[i] = new ExperimentCondition("Throttle " + Signed(throttle), throttle);
                    }
                    return levels;
                case PhysicsExperimentKind.Hover:
                    return new[] { new ExperimentCondition("Trimmed rotors"), new ExperimentCondition("Cold rotors", trimMotors: false) };
                case PhysicsExperimentKind.Rotation:
                    var rotations = new List<ExperimentCondition>();
                    foreach (ExperimentAxis axis in new[] { ExperimentAxis.Pitch, ExperimentAxis.Roll, ExperimentAxis.Yaw })
                    {
                        foreach (float command in new[] { -settings.HighInput, -settings.LowInput, settings.LowInput, settings.HighInput })
                            rotations.Add(new ExperimentCondition(axis + " " + Signed(command), command, axis));
                    }
                    return rotations;
                case PhysicsExperimentKind.Momentum:
                    return new[] { new ExperimentCondition("Pitch pulse " + Signed(settings.LowInput), settings.LowInput) };
                default:
                    return new[]
                    {
                        new ExperimentCondition(SpeedLabel(settings.LowSpeedMps), speed: settings.LowSpeedMps),
                        new ExperimentCondition(SpeedLabel(settings.HighSpeedMps), speed: settings.HighSpeedMps)
                    };
            }
        }

        static string Signed(float value) => value.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture);
        static string SpeedLabel(float value) => value.ToString("0.###", CultureInfo.InvariantCulture) + " m/s approach";

        public Vector3 SelectAxis(Vector3 pitchRollYaw)
        {
            return new Vector3(Axis == ExperimentAxis.Pitch ? pitchRollYaw.x : 0,
                Axis == ExperimentAxis.Roll ? pitchRollYaw.y : 0, Axis == ExperimentAxis.Yaw ? pitchRollYaw.z : 0);
        }

        public float ReadAxis(Vector3 unityBodyXyz) => Axis switch
        {
            ExperimentAxis.Pitch => unityBodyXyz.x,
            ExperimentAxis.Roll => unityBodyXyz.z,
            _ => unityBodyXyz.y
        };
    }

    internal sealed class ExperimentTrialCapture
    {
        public readonly PhysicsExperimentTrial Trial;
        public readonly ExperimentCondition Condition;
        public readonly List<PhysicsExperimentSample> Samples;
        public readonly List<PhysicsExperimentCollision> Collisions = new List<PhysicsExperimentCollision>();
        public double GroundCrossingSeconds = double.NaN;
        public double PreviousClearance, PreviousTime, OrientationDegrees;
        public double WallContactSeconds = double.NaN;
        public double MaximumPenetration;
        public double ReleaseTimeSeconds = double.NaN;

        public ExperimentTrialCapture(PhysicsExperimentTrial trial, ExperimentCondition condition, int capacity)
        {
            Trial = trial;
            Condition = condition;
            Samples = new List<PhysicsExperimentSample>(capacity);
            PreviousClearance = trial.GroundClearanceMetres;
        }
    }

    public sealed class PhysicsExperimentRunner : MonoBehaviour
    {
        DroneFlight drone;
        BoxCollider ground, wall;
        Collider[] droneColliders;
        bool[] originalGroundCollisionIgnore;
        FlightTelemetryRecorder telemetry;
        Vector3 spawn;
        float originalGravity, originalAirDensity, originalLinearDamping;
        PhysicsExperimentKind kind;
        PhysicsExperimentSettings settings;
        PhysicsExperimentConfiguration configuration;
        IReadOnlyList<ExperimentCondition> conditions;
        List<PhysicsExperimentTrial> trials;
        ExperimentTrialCapture capture;
        bool overridesActive;

        public DroneFlight Drone => drone;
        public bool IsRunning { get; private set; }
        public string Status { get; private set; } = "Select and run an experiment.";
        public PhysicsExperimentResult Result { get; private set; }
        public int TrialNumber { get; private set; }
        public int TotalTrials { get; private set; }

        public void Initialize(DroneFlight flight, BoxCollider groundPlane, BoxCollider collisionWall, Vector3 labSpawn)
        {
            if (drone) throw new InvalidOperationException("Physics Lab is already initialized.");
            drone = flight;
            ground = groundPlane;
            wall = collisionWall;
            spawn = labSpawn;
            droneColliders = drone.GetComponentsInChildren<Collider>();
            originalGroundCollisionIgnore = new bool[droneColliders.Length];
            telemetry = FlightTelemetryRecorder.Attach(drone);
            telemetry.Sampled += OnSampled;
            telemetry.CollisionObserved += OnCollisionObserved;
        }

        public bool StartRun(PhysicsExperimentKind experiment, PhysicsExperimentSettings requested)
        {
            if (IsRunning) return false;
            if (experiment < PhysicsExperimentKind.FreeFall || experiment > PhysicsExperimentKind.Collision)
                return Reject("Select a supported experiment.");
            if (!drone || !drone.Body || !ground || !wall || droneColliders.Length == 0)
                return Reject("The lab drone, ground and wall must be configured.");
            if (!Validate(experiment, requested)) return false;

            kind = experiment;
            settings = requested;
            conditions = ExperimentCondition.For(kind, settings);
            TotalTrials = settings.Trials * conditions.Count;
            TrialNumber = 0;
            trials = new List<PhysicsExperimentTrial>(TotalTrials);
            Result = null;
            ApplyOverrides();
            Physics.SyncTransforms();
            configuration = new PhysicsExperimentConfiguration(drone, ground.bounds.max.y, wall.bounds.min.z);
            IsRunning = true;
            BeginTrial();
            return true;
        }

        bool Validate(PhysicsExperimentKind experiment, PhysicsExperimentSettings s)
        {
            if (s.Trials < 1 || s.Trials > 20) return Reject("Choose 1 to 20 repetitions per condition.");
            if (!Between(s.AltitudeMetres, .05f, 100)) return Reject("Choose a clearance between 0.05 and 100 m.");
            if (!Between(s.DurationSeconds, .04f, 20) || s.DurationSeconds < 2 * Time.fixedDeltaTime || Time.fixedDeltaTime < .001f)
                return Reject("Choose a duration from two physics steps to 20 s (timestep at least 1 ms).");
            if (!Between(s.Gravity, 0, 60) || !Between(s.AirDensity, 0, 10))
                return Reject("Gravity must be 0–60 m/s² and air density 0–10 kg/m³.");
            if (!Between(s.Tolerance, 0, 1000)) return Reject("Tolerance must be between 0 and 1000.");
            if (experiment == PhysicsExperimentKind.FreeFall && s.Gravity <= 0) return Reject("A drop requires positive gravity.");
            if (experiment == PhysicsExperimentKind.Thrust && (!Between(s.LowInput, -1, 1) ||
                !Between(s.HighInput, -1, 1) || s.HighInput - s.LowInput < .01f))
                return Reject("Thrust levels must increase between −1 and 1.");
            if (experiment == PhysicsExperimentKind.Rotation && (!Between(s.LowInput, .01f, 1) ||
                !Between(s.HighInput, .01f, 1) || s.HighInput - s.LowInput < .01f))
                return Reject("Rotation needs two distinct magnitudes between 0.01 and 1.");
            if (experiment == PhysicsExperimentKind.Momentum && !Between(s.LowInput, .01f, 1))
                return Reject("Choose a pitch pulse magnitude between 0.01 and 1.");
            if (experiment == PhysicsExperimentKind.Collision && (!Between(s.LowSpeedMps, .1f, 40) ||
                !Between(s.HighSpeedMps, .1f, 40) || s.HighSpeedMps <= s.LowSpeedMps ||
                !Between(s.WallDistanceMetres, .1f, 15) || s.AltitudeMetres >= wall.bounds.max.y - ground.bounds.max.y))
                return Reject("Choose increasing approach speeds, a start distance of 0.1–15 m and a clearance below the wall top.");
            return true;
        }

        static bool Between(float value, float minimum, float maximum) => value >= minimum && value <= maximum;

        bool Reject(string reason)
        {
            Status = reason;
            return false;
        }

        void ApplyOverrides()
        {
            originalGravity = drone.gravity;
            originalAirDensity = drone.airDensity;
            originalLinearDamping = drone.Body.linearDamping;
            drone.gravity = settings.Gravity;
            bool idealTranslation = kind == PhysicsExperimentKind.FreeFall || kind == PhysicsExperimentKind.Thrust;
            drone.airDensity = idealTranslation ? 0 : settings.AirDensity;
            if (idealTranslation) drone.Body.linearDamping = 0;
            if (kind == PhysicsExperimentKind.FreeFall)
            {
                // Let the diagnostic crossing geometry be measured independently of a contact impulse.
                for (int i = 0; i < droneColliders.Length; i++)
                {
                    originalGroundCollisionIgnore[i] = Physics.GetIgnoreCollision(droneColliders[i], ground);
                    Physics.IgnoreCollision(droneColliders[i], ground, true);
                }
            }
            overridesActive = true;
        }

        void RestoreOverrides()
        {
            if (!overridesActive) return;
            overridesActive = false;
            if (drone)
            {
                drone.gravity = originalGravity;
                drone.airDensity = originalAirDensity;
                if (drone.Body) drone.Body.linearDamping = originalLinearDamping;
                drone.ClearExperimentCommand();
            }
            if (ground && kind == PhysicsExperimentKind.FreeFall)
                for (int i = 0; i < droneColliders.Length; i++)
                    if (droneColliders[i]) Physics.IgnoreCollision(droneColliders[i], ground, originalGroundCollisionIgnore[i]);
        }

        void BeginTrial()
        {
            ExperimentCondition condition = conditions[TrialNumber / settings.Trials];
            int repetition = TrialNumber % settings.Trials + 1;
            TrialNumber++;
            drone.ResetDrone();
            SetPose(spawn, Vector3.zero);
            Bounds bounds = DroneBounds();
            float bottomOffset = drone.Body.position.y - bounds.min.y;
            float noseOffset = bounds.max.z - drone.Body.position.z;
            var position = new Vector3(spawn.x, configuration.GroundHeight + settings.AltitudeMetres + bottomOffset, spawn.z);
            if (kind == PhysicsExperimentKind.Collision)
                position = new Vector3(wall.bounds.center.x, position.y, configuration.WallFaceZ - settings.WallDistanceMetres - noseOffset);
            Vector3 velocity = Vector3.forward * condition.Speed;
            SetPose(position, velocity);
            var trial = new PhysicsExperimentTrial
            {
                Number = TrialNumber, Repetition = repetition, Condition = condition.Label,
                InitialPosition = drone.Body.position, InitialVelocity = drone.Body.linearVelocity,
                InitialRotation = drone.Body.rotation, GroundClearanceMetres = DroneBounds().min.y - configuration.GroundHeight,
                AppliedAirDensity = drone.airDensity
            };
            float captureDuration = settings.DurationSeconds + (kind == PhysicsExperimentKind.Collision ? .2f : 0);
            capture = new ExperimentTrialCapture(trial, condition, Mathf.CeilToInt(captureDuration / configuration.StepSeconds) + 1);
            ApplyCommand(true);
            if (condition.TrimMotors) drone.InitializeExperimentMotorsAtCollective();
            telemetry.ResetSamples();
            Status = $"Trial {TrialNumber}/{TotalTrials}  {condition.Label}  repetition {repetition}/{settings.Trials}";
        }

        void SetPose(Vector3 position, Vector3 velocity)
        {
            Rigidbody body = drone.Body;
            body.position = position;
            body.rotation = Quaternion.identity;
            drone.transform.SetPositionAndRotation(position, Quaternion.identity);
            body.linearVelocity = velocity;
            body.angularVelocity = Vector3.zero;
            body.WakeUp();
            Physics.SyncTransforms();
        }

        Bounds DroneBounds()
        {
            Bounds bounds = droneColliders[0].bounds;
            for (int i = 1; i < droneColliders.Length; i++) bounds.Encapsulate(droneColliders[i].bounds);
            return bounds;
        }

        void ApplyCommand(bool activeInput)
        {
            ExperimentCondition condition = capture.Condition;
            float throttle = kind == PhysicsExperimentKind.Thrust ? condition.Command : 0;
            Vector3 rotation = kind == PhysicsExperimentKind.Rotation || kind == PhysicsExperimentKind.Momentum && activeInput
                ? condition.SelectAxis(Vector3.one * condition.Command) : Vector3.zero;
            drone.SetExperimentCommand(kind != PhysicsExperimentKind.FreeFall, throttle, rotation.x, rotation.y, rotation.z);
        }

        void OnCollisionObserved(FlightCollisionSample collision)
        {
            if (!IsRunning || capture == null) return;
            bool isWall = collision.Other == wall;
            capture.Collisions.Add(new PhysicsExperimentCollision(collision, isWall));
            if (isWall && double.IsNaN(capture.WallContactSeconds)) capture.WallContactSeconds = collision.TimeSeconds;
        }

        void OnSampled(FlightTelemetrySample sample)
        {
            if (!IsRunning || capture == null) return;
            if (Mathf.Abs(sample.StepSeconds - configuration.StepSeconds) > .000001f)
            {
                FinishRun("The physics timestep changed during the experiment.");
                return;
            }
            capture.Samples.Add(BuildSample(sample));
            if (!TrialFinished(sample)) return;
            bool resetVerified = kind != PhysicsExperimentKind.Collision || VerifyReset();
            trials.Add(PhysicsExperimentAnalysis.Evaluate(capture, kind, settings, configuration, resetVerified));
            capture = null;
            if (TrialNumber < TotalTrials) BeginTrial();
            else FinishRun(null);
        }

        PhysicsExperimentSample BuildSample(FlightTelemetrySample sample)
        {
            double initial = capture.Trial.GroundClearanceMetres;
            switch (kind)
            {
                case PhysicsExperimentKind.FreeFall:
                    return new PhysicsExperimentSample(sample, PhysicsExperimentMath.FallClearance(initial, settings.Gravity, sample.TimeSeconds),
                        PhysicsExperimentMath.FallVelocity(settings.Gravity, sample.TimeSeconds), -settings.Gravity);
                case PhysicsExperimentKind.Thrust:
                    return new PhysicsExperimentSample(sample, referenceAcceleration: PhysicsExperimentMath.VerticalAcceleration(
                        sample.WorldThrust.y, sample.MassKg, sample.GravityMetresPerSecondSquared));
                case PhysicsExperimentKind.Hover:
                    return new PhysicsExperimentSample(sample, initial, 0, 0);
                case PhysicsExperimentKind.Rotation:
                    Quaternion relative = Quaternion.Inverse(capture.Trial.InitialRotation) * sample.Rotation;
                    float component = capture.Condition.ReadAxis(new Vector3(relative.x, relative.y, relative.z));
                    float wrapped = 2 * Mathf.Atan2(component, relative.w) * Mathf.Rad2Deg;
                    capture.OrientationDegrees += Mathf.DeltaAngle((float)capture.OrientationDegrees, wrapped);
                    return new PhysicsExperimentSample(sample, referenceRate: capture.Condition.ReadAxis(sample.CommandBodyRateRadians) * Mathf.Rad2Deg,
                        measuredRate: capture.Condition.ReadAxis(sample.BodyAngularVelocityRadians) * Mathf.Rad2Deg,
                        orientation: capture.OrientationDegrees);
                default:
                    return new PhysicsExperimentSample(sample);
            }
        }

        bool TrialFinished(FlightTelemetrySample sample)
        {
            double time = sample.TimeSeconds;
            if (kind == PhysicsExperimentKind.FreeFall)
            {
                double clearance = PhysicsExperimentAnalysis.Clearance(capture.Trial, sample);
                if (clearance <= 0)
                {
                    capture.GroundCrossingSeconds = PhysicsExperimentMath.CrossingTime(capture.PreviousTime,
                        capture.PreviousClearance, time, clearance, 0);
                    return true;
                }
                capture.PreviousClearance = clearance;
                capture.PreviousTime = time;
            }
            else if (kind == PhysicsExperimentKind.Momentum && double.IsNaN(capture.ReleaseTimeSeconds) &&
                time >= Math.Min(.6, settings.DurationSeconds / 3.0))
            {
                capture.ReleaseTimeSeconds = time;
                ApplyCommand(false);
            }
            else if (kind == PhysicsExperimentKind.Collision)
            {
                capture.MaximumPenetration = Math.Max(capture.MaximumPenetration, DroneBounds().max.z - configuration.WallFaceZ);
                if (!double.IsNaN(capture.WallContactSeconds)) return time >= capture.WallContactSeconds + .2;
            }
            return time + 1e-6 >= settings.DurationSeconds;
        }

        bool VerifyReset()
        {
            drone.ResetDrone();
            bool stopped = !drone.armed && !drone.crashed && !drone.Body.isKinematic &&
                drone.Body.linearVelocity.sqrMagnitude < 1e-8f && drone.Body.angularVelocity.sqrMagnitude < 1e-8f &&
                Vector3.Distance(drone.Body.position, spawn) < .01f;
            for (int i = 0; i < 4; i++) stopped &= drone.GetMotorRpm(i) < .01f;
            return stopped;
        }

        public void StopRun()
        {
            if (IsRunning) FinishRun("Stopped by the operator.");
        }

        public void ResetLab()
        {
            if (IsRunning) FinishRun("Reset by the operator.");
            if (drone) ResetPose();
            Result = null;
            TrialNumber = TotalTrials = 0;
            Status = "Lab reset. Select an experiment.";
        }

        void FinishRun(string interruption)
        {
            IsRunning = false;
            if (capture != null)
            {
                trials.Add(PhysicsExperimentAnalysis.Incomplete(capture, interruption));
                capture = null;
            }
            if (drone) ResetPose();
            RestoreOverrides();
            Result = PhysicsExperimentAnalysis.Compile(kind, settings, configuration, trials, interruption);
            Status = interruption ?? ("Completed " + trials.Count + " trials.");
        }

        void ResetPose()
        {
            drone.ResetDrone();
            SetPose(spawn, Vector3.zero);
            if (telemetry) telemetry.ResetSamples();
        }

        void OnDisable()
        {
            if (IsRunning && drone && drone.Body) ResetPose();
            RestoreOverrides();
            IsRunning = false;
        }

        void OnDestroy()
        {
            if (!telemetry) return;
            telemetry.Sampled -= OnSampled;
            telemetry.CollisionObserved -= OnCollisionObserved;
        }
    }
}
