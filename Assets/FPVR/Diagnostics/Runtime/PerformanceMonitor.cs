using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FPVR.Tutorials;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using Debug = UnityEngine.Debug;

namespace FPVR.Diagnostics
{
    public sealed class PerformanceMonitor : MonoBehaviour, IPerformanceOverlaySource
    {
        const double LiveWindowSeconds = 30;
        const double BytesPerMiB = 1048576;
        static PerformanceMonitor instance;

        readonly FrameTimeTracker frameTracker = new FrameTimeTracker();
        PerformanceHardware hardware;
        readonly TimedPerformanceSamples liveFrames = new TimedPerformanceSamples(30 * 480);
        readonly TimedPerformanceSamples liveInputs = new TimedPerformanceSamples(30 * 400);
        PerformanceSettings settings;
        bool ownsSettings;
        PerformanceOverlay overlay;
        DroneView pilot;
        DroneFlight drone;
        TutorialSession tutorial;
        Scene flightScene;
        string environmentName, courseId;
        int lastFrame = -1, duration;
        long lastFrameTicks;
        float spawnHeight;
        double frameMs = double.NaN, lastRenderAt, inputMs = double.NaN, lastInputAt, nextHardwareAt;
        bool xr, justStarted, stopRequested;
        BenchmarkScenario scenario;
        BenchmarkRun run, completed;
        Task<BenchmarkSummary> summaryTask;
        BenchmarkSummary? summary;
        Task<string> exportTask;
        string status = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void BindInitialScene()
        {
            if (!instance) OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        static void OnSceneUnloaded(Scene scene)
        {
            if (instance && instance.flightScene == scene) instance.Bind(null, default);
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Additive && instance && instance.pilot) return;
            DroneView scenePilot = null;
            foreach (var view in FindObjectsByType<DroneView>())
            {
                if (view.gameObject.scene != scene || !view.view || !view.drone) continue;
                scenePilot = view;
                break;
            }

            if (!instance && scenePilot)
            {
                var host = new GameObject("FPVR Performance Diagnostics");
                DontDestroyOnLoad(host);
                instance = host.AddComponent<PerformanceMonitor>();
            }
            if (instance) instance.Bind(scenePilot, scene);
        }

        void Awake()
        {
            hardware = new PerformanceHardware();
            settings = Resources.Load<PerformanceSettings>("PerformanceSettings");
            if (!settings)
            {
                settings = ScriptableObject.CreateInstance<PerformanceSettings>();
                ownsSettings = true;
            }
            duration = Mathf.Clamp(settings.defaultDurationSeconds, 1, 600);
            scenario = settings.defaultScenario;
            RenderPipelineManager.endCameraRendering += OnCameraRendered;
        }

        void OnDestroy()
        {
            RenderPipelineManager.endCameraRendering -= OnCameraRendered;
            if (drone)
            {
                drone.InputLatencyMeasured -= OnInputMeasured;
                drone.ResetCourse -= OnDroneReset;
            }
            if (ownsSettings) Destroy(settings);
        }

        void Bind(DroneView scenePilot, Scene scene)
        {
            if (run != null)
            {
                run.MarkInterrupted("Flight scene changed during recording.");
                Finish("Scene changed");
            }
            if (drone)
            {
                drone.InputLatencyMeasured -= OnInputMeasured;
                drone.ResetCourse -= OnDroneReset;
            }
            if (overlay)
            {
                overlay.enabled = false;
                Destroy(overlay.gameObject);
            }
            overlay = null;
            pilot = scenePilot;
            drone = pilot ? pilot.drone : null;
            tutorial = null;
            flightScene = pilot ? scene : default;
            if (!pilot) return;

            foreach (var session in FindObjectsByType<TutorialSession>())
                if (session.pilot == pilot) { tutorial = session; break; }
            ReadEnvironment();
            drone.InputLatencyMeasured += OnInputMeasured;
            drone.ResetCourse += OnDroneReset;
            spawnHeight = drone.transform.position.y;
            ResetLive();
            RefreshHardware(Time.realtimeSinceStartupAsDouble, XRSettings.isDeviceActive);

            var overlayObject = new GameObject("Performance Overlay");
            overlayObject.transform.SetParent(transform, false);
            overlay = overlayObject.AddComponent<PerformanceOverlay>();
            overlay.Initialize(pilot.view, this, settings.keyboardToggle, settings.questToggle, settings.gamepadToggle);
        }

