# FPVR PhysicsLab

## Open and use the lab

In Unity 6000.6.4f1, choose **FPVR > Physics Lab > Play Lab Scene**. **Open Lab Scene** opens the scene for editing. The Play command temporarily selects PhysicsLab as the startup scene and restores the previous choice after Play Mode. For a dedicated player build, put `Assets/FPVR/PhysicsLab/Scenes/PhysicsLab.unity` first in a separate validation build profile. Load the lab on its own because it sets the fixed timestep for the scene.

The scene instantiates `Assets/FPVR/Prefabs/Drone.prefab`. The floor is at world Y = 0 m. Its grid lines are 2 m apart, with X and Z markers every 4 m and an altitude ruler marked every 2 m. The wall is centered at Z = 7 m. The observation camera starts active. Use **View** to switch between it and the existing `DroneView` FPV rig.

Use the experiment selector and parameter controls, then select **Start**. Each condition runs five repetitions by default. **Stop** preserves the partial capture as **NOT EVALUATED**. **Reset** returns the shared drone to its rest pose and clears the last result. Use the results arrows to browse the graphs, legend, and summary pages.

| Action | Keyboard | Gamepad | Quest |
| --- | --- | --- | --- |
| Toggle telemetry in a flight scene | F5 | View or Select | Right thumbstick click |
| Navigate the lab controls | Tab or Shift+Tab | D-pad up or down | Left thumbstick click |
| Adjust the selected control | `[` or `]` | D-pad left or right | Left or right trigger |
| Activate the selected control | Enter | A | Right A |

The lab controls also support desktop mouse clicks. Normal gameplay starts with telemetry hidden. The live overlay reports position-derived altitude, speed and vertical speed, acceleration, attitude, body rates, throttle, mass and per-motor force and RPM. Its motor diagram uses the same rotor ordering as the flight model.

## Flight model and measurement conventions

`DroneFlight` runs the acro body-rate controller used by the demo and tutorials. Mode 2 maps the left stick to throttle and yaw and the right stick to pitch and roll. Keyboard input is smoothed. The controller applies stick expo and converts the axes to target body rates. A PI rate loop requests angular acceleration, uses the Rigidbody inertia tensor to calculate torque, and allocates the request across a four-motor X layout. Pitch and roll have priority over yaw when motor headroom is limited. Neutral steering asks for zero body rate and can retain a tilted attitude.

The shared Rigidbody uses a 0.8 kg mass, a 0.55 × 0.16 × 0.55 m box collider, collider-derived inertia, interpolation, and continuous dynamic collision detection. `DroneFlight` disables built-in gravity and Rigidbody damping while active. It applies its configured world-down acceleration and body-axis quadratic linear and angular drag. Each rotor has a first-order speed response and produces thrust proportional to squared RPM. The model integrates mean squared RPM over each step and applies upward forces at the rotor positions. It also applies rotor reaction torque, gyroscopic coupling, and rotational drag. Armed contact above 3.5 m/s relative impact speed triggers the existing crash flag and motor cutoff.

The nominal motor parameters are 6 N per rotor, 24,000 RPM, and a 35 ms response time constant. Centered throttle targets the drone's weight and does not close a feedback loop on altitude. The lab default timestep is 1/90 s, matching the demo and tutorials. Edit **Fixed Step Seconds** on the Physics Lab scene object to vary it. The lab restores the previous timestep on exit. [Unity Rigidbody](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rigidbody.html) · [Unity force application and solver timing](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rigidbody.AddForce.html)

Telemetry samples the solved Rigidbody before the next flight step queues its forces. Simulation time begins at each trial's initial pose and advances by the fixed timestep. Acceleration is the change in solved velocity divided by that step, so an impact can produce a large finite-difference value. Applied thrust, command, mass and torque describe the step that produced the sampled state. Contacts use Unity's collision time, first contact point, relative-velocity vector and impulse. No contact point is recorded when Unity supplies none.

