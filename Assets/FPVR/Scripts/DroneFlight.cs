using FPVR.Diagnostics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace FPVR
{
    [RequireComponent(typeof(Rigidbody))]
    public class DroneFlight : MonoBehaviour
    {
        [Header("Quadrotor (metres, kilograms, seconds)")]
        [Min(0)] public float gravity = 9.81f;
        [Tooltip("Distance from the centre of mass to each motor in an X layout.")]
        [Min(.01f)] public float armLength = .22f;
        [Tooltip("Maximum thrust of ONE motor, in newtons.")]
        [Min(.01f)] public float maxMotorThrust = 6f;
        [Min(1)] public float maxMotorRpm = 24000f;
        [Tooltip("Motor/ESC time constant in seconds: RPM approaches its command exponentially.")]
        [Min(.001f)] public float motorTimeConstant = .035f;
        [Tooltip("Propeller reaction torque / thrust, in metres.")]
        [Min(0)] public float propellerTorqueRatio = .015f;
        [Tooltip("Axial inertia of ONE motor and propeller, in kg m².")]
        [Min(0)] public float rotorInertia = .0000015f;

        [Header("Air resistance")]
        [Min(0)] public float airDensity = 1.225f;
        [Tooltip("Drag coefficient times frontal area on local X/Y/Z, in m². Zero disables drag.")]
        public Vector3 dragArea = new Vector3(.018f, .035f, .018f);
        [Tooltip("Local X/Y/Z rotational drag coefficients, in N m / (rad/s)².")]
        public Vector3 angularDrag = new Vector3(.001f, .002f, .001f);

        [Header("Mode 2 / acro rate controller")]
        [Tooltip("Maximum body rotation rates in degrees/second: X pitch, Y yaw, Z roll.")]
        public Vector3 maxRates = new Vector3(240, 180, 240);
        [Range(0, 1)] public float stickExpo = .3f;
        [Range(0, .4f)] public float stickDeadzone = .08f;
        [Tooltip("Rate error to angular acceleration gain, in 1/seconds.")]
        [Min(0)] public float rateGain = 12f;
        [Tooltip("Integral rate-error gain, in 1/seconds². Corrects sustained aerodynamic loads.")]
        [Min(0)] public float rateIntegralGain = 4f;
        [Tooltip("Maximum accumulated rate error per axis, in radians. Prevents integral windup.")]
        [Min(0)] public float integralLimit = 1f;
        [Tooltip("Keyboard stick smoothing bandwidth, in 1/seconds.")]
        [Min(0)] public float keyResponse = 10f;
        [Tooltip("Crash speed in metres per second.")]
        [Min(0)] public float crashSpeed = 3.5f;

        public bool armed, crashed;
        public Rigidbody Body { get; private set; }
        public Vector2 Tilt => tilt;
        public float Climb => throttle;
        // Actual total thrust / level hover thrust; retained for the existing audio system.
        public float Thrust { get; private set; }
        // Actual motor-generated body torque, in N m (X pitch, Y yaw, Z roll).
        public Vector3 LocalTorque { get; private set; }
        public Vector2 LeftStick { get; private set; }
        public Vector2 RightStick { get; private set; }
        public System.Action ResetCourse;
        public event System.Action<InputLatencySample> InputLatencyMeasured;

        // A telemetry reader pairs these applied quantities with the following solved Rigidbody state.
        internal long PhysicsStep { get; private set; }
        internal float PhysicsStepSeconds { get; private set; }
        internal float AppliedMassKg { get; private set; }
        internal float AppliedGravity { get; private set; }
        internal FlightInputValues AppliedInputs { get; private set; }
        internal Vector3 AppliedBodyRate { get; private set; }
        internal Vector3 AppliedWorldThrust { get; private set; }
        internal Vector3 AppliedBodyTorque { get; private set; }
        internal bool AppliedArmed { get; private set; }
        internal event System.Action<Collision, bool> PhysicsCollision;

        // Motor order: front-left, front-right, back-left, back-right.
        // Opposite diagonals counter-rotate, viewed along local +Y.
        static readonly float[] Spin = { -1, 1, 1, -1 };
        readonly float[] motorSpeed = new float[4]; // rad/s, magnitudes
        readonly float[] motorCommand = new float[4]; // newtons
        readonly float[] motorThrust = new float[4]; // actual mean thrust this physics step
        readonly InputLatencyTracker inputLatency = new InputLatencyTracker();
        Vector3 spawn, rateIntegral;
        Quaternion spawnRotation;
        Vector2 tilt, keyTilt;
        float throttle, yaw, keyThrottle, keyYaw;
        bool previousReset, hasFocus = true, originalGravity, experimentControl;
        float originalLinearDamping, originalAngularDamping, originalMaxAngularVelocity;
        InputAction leftStickAction, rightStickAction, resetAction;

        public float GetMotorRpm(int index) => motorSpeed[index] * (60f / (2f * Mathf.PI));
        public float GetMotorThrust(int index) => motorThrust[index];

        static InputAction XRAction(string name, InputActionType type, params string[] bindings)
        {
            var action = new InputAction(name, type);
            foreach (var binding in bindings) action.AddBinding(binding);
            action.Enable();
            return action;
        }

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            spawn = Body.position;
            spawnRotation = Body.rotation;
            originalGravity = Body.useGravity;
            originalLinearDamping = Body.linearDamping;
            originalAngularDamping = Body.angularDamping;
            originalMaxAngularVelocity = Body.maxAngularVelocity;
            ConfigureBody();
        }

        void ConfigureBody()
        {
            // Apply gravity once, explicitly world-down, without changing global Physics.gravity.
            // All other forces/torques are in physical units; collider geometry supplies inertia.
            Body.useGravity = false;
            Body.linearDamping = Body.angularDamping = 0;
            Body.maxAngularVelocity = 100f;
        }

        void OnEnable()
        {
            if (Body) ConfigureBody();
            leftStickAction = XRAction("Left Stick", InputActionType.Value,
                "<XRController>{LeftHand}/{Primary2DAxis}", "<XRController>{LeftHand}/thumbstick");
            rightStickAction = XRAction("Right Stick", InputActionType.Value,
                "<XRController>{RightHand}/{Primary2DAxis}", "<XRController>{RightHand}/thumbstick");
            resetAction = XRAction("Reset", InputActionType.Button,
                "<XRController>{LeftHand}/primaryButton", "<XRController>{LeftHand}/{PrimaryButton}");
            inputLatency.Deadzone = stickDeadzone;
            inputLatency.Connect(leftStickAction, rightStickAction);
        }

        void OnDisable()
        {
            inputLatency.Disconnect();
            leftStickAction?.Dispose(); rightStickAction?.Dispose(); resetAction?.Dispose();
            leftStickAction = rightStickAction = resetAction = null;
            armed = false;
            if (Body)
            {
                Body.useGravity = originalGravity;
                Body.linearDamping = originalLinearDamping;
                Body.angularDamping = originalAngularDamping;
                Body.maxAngularVelocity = originalMaxAngularVelocity;
            }
        }

        static Vector2 Larger(Vector2 a, Vector2 b) => a.sqrMagnitude >= b.sqrMagnitude ? a : b;

        void Update()
        {
            if (!hasFocus || experimentControl || FlightSettingsMenu.IsBlockingInput) return;
            var keyboard = Keyboard.current;
            var keys = FlightInputValues.ReadKeyboard(keyboard);
            bool reset = keyboard != null && keyboard.rKey.isPressed;
            // Exact first-order response instead of frame-dependent increments; axes stay independent.
            float response = 1f - Mathf.Exp(-Mathf.Max(0, keyResponse) * Time.deltaTime);
            keyTilt = Vector2.Lerp(keyTilt, new Vector2(keys.Roll, keys.Pitch), response);
            keyThrottle = Mathf.Lerp(keyThrottle, keys.Throttle, response);
            keyYaw = Mathf.Lerp(keyYaw, keys.Yaw, response);
            tilt = keyTilt; throttle = keyThrottle; yaw = keyYaw;

            var gamepad = Gamepad.current;
            FlightInputValues pad = default;
            if (gamepad != null)
            {
                pad = FlightInputValues.FromSticks(gamepad.leftStick.ReadValue(), gamepad.rightStick.ReadValue(), stickDeadzone);
                ApplySticks(pad);
                reset |= gamepad.buttonNorth.isPressed;
            }
            var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 ls);
            right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 rs);
            Vector2 actionLeft = leftStickAction?.ReadValue<Vector2>() ?? Vector2.zero;
            Vector2 actionRight = rightStickAction?.ReadValue<Vector2>() ?? Vector2.zero;
            ls = Larger(ls, actionLeft);
            rs = Larger(rs, actionRight);
            LeftStick = ls; RightStick = rs;
            var xr = FlightInputValues.FromSticks(ls, rs, stickDeadzone);
            ApplySticks(xr);
            if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool x)) reset |= x;
            reset |= resetAction != null && resetAction.IsPressed();

            if (reset)
            {
                if (!previousReset) ResetDrone();
                else inputLatency.Clear();
            }
            else
            {
                if ((keys.Active || pad.Active || xr.Active) && !armed && !crashed) armed = true;
                if (!Body.isKinematic && armed && !crashed)
                    inputLatency.Latch(keyboard, keys, gamepad, pad, leftStickAction?.activeControl,
                        rightStickAction?.activeControl, FlightInputValues.FromSticks(actionLeft, actionRight, stickDeadzone),
                        xr, FlightCommands());
                else
                    inputLatency.Clear();
            }
            inputLatency.Deadzone = stickDeadzone;
            previousReset = reset;
        }

        void ApplySticks(FlightInputValues sticks)
        {
            if (sticks.Roll != 0) tilt.x = sticks.Roll;
            if (sticks.Pitch != 0) tilt.y = sticks.Pitch;
            if (sticks.Throttle != 0) throttle = sticks.Throttle;
            if (sticks.Yaw != 0) yaw = sticks.Yaw;
        }

        FlightInputValues FlightCommands() => new FlightInputValues(throttle, tilt.y, tilt.x, yaw);

        // Lab inputs begin at the effective flight axes, after hardware deadzones and keyboard smoothing.
        internal void SetExperimentCommand(bool motorsArmed, float throttle, float pitch, float roll, float yaw)
        {
            if (!experimentControl) inputLatency.Clear();
            experimentControl = true;
            armed = motorsArmed && !crashed;
            this.throttle = Mathf.Clamp(throttle, -1, 1);
            tilt = new Vector2(Mathf.Clamp(roll, -1, 1), Mathf.Clamp(pitch, -1, 1));
            this.yaw = Mathf.Clamp(yaw, -1, 1);
        }

        internal void ClearExperimentCommand()
        {
            if (!experimentControl) return;
            experimentControl = armed = previousReset = false;
            throttle = yaw = keyThrottle = keyYaw = 0;
            tilt = keyTilt = LeftStick = RightStick = Vector2.zero;
            inputLatency.Clear();
        }

        // Set initial rotor state for a trimmed trial. The next physics step still computes and applies the forces.
        internal void InitializeExperimentMotorsAtCollective()
        {
            if (!experimentControl || !armed) return;
            float totalLimit = 4f * Mathf.Max(.01f, maxMotorThrust);
            float speed = MaximumMotorSpeed() * Mathf.Sqrt(Collective(Body.mass * gravity) / totalLimit);
            for (int i = 0; i < motorSpeed.Length; i++) motorSpeed[i] = speed;
        }

        float MaximumMotorSpeed() => Mathf.Max(1, maxMotorRpm) * (2f * Mathf.PI / 60f);

        float Collective(float hoverForce)
        {
            float totalLimit = 4f * Mathf.Max(.01f, maxMotorThrust);
            float throttleInput = experimentControl ? throttle : FlightSensitivity.ShapeThrottle(throttle);
            float collective = throttleInput < 0 ? hoverForce * (1f + throttleInput) :
                Mathf.Lerp(hoverForce, totalLimit, throttleInput);
            return Mathf.Clamp(collective, 0, totalLimit);
        }

        float RateCurve(float value) => Mathf.Lerp(value, value * value * value, stickExpo);

        // Inertia maps local angular velocity/acceleration into local momentum/torque.
        Vector3 Inertia(Vector3 value)
        {
            Quaternion principalAxes = Body.inertiaTensorRotation;
            return principalAxes * Vector3.Scale(Body.inertiaTensor, Quaternion.Inverse(principalAxes) * value);
        }

        void FixedUpdate()
        {
            if (Body.isKinematic)
            {
                inputLatency.DiscardLatched();
                return;
            }
            float dt = Time.fixedDeltaTime;
            Quaternion rotation = Body.rotation;
            Quaternion inverse = Quaternion.Inverse(rotation);
            Vector3 omega = inverse * Body.angularVelocity;
            Vector3 velocity = inverse * Body.linearVelocity;
            Body.AddForce(Vector3.down * gravity, ForceMode.Acceleration);
            Vector3 drag = -.5f * airDensity * Vector3.Scale(dragArea, SquaredSigned(velocity));
            Body.AddForce(rotation * drag, ForceMode.Force);

            // Continuous control chain:
            // sticks -> body rates -> PI angular acceleration -> I*alpha -> four motor forces
            // -> RPM target -> dRPM/dt=(target-RPM)/tau -> F=kF*RPM² -> rigid-body motion.
            float hoverForce = Body.mass * gravity;
            float collective = Collective(hoverForce);
            bool powered = armed && !crashed && collective > .0001f;
            Vector3 desiredRate = Vector3.zero;
            if (powered)
            {
                Vector3 rateInput = new Vector3(RateCurve(tilt.y), RateCurve(yaw), -RateCurve(tilt.x));
                if (!experimentControl)
                {
                    rateInput.x *= FlightSensitivity.Multiplier(FlightSensitivity.Axis.Pitch);
                    rateInput.y *= FlightSensitivity.Multiplier(FlightSensitivity.Axis.Yaw);
                    rateInput.z *= FlightSensitivity.Multiplier(FlightSensitivity.Axis.Roll);
                }
                desiredRate = Vector3.Scale(maxRates, rateInput) * Mathf.Deg2Rad;
                Vector3 error = desiredRate - omega;
                Vector3 acceleration = error * rateGain + rateIntegral * rateIntegralGain;
                // Feed forward rigid-body gyroscopic coupling; the physical term below still runs
                // with motors OFF, so a freely tumbling body retains its angular momentum.
                Vector3 requestedTorque = Inertia(acceleration) + Vector3.Cross(omega, Inertia(omega));
                float authority = MixMotors(collective, requestedTorque);
                // Stop accumulating error when the motor allocator runs out of differential authority.
                if (authority >= .999f)
                    rateIntegral = ClampAxes(rateIntegral + error * dt, integralLimit);
            }
            else
            {
                rateIntegral = Vector3.zero;
                for (int i = 0; i < 4; i++) motorCommand[i] = 0;
            }

            Vector3 motorTorque = StepMotors(rotation, dt, out float rotorMomentum);
            // Euler's rigid-body equation: I*omegaDot = torque - omega x (I*omega + Hrotors).
            // Unity/PhysX integrates orientation as a quaternion; no Euler angles or angle targets.
            Vector3 gyroscopic = -Vector3.Cross(omega, Inertia(omega) + Vector3.up * rotorMomentum);
            Vector3 rotationalDrag = -Vector3.Scale(angularDrag, SquaredSigned(omega));
            Vector3 correctionTorque = gyroscopic + rotationalDrag;
            Body.AddTorque(rotation * correctionTorque, ForceMode.Force);
            LocalTorque = motorTorque;
            float actualForce = motorThrust[0] + motorThrust[1] + motorThrust[2] + motorThrust[3];
            Thrust = hoverForce > .0001f ? actualForce / hoverForce : 0;
            PhysicsStep++;
            PhysicsStepSeconds = dt;
            AppliedMassKg = Body.mass;
            AppliedGravity = gravity;
            AppliedInputs = FlightCommands();
            AppliedBodyRate = desiredRate;
            AppliedWorldThrust = (rotation * Vector3.up) * actualForce;
            AppliedBodyTorque = motorTorque + correctionTorque;
            AppliedArmed = armed;
            // End the measurement after updating the simulation's motor state and forces.
            inputLatency.Complete(AppliedInputs, armed && !crashed, powered, InputLatencyMeasured);
        }

        // Keep total thrust set by throttle. Limit pitch/roll first, then fit yaw into the
        // remaining motor headroom; steering must never raise or lower collective thrust.
        float MixMotors(float collective, Vector3 torque)
        {
            float lever = Mathf.Max(.01f, armLength) / Mathf.Sqrt(2f);
            float pitch = torque.x / (4f * lever), roll = torque.z / (4f * lever);
            float turn = propellerTorqueRatio > .000001f ? torque.y / (4f * propellerTorqueRatio) : 0;
            float limit = Mathf.Max(.01f, maxMotorThrust);
            float common = Mathf.Clamp(collective * .25f, 0, limit);
            motorCommand[0] = -pitch - roll;
            motorCommand[1] = -pitch + roll;
            motorCommand[2] = pitch - roll;
            motorCommand[3] = pitch + roll;
            float tiltScale = 1f;
            for (int i = 0; i < 4; i++)
                tiltScale = Mathf.Min(tiltScale, MotorHeadroom(common, motorCommand[i], limit));
            for (int i = 0; i < 4; i++) motorCommand[i] = common + motorCommand[i] * tiltScale;

            float yawScale = 1f;
            for (int i = 0; i < 4; i++)
                yawScale = Mathf.Min(yawScale, MotorHeadroom(motorCommand[i], -Spin[i] * turn, limit));
            for (int i = 0; i < 4; i++)
                motorCommand[i] = Mathf.Clamp(motorCommand[i] - Spin[i] * turn * yawScale, 0, limit);
            return Mathf.Min(tiltScale, yawScale);
        }

        static float MotorHeadroom(float current, float differential, float limit) => differential > 0 ?
            Mathf.Clamp01((limit - current) / differential) : differential < 0 ?
            Mathf.Clamp01(current / -differential) : 1f;

        Vector3 MotorPosition(int index)
        {
            float lever = Mathf.Max(.01f, armLength) / Mathf.Sqrt(2f);
            return new Vector3(index % 2 == 0 ? -lever : lever, 0, index < 2 ? lever : -lever);
        }

        Vector3 StepMotors(Quaternion rotation, float dt, out float rotorMomentum)
        {
            float maxSpeed = MaximumMotorSpeed();
            float thrustCoefficient = Mathf.Max(.01f, maxMotorThrust) / (maxSpeed * maxSpeed);
            float tau = Mathf.Max(.001f, motorTimeConstant), decay = Mathf.Exp(-dt / tau);
            float meanDecay = tau * (1f - decay) / dt;
            float meanSquaredDecay = tau * (1f - decay * decay) / (2f * dt);
            Vector3 torque = Vector3.zero;
            rotorMomentum = 0;
            Vector3 up = rotation * Vector3.up;
            for (int i = 0; i < 4; i++)
            {
                float before = motorSpeed[i];
                float target = Mathf.Sqrt(motorCommand[i] / thrustCoefficient);
                float difference = before - target;
                float after = target + difference * decay;
                motorSpeed[i] = after;
                // Analytic mean RPM² over this step avoids a timestep-dependent thrust overshoot.
                float meanSquare = target * target + 2f * target * difference * meanDecay +
                    difference * difference * meanSquaredDecay;
                float force = thrustCoefficient * Mathf.Max(0, meanSquare);
                motorThrust[i] = force;
                Vector3 arm = MotorPosition(i);
                Body.AddForceAtPosition(up * force, Body.worldCenterOfMass + rotation * arm, ForceMode.Force);
                float reaction = -Spin[i] * (propellerTorqueRatio * force + rotorInertia * (after - before) / dt);
                Body.AddTorque(up * reaction, ForceMode.Force);
                torque += Vector3.Cross(arm, Vector3.up * force) + Vector3.up * reaction;
                rotorMomentum += Spin[i] * rotorInertia * (target + difference * meanDecay);
            }
            return torque;
        }

        static Vector3 SquaredSigned(Vector3 v) => new Vector3(v.x * Mathf.Abs(v.x), v.y * Mathf.Abs(v.y), v.z * Mathf.Abs(v.z));
        static Vector3 ClampAxes(Vector3 v, float limit) => new Vector3(
            Mathf.Clamp(v.x, -limit, limit), Mathf.Clamp(v.y, -limit, limit), Mathf.Clamp(v.z, -limit, limit));

        public void ResetDrone()
        {
            inputLatency.Clear();
            Body.isKinematic = false;
            Body.linearVelocity = Body.angularVelocity = Vector3.zero;
            Body.position = spawn; Body.rotation = spawnRotation;
            transform.SetPositionAndRotation(spawn, spawnRotation);
            armed = crashed = false;
            Thrust = 0; LocalTorque = rateIntegral = Vector3.zero;
            tilt = keyTilt = LeftStick = RightStick = Vector2.zero;
            throttle = yaw = keyThrottle = keyYaw = 0;
            for (int i = 0; i < 4; i++) motorSpeed[i] = motorCommand[i] = motorThrust[i] = 0;
            ResetCourse?.Invoke();
        }

        void OnCollisionEnter(Collision collision)
        {
            bool triggeredCrash = false;
            if (armed && collision.relativeVelocity.magnitude > crashSpeed)
            {
                triggeredCrash = !crashed;
                crashed = true; armed = false;
                inputLatency.Clear();
                // Cut motor commands, but let the physics solver handle impact and the wreck's fall.
                // RPM decays naturally; neither linear nor angular momentum is erased here.
            }
            PhysicsCollision?.Invoke(collision, triggeredCrash);
        }

        void OnApplicationFocus(bool focus)
        {
            hasFocus = focus;
            inputLatency.SetFocus(focus);
            if (!focus && !experimentControl)
            {
                armed = false;
                tilt = keyTilt = Vector2.zero;
                throttle = yaw = keyThrottle = keyYaw = 0;
            }
        }
    }
}