        void ResetLive()
        {
            lastFrame = -1;
            lastFrameTicks = 0;
            frameMs = inputMs = double.NaN;
            liveFrames.Clear();
            liveInputs.Clear();
            if (overlay) overlay.ResetGraphs();
        }

        void ReadEnvironment()
        {
            if (tutorial)
            {
                environmentName = tutorial.Course?.Environment;
                courseId = tutorial.Course?.Id;
            }
            else
            {
                environmentName = flightScene.name == "FPVR_Demo" ? "Demo field" : flightScene.name;
                courseId = null;
            }
        }

        void Update()
        {
            ReadCompletedTasks();
            if (!pilot) return;

            double now = Time.realtimeSinceStartupAsDouble;
            bool xrActive = XRSettings.isDeviceActive;
            if (now >= nextHardwareAt || xrActive != xr) RefreshHardware(now, xrActive);
            string previousEnvironment = environmentName, previousCourse = courseId;
            ReadEnvironment();
            if (environmentName != previousEnvironment || courseId != previousCourse)
            {
                if (run != null)
                {
                    run.MarkInterrupted("Flight environment changed during recording.");
                    Finish("Environment changed");
                }
                ResetLive();
            }
            if (run == null) return;

            if (!pilot.view || !pilot.view.isActiveAndEnabled)
            {
                run.MarkInterrupted("Pilot camera stopped rendering.");
                Finish("Camera disabled");
                return;
            }
            if (!Application.isFocused && !Application.isBatchMode) run.MarkInterrupted("Application lost focus.");
            if (Time.timeScale == 0 || (tutorial && tutorial.Attempt?.Phase != TutorialPhase.Flying))
                run.MarkInterrupted("Flight was paused or left gameplay.");
            if (!justStarted && run.Scenario != BenchmarkScenario.StationaryDrone && !InAcceptanceFlight())
                run.MarkFlightInterrupted("Continuous airborne flight was interrupted.");
        }

        void RefreshHardware(double now, bool xrActive)
        {
            if (run != null && xrActive != xr) run.MarkInterrupted("XR execution mode changed.");
            xr = xrActive;
            string previousHeadset = hardware.Headset;
            hardware.Refresh(xrActive);
            if (run != null && previousHeadset != hardware.Headset) run.MarkInterrupted("XR headset changed during recording.");
            nextHardwareAt = now + 1;
        }

        bool InAcceptanceFlight() => drone && drone.isActiveAndEnabled && drone.Body && !drone.Body.isKinematic &&
            drone.armed && !drone.crashed && drone.Body.position.y > (tutorial?.Course?.Start.y ?? spawnHeight) + .15f &&
            (!tutorial || tutorial.Attempt?.Phase == TutorialPhase.Flying);

        void OnDroneReset()
        {
            if (run != null && run.Scenario != BenchmarkScenario.StationaryDrone)
                run.MarkFlightInterrupted("Drone was reset during recording.");
        }
        void OnApplicationFocus(bool focused) { if (!focused) run?.MarkInterrupted("Application lost focus."); }
        void OnApplicationPause(bool paused) { if (paused) run?.MarkInterrupted("Application was suspended."); }

        void OnCameraRendered(ScriptableRenderContext context, Camera camera)
        {
            if (!pilot || camera != pilot.view || lastFrame == Time.frameCount) return;
            long ticks = Stopwatch.GetTimestamp();
            double now = Time.realtimeSinceStartupAsDouble;
            lastFrame = Time.frameCount;
            lastRenderAt = now;

            bool freshTiming = frameTracker.Capture(now, run != null || (overlay && overlay.IsVisible));
            if (lastFrameTicks != 0 && ticks > lastFrameTicks)
            {
                frameMs = (ticks - lastFrameTicks) * (1000.0 / Stopwatch.Frequency);
                liveFrames.Add(now, frameMs);
                if (overlay) overlay.PushFrame(now, frameMs);

                if (run != null && !justStarted)
                {
                    double elapsed = run.ElapsedAt(ticks);
                    run.AddFrame(new BenchmarkFrameRow(elapsed, frameMs,
                        freshTiming ? frameTracker.CpuMilliseconds : double.NaN,
                        freshTiming ? frameTracker.GpuMilliseconds : double.NaN, frameTracker.MemoryBytes, DroneSpeed()));
                    if (elapsed >= run.Duration || stopRequested)
                        Finish(elapsed >= run.Duration ? "Duration reached" : "Stopped by operator");
                }
            }
            lastFrameTicks = ticks;

            if (run == null || !justStarted) return;
            if (run.Scenario != BenchmarkScenario.StationaryDrone && !InAcceptanceFlight())
                run.MarkFlightInterrupted("Begin while the drone is airborne and armed.");
            run.BeginAt(ticks, DateTimeOffset.UtcNow);
            justStarted = false;
            if (stopRequested) Finish("Stopped before recording frames");
        }

