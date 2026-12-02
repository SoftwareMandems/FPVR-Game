using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.XR;

namespace FPVR.Diagnostics
{
    public enum FlightInputAxis { Throttle, Pitch, Roll, Yaw }

    public enum FlightInputSource { Keyboard, Gamepad, XR }

    public readonly struct InputLatencySample
    {
        public readonly long EventId;
        public readonly FlightInputAxis Axis;
        public readonly FlightInputSource Source;
        public readonly int EventAxisMask;
        public readonly long ReceivedTimestamp;
        public readonly long ConsumedTimestamp;

        public double Milliseconds => (ConsumedTimestamp - ReceivedTimestamp) * (1000d / Stopwatch.Frequency);

        internal InputLatencySample(long eventId, FlightInputAxis axis, FlightInputSource source, int eventAxisMask,
            long receivedTimestamp, long consumedTimestamp)
        {
            EventId = eventId;
            Axis = axis;
            Source = source;
            EventAxisMask = eventAxisMask;
            ReceivedTimestamp = receivedTimestamp;
            ConsumedTimestamp = consumedTimestamp;
        }
    }

    // Keep the event reader and flight polling on the same key mapping and stick deadzone.
    internal readonly struct FlightInputValues
    {
        public readonly float Throttle, Pitch, Roll, Yaw;

        public FlightInputValues(float throttle, float pitch, float roll, float yaw)
        {
            Throttle = throttle;
            Pitch = pitch;
            Roll = roll;
            Yaw = yaw;
        }

        public float this[int index] => index switch
        {
            (int)FlightInputAxis.Throttle => Throttle,
            (int)FlightInputAxis.Pitch => Pitch,
            (int)FlightInputAxis.Roll => Roll,
            _ => Yaw
        };

        public bool Active => new Vector2(Yaw, Throttle) != Vector2.zero || new Vector2(Roll, Pitch) != Vector2.zero;

        public static FlightInputValues ReadKeyboard(Keyboard keyboard)
        {
            if (keyboard == null) return default;
            // Mode 2 equivalents. W/up pitches the nose down, as on an FPV transmitter.
            return new FlightInputValues(
                Keys(keyboard.spaceKey.isPressed,
                    keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed || keyboard.leftCtrlKey.isPressed),
                Keys(keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed,
                    keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed),
                Keys(keyboard.eKey.isPressed, keyboard.qKey.isPressed),
                Keys(keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed,
                    keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed));
        }

        static float Keys(bool positive, bool negative) => (positive ? 1 : 0) - (negative ? 1 : 0);

        public static FlightInputValues FromSticks(Vector2 left, Vector2 right, float deadzone) =>
            new FlightInputValues(Dead(left.y, deadzone), Dead(right.y, deadzone),
                Dead(right.x, deadzone), Dead(left.x, deadzone));

        static float Dead(float value, float deadzone)
        {
            float magnitude = Mathf.Abs(value);
            return magnitude <= deadzone ? 0 : Mathf.Sign(value) *
                Mathf.Clamp01((magnitude - deadzone) / (1f - deadzone));
        }
    }

    internal sealed class InputLatencyTracker
    {
        const int AxisCount = 4;

        readonly struct Receipt
        {
            public readonly long Id, Timestamp;
            public readonly int Batch, Mask;
            public readonly float Value;
            public readonly FlightInputSource Source;

            public Receipt(long id, long timestamp, int batch, int mask, float value, FlightInputSource source)
            {
                Id = id;
                Timestamp = timestamp;
                Batch = batch;
                Mask = mask;
                Value = value;
                Source = source;
            }
        }

        sealed class ObservedControl
        {
            public readonly InputControl Control;
            public readonly FlightInputSource Source;
            public readonly bool LeftHand;
            public readonly Receipt[] Latest = new Receipt[AxisCount];
            public FlightInputValues BeforeEvent, AfterEvent;
            public int ChangedAxes;

            public ObservedControl(InputControl control, FlightInputSource source, bool leftHand)
            {
                Control = control;
                Source = source;
                LeftHand = leftHand;
            }

