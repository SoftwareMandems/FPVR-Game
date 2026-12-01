# FPVR performance diagnostics

## Overlay and benchmark controls

Enter a flight scene. The monitor attaches to the existing pilot rig at runtime, and the overlay starts hidden. The desktop overlay sits in the upper-right corner. In VR the stereo panel sits above and to the right of the center of view.

| Action | Keyboard | Quest | Gamepad |
| --- | --- | --- | --- |
| Toggle overlay | F8 | Left Y | Press right stick |
| Cycle selected benchmark control while visible | | Left grip | Left shoulder |
| Activate selected benchmark control while visible | | Right grip | Right shoulder |
| Cycle benchmark scenario | F7 | Select **Scenario** and activate | Select **Scenario** and activate |
| Cycle benchmark duration | F6 | Select **Duration** and activate | Select **Duration** and activate |
| Start or stop recording | F9 | Select **Start/Stop** and activate | Select **Start/Stop** and activate |
| Reset benchmark | F10 | Select **Reset** and activate | Select **Reset** and activate |
| Export completed recording | F11 | Select **Export** and activate | Select **Export** and activate |

Keyboard benchmark controls also work while the overlay is hidden. The benchmark records with the overlay in either state. Its summary freezes on completion, and the current readings and rolling plots stay live. Keep the overlay state consistent between comparable trials and record it in your test notes.

## Run a benchmark

1. Load the intended scene and enter active flight. The scenario setting labels how you plan to use the existing scene. Choose **Stationary Drone** for a baseline, **Normal Free Flight** for continuous normal piloting, **Obstacle Course Flight** for a timed course workload, or **Custom Session** for a repeatable activity of your choice.
2. Select a duration. The default is 120 seconds of normal free flight. For a requirement run, take off and establish flight before starting the recording. Let it reach the selected duration or stop it manually to preserve the captured data. Reset clears the current benchmark and its on-screen summary.
3. Read the session summary and the individual requirement statuses with their reasons. Export completed runs before starting another one. Retain the capture files and record the build or commit, environment, headset, operating system, controller, and whether the overlay was visible.

For editor runs, use **FPVR > Tutorials > Play Tutorial Scene** or **FPVR > Courses > Play Obstacle Courses**. For deployed benchmarks, add the desired flight scenes to a validation build profile and put the scene you want to launch first. Place `FPVR_Tutorials` first to run the Meadow, Practice Hangar, and reference input tests from one build. The stock profile launches the main menu and demo. The existing course and menu configuration is documented in [TUTORIALS.md](TUTORIALS.md).

## Evaluate the requirements

| Criterion | Evidence to collect |
| --- | --- |
| **NFR-PERF-01** | On a standalone target headset build, record **Normal Free Flight** continuously for at least 120 seconds in each required environment. The defaults are Quest 3S, Meadow, and Practice Hangar. Run Meadow in the tutorial's **Free flight** activity. Enter the Practice Hangar activity or course and fly normally for the full window before finishing. Collect one capture per environment. Each capture must average at least 72 application frames per second over its required window. |
| **NFR-PERF-02** | Open the reference activity, **FPVR_Tutorials / Free flight**, and record representative throttle, pitch, roll, and yaw changes during flight. Collect the first 100 complete flight-control events for the applicable configuration. At least 95 must reach their first corresponding simulation update in 100 ms or less. The reference configurations are Quest 3S standalone with motion controls and Windows 11 PCVR with Quest 3S and a gamepad. Report each configuration separately. |
| **Hazard target** | Retain the separate percentage of complete input events at or below 50 ms as a stricter design measurement. The SRS decision still uses its 100 ms threshold. |

A run can show **PASS**, **FAIL**, or **INSUFFICIENT DATA**. The frame-rate decision uses only frames completed within the required window and applies to the recorded environment. The input decision uses the reference activity and the specified controller configuration. Collect the required runs for both environments and both configurations before drawing a project-wide conclusion.

For a qualifying capture, stay armed and more than 0.15 m above the launch elevation throughout the run. This is the monitor's airborne check for the existing flat-floor test environments. A pause, crash, reset, environment change, or loss of focus or XR mode disqualifies an interrupted run. A session with too little data or an exceeded capture buffer still produces a summary with the relevant insufficient-data reason.

## Measurement definitions