        void OnInputMeasured(InputLatencySample sample)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            inputMs = sample.Milliseconds;
            lastInputAt = now;
            liveInputs.Add(now, inputMs);
            if (overlay) overlay.PushInput(now, inputMs);
            if (run == null || justStarted || sample.ReceivedTimestamp < run.StartedTicks) return;

            run.AddInput(new BenchmarkInputRow(run.ElapsedAt(sample.ConsumedTimestamp),
                run.ElapsedAt(sample.ReceivedTimestamp), sample.EventId, sample.Axis, sample.Source,
                sample.EventAxisMask, sample.Milliseconds, DroneSpeed()));
        }

        float DroneSpeed() => drone && drone.Body ? drone.Body.linearVelocity.magnitude : float.NaN;

        public void CycleScenario()
        {
            if (run != null) return;
            scenario = (BenchmarkScenario)(((int)scenario + 1) % 4);
        }

        public void CycleDuration()
        {
            if (run != null || settings.durationPresets == null || settings.durationPresets.Length == 0) return;
            int index = Array.IndexOf(settings.durationPresets, duration);
            duration = Mathf.Clamp(settings.durationPresets[(index + 1) % settings.durationPresets.Length], 1, 600);
        }

        public void StartOrStopBenchmark()
        {
            if (run != null) { stopRequested = true; return; }
            if (summaryTask != null || exportTask != null || !pilot) return;
            if (tutorial && tutorial.Attempt?.Phase != TutorialPhase.Flying)
            {
                status = "Enter flight to start recording.";
                return;
            }
            ReadEnvironment();
            RefreshHardware(Time.realtimeSinceStartupAsDouble, XRSettings.isDeviceActive);
            bool target = hardware.IsTargetHeadset(settings.targetHeadset);
            run = new BenchmarkRun(settings, scenario, duration, Stopwatch.GetTimestamp(), DateTimeOffset.UtcNow,
                flightScene.name, environmentName, courseId, PerformanceHardware.ModeLabel(hardware.Mode), hardware.Label,
                target && hardware.Mode == PerformanceExecutionMode.StandaloneXR,
                target && hardware.Mode == PerformanceExecutionMode.PCVR && hardware.IsWindows11,
                settings.IsRequiredEnvironment(environmentName), settings.IsInputReference(flightScene.name, courseId),
                duration * 480 + 480, duration * 400 + 400);
            completed = null;
            summary = null;
            justStarted = true;
            stopRequested = false;
            status = "";
            RecordHardware(run);
        }

        void RecordHardware(BenchmarkRun recording)
        {
            recording.AddMetadata("unity_version", Application.unityVersion);
            recording.AddMetadata("app_version", Application.version);
            recording.AddMetadata("development_build", Debug.isDebugBuild.ToString());
            recording.AddMetadata("platform", Application.platform.ToString());
            recording.AddMetadata("device_model", hardware.DeviceModel);
            recording.AddMetadata("headset", hardware.Headset);
            recording.AddMetadata("target_headset_identifier", settings.targetHeadset);
            recording.AddMetadata("os", hardware.OS);
            recording.AddMetadata("cpu", hardware.CPU);
            recording.AddMetadata("gpu", hardware.GPU);
            recording.AddMetadata("graphics_api", hardware.GraphicsApi);
            int memorySize = SystemInfo.systemMemorySize;
            recording.AddMetric("system_memory_mib", memorySize > 0 ? memorySize : double.NaN);
            recording.AddMetric("headset_refresh_hz_at_start", hardware.HeadsetHz);
            recording.AddMetadata("reference_input_scene", settings.referenceInputScene);
            recording.AddMetadata("reference_input_course", settings.referenceInputCourse);
            recording.AddMetadata("required_environments", string.Join(" | ", settings.requiredEnvironments ?? Array.Empty<string>()));
            recording.AddMetadata("overlay_visible_at_start", (overlay && overlay.IsVisible).ToString());
            recording.AddMetric("fixed_timestep_ms", 1000.0 * Time.fixedDeltaTime);
        }

        void Finish(string reason)
        {
            BenchmarkRun recording = run;
            run = null;
            stopRequested = justStarted = false;
            recording.Complete(reason);
            completed = recording;
            summaryTask = Task.Run(recording.CalculateSummary);
            status = "Preparing summary…";
        }