            public FlightInputValues Read(float deadzone)
            {
                if (Control is Keyboard keyboard) return FlightInputValues.ReadKeyboard(keyboard);
                if (Control is Gamepad gamepad)
                    return FlightInputValues.FromSticks(gamepad.leftStick.ReadValue(), gamepad.rightStick.ReadValue(), deadzone);
                var stick = ((Vector2Control)Control).ReadValue();
                return LeftHand ? FlightInputValues.FromSticks(stick, default, deadzone) :
                    FlightInputValues.FromSticks(default, stick, deadzone);
            }
        }

        readonly Dictionary<InputControl, ObservedControl> observed = new Dictionary<InputControl, ObservedControl>();
        readonly List<ObservedControl> eventControls = new List<ObservedControl>(2);
        readonly Receipt[] latched = new Receipt[AxisCount];
        readonly InputControl[] lastSources = new InputControl[AxisCount];
        readonly float[] lastTargets = new float[AxisCount];
        InputAction leftAction, rightAction;
        InputDevice eventDevice;
        FlightInputValues lastSimulated;
        int eventId, batch, simulatedAxes;
        long receiptTime, nextId;
        bool focused = true;

        public float Deadzone { get; set; }

        public void Connect(InputAction left, InputAction right)
        {
            leftAction = left;
            rightAction = right;
            InputSystem.onEvent += ReceiveEvent;
            InputState.onChange += ReadEventState;
            InputSystem.onDeviceChange += OnDeviceChange;
        }

        public void Disconnect()
        {
            InputSystem.onEvent -= ReceiveEvent;
            InputState.onChange -= ReadEventState;
            InputSystem.onDeviceChange -= OnDeviceChange;
            leftAction = rightAction = null;
            observed.Clear();
            Clear();
        }

        public void SetFocus(bool value)
        {
            focused = value;
            if (!value) Clear();
        }

        void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (change != InputDeviceChange.Removed && change != InputDeviceChange.Disconnected &&
                change != InputDeviceChange.Disabled) return;
            if (device is not Keyboard && device is not Gamepad && device is not XRController) return;
            observed.Clear();
            Clear();
        }

        void ReceiveEvent(InputEventPtr inputEvent, InputDevice device)
        {
            if (!focused || InputState.currentUpdateType == InputUpdateType.Editor ||
                (inputEvent.type != StateEvent.Type && inputEvent.type != DeltaStateEvent.Type)) return;
            if (device is not Keyboard && device is not Gamepad && device is not XRController) return;

            receiptTime = Stopwatch.GetTimestamp();
            eventId = inputEvent.id;
            eventDevice = device;
            eventControls.Clear();

            if (device is Keyboard) CaptureBeforeState(device, FlightInputSource.Keyboard);
            else if (device is Gamepad) CaptureBeforeState(device, FlightInputSource.Gamepad);
            else
            {
                CaptureBoundSticks(leftAction, device, true);
                CaptureBoundSticks(rightAction, device, false);
            }
        }

        void CaptureBoundSticks(InputAction action, InputDevice device, bool leftHand)
        {
            if (action == null) return;
            foreach (var control in action.controls)
                if (control.device == device && control is Vector2Control)
                    CaptureBeforeState(control, FlightInputSource.XR, leftHand);
        }

        void CaptureBeforeState(InputControl control, FlightInputSource source, bool leftHand = false)
        {
            if (!observed.TryGetValue(control, out var state))
            {
                state = new ObservedControl(control, source, leftHand);
                observed.Add(control, state);
            }
            if (eventControls.Contains(state)) return;
            state.BeforeEvent = state.Read(Deadzone);
            eventControls.Add(state);
        }