| Metric | Definition |
| --- | --- |
| Application FPS and frame time | Monotonic elapsed time between URP pilot-camera completions gives frame time in milliseconds. Multipass or duplicate callbacks count once per Unity frame. Current FPS is `1000 / frame time`. Average FPS is `1000 / mean frame time`. Minimum and maximum FPS use the slowest and fastest intervals respectively. The 1% low is `1000 / mean frame time of the slowest ceil(0.01 × frame count) frames`. |
| Requirement FPS | Frames delivered within the required continuous interval divided by the configured interval in seconds. Compare with the configured required FPS for the current environment. |
| CPU/GPU frame time | The latest timing Unity's Frame Timing Manager reports, where supported. These results can arrive several frames later. CSV timing columns label the latest reported reading. |
| Headset refresh | The XR display subsystem's reported refresh rate, where exposed, in Hz. The application FPS measurement has its own row. |
| Memory | Unity-tracked allocated bytes from the Profiler, sampled approximately once per second. The display uses MiB. The summary reports the minimum, maximum, and mean of available readings attached to captured frames. |
| Software input to physics | A monotonic `Stopwatch` measures from the Input System receiving a state event to the end of the first drone `FixedUpdate` that consumes the corresponding effective control change and updates motor state and forces. The event-to-axis correlation respects the existing controls, deadzone and source priority. The measurement ends before the ensuing physics solver and rendered presentation. Controller transport, headset tracking and display scanout are outside this interval. |
| Input statistics and sample count | Live readings use correlated axis samples. Benchmark event statistics group axes by event ID and count each complete event once, using the slowest required axis. Events whose input was superseded or only partially applied are excluded from the valid event cohort. The requirement uses the first configured number of complete events from the reference controller source. Threshold comparisons include equality. |
| Percentiles and elapsed time | P95 uses the sample at ascending rank `ceil(0.95 × sample count)`. Elapsed time uses the same monotonic session clock. |
| Rolling plots | Each plot keeps about 30 seconds in fixed 100 ms time bins. The FPS plot shows frame count divided by summed frame time for each bin. The frame-time and input plots show the highest measured value in the bin. Empty bins indicate missing measurements. |

Live aggregates cover up to 30 seconds of data. Completed runs use the full capture for summary statistics and keep the current readings and plots live. The FPS line and frame-time budget derive from the configured target. Unsupported measurements display `N/A` in the overlay and use blank cells in the CSV. [Unity Frame Timing Manager](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/FrameTimingManager.html) · [Unity XR refresh-rate API](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/XR.XRDisplaySubsystem.TryGetDisplayRefreshRate.html)

## Export and retrieve results

Stop the benchmark or wait for completion, then press **F11** or select **Export**. Export writes in the background and reports completion in the overlay. Unity's log records the full path. Each run is published under `Application.persistentDataPath/FPVR-Benchmarks/<UTC start>-<run ID>/`.

| File | Contents |
| --- | --- |
| `frames.csv` | UTC and elapsed time, application FPS, interval, available CPU/GPU timing, Unity allocated bytes, speed in m/s, scene and execution mode. |
| `inputs.csv` | Receipt and consumption times, event ID, control axis, input source, expected axis mask, software response in ms, speed in m/s, scene and execution mode. Axis mask bits are Throttle `1`, Pitch `2`, Roll `4`, and Yaw `8`. Rows with the same event ID can be grouped to check that all expected axes were observed. |
| `summary.csv` | Settings and hardware metadata, session statistics, sample counts, separate threshold percentages, and requirement statuses with their reasons. |

UTC timestamps use a wall-clock anchor at benchmark start and offsets from the monotonic clock. Each CSV uses UTF-8 and decimal points regardless of locale. Files appear together when the completed export directory is published. In Windows, open the path from the Unity log. On Quest, retrieve the application directory through your connected development device tooling. `adb pull "<logged export directory>"` copies the entire run to the current workstation directory when Android Debug Bridge can access the logged path.

## Configure and verify

Edit `Assets/FPVR/Diagnostics/Resources/PerformanceSettings.asset` to set the keyboard, Quest and gamepad toggle bindings, the default duration and scenario, duration presets, required flight window and FPS, headset model, environments, reference activity, and both latency thresholds. The defaults implement the criteria above. No scene objects or Inspector references are required for the monitor itself. CPU and GPU timing availability depends on Unity's Frame Timing Stats player settings, graphics API and target hardware.

Run these Unity editor checks from **FPVR > Diagnostics**. For batch execution, prepend `FPVR.Diagnostics.EditorTools.` to the listed method name.

| Menu item | Batch method | Coverage |
| --- | --- | --- |
| Run Performance Model Checks | `PerformanceModelChecks.Run` | Frame and percentile math, rolling buffers, requirement guards, and event aggregation |
| Run Input Correlation Checks | `InputLatencyChecks.Run` | Correlation of Input System flight events to simulation updates |
| Run CSV Export Checks | `PerformanceExportChecks.Run` | File layout, UTC timestamps, unavailable data, quoted and international text, and cleanup after a failed write |
| Run Desktop Play Mode Check | `PerformancePlayChecks.Run` | Main menu to Demo, overlay toggling during flight, frame and input capture, start/stop/reset, automatic completion, and export |