        public void ResetBenchmark()
        {
            if (summaryTask != null || exportTask != null) return;
            run = completed = null;
            stopRequested = justStarted = false;
            summary = null;
            status = "Benchmark reset.";
        }

        public void ExportBenchmark()
        {
            if (exportTask != null) return;
            if (completed == null || !summary.HasValue)
            {
                status = "Complete a benchmark before exporting.";
                return;
            }
            status = "Exporting CSV…";
            exportTask = PerformanceDataExporter.ExportAsync(Application.persistentDataPath, completed.StartedUtc,
                completed.Scene, completed.Mode, completed.Frames, completed.FrameCount, completed.Inputs,
                completed.InputCount, completed.Metadata);
        }

        void ReadCompletedTasks()
        {
            if (summaryTask != null && summaryTask.IsCompleted)
            {
                if (summaryTask.IsCompletedSuccessfully)
                {
                    summary = summaryTask.Result;
                    WriteSummaryMetadata(completed, summary.Value);
                    status = completed.FrameOverflow || completed.InputOverflow ? "Recording capacity reached." : "Summary ready for export.";
                }
                else
                {
                    status = "Benchmark summary failed.";
                    Debug.LogError(summaryTask.Exception);
                }
                summaryTask = null;
            }
            if (exportTask != null && exportTask.IsCompleted)
            {
                if (exportTask.IsCompletedSuccessfully)
                {
                    status = "CSV saved to " + System.IO.Path.GetFileName(exportTask.Result);
                    Debug.Log("FPVR benchmark CSV saved to " + exportTask.Result);
                }
                else
                {
                    status = "CSV export failed. See the player log.";
                    Debug.LogError(exportTask.Exception);
                }
                exportTask = null;
            }
        }

        static void WriteSummaryMetadata(BenchmarkRun completed, BenchmarkSummary result)
        {
            completed.AddMetadata("scenario", ScenarioLabel(completed.Scenario));
            completed.AddMetadata("environment", completed.Environment);
            completed.AddMetadata("course_id", completed.Course);
            completed.AddMetadata("stop_reason", completed.StopReason);
            completed.AddMetadata("interruption", completed.Interruption);
            completed.AddMetadata("active_flight_interruption", completed.FlightInterruption);
            completed.AddMetadata("frame_buffer_overflow", completed.FrameOverflow.ToString());
            completed.AddMetadata("input_buffer_overflow", completed.InputOverflow.ToString());
            completed.AddMetric("configured_duration_s", completed.Duration);
            completed.AddMetric("elapsed_s", completed.Elapsed);
            completed.AddMetric("average_fps", PerformanceStatistics.Fps(result.Frame.Mean));
            completed.AddMetric("minimum_fps", PerformanceStatistics.Fps(result.Frame.Maximum));
            completed.AddMetric("maximum_fps", PerformanceStatistics.Fps(result.Frame.Minimum));
            completed.AddMetric("one_percent_low_fps", result.Frame.OnePercentLowFps);
            completed.AddMetric("average_frame_ms", result.Frame.Mean);
            completed.AddMetric("p95_frame_ms", result.Frame.P95);
            completed.AddMetric("average_input_ms", result.Input.Mean);
            completed.AddMetric("median_input_ms", result.Input.P50);
            completed.AddMetric("minimum_input_ms", result.Input.Minimum);
            completed.AddMetric("p95_input_ms", result.Input.P95);
            completed.AddMetric("maximum_input_ms", result.Input.Maximum);
            completed.AddMetric("valid_input_events", result.Input.Count);
            completed.AddMetric("incomplete_input_events", result.IncompleteInputEvents);
            completed.AddMetric("input_within_target_pct", result.Input.WithinTarget);
            completed.AddMetric("input_within_hazard_target_pct", result.Input.WithinHazard);
            completed.AddMetric("minimum_unity_allocated_bytes", AvailableMemory(result.MemoryMinimum));
            completed.AddMetric("average_unity_allocated_bytes", result.MemoryMean);
            completed.AddMetric("maximum_unity_allocated_bytes", AvailableMemory(result.MemoryMaximum));
            completed.AddMetric("rendering_target_fps", completed.TargetFps);
            completed.AddMetric("rendering_required_seconds", completed.RequiredSeconds);
            completed.AddMetric("rendering_assessed_fps", result.AssessedFps);
            completed.AddMetadata("nfr_perf_01_environment_status", result.FrameAssessment.Status);
            completed.AddMetadata("nfr_perf_01_detail", result.FrameAssessment.Reason);
            completed.AddMetric("input_target_ms", completed.InputTargetMs);
            completed.AddMetric("hazard_target_ms", completed.HazardMs);
            completed.AddMetric("input_required_pct", completed.RequiredInputPercent);
            completed.AddMetric("input_required_events", completed.RequiredInputEvents);
            completed.AddMetric("input_assessed_events", result.AssessedInputCount);
            completed.AddMetric("input_assessed_pct", result.AssessedInputPercent);
            completed.AddMetadata("nfr_perf_02_configuration_status", result.InputAssessment.Status);
            completed.AddMetadata("nfr_perf_02_detail", result.InputAssessment.Reason);
        }

