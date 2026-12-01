using UnityEngine;
using UnityEngine.Profiling;

namespace FPVR.Diagnostics
{
    sealed class FrameTimeTracker
    {
        readonly FrameTiming[] timings = new FrameTiming[1];
        ulong lastTimingStamp;
        double lastTimingAt = double.NegativeInfinity, nextMemoryAt;

        public double CpuMilliseconds { get; private set; } = double.NaN;
        public double GpuMilliseconds { get; private set; } = double.NaN;
        public long MemoryBytes { get; private set; } = -1;

        public bool Capture(double now, bool captureTimings)
        {
            if (now >= nextMemoryAt)
            {
                long allocated = Profiler.GetTotalAllocatedMemoryLong();
                MemoryBytes = allocated > 0 ? allocated : -1;
                nextMemoryAt = now + 1;
            }

            if (now - lastTimingAt > 1)
                CpuMilliseconds = GpuMilliseconds = double.NaN;
            if (!captureTimings || !FrameTimingManager.IsFeatureEnabled()) return false;

            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, timings) == 0 ||
                timings[0].frameStartTimestamp == 0 || timings[0].frameStartTimestamp == lastTimingStamp)
                return false;

            lastTimingStamp = timings[0].frameStartTimestamp;
            lastTimingAt = now;
            CpuMilliseconds = ValidTiming(timings[0].cpuFrameTime);
            GpuMilliseconds = ValidTiming(timings[0].gpuFrameTime);
            return true;
        }

        static double ValidTiming(double ms) => ms > 0 && !double.IsInfinity(ms) ? ms : double.NaN;
    }
}