| Quantity | Convention |
| --- | --- |
| Position, velocity and acceleration | World X right, Y up, Z forward. Units m, m/s and m/s². Altitude in the lab is position Y. Fall and hover use collider-bottom clearance over the ground reference. |
| Attitude and rates | Attitude is pitch, roll, yaw in degrees for the readout, derived from the solved quaternion. Body-rate vectors use local X pitch, Y yaw, Z roll in rad/s. Positive roll input requests a negative local Z rate. The rotation test uses signed body-axis rates and relative quaternion twist in degrees. |
| Forces, torque and inputs | Thrust in N, model torques in body-local N·m, mass in kg, gravity in m/s². Effective flight inputs use −1 to +1. Rotor order is front left, front right, rear left, rear right. Angular velocity in the overlay is converted to deg/s. |

The model approximates a rigid frame and identical motors. It has no calibrated motor or propeller data, battery sag, wind field, ground effect, or modeled propeller wash. The prefab dimensions describe the collision box. The rendered model is a visual asset. The lab's trim initializer sets rotor speed using the existing force curve and leaves all forces and motion to the flight controller and PhysX.

## Run the six experiments

Use the defaults for the PoC first. The panel exposes repetitions, clearance, duration, gravity, air density, the selected experiment's tolerance, and applicable input or collision settings. The tolerances below are provisional. Each trial resets the pose and controller state. Completion and stop restore temporary gravity, drag and contact overrides.

| Experiment | Procedure and evaluation |
| --- | --- |
| **A. Gravity and free fall** | Drop with zero initial velocity and motors off. Translational drag and damping are disabled. The drone-ground contact pair is ignored during this trial so the collider-bottom crossing of Y = 0 can be interpolated without a contact impulse. Compare clearance with `h₀ − ½gt²`, vertical speed with `−gt`, and fall time with `√(2h₀/g)`. Default clearance 10 m and absolute fall-time tolerance 0.03 s. |
| **B. Thrust and acceleration** | Run five throttle levels between −0.70 and +0.70 from a level, zero-velocity pose. Start the motors at the chosen collective equilibrium and disable translational drag and damping. Compare the step's vertical acceleration with `(Tᵧ − mg) / m` using the applied world-up thrust. Estimate hover thrust from the measured acceleration zero crossing. Default maximum acceleration residual 0.08 m/s². |
| **C. Open-loop hover** | Run trimmed and cold-rotor starts at neutral throttle from the same level pose, at rest. Compare altitude and vertical velocity with constant clearance and zero vertical speed. Record max and mean altitude deviation, max orientation deviation, and thrust. Default duration 2.5 s and peak altitude tolerance 0.20 m. |
| **D. Pitch, roll and yaw** | Step each axis separately, at both signs of 0.25 and 0.65 input. Compare actual rates with the commanded acro rates. Record relative orientation, 10–90% rise time, overshoot, 5% settling when observed, and error over the last 20% of the trial. Default terminal rate tolerance 14 deg/s. |
| **E. Momentum and inertia** | Apply a pitch-rate pulse from level hover, then return steering to neutral. Plot horizontal speed and displacement, and measure the one-step speed change, peak increase and minimum speed change rate. Default one-step speed-change tolerance 0.50 m/s, with motion required after release. Neutral requests zero rate, so remaining tilt can keep producing forward thrust. |
| **F. Wall collision** | Seed forward velocity at 2.5 and 7.0 m/s from a known distance and hold a neutral flight command. Record wall contact, actual impact speed, penetration, response, crash flag and recovery via `ResetDrone`. The default penetration tolerance is 0.05 m. The crash check uses actual impact speed. |

## Export and create charts

Select **Export** after a completed or stopped run. The worker publishes an entire folder at `Application.persistentDataPath/FPVR-PhysicsLab/<UTC stamp>-<ID>`. The panel shows the folder name and Unity's log shows its full path.

