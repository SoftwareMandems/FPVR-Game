using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace FPVR.Diagnostics.EditorTools
{
    public static class InputLatencyChecks
    {
        [MenuItem("FPVR/Diagnostics/Run Input Correlation Checks")]
        public static void Run()
        {
            var previousSettings = InputSystem.settings;
            var previousGamepad = Gamepad.current;
            var settings = UnityEngine.Object.Instantiate(previousSettings);
            var previousHideFlags = previousSettings.hideFlags;
            settings.updateMode = InputSettings.UpdateMode.ProcessEventsManually;
            settings.SetInternalFeatureFlag("RUN_PLAYER_UPDATES_IN_EDIT_MODE", true);
            var owner = new GameObject("Input correlation check") { hideFlags = HideFlags.HideAndDontSave };
            Gamepad pad = null;
            DroneFlight drone = null;
            bool callLifecycle = !Application.isPlaying;
            try
            {
                // Input System destroys its default settings object when replacing it.
                // Preserve that object so the original editor configuration can be restored.
                if (previousHideFlags == HideFlags.HideAndDontSave) previousSettings.hideFlags = HideFlags.DontSave;
                InputSystem.settings = settings;
                pad = InputSystem.AddDevice<Gamepad>();
                pad.MakeCurrent();
                drone = owner.AddComponent<DroneFlight>();
                if (callLifecycle)
                {
                    Step(drone, "Awake");
                    Step(drone, "OnEnable");
                }
                CheckCorrelation(drone, pad);
            }
            finally
            {
                if (callLifecycle && drone) Step(drone, "OnDisable");
                UnityEngine.Object.DestroyImmediate(owner);
                if (pad != null && pad.added) InputSystem.RemoveDevice(pad);
                if (previousGamepad != null && previousGamepad.added) previousGamepad.MakeCurrent();
                InputSystem.settings = previousSettings;
                previousSettings.hideFlags = previousHideFlags;
                if (settings) UnityEngine.Object.DestroyImmediate(settings);
            }
            UnityEngine.Debug.Log("FPVR input correlation checks passed (receipt, four axes, Update to FixedUpdate, delta events, superseding, motor cutoff, reset, and kinematic gaps).");
        }

        static void CheckCorrelation(DroneFlight drone, Gamepad pad)
        {
            const int allAxes = 15;
            const int rightAxes = (1 << (int)FlightInputAxis.Pitch) | (1 << (int)FlightInputAxis.Roll);
            var samples = new List<InputLatencySample>();
            drone.InputLatencyMeasured += samples.Add;

            var left = new Vector2(.3f, .55f);
            var right = new Vector2(.2f, -.45f);
            Queue(pad, left, right);
            long beforePolling = Stopwatch.GetTimestamp();
            Step(drone, "FixedUpdate");
            Require(samples.Count == 0, "A physics step must wait for the flight Update to latch the command.");
            Step(drone, "Update");
            Require(drone.armed && samples.Count == 0, "Polling alone must arm the drone without reporting a response.");
            Step(drone, "FixedUpdate");
            Require(samples.Count == 4 && drone.Thrust > 0, "A powered motor step must consume all four changed axes.");
            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                Require(sample.Axis == (FlightInputAxis)i && sample.Source == FlightInputSource.Gamepad &&
                    sample.EventId == samples[0].EventId && sample.EventAxisMask == allAxes,
                    "One device event must share the same ID and four-axis mask across its rows.");
                Require(sample.ReceivedTimestamp <= beforePolling && sample.ConsumedTimestamp >= beforePolling && sample.Milliseconds >= 0,
                    "Monotonic timestamps must surround the actual motor step.");
            }
            long firstId = samples[0].EventId;
            Step(drone, "FixedUpdate");
            Require(samples.Count == 4, "The same inputs must not be counted during later physics steps.");
            samples.Clear();

            left = new Vector2(.45f, .72f);
            Queue(pad, left, new Vector2(.42f, -.18f));
            right = new Vector2(.31f, -.65f);
            InputSystem.QueueDeltaStateEvent(pad.rightStick, right);
            InputSystem.Update();
            Step(drone, "Update");
            Step(drone, "FixedUpdate");
            Require(samples.Count == 4, "The newest event per axis should supply one sample.");
            Require(samples[0].EventId > firstId && samples[0].EventId == samples[3].EventId && samples[0].EventAxisMask == allAxes,
                "The first event should retain its left axes and original four-axis mask.");
            Require(samples[1].EventId > samples[0].EventId && samples[1].EventId == samples[2].EventId && samples[1].EventAxisMask == rightAxes,
                "The subsequent delta event must replace only the right-stick axes.");
            samples.Clear();

            Queue(pad, new Vector2(0, -.5f), right);
            Step(drone, "Update");
            Queue(pad, left, right);
            Step(drone, "Update");
            Step(drone, "FixedUpdate");
            Require(samples.Count == 0, "A command changed and restored before physics must not claim a simulated response.");

            left = Vector2.down;
            Queue(pad, left, right);
            Step(drone, "Update");
            Step(drone, "FixedUpdate");
            Require(samples.Count == 1 && samples[0].Axis == FlightInputAxis.Throttle,
                "Motor cutoff must consume throttle and defer yaw.");
            long cutoffId = samples[0].EventId;
            samples.Clear();

            right = new Vector2(.31f, -.42f);
            Queue(pad, left, right);
            Step(drone, "Update");
            Step(drone, "FixedUpdate");
            Require(samples.Count == 0, "Steering must wait while collective thrust is zero.");
            long beforePower = Stopwatch.GetTimestamp();

            left = new Vector2(0, .5f);
            Queue(pad, left, right);
            Step(drone, "Update");
            Step(drone, "FixedUpdate");
            Require(samples.Count >= 2 && samples[0].Axis == FlightInputAxis.Throttle &&
                samples[1].Axis == FlightInputAxis.Pitch && samples[1].ReceivedTimestamp <= beforePower &&
                samples[1].ConsumedTimestamp >= beforePower,
                "A still-current steering event must complete after power resumes.");
            Require(samples.Exists(sample => sample.Axis == FlightInputAxis.Yaw && sample.EventId == cutoffId),
                "The cutoff event's yaw must stay associated with its earlier throttle sample.");
            samples.Clear();

            Queue(pad, left, Vector2.zero);
            Step(drone, "Update");
            drone.Body.isKinematic = true;
            Step(drone, "FixedUpdate");
            drone.Body.isKinematic = false;
            Step(drone, "FixedUpdate");
            Require(samples.Count == 0, "A kinematic interruption must invalidate any latched inputs.");

            Queue(pad, Vector2.zero, Vector2.zero);
            Step(drone, "Update");
            drone.ResetDrone();
            Step(drone, "FixedUpdate");
            Require(samples.Count == 0, "A reset must discard inputs from the previous flight state.");
        }

        static void Queue(Gamepad pad, Vector2 left, Vector2 right)
        {
            InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = left, rightStick = right });
            InputSystem.Update();
        }

        static void Step(DroneFlight drone, string method) =>
            typeof(DroneFlight).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(drone, null);

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
