using System;
using UnityEngine;

namespace FPVR.Diagnostics
{
    public enum BenchmarkScenario { StationaryDrone, NormalFreeFlight, ObstacleCourseFlight, CustomSession }
    public enum PerformanceExecutionMode { EditorDesktop, EditorPCVR, Desktop, PCVR, StandaloneXR, OtherPlayer }

    [CreateAssetMenu(menuName = "FPVR/Performance Settings")]
    public sealed class PerformanceSettings : ScriptableObject
    {
        [Header("Overlay input bindings")]
        public string keyboardToggle = "<Keyboard>/f8";
        public string questToggle = "<XRController>{LeftHand}/secondaryButton";
        public string gamepadToggle = "<Gamepad>/rightStickPress";

        [Header("Benchmark")]
        [Range(1, 600)] public int defaultDurationSeconds = 120;
        public int[] durationPresets = { 15, 30, 60, 120, 180, 300 };
        public BenchmarkScenario defaultScenario = BenchmarkScenario.NormalFreeFlight;

        [Header("NFR-PERF-01")]
        [Min(1)] public float targetRenderedFps = 72;
        [Min(1)] public float requiredFlightSeconds = 120;
        [Tooltip("Matched against the actual tutorial/course environment in the running scene.")]
        public string[] requiredEnvironments = { "Meadow", "Practice Hangar" };
        [Tooltip("Case and punctuation are ignored when matching the device model or XR headset name.")]
        public string targetHeadset = "Quest 3S";

        [Header("NFR-PERF-02")]
        [Min(1)] public float inputTargetMs = 100;
        [Range(0, 100)] public float requiredInputPercent = 95;
        [Min(1)] public int requiredInputEvents = 100;
        [Tooltip("This scene and course identify the agreed input test environment.")]
        public string referenceInputScene = "FPVR_Tutorials";
        public string referenceInputCourse = "free-flight";

        [Header("Hazard analysis")]
        [Min(1)] public float hazardInputTargetMs = 50;

        public bool IsRequiredEnvironment(string environment) => !string.IsNullOrEmpty(environment) &&
            requiredEnvironments != null && Array.Exists(requiredEnvironments,
                name => string.Equals(name?.Trim(), environment, StringComparison.OrdinalIgnoreCase));

        public bool IsInputReference(string scene, string course) => !string.IsNullOrWhiteSpace(referenceInputScene) &&
            string.Equals(scene, referenceInputScene.Trim(), StringComparison.Ordinal) &&
            string.Equals(course ?? "", referenceInputCourse?.Trim() ?? "", StringComparison.Ordinal);
    }
}
