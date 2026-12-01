using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace FPVR.Diagnostics.EditorTools
{
    public static class PerformanceExportChecks
    {
        [MenuItem("FPVR/Diagnostics/Run CSV Export Checks")]
        public static void Run()
        {
            string dataPath = Path.Combine(Path.GetTempPath(), "FPVR-Export-Check-" + Guid.NewGuid().ToString("N"));
            CultureInfo previousCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                CheckCsv(dataPath);
                CheckPartialFailure(dataPath);
                Debug.Log("FPVR CSV export checks passed (timestamps, event correlation, quoting, unavailable fields, culture, concurrent exports, partial-write cleanup).");
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
                if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
            }
        }

        static void CheckCsv(string dataPath)
        {
            var start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.FromHours(-4));
            const string scene = "Flight, \"Courtyard\"";
            const string mode = "Editor Desktop";
            var frames = new[]
            {
                new BenchmarkFrameRow(.125, 12.5, double.NaN, double.PositiveInfinity, 2048, 3.5f),
                new BenchmarkFrameRow(.25, 12.5, 11.5, 9.5, -1, float.NaN),
                new BenchmarkFrameRow(.5, 12.5, 11.5, 9.5, 2048, 3.5f)
            };
            var inputs = new[]
            {
                new BenchmarkInputRow(.125, .0625, 7, FlightInputAxis.Throttle, FlightInputSource.XR, 9, 62.5, 2.5f),
                new BenchmarkInputRow(.125, .0625, 7, FlightInputAxis.Yaw, FlightInputSource.XR, 9, 62.5, float.NaN)
            };
            var metadata = new[] { new KeyValuePair<string, string>("device", "Modèle, \"Test\"\r\nStandalone") };
            Task<string> first = PerformanceDataExporter.ExportAsync(dataPath, start, scene, mode, frames, 2, inputs, 2, metadata);
            Task<string> second = PerformanceDataExporter.ExportAsync(dataPath, start, scene, mode, frames, 2, inputs, 2, metadata);
            string[] outputs = Task.WhenAll(first, second).GetAwaiter().GetResult();
            Require(outputs[0] != outputs[1], "Concurrent exports must publish distinct directories.");
            foreach (string directory in outputs)
            {
                string[] frameLines = File.ReadAllLines(Path.Combine(directory, "frames.csv"));
                Require(frameLines.Length == 3 && frameLines[0].Contains("application_fps,frame_time_ms"), "Unexpected frame count or header.");
                Require(frameLines[1] == "2026-07-01T13:00:00.1250000Z,0.125,80,12.5,,,2048,3.5,\"Flight, \"\"Courtyard\"\"\",Editor Desktop",
                    "Frame CSV failed to write UTC, derived FPS, invariant numbers, blanks, or quoted scene correctly.");
                Require(frameLines[2].Contains(",80,12.5,11.5,9.5,,,"), "Supported timings and unavailable memory/speed were lost.");

                string[] inputLines = File.ReadAllLines(Path.Combine(directory, "inputs.csv"));
                Require(inputLines.Length == 3 && inputLines[0].Contains("input_received_timestamp_utc"), "Unexpected input count or header.");
                Require(inputLines[1].Contains(",2026-07-01T13:00:00.0625000Z,0.0625,7,Throttle,XR,9,62.5,2.5,"),
                    "Input CSV lost receipt time, event ID, axis, source, mask, latency, or speed.");
                Require(inputLines[2].Contains(",7,Yaw,XR,9,62.5,,"), "Multiple axes on the same event must preserve their shared ID.");

                string summary = File.ReadAllText(Path.Combine(directory, "summary.csv"));
                Require(summary.Contains("recorded_frame_rows,2\r\nrecorded_input_axis_rows,2\r\n"), "Summary row counts were lost.");
                Require(summary.Contains("device,\"Modèle, \"\"Test\"\"\r\nStandalone\"\r\n"), "Multiline Unicode metadata did not round trip.");
            }
        }

        static void CheckPartialFailure(string dataPath)
        {
            var frames = new[] { new BenchmarkFrameRow(2, 12.5, 11.5, 9.5, 2048, 3.5f) };
            string benchmarkRoot = Path.Combine(dataPath, "FPVR-Benchmarks");
            int before = Directory.GetFileSystemEntries(benchmarkRoot).Length;
            try
            {
                PerformanceDataExporter.ExportAsync(dataPath, DateTimeOffset.MaxValue, "Scene", "Editor", frames, 1,
                    Array.Empty<BenchmarkInputRow>(), 0, Array.Empty<KeyValuePair<string, string>>()).GetAwaiter().GetResult();
            }
            catch (ArgumentOutOfRangeException)
            {
                Require(Directory.GetFileSystemEntries(benchmarkRoot).Length == before, "A failed export left a partial directory behind.");
                return;
            }
            throw new InvalidOperationException("Expected out-of-range row timestamp to fail the export.");
        }

        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException("FPVR CSV export check failed: " + message);
        }
    }
}