For the batch Play Mode check, enable graphics and omit `-quit` so the check can exit the editor after Play Mode. The check leaves an example capture under `Application.persistentDataPath/FPVR-Benchmarks`.

In each available execution mode, start a flight, toggle the overlay both ways without stopping the flight, exercise all four axes, and run a short benchmark and export. Confirm the headset panel is legible, the toggle and benchmark controls are accessible, and the CSV shows the expected mode and source. Run the full requirement procedures on the named reference hardware and retain the actual outcomes for the Verification and Validation Report.

## Verification results and limits

- Unity 6000.6.4f1 model, input correlation, and CSV export checks passed. The input check exercised all four axes with queued input events, including events superseded before physics and steering deferred while collective thrust was cut.
- Desktop Play Mode passed from the main menu into the demo. It verified the hidden default, keyboard toggling during flight, rendered frames and input samples, manual and timed completion, reset, and a three-file export. Both requirement decisions were **INSUFFICIENT DATA** in the short desktop run.
- Visual review at 1280 × 720 covered live and completed panels, plot labels and thresholds, and clearance around the central view. Queued gamepad input also exercised right-stick toggling and the shoulder-button commands. Existing tutorial and obstacle-course Play Mode checks passed.
- An isolated Windows x64 Mono build completed with zero errors and one XR Interaction Toolkit sample-cache warning. The player stayed running during a headless startup check. The configured Windows IL2CPP build was blocked because the local Unity installation lacks that module.
- PCVR and Quest standalone hardware tests were unavailable. Headset positioning, physical controller mappings, timing availability, and the two SRS thresholds still require the reference-device runs above.
- XR input polled through the legacy API needs a matching timestamped Input System event to produce a latency sample. If the XR runtime reports a generic headset name and the configured target model cannot be identified, the corresponding hardware-gated decision stays **INSUFFICIENT DATA**. The application frame loop and software response interval can be verified independently of headset refresh and display latency.

## Short PoC demonstration

1. Load **Free flight**, toggle the overlay and point out application FPS, frame time and separate headset Hz.
2. Select a short duration for the live demo, take off, and start a **Normal Free Flight** benchmark. Make a few throttle, pitch, roll, and yaw changes while flying around the scene. Show the graphs and software input-to-physics readout.
3. Stop or allow the timer to finish. Show the frozen summary, the separate 100 ms and 50 ms targets, and why any requirement reads **INSUFFICIENT DATA**.
4. Export and open `summary.csv` along with one raw data file. For a short presentation, use separately collected full-length headset runs to show any actual requirement outcomes.

## Implementation files

| Files | Purpose |
| --- | --- |
| `Assets/FPVR/Scripts/DroneFlight.cs` | Instrument the existing command dispatch and motor update. |
| `Assets/FPVR/Diagnostics/Runtime/InputLatencyTracker.cs` | Clock and correlate Input System events with their first corresponding simulation updates. |
| `Assets/FPVR/Diagnostics/Runtime/PerformanceMonitor.cs`, `FrameTimeTracker.cs`, `PerformanceHardware.cs` | Attach to pilot scenes, sample rendered frames and hardware, and coordinate recording. |
| `Assets/FPVR/Diagnostics/Runtime/PerformanceOverlay.cs`, `RollingPerformanceGraph.cs` | Build the desktop and headset panels and their rolling charts. |
| `Assets/FPVR/Diagnostics/Runtime/BenchmarkRun.cs`, `PerformanceStatistics.cs` | Compute distributions and evaluate per-run eligibility and thresholds. |
| `Assets/FPVR/Diagnostics/Runtime/PerformanceDataExporter.cs` | Export a finished capture on a worker thread. |
| `Assets/FPVR/Diagnostics/Runtime/PerformanceSettings.cs`, `Assets/FPVR/Diagnostics/Resources/PerformanceSettings.asset` | Store the editable controls, thresholds, and benchmark defaults. |
| `Assets/FPVR/Diagnostics/Editor/PerformanceModelChecks.cs`, `InputLatencyChecks.cs`, `PerformanceExportChecks.cs`, `PerformancePlayChecks.cs` | Run model, input correlation, export, and desktop scene checks. |
| `ProjectSettings/ProjectSettings.asset` | Enable Unity Frame Timing Stats. |
| `README.md`, `PERFORMANCE.md` | Link and document the feature. |

Unity `.meta` files accompany the new assets, scripts, and folders.