        // Unity calls this after writing the device state, including partial DeltaState events.
        void ReadEventState(InputDevice device, InputEventPtr inputEvent)
        {
            if (!inputEvent.valid || device != eventDevice || inputEvent.id != eventId) return;
            eventDevice = null;

            int eventAxes = 0;
            foreach (var control in eventControls)
            {
                control.AfterEvent = control.Read(Deadzone);
                control.ChangedAxes = 0;
                for (int i = 0; i < AxisCount; i++)
                    if (control.BeforeEvent[i] != control.AfterEvent[i]) control.ChangedAxes |= 1 << i;
                eventAxes |= control.ChangedAxes;
            }
            if (eventAxes == 0) return;

            long id = ++nextId;
            foreach (var control in eventControls)
                for (int i = 0; i < AxisCount; i++)
                    if ((control.ChangedAxes & (1 << i)) != 0)
                        control.Latest[i] = new Receipt(id, receiptTime, batch, eventAxes, control.AfterEvent[i], control.Source);
        }

        public void Latch(Keyboard keyboard, FlightInputValues keys, Gamepad gamepad, FlightInputValues pad,
            InputControl leftControl, InputControl rightControl, FlightInputValues actions, FlightInputValues xr,
            FlightInputValues commands)
        {
            for (int i = 0; i < AxisCount; i++)
            {
                InputControl source = keyboard;
                float target = keys[i];
                if (pad[i] != 0)
                {
                    source = gamepad;
                    target = pad[i];
                }
                if (xr[i] != 0)
                {
                    // A legacy XR poll can win arbitration. Require the same effective axis
                    // value from the action before attributing it to a timestamped event.
                    source = Mathf.Approximately(xr[i], actions[i]) ?
                        (i == (int)FlightInputAxis.Throttle || i == (int)FlightInputAxis.Yaw ? leftControl : rightControl) : null;
                    target = xr[i];
                }

                Receipt receipt = Match(source, i, target);
                if (receipt.Id == 0 && source != lastSources[i])
                {
                    // An analog release can select a fallback command. The release, not an old
                    // held fallback value, is the correlated event in that case.
                    if ((lastSources[i] == gamepad && gamepad != null && pad[i] == 0 && xr[i] == 0) ||
                        (lastSources[i] is Vector2Control && xr[i] == 0 && actions[i] == 0))
                        receipt = Match(lastSources[i], i, 0);
                }

                if ((simulatedAxes & (1 << i)) != 0 && commands[i] == lastSimulated[i]) latched[i] = default;
                else if (receipt.Id != 0) latched[i] = receipt;
                else if (source != lastSources[i] || target != lastTargets[i]) latched[i] = default;

                lastSources[i] = source;
                lastTargets[i] = target;
            }
            batch++;
        }

        Receipt Match(InputControl source, int axis, float value)
        {
            if (source == null || !observed.TryGetValue(source, out var control)) return default;
            var receipt = control.Latest[axis];
            return receipt.Batch == batch && Mathf.Approximately(receipt.Value, value) ? receipt : default;
        }

        public void Complete(FlightInputValues commands, bool throttleUsed, bool steeringUsed,
            Action<InputLatencySample> report)
        {
            if (!throttleUsed)
            {
                DiscardLatched();
                return;
            }

            simulatedAxes = steeringUsed ? (1 << AxisCount) - 1 : 1 << (int)FlightInputAxis.Throttle;
            lastSimulated = commands;
            long completedAt = 0;
            for (int i = 0; i < AxisCount; i++)
            {
                // At zero collective the existing flight model does not read the steering axes.
                // Keep a still-current steering input until powered physics can actually consume it.
                if ((simulatedAxes & (1 << i)) == 0) continue;
                var receipt = latched[i];
                latched[i] = default;
                if (report == null || receipt.Id == 0) continue;
                if (completedAt == 0) completedAt = Stopwatch.GetTimestamp();
                report(new InputLatencySample(receipt.Id, (FlightInputAxis)i, receipt.Source, receipt.Mask,
                    receipt.Timestamp, completedAt));
            }
        }

        public void DiscardLatched()
        {
            Array.Clear(latched, 0, latched.Length);
            simulatedAxes = 0;
        }

        public void Clear()
        {
            eventDevice = null;
            eventControls.Clear();
            batch++;
            DiscardLatched();
            Array.Clear(lastSources, 0, lastSources.Length);
            Array.Clear(lastTargets, 0, lastTargets.Length);
        }
    }
}