        public PerformanceOverlaySnapshot ReadOverlaySnapshot()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            var recording = run ?? completed;
            double target = recording?.InputTargetMs ?? settings.inputTargetMs;
            double hazard = recording?.HazardMs ?? settings.hazardInputTargetMs;
            PerformanceDistribution frames = summary?.Frame ?? liveFrames.Read(now - LiveWindowSeconds);
            PerformanceDistribution inputs = summary?.Input ?? liveInputs.Read(now - LiveWindowSeconds, target, hazard);
            double currentFrame = now - lastRenderAt <= LiveWindowSeconds ? frameMs : double.NaN;
            return new PerformanceOverlaySnapshot
            {
                CurrentFps = PerformanceStatistics.Fps(currentFrame), CurrentFrameMs = currentFrame,
                AverageFps = PerformanceStatistics.Fps(frames.Mean), MinimumFps = PerformanceStatistics.Fps(frames.Maximum),
                MaximumFps = PerformanceStatistics.Fps(frames.Minimum), OnePercentLowFps = frames.OnePercentLowFps,
                AverageFrameMs = frames.Mean, P95FrameMs = frames.P95,
                CpuFrameMs = frameTracker.CpuMilliseconds, GpuFrameMs = frameTracker.GpuMilliseconds,
                MemoryMiB = AvailableMemory(frameTracker.MemoryBytes) / BytesPerMiB,
                MemoryMinimumMiB = AvailableMemory(summary?.MemoryMinimum ?? -1) / BytesPerMiB,
                MemoryAverageMiB = (summary?.MemoryMean ?? double.NaN) / BytesPerMiB,
                MemoryMaximumMiB = AvailableMemory(summary?.MemoryMaximum ?? -1) / BytesPerMiB,
                LatestInputMs = now - lastInputAt <= LiveWindowSeconds ? inputMs : double.NaN,
                AverageInputMs = inputs.Mean, MinimumInputMs = inputs.Minimum, P95InputMs = inputs.P95,
                MaximumInputMs = inputs.Maximum, InputWithinTargetPercent = inputs.WithinTarget,
                InputWithinHazardPercent = inputs.WithinHazard, InputSamples = inputs.Count,
                InputAxisSamples = summary.HasValue ? completed.InputCount : inputs.Count,
                ElapsedSeconds = recording?.Elapsed ?? 0, DurationSeconds = duration,
                TargetFps = recording?.TargetFps ?? settings.targetRenderedFps, InputTargetMs = target, HazardTargetMs = hazard,
                HeadsetHz = hardware.HeadsetHz, ExecutionMode = completed?.Mode ?? PerformanceHardware.ModeLabel(hardware.Mode),
                Environment = completed?.Environment ?? environmentName, Hardware = completed?.Hardware ?? hardware.Label,
                Scenario = ScenarioLabel(scenario), CompletedScenario = completed == null ? null : ScenarioLabel(completed.Scenario),
                CompletedDurationSeconds = completed?.Duration ?? 0, IsRecording = run != null, HasSummary = summary.HasValue,
                FrameAssessment = summary?.FrameAssessment.Status, FrameAssessmentDetail = summary?.FrameAssessment.Reason,
                InputAssessment = summary?.InputAssessment.Status, InputAssessmentDetail = summary?.InputAssessment.Reason,
                ExportStatus = status
            };
        }

        static double AvailableMemory(long bytes) => bytes >= 0 ? bytes : double.NaN;

        static string ScenarioLabel(BenchmarkScenario value) => value switch
        {
            BenchmarkScenario.StationaryDrone => "Stationary drone",
            BenchmarkScenario.NormalFreeFlight => "Normal free flight",
            BenchmarkScenario.ObstacleCourseFlight => "Obstacle-course flight",
            _ => "Custom gameplay"
        };
    }
}
