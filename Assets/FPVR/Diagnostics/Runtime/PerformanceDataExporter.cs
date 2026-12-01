using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace FPVR.Diagnostics
{
    public readonly struct BenchmarkFrameRow
    {
        public readonly double ElapsedSeconds;
        public readonly double FrameTimeMs;
        public readonly double CpuFrameTimeMs;
        public readonly double GpuFrameTimeMs;
        public readonly long MemoryBytes;
        public readonly float DroneVelocityMps;

        public BenchmarkFrameRow(double elapsedSeconds, double frameTimeMs, double cpuFrameTimeMs,
            double gpuFrameTimeMs, long memoryBytes, float droneVelocityMps)
        {
            ElapsedSeconds = elapsedSeconds;
            FrameTimeMs = frameTimeMs;
            CpuFrameTimeMs = cpuFrameTimeMs;
            GpuFrameTimeMs = gpuFrameTimeMs;
            MemoryBytes = memoryBytes;
            DroneVelocityMps = droneVelocityMps;
        }
    }

    public readonly struct BenchmarkInputRow
    {
        public readonly double ElapsedSeconds;
        public readonly double ReceivedElapsedSeconds;
        public readonly long EventId;
        public readonly FlightInputAxis Axis;
        public readonly FlightInputSource Source;
        public readonly int EventAxisMask;
        public readonly double LatencyMs;
        public readonly float DroneVelocityMps;

        public BenchmarkInputRow(double elapsedSeconds, double receivedElapsedSeconds, long eventId,
            FlightInputAxis axis, FlightInputSource source, int eventAxisMask, double latencyMs, float droneVelocityMps)
        {
            ElapsedSeconds = elapsedSeconds;
            ReceivedElapsedSeconds = receivedElapsedSeconds;
            EventId = eventId;
            Axis = axis;
            Source = source;
            EventAxisMask = eventAxisMask;
            LatencyMs = latencyMs;
            DroneVelocityMps = droneVelocityMps;
        }
    }

    public static class PerformanceDataExporter
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly char[] CsvSpecialCharacters = { ',', '"', '\r', '\n' };

        /// <summary>Writes a finished benchmark off the game thread and returns its export directory.</summary>
        /// <remarks>The caller owns the arrays and metadata and keeps them unchanged until this task finishes.</remarks>
        public static Task<string> ExportAsync(string persistentDataPath, DateTimeOffset startedUtc, string scene,
            string executionMode, BenchmarkFrameRow[] frames, int frameCount, BenchmarkInputRow[] inputs, int inputCount,
            IReadOnlyList<KeyValuePair<string, string>> metadata)
        {
            if (string.IsNullOrWhiteSpace(persistentDataPath)) throw new ArgumentException("An application data path is required.", nameof(persistentDataPath));
            if (frames == null) throw new ArgumentNullException(nameof(frames));
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (metadata == null) throw new ArgumentNullException(nameof(metadata));
            if (frameCount < 0 || frameCount > frames.Length) throw new ArgumentOutOfRangeException(nameof(frameCount));
            if (inputCount < 0 || inputCount > inputs.Length) throw new ArgumentOutOfRangeException(nameof(inputCount));

            return Task.Run(() => WriteExport(persistentDataPath, startedUtc.ToUniversalTime(), scene, executionMode,
                frames, frameCount, inputs, inputCount, metadata));
        }

        static string WriteExport(string persistentDataPath, DateTimeOffset startedUtc, string scene, string executionMode,
            BenchmarkFrameRow[] frames, int frameCount, BenchmarkInputRow[] inputs, int inputCount,
            IReadOnlyList<KeyValuePair<string, string>> metadata)
        {
            string benchmarkRoot = Path.Combine(persistentDataPath, "FPVR-Benchmarks");
            string exportName = startedUtc.ToString("yyyyMMdd'T'HHmmssfff'Z'", Invariant) + "-" + Guid.NewGuid().ToString("N");
            string exportPath = Path.Combine(benchmarkRoot, exportName);
            string stagingPath = Path.Combine(benchmarkRoot, "." + exportName + ".tmp");
            Directory.CreateDirectory(stagingPath);
            try
            {
                WriteFrameRows(Path.Combine(stagingPath, "frames.csv"), startedUtc, scene, executionMode, frames, frameCount);
                WriteInputRows(Path.Combine(stagingPath, "inputs.csv"), startedUtc, scene, executionMode, inputs, inputCount);
                WriteSummary(Path.Combine(stagingPath, "summary.csv"), startedUtc, scene, executionMode, frameCount, inputCount, metadata);
                Directory.Move(stagingPath, exportPath);
                return exportPath;
            }
            catch
            {
                try { Directory.Delete(stagingPath, true); }
                catch (Exception cleanupError) when (cleanupError is IOException || cleanupError is UnauthorizedAccessException) { }
                throw;
            }
        }

        static void WriteFrameRows(string path, DateTimeOffset startedUtc, string scene, string executionMode,
            BenchmarkFrameRow[] frames, int count)
        {
            using var writer = OpenCsv(path);
            writer.WriteLine("timestamp_utc,benchmark_elapsed_s,application_fps,frame_time_ms,latest_reported_cpu_frame_ms," +
                "latest_reported_gpu_frame_ms,unity_allocated_memory_bytes,drone_velocity_mps,scene,execution_mode");
            for (int i = 0; i < count; i++)
            {
                BenchmarkFrameRow row = frames[i];
                WriteRow(writer, Timestamp(startedUtc, row.ElapsedSeconds), Number(row.ElapsedSeconds),
                    row.FrameTimeMs > 0 ? Number(1000 / row.FrameTimeMs) : null, Number(row.FrameTimeMs),
                    Number(row.CpuFrameTimeMs), Number(row.GpuFrameTimeMs),
                    row.MemoryBytes >= 0 ? row.MemoryBytes.ToString(Invariant) : null,
                    Number(row.DroneVelocityMps), scene, executionMode);
            }
        }

        static void WriteInputRows(string path, DateTimeOffset startedUtc, string scene, string executionMode,
            BenchmarkInputRow[] inputs, int count)
        {
            using var writer = OpenCsv(path);
            writer.WriteLine("timestamp_utc,benchmark_elapsed_s,input_received_timestamp_utc,input_received_elapsed_s," +
                "input_event_id,input_axis,input_source,input_event_axis_mask,input_response_ms,drone_velocity_mps,scene,execution_mode");
            for (int i = 0; i < count; i++)
            {
                BenchmarkInputRow row = inputs[i];
                WriteRow(writer, Timestamp(startedUtc, row.ElapsedSeconds), Number(row.ElapsedSeconds),
                    Timestamp(startedUtc, row.ReceivedElapsedSeconds), Number(row.ReceivedElapsedSeconds),
                    row.EventId.ToString(Invariant), row.Axis.ToString(), row.Source.ToString(),
                    row.EventAxisMask.ToString(Invariant), Number(row.LatencyMs),
                    Number(row.DroneVelocityMps), scene, executionMode);
            }
        }

        static void WriteSummary(string path, DateTimeOffset startedUtc, string scene, string executionMode,
            int frameCount, int inputCount, IReadOnlyList<KeyValuePair<string, string>> metadata)
        {
            using var writer = OpenCsv(path);
            writer.WriteLine("key,value");
            WriteRow(writer, "schema_version", "1");
            WriteRow(writer, "benchmark_start_utc", Timestamp(startedUtc, 0));
            WriteRow(writer, "scene", scene);
            WriteRow(writer, "execution_mode", executionMode);
            WriteRow(writer, "recorded_frame_rows", frameCount.ToString(Invariant));
            WriteRow(writer, "recorded_input_axis_rows", inputCount.ToString(Invariant));
            foreach (KeyValuePair<string, string> entry in metadata)
                WriteRow(writer, entry.Key, entry.Value);
        }

        static StreamWriter OpenCsv(string path) => new StreamWriter(path, false, Utf8, 65536) { NewLine = "\r\n" };

        static string Timestamp(DateTimeOffset startedUtc, double elapsedSeconds)
        {
            if (double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds)) return null;
            // Use ticks explicitly because AddSeconds rounds to milliseconds on some Unity runtimes.
            long elapsedTicks = checked((long)Math.Round(elapsedSeconds * TimeSpan.TicksPerSecond));
            return startedUtc.AddTicks(elapsedTicks).UtcDateTime.ToString("O", Invariant);
        }

        static string Number(double value) => double.IsNaN(value) || double.IsInfinity(value)
            ? null : value.ToString("R", Invariant);

        static string Number(float value) => float.IsNaN(value) || float.IsInfinity(value)
            ? null : value.ToString("R", Invariant);

        static void WriteRow(TextWriter writer, params string[] cells)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0) writer.Write(',');
                string cell = cells[i];
                if (cell == null) continue;
                if (cell.IndexOfAny(CsvSpecialCharacters) < 0)
                {
                    writer.Write(cell);
                    continue;
                }

                writer.Write('"');
                writer.Write(cell.Replace("\"", "\"\""));
                writer.Write('"');
            }
            writer.WriteLine();
        }
    }
}
