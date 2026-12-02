using System;

namespace FPVR.Diagnostics
{
    public static class PerformanceStatistics
    {
        public static double Fps(double frameTimeMs) => frameTimeMs > 0 ? 1000 / frameTimeMs : double.NaN;

        // Nearest rank over the ascending samples. Sorting is the caller's responsibility.
        public static double Percentile(double[] sorted, int count, double percentile)
        {
            if (count == 0) return double.NaN;
            int rank = Math.Max(1, (int)Math.Ceiling(count * percentile));
            return sorted[rank - 1];
        }

        // Reciprocal of the mean frame interval among the slowest ceil(1% of N) frames.
        public static double OnePercentLow(double[] sortedFrameMs, int count)
        {
            if (count == 0) return double.NaN;
            int slowFrameCount = (count + 99) / 100;
            double total = 0;
            for (int i = count - slowFrameCount; i < count; i++) total += sortedFrameMs[i];
            return Fps(total / slowFrameCount);
        }

        public static double Percentage(int matched, int count) => count > 0 ? 100.0 * matched / count : double.NaN;
    }

    public readonly struct PerformanceDistribution
    {
        public readonly int Count;
        public readonly double Mean, Minimum, Maximum, P50, P95, OnePercentLowFps, WithinTarget, WithinHazard;

        public PerformanceDistribution(double[] values, int count, double target = double.NaN,
            double hazard = double.NaN)
        {
            Count = count;
            double sum = 0;
            int withinTarget = 0, withinHazard = 0;
            for (int i = 0; i < count; i++)
            {
                double value = values[i];
                sum += value;
                if (value <= target) withinTarget++;
                if (value <= hazard) withinHazard++;
            }

            Array.Sort(values, 0, count);
            Mean = count == 0 ? double.NaN : sum / count;
            Minimum = count == 0 ? double.NaN : values[0];
            Maximum = count == 0 ? double.NaN : values[count - 1];
            P50 = PerformanceStatistics.Percentile(values, count, .5);
            P95 = PerformanceStatistics.Percentile(values, count, .95);
            OnePercentLowFps = PerformanceStatistics.OnePercentLow(values, count);
            WithinTarget = double.IsNaN(target) ? double.NaN : PerformanceStatistics.Percentage(withinTarget, count);
            WithinHazard = double.IsNaN(hazard) ? double.NaN : PerformanceStatistics.Percentage(withinHazard, count);
        }
    }

    public sealed class TimedPerformanceSamples
    {
        readonly double[] times, values, scratch;
        int next, count;

        public TimedPerformanceSamples(int capacity)
        {
            times = new double[capacity];
            values = new double[capacity];
            scratch = new double[capacity];
        }

        public void Clear() => next = count = 0;

        public void Add(double seconds, double value)
        {
            times[next] = seconds;
            values[next] = value;
            next = (next + 1) % values.Length;
            count = Math.Min(count + 1, values.Length);
        }

        public PerformanceDistribution Read(double cutoff, double target = double.NaN, double hazard = double.NaN)
        {
            int included = 0;
            for (int i = 0; i < count; i++)
            {
                int index = (next - 1 - i + values.Length) % values.Length;
                if (times[index] < cutoff) break;
                scratch[included++] = values[index];
            }
            return new PerformanceDistribution(scratch, included, target, hazard);
        }
    }
}
