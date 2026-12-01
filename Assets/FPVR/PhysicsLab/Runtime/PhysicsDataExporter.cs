using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    public static class PhysicsDataExporter
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        /// <summary>Exports a completed experiment. Call from the Unity thread and keep the result immutable.</summary>
        public static Task<string> ExportAsync(string persistentDataPath, PhysicsExperimentResult result,
            PhysicsReferenceDrone reference = null)
        {
            if (string.IsNullOrWhiteSpace(persistentDataPath)) throw new ArgumentException("An application data path is required.", nameof(persistentDataPath));
            if (result == null) throw new ArgumentNullException(nameof(result));
            var metadata = SnapshotMetadata(reference);
            var exportedAt = DateTimeOffset.UtcNow;
            return Task.Run(() => WriteExport(persistentDataPath, result, exportedAt, metadata));
        }

        static List<KeyValuePair<string, string>> SnapshotMetadata(PhysicsReferenceDrone reference)
        {
            var metadata = new List<KeyValuePair<string, string>>();
            void Add(string key, string value) => metadata.Add(new KeyValuePair<string, string>(key, value));
            void Spec(string key, float value) => Add(key, value > 0 && !float.IsInfinity(value) ? value.ToString("R", Invariant) : "");

            Add("unity_version", Application.unityVersion);
            Add("application_version", Application.version);
            Add("execution_platform", Application.platform.ToString());
            Add("validation_scope", "Physics verification with simulation telemetry and mathematical or command references");
            Add("physical_drone_validation", "NOT EVALUATED");
            bool documented = reference && !string.IsNullOrWhiteSpace(reference.model) && !string.IsNullOrWhiteSpace(reference.source);
            Add("reference_profile_status", documented ? "Documented specifications supplied; no physical flight-log comparison" :
                "No sourced reference drone profile assigned");
            if (!documented) return metadata;

            Add("reference_drone_model", reference.model);
            Add("reference_drone_source", reference.source);
            Spec("reference_mass_kg", reference.massKg);
            Spec("reference_width_m", reference.dimensionsMetres.x);
            Spec("reference_height_m", reference.dimensionsMetres.y);
            Spec("reference_length_m", reference.dimensionsMetres.z);
            Add("reference_motors", reference.motorSpecifications);
            Spec("reference_propeller_diameter_m", reference.propellerDiameterPitchMetres.x);
            Spec("reference_propeller_pitch_m", reference.propellerDiameterPitchMetres.y);
            Spec("reference_maximum_thrust_n", reference.maximumThrustNewtons);
            Spec("reference_thrust_to_weight", reference.thrustToWeightRatio);
            Spec("reference_max_pitch_rate_deg_s", reference.maximumRatesDegreesPerSecond.x);
            Spec("reference_max_roll_rate_deg_s", reference.maximumRatesDegreesPerSecond.y);
            Spec("reference_max_yaw_rate_deg_s", reference.maximumRatesDegreesPerSecond.z);
            Add("reference_flight_controller", reference.flightControllerConfiguration);
            return metadata;
        }

        static string WriteExport(string persistentDataPath, PhysicsExperimentResult result, DateTimeOffset exportedAt,
            List<KeyValuePair<string, string>> metadata)
        {
            string root = Path.Combine(persistentDataPath, "FPVR-PhysicsLab");
            string name = exportedAt.ToString("yyyyMMdd'T'HHmmssfff'Z'", Invariant) + "-" + Guid.NewGuid().ToString("N");
            string published = Path.Combine(root, name);
            string staging = Path.Combine(root, "." + name + ".tmp");
            Directory.CreateDirectory(staging);
            try
            {
                WriteSummary(Path.Combine(staging, "summary.csv"), result, exportedAt, metadata);
                WriteTrials(Path.Combine(staging, "trials.csv"), result);
                WriteTelemetry(Path.Combine(staging, "telemetry.csv"), result);
                WriteCollisions(Path.Combine(staging, "collisions.csv"), result);
                WritePlots(Path.Combine(staging, "plots.csv"), result);
                Publish(staging, published);
                return published;
            }
            catch
            {
                try { Directory.Delete(staging, true); }
                catch (Exception cleanupError) when (cleanupError is IOException || cleanupError is UnauthorizedAccessException) { }
                throw;
            }
        }

        static void Publish(string staging, string published)
        {
            // A scanner can briefly hold a just-written file open on Windows. Retry the atomic move on the worker.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Move(staging, published);
                    return;
                }
                catch (IOException) when (attempt < 4 && Directory.Exists(staging) && !Directory.Exists(published))
                {
                    Thread.Sleep(25 << attempt);
                }
            }
        }

        static void WriteSummary(string path, PhysicsExperimentResult result, DateTimeOffset exportedAt,
            List<KeyValuePair<string, string>> metadata)
        {
            using var csv = new CsvWriter(path, "key,value");
            var settings = result.Settings;
            var drone = result.Configuration;
            csv.Entry("schema_version", "1");
            csv.Entry("exported_at_utc", exportedAt.UtcDateTime.ToString("O", Invariant));
            csv.Entry("experiment_id", result.Kind.ToString());
            csv.Entry("experiment_name", ExperimentName(result.Kind));
            csv.Entry("status", result.Status);
            csv.Entry("summary", result.Summary);
            csv.Entry("trial_count", result.Trials.Count);
            csv.Entry("requested_repetitions", settings.Trials);
            csv.Entry("initial_altitude_setting_m", settings.AltitudeMetres);
            csv.Entry("duration_setting_s", settings.DurationSeconds);
            csv.Entry("configured_gravity_m_s2", settings.Gravity);
            csv.Entry("configured_air_density_kg_m3", settings.AirDensity);
            csv.Entry("configured_tolerance", settings.Tolerance);
            csv.Entry("tolerances", "Provisional engineering checks; per-metric tolerances and units are in trials.csv.");
            csv.Entry("configured_low_input", settings.LowInput);
            csv.Entry("configured_high_input", settings.HighInput);
            csv.Entry("configured_low_speed_m_s", settings.LowSpeedMps);
            csv.Entry("configured_high_speed_m_s", settings.HighSpeedMps);
            csv.Entry("configured_wall_distance_m", settings.WallDistanceMetres);
            csv.Entry("flight_mode", "Acro, body rate control");
            csv.Entry("fixed_timestep_s", drone.StepSeconds);
            csv.Entry("mass_kg", drone.MassKg);
            csv.Entries("inertia_tensor_kg_m2", drone.InertiaTensor);
            csv.Entries("inertia_tensor_rotation", drone.InertiaTensorRotation);
            csv.Entry("max_thrust_per_motor_n", drone.MaxMotorThrust);
            csv.Entry("max_motor_speed_rpm", drone.MaxMotorRpm);
            csv.Entry("motor_time_constant_s", drone.MotorTimeConstant);
            csv.Entry("propeller_torque_ratio_m", drone.PropellerTorqueRatio);
            csv.Entry("rotor_axial_inertia_kg_m2", drone.RotorInertia);
            csv.Entry("motor_arm_length_m", drone.ArmLength);
            csv.Entry("rate_gain_per_s", drone.RateGain);
            csv.Entry("rate_integral_gain_per_s2", drone.RateIntegralGain);
            csv.Entry("rate_integral_limit_rad", drone.IntegralLimit);
            csv.Entry("stick_expo", drone.StickExpo);
            csv.Entries("max_body_rate_deg_s", drone.MaxRates);
            csv.Entries("drag_area_m2", drone.DragArea);
            csv.Entries("angular_drag_nm_per_rad_s_squared", drone.AngularDrag);
            csv.Entry("linear_damping", drone.LinearDamping);
            csv.Entry("angular_damping", drone.AngularDamping);
            csv.Entry("crash_speed_m_s", drone.CrashSpeed);
            csv.Entry("collision_detection_mode", drone.CollisionDetectionMode);
            csv.Entry("ground_y_m", drone.GroundHeight);
            csv.Entry("wall_face_z_m", drone.WallFaceZ);
            csv.Entry("axes", "Unity world +Y up; drone body +X pitch, +Y yaw, +Z roll; Euler columns explicitly ordered pitch, roll, yaw");
            csv.Entry("motor_order", "Front left, front right, back left, back right");
            csv.Entry("signed_telemetry_error", "Measured value minus its mathematical or command reference");
            csv.Entry("unavailable_values", "Blank cells represent unavailable quantities");
            foreach (var entry in metadata) csv.Entry(entry.Key, entry.Value);
        }

        static string ExperimentName(PhysicsExperimentKind kind) => kind switch
        {
            PhysicsExperimentKind.FreeFall => "Gravity and free fall",
            PhysicsExperimentKind.Thrust => "Thrust and vertical acceleration",
            PhysicsExperimentKind.Hover => "Open-loop hover",
            PhysicsExperimentKind.Rotation => "Pitch, roll and yaw response",
            PhysicsExperimentKind.Momentum => "Momentum and inertia",
            PhysicsExperimentKind.Collision => "Wall collision and recovery",
            _ => kind.ToString()
        };

        static void WriteTrials(string path, PhysicsExperimentResult result)
        {
            using var csv = new CsvWriter(path, "experiment_id,trial_number,repetition,condition,trial_status,trial_summary," +
                "sample_count,collision_count,initial_x_m,initial_y_m,initial_z_m,initial_vx_m_s,initial_vy_m_s,initial_vz_m_s," +
                "initial_rotation_x,initial_rotation_y,initial_rotation_z,initial_rotation_w,initial_ground_clearance_m,applied_air_density_kg_m3," +
                "metric,unit,actual,reference,absolute_error,percent_error,rmse,tolerance");
            string experiment = result.Kind.ToString();
            foreach (PhysicsExperimentTrial trial in result.Trials)
            {
                if (trial.Metrics.Count == 0)
                {
                    WriteTrial(csv, experiment, trial);
                    for (int column = 0; column < 8; column++) csv.Cell((string)null);
                    csv.EndRow();
                }
                foreach (PhysicsExperimentMetric metric in trial.Metrics)
                {
                    WriteTrial(csv, experiment, trial);
                    csv.Cell(metric.Name);
                    csv.Cell(metric.Unit);
                    csv.Cell(metric.Actual);
                    csv.Cell(metric.Reference);
                    csv.Cell(metric.AbsoluteError);
                    csv.Cell(metric.PercentError);
                    csv.Cell(metric.Rmse);
                    csv.Cell(metric.Tolerance);
                    csv.EndRow();
                }
            }
        }

        static void WriteTrial(CsvWriter csv, string experiment, PhysicsExperimentTrial trial)
        {
            csv.Cell(experiment);
            csv.Cell(trial.Number);
            csv.Cell(trial.Repetition);
            csv.Cell(trial.Condition);
            csv.Cell(trial.Status);
            csv.Cell(trial.Summary);
            csv.Cell(trial.Samples.Count);
            csv.Cell(trial.Collisions.Count);
            csv.Cells(trial.InitialPosition);
            csv.Cells(trial.InitialVelocity);
            csv.Cells(trial.InitialRotation);
            csv.Cell(trial.GroundClearanceMetres);
            csv.Cell(trial.AppliedAirDensity);
        }

        static void WriteTelemetry(string path, PhysicsExperimentResult result)
        {
            using var csv = new CsvWriter(path, "experiment_id,trial_number,sequence,trial_time_s,step_s," +
                "position_x_m,position_y_m,position_z_m,altitude_m,velocity_x_m_s,velocity_y_m_s,velocity_z_m_s," +
                "acceleration_x_m_s2,acceleration_y_m_s2,acceleration_z_m_s2,rotation_x,rotation_y,rotation_z,rotation_w," +
                "pitch_deg,roll_deg,yaw_deg,body_rate_x_rad_s,body_rate_y_rad_s,body_rate_z_rad_s," +
                "command_rate_x_rad_s,command_rate_y_rad_s,command_rate_z_rad_s,mass_kg,total_thrust_n," +
                "world_thrust_x_n,world_thrust_y_n,world_thrust_z_n,body_motor_torque_x_nm,body_motor_torque_y_nm,body_motor_torque_z_nm," +
                "body_torque_x_nm,body_torque_y_nm,body_torque_z_nm,gravity_m_s2,throttle,pitch_input,roll_input,yaw_input," +
                "motor_fl_n,motor_fr_n,motor_bl_n,motor_br_n,motor_fl_rpm,motor_fr_rpm,motor_bl_rpm,motor_br_rpm,armed,crashed," +
                "clearance_m,reference_clearance_m,clearance_error_m,reference_vertical_velocity_m_s,vertical_velocity_error_m_s," +
                "reference_vertical_acceleration_m_s2,vertical_acceleration_error_m_s2,orientation_deg,measured_body_rate_deg_s," +
                "reference_body_rate_deg_s,body_rate_error_deg_s");
            string experiment = result.Kind.ToString();
            float groundY = result.Configuration.GroundHeight;
            foreach (PhysicsExperimentTrial trial in result.Trials)
            foreach (PhysicsExperimentSample sample in trial.Samples)
            {
                var flight = sample.Flight;
                csv.Cell(experiment);
                csv.Cell(trial.Number);
                csv.Cell(flight.Sequence);
                csv.Cell(sample.TimeSeconds);
                csv.Cell(flight.StepSeconds);
                csv.Cells(flight.Position);
                csv.Cell(flight.Position.y - groundY);
                csv.Cells(flight.Velocity);
                csv.Cells(flight.Acceleration);
                csv.Cells(flight.Rotation);
                csv.Cells(flight.PitchRollYawDegrees);
                csv.Cells(flight.BodyAngularVelocityRadians);
                csv.Cells(flight.CommandBodyRateRadians);
                csv.Cell(flight.MassKg);
                csv.Cell(flight.ThrustNewtons);
                csv.Cells(flight.WorldThrust);
                csv.Cells(flight.BodyMotorTorque);
                csv.Cells(flight.BodyTorque);
                csv.Cell(flight.GravityMetresPerSecondSquared);
                csv.Cell(flight.Throttle);
                csv.Cell(flight.PitchInput);
                csv.Cell(flight.RollInput);
                csv.Cell(flight.YawInput);
                csv.Cells(flight.MotorForces);
                csv.Cells(flight.MotorSpeedsRpm);
                csv.Cell(flight.IsArmed);
                csv.Cell(flight.IsCrashed);

                double clearance = double.IsNaN(sample.ReferencePosition) ? double.NaN :
                    flight.Position.y - trial.InitialPosition.y + trial.GroundClearanceMetres;
                csv.Cell(clearance);
                csv.Cell(sample.ReferencePosition);
                csv.Cell(clearance - sample.ReferencePosition);
                csv.Cell(sample.ReferenceVelocity);
                csv.Cell(flight.Velocity.y - sample.ReferenceVelocity);
                csv.Cell(sample.ReferenceAcceleration);
                csv.Cell(flight.Acceleration.y - sample.ReferenceAcceleration);
                csv.Cell(sample.OrientationDegrees);
                csv.Cell(sample.MeasuredRateDegreesPerSecond);
                csv.Cell(sample.ReferenceRateDegreesPerSecond);
                csv.Cell(sample.MeasuredRateDegreesPerSecond - sample.ReferenceRateDegreesPerSecond);
                csv.EndRow();
            }
        }

        static void WriteCollisions(string path, PhysicsExperimentResult result)
        {
            using var csv = new CsvWriter(path, "experiment_id,trial_number,sequence,trial_time_s,collider,is_wall," +
                "relative_vx_m_s,relative_vy_m_s,relative_vz_m_s,contact_x_m,contact_y_m,contact_z_m," +
                "impulse_x_n_s,impulse_y_n_s,impulse_z_n_s,crashed,triggered_crash");
            string experiment = result.Kind.ToString();
            foreach (PhysicsExperimentTrial trial in result.Trials)
            foreach (PhysicsExperimentCollision collision in trial.Collisions)
            {
                csv.Cell(experiment);
                csv.Cell(trial.Number);
                csv.Cell(collision.Sequence);
                csv.Cell(collision.TimeSeconds);
                csv.Cell(collision.OtherName);
                csv.Cell(collision.IsWall);
                csv.Cells(collision.RelativeVelocity);
                csv.Cells(collision.ContactPoint);
                csv.Cells(collision.Impulse);
                csv.Cell(collision.Crashed);
                csv.Cell(collision.TriggeredCrash);
                csv.EndRow();
            }
        }

        static void WritePlots(string path, PhysicsExperimentResult result)
        {
            using var csv = new CsvWriter(path, "experiment_id,plot_id,title,x_axis,y_axis,metric_names,series_id,series,is_reference,point_index,x,y");
            string experiment = result.Kind.ToString();
            for (int plotIndex = 0; plotIndex < result.Plots.Count; plotIndex++)
            {
                PhysicsExperimentPlot plot = result.Plots[plotIndex];
                string metricNames = string.Join("|", plot.MetricNames);
                for (int seriesIndex = 0; seriesIndex < plot.Series.Count; seriesIndex++)
                {
                    PhysicsExperimentSeries series = plot.Series[seriesIndex];
                    for (int pointIndex = 0; pointIndex < series.Points.Count; pointIndex++)
                    {
                        Vector2 point = series.Points[pointIndex];
                        csv.Cell(experiment);
                        csv.Cell(plotIndex + 1);
                        csv.Cell(plot.Title);
                        csv.Cell(plot.Horizontal);
                        csv.Cell(plot.Vertical);
                        csv.Cell(metricNames);
                        csv.Cell(seriesIndex + 1);
                        csv.Cell(series.Label);
                        csv.Cell(series.IsReference);
                        csv.Cell(pointIndex + 1);
                        csv.Cell(point.x);
                        csv.Cell(point.y);
                        csv.EndRow();
                    }
                }
            }
        }

        sealed class CsvWriter : IDisposable
        {
            static readonly char[] SpecialCharacters = { ',', '"', '\r', '\n' };
            readonly StreamWriter writer;
            bool hasCell;

            public CsvWriter(string path, string header)
            {
                writer = new StreamWriter(path, false, new UTF8Encoding(false), 65536) { NewLine = "\r\n" };
                writer.WriteLine(header);
            }

            public void Entry(string key, string value) { Cell(key); Cell(value); EndRow(); }
            public void Entry(string key, double value) { Cell(key); Cell(value); EndRow(); }
            public void Entry(string key, float value) { Cell(key); Cell(value); EndRow(); }
            public void Entry(string key, int value) { Cell(key); Cell(value); EndRow(); }
            public void Entries(string key, Vector3 value)
            {
                Entry(key + "_x", value.x);
                Entry(key + "_y", value.y);
                Entry(key + "_z", value.z);
            }
            public void Entries(string key, Quaternion value)
            {
                Entry(key + "_x", value.x);
                Entry(key + "_y", value.y);
                Entry(key + "_z", value.z);
                Entry(key + "_w", value.w);
            }

            public void Cell(string value)
            {
                Separate();
                if (value == null) return;
                if (value.IndexOfAny(SpecialCharacters) < 0) writer.Write(value);
                else
                {
                    writer.Write('"');
                    writer.Write(value.Replace("\"", "\"\""));
                    writer.Write('"');
                }
            }

            public void Cell(double value) => Cell(double.IsNaN(value) || double.IsInfinity(value) ? null : value.ToString("R", Invariant));
            public void Cell(float value) => Cell(float.IsNaN(value) || float.IsInfinity(value) ? null : value.ToString("R", Invariant));
            public void Cell(long value) => Cell(value.ToString(Invariant));
            public void Cell(bool value) => Cell(value ? "true" : "false");

            public void Cells(Vector3 value) { Cell(value.x); Cell(value.y); Cell(value.z); }
            public void Cells(Vector4 value) { Cell(value.x); Cell(value.y); Cell(value.z); Cell(value.w); }
            public void Cells(Quaternion value) { Cell(value.x); Cell(value.y); Cell(value.z); Cell(value.w); }

            void Separate()
            {
                if (hasCell) writer.Write(',');
                hasCell = true;
            }

            public void EndRow() { writer.WriteLine(); hasCell = false; }
            public void Dispose() => writer.Dispose();
        }
    }
}
