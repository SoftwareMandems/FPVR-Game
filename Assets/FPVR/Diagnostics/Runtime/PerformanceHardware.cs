using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace FPVR.Diagnostics
{
    sealed class PerformanceHardware
    {
        readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

        public PerformanceExecutionMode Mode { get; private set; }
        public string Headset { get; private set; }
        public string DeviceModel { get; } = SystemInfo.deviceModel;
        public string OS { get; } = SystemInfo.operatingSystem;
        public string CPU { get; } = SystemInfo.processorType;
        public string GPU { get; } = SystemInfo.graphicsDeviceName;
        public string GraphicsApi { get; } = SystemInfo.graphicsDeviceType.ToString();
        public double HeadsetHz { get; private set; } = double.NaN;

        public void Refresh(bool xr)
        {
            Mode = DetectMode(xr);
            HeadsetHz = double.NaN;
            Headset = xr ? InputDevices.GetDeviceAtXRNode(XRNode.Head).name : null;
            if (!xr) return;

            SubsystemManager.GetSubsystems(displays);
            foreach (var display in displays)
            {
                if (display.running && display.TryGetDisplayRefreshRate(out float hz) && hz > 0 && !float.IsInfinity(hz))
                {
                    HeadsetHz = hz;
                    break;
                }
            }
        }

        public static PerformanceExecutionMode DetectMode(bool xr)
        {
            if (Application.isEditor) return xr ? PerformanceExecutionMode.EditorPCVR : PerformanceExecutionMode.EditorDesktop;
            if (Application.platform == RuntimePlatform.Android)
                return xr ? PerformanceExecutionMode.StandaloneXR : PerformanceExecutionMode.OtherPlayer;
            if (Application.isMobilePlatform) return PerformanceExecutionMode.OtherPlayer;
            return xr ? PerformanceExecutionMode.PCVR : PerformanceExecutionMode.Desktop;
        }

        public bool IsTargetHeadset(string targetModel)
        {
            string expected = NormalizeModel(targetModel);
            return expected.Length > 0 && (NormalizeModel(Headset).Contains(expected) ||
                (Mode == PerformanceExecutionMode.StandaloneXR && NormalizeModel(DeviceModel).Contains(expected)));
        }

        public bool IsWindows11 => Application.platform == RuntimePlatform.WindowsPlayer &&
            (OS.IndexOf("Windows 11", StringComparison.OrdinalIgnoreCase) >= 0 || Environment.OSVersion.Version.Build >= 22000);

        public string Label => string.IsNullOrWhiteSpace(Headset) ? GPU : Headset + " / " + GPU;

        public static string ModeLabel(PerformanceExecutionMode mode) => mode switch
        {
            PerformanceExecutionMode.EditorDesktop => "Editor / desktop",
            PerformanceExecutionMode.EditorPCVR => "Editor / PCVR",
            PerformanceExecutionMode.StandaloneXR => "Standalone XR",
            PerformanceExecutionMode.OtherPlayer => "Other player",
            _ => mode.ToString()
        };

        static string NormalizeModel(string model) => string.IsNullOrEmpty(model) ? "" :
            string.Concat(Array.FindAll(model.ToLowerInvariant().ToCharArray(), char.IsLetterOrDigit));
    }
}