| File | Contents |
| --- | --- |
| `summary.csv` | Experiment and verdict, requested and applied conditions, physics configuration, timestep, tolerances, repeatability summary, optional reference profile metadata. |
| `trials.csv` | Condition and repetition, initial state, measured and reference metric values, absolute and percentage error, RMSE, threshold and verdict. Percentage error is blank for zero or absent reference values. |
| `telemetry.csv` | Fixed-step simulation samples, effective controls, force and pose quantities, rotor outputs and applicable theoretical values and residuals. |
| `collisions.csv` | Contact object, time, relative velocity, point, impulse, wall flag and crash flags. |
| `plots.csv` | The measured and theoretical series from the in-game graphs, with unit-bearing axes. |

From the repository root, use Python 3.10+ and Matplotlib to generate labelled 300 DPI PNG charts and `analysis_metrics.csv`. The metrics file recomputes per-condition means, standard deviations and errors from the actual trial rows. Plot curves use the first recorded repetition of each condition. The summary statistics use all repetitions.

```powershell
python -m pip install matplotlib
python Tools/PhysicsLab/plot_experiment.py "<completed export folder>" --out "<charts folder>"
```

## Physical reference and future improvements

The sibling FPVR documentation identifies selection of the physical reference drone as an open decision. See `docs/SRS/SRS.tex`, `docs/Design/SoftDetailedDes/MIS.tex`, and `docs/VnVPlan/VnVPlan.tex`. Neither checkout contained attributable flight logs for a reference aircraft. Unity marks physical-drone validation **NOT EVALUATED**. The lab verifies specified physics relationships and repeatability in simulation.

Once a reference drone is selected, create an asset via **Assets > Create > FPVR > Physics Lab > Reference Drone**, add sourced specs, and assign it on the Physics Lab scene object. The export records profile provenance. Future physical-log comparison should match axes, stick curve and rate mode, units, start state, and sample timing before evaluating residuals. Bench-test actual thrust versus RPM, motor lag and mass/inertia first. Use measured flight logs to test drag and controller response, then add wind, ground effect, battery behavior or a separate assisted altitude mode where supported by the training requirements.

## Measured PoC results

Unity 6000.6.4f1 on Windows completed 115 trials at a 1/90 s physics step, with a 0.8 kg drone and 9.81 m/s² gravity. The default conditions repeated to the reported precision. These results use the provisional tolerances in the experiment table.

| Experiment | Trial verdicts | Observed result |
| --- | --- | --- |
| Gravity and free fall | 5 pass | 10 m in 1.42230 s versus 1.42784 s theoretical. Absolute error 0.00555 s (0.388%). Clearance RMSE 0.04537 m and vertical-speed RMSE 8.15 × 10⁻⁶ m/s. |
| Thrust and acceleration | 25 pass | Measured upward thrust 2.354 to 19.154 N and initial acceleration −6.867 to +14.133 m/s². Estimated equilibrium thrust 7.848 N, matching the configured weight to the reported precision. |
| Open-loop hover | 5 pass, 5 fail | Trimmed start had 0 m recorded altitude deviation. All cold starts lost 1.249 m within 2.5 s, exceeding the 0.20 m tolerance. Orientation deviation remained 0° in both conditions. |
| Pitch, roll and yaw | 60 pass | Across three axes, two signs and two magnitudes, the largest final-window mean rate error was 1.763 deg/s. A high-yaw case had 35.448 deg/s transient RMSE, which the terminal-rate verdict does not cover. |
| Momentum and inertia | 5 pass | Speed changed from 1.013 to 1.055 m/s across the release step and the drone displaced 4.463 m horizontally. Retained tilt continued to produce horizontal acceleration with neutral steering. |
| Wall collision | 10 pass | Measured impact speeds were 2.416 and 6.761 m/s. Only the faster contact triggered the crash flag. Peak wall penetration rounded to 0.000 and 0.021 m respectively. All trials detected contact and reset successfully. |

The drop crossed the reference about half a fixed step early despite tracking the theoretical velocity closely, consistent with a fixed-step integration position error. Cold-start altitude loss exposes the limits of neutral throttle as a hover command. Thrust is below weight while motors spin up, and the model has no altitude feedback to recover the lost height. The rate loop meets the default terminal criterion while its transient response still warrants physical calibration. These results cover the specified flat-floor and stationary-wall cases.

## Tests and demonstration

Use **FPVR > Physics Lab > Run All Experiment Checks** to run the saved scene, default 115 trials, fixed-step telemetry checks, free-fall repeatability, stop/reset and restoration, wall checks and automated exports. Unity writes the test exports under `Logs/PhysicsLabVerification`. The batch entry point is `FPVR.PhysicsLab.EditorTools.PhysicsLabPlayChecks.Run`. Omit `-quit` for that check. Use `FPVR.PhysicsLab.EditorTools.PhysicsExperimentModelChecks.Run` with `-quit` for the mathematical checks.

The all-experiment Play Mode check, mathematical checks, input-correlation checks, and the performance diagnostics, tutorial, and obstacle-course regressions passed. The desktop graphics pass exercised both cameras, the hidden-by-default overlay in the lab and demo, keyboard and virtual gamepad controls, gravity results, plot navigation, export, and reset. The batch suite accelerated wall time while keeping the 1/90 s solver step. The cold-start hover failure is an experimental result, and the automation retains it in the exported runs.

A repeat run encountered a Windows file-access error while moving a completed export into place. After adding bounded retries on the export worker, three complete runs published all six experiment folders. The chart script generated 18 PNGs and a per-condition statistics file for each experiment from actual exports. PCVR, Quest standalone, and physical-drone experiments were unavailable.

For the PoC, open the lab, show the altitude ruler and F5 motor telemetry, and run the five free-fall drops. Compare the measured and theoretical curves and the crossing times. Run hover and use its trimmed and cold results to show how the lab detects drift. Run the low- and high-speed collision trials or open a saved result. Export one run and show the CSV and generated figure.

## Implementation files

| Files | Responsibility |
| --- | --- |
| `Assets/FPVR/Scripts/DroneFlight.cs`, `Runtime/FlightTelemetryRecorder.cs` | Shared controller instrumentation, scoped lab commands, fixed-step and contact telemetry. |
| `Runtime/PhysicsLabSession.cs`, `Runtime/PhysicsLabRoom.cs`, `Scenes/PhysicsLab.unity` | Standalone lab scene, shared prefab, geometry, cameras, and gameplay overlay attachment. |
| `Runtime/PhysicsExperimentRunner.cs`, `Runtime/PhysicsExperimentModels.cs`, `Runtime/PhysicsExperimentAnalysis.cs` | Trial lifecycle, typed samples, theory, verdicts, statistics, and plot series. |
| `Runtime/PhysicsLabPanel.cs`, `Runtime/PhysicsLabUi.cs`, `Runtime/PhysicsResultChart.cs`, `Runtime/PhysicsTelemetryOverlay.cs` | Experiment controls, charts and normal-flight telemetry. |
| `Runtime/PhysicsDataExporter.cs`, `Runtime/PhysicsReferenceDrone.cs`, `Tools/PhysicsLab/plot_experiment.py` | Export, optional reference specifications and publication figures. |
| `Editor/PhysicsLabEditor.cs`, `Editor/PhysicsExperimentModelChecks.cs`, `Editor/PhysicsLabPlayChecks.cs` | Editor menus and automated verification. |
| `README.md`, `PHYSICS_LAB.md` | Usage, methodology and evidence. |

Runtime, Editor and Scenes paths in the table are under `Assets/FPVR/PhysicsLab`. Unity metadata accompanies the new assets.
