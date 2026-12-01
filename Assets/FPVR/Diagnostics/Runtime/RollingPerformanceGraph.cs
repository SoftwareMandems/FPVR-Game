using System;
using UnityEngine;
using UnityEngine.UI;

namespace FPVR.Diagnostics
{
    // Each bucket represents 100 ms of real time. Missing intervals are left empty.
    internal sealed class PerformanceGraphHistory
    {
        public const int WindowSeconds = 30;
        public const int BucketsPerSecond = 10;
        const int Capacity = WindowSeconds * BucketsPerSecond + 1;

        struct Bucket
        {
            public long Tick;
            public int FrameCount;
            public double FrameSum;
            public double FramePeak;
            public bool HasInput;
            public double InputPeak;
        }

        readonly Bucket[] buckets = new Bucket[Capacity];
        double latestClock = double.NegativeInfinity;
        double latestRealtime;

        public bool HasSamples => !double.IsNegativeInfinity(latestClock);
        public double Now => latestClock + (Time.realtimeSinceStartupAsDouble - latestRealtime);

        public void AddFrame(double clock, double milliseconds)
        {
            if (!Valid(clock, milliseconds) || milliseconds == 0) return;
            ref var bucket = ref GetBucket(clock);
            bucket.FrameCount++;
            bucket.FrameSum += milliseconds;
            bucket.FramePeak = Math.Max(bucket.FramePeak, milliseconds);
        }

        public void AddInput(double clock, double milliseconds)
        {
            if (!Valid(clock, milliseconds)) return;
            ref var bucket = ref GetBucket(clock);
            bucket.HasInput = true;
            bucket.InputPeak = Math.Max(bucket.InputPeak, milliseconds);
        }

        public void Clear()
        {
            Array.Clear(buckets, 0, buckets.Length);
            latestClock = double.NegativeInfinity;
        }

        bool Valid(double clock, double milliseconds) => clock >= 0 && !double.IsInfinity(clock) &&
            clock >= latestClock - WindowSeconds && milliseconds >= 0 && !double.IsInfinity(milliseconds);

        static int Index(long tick) => (int)(tick % Capacity);
        public static long TickAt(double clock) => (long)Math.Floor(clock * BucketsPerSecond);

        ref Bucket GetBucket(double clock)
        {
            if (clock >= latestClock)
            {
                latestClock = clock;
                latestRealtime = Time.realtimeSinceStartupAsDouble;
            }
            long tick = TickAt(clock);
            ref var bucket = ref buckets[Index(tick)];
            if (bucket.Tick != tick) bucket = new Bucket { Tick = tick };
            return ref bucket;
        }

        public bool Read(long tick, PerformanceGraphMetric metric, out double value)
        {
            value = 0;
            if (tick < 0) return false;
            ref var bucket = ref buckets[Index(tick)];
            if (bucket.Tick != tick) return false;
            if (metric == PerformanceGraphMetric.Latency)
            {
                value = bucket.InputPeak;
                return bucket.HasInput;
            }
            if (bucket.FrameCount == 0) return false;
            value = metric == PerformanceGraphMetric.Fps ? 1000d * bucket.FrameCount / bucket.FrameSum : bucket.FramePeak;
            return true;
        }
    }

    internal enum PerformanceGraphMetric { Fps, FrameTime, Latency }

    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class RollingPerformanceGraph : Graphic
    {
        static readonly Color32 Grid = new Color32(70, 99, 119, 120);
        static readonly Color32 Line = new Color32(74, 220, 245, 255);
        static readonly Color32 Target = new Color32(255, 198, 110, 180);
        static readonly Color32 Hazard = new Color32(104, 235, 173, 180);

        PerformanceGraphHistory history;
        PerformanceGraphMetric metric;
        double now, primary, secondary;
        float maximum = 1;

        public void Bind(PerformanceGraphHistory samples, PerformanceGraphMetric kind)
        {
            history = samples;
            metric = kind;
            raycastTarget = false;
        }

        public float Refresh(double primaryThreshold, double secondaryThreshold = double.NaN)
        {
            primary = primaryThreshold;
            secondary = secondaryThreshold;
            now = history.Now;
            double peak = metric == PerformanceGraphMetric.Fps ? 90 : metric == PerformanceGraphMetric.FrameTime ? 20 : 100;
            if (primary > 0) peak = Math.Max(peak, primary);
            if (secondary > 0) peak = Math.Max(peak, secondary);
            if (history.HasSamples)
            {
                long first = PerformanceGraphHistory.TickAt(now - PerformanceGraphHistory.WindowSeconds);
                long last = PerformanceGraphHistory.TickAt(now);
                for (long tick = first; tick <= last; tick++)
                    if (history.Read(tick, metric, out double value)) peak = Math.Max(peak, value);
            }
            double step = metric == PerformanceGraphMetric.Fps ? 30 : metric == PerformanceGraphMetric.FrameTime ? 10 : 50;
            maximum = (float)(Math.Ceiling(peak * 1.08 / step) * step);
            SetVerticesDirty();
            return maximum;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = rectTransform.rect;
            for (int i = 0; i <= 6; i++)
            {
                float x = rect.xMin + i * rect.width / 6;
                Segment(mesh, new Vector2(x, rect.yMin), new Vector2(x, rect.yMax), 1.25f, Grid);
            }
            for (int i = 0; i <= 2; i++)
            {
                float y = rect.yMin + i * rect.height / 2;
                Segment(mesh, new Vector2(rect.xMin, y), new Vector2(rect.xMax, y), 1.25f, Grid);
            }
            Threshold(mesh, rect, primary, Target);
            Threshold(mesh, rect, secondary, Hazard);
            if (history == null || !history.HasSamples) return;

            double start = now - PerformanceGraphHistory.WindowSeconds;
            long first = PerformanceGraphHistory.TickAt(start);
            long last = PerformanceGraphHistory.TickAt(now);
            var previous = Vector2.zero;
            bool connected = false;
            for (long tick = first; tick <= last; tick++)
            {
                if (!history.Read(tick, metric, out double value))
                {
                    connected = false;
                    continue;
                }
                double midpoint = (tick + .5) / PerformanceGraphHistory.BucketsPerSecond;
                var point = new Vector2(
                    rect.xMin + rect.width * Mathf.Clamp01((float)((midpoint - start) / PerformanceGraphHistory.WindowSeconds)),
                    rect.yMin + rect.height * Mathf.Clamp01((float)(value / maximum)));
                if (connected) Segment(mesh, previous, point, 1.9f, Line);
                else Segment(mesh, point - Vector2.right, point + Vector2.right, 1.9f, Line);
                previous = point;
                connected = true;
            }
        }

        void Threshold(VertexHelper mesh, Rect rect, double value, Color32 color)
        {
            if (!(value > 0) || value > maximum) return;
            float y = rect.yMin + rect.height * (float)(value / maximum);
            for (float x = rect.xMin; x < rect.xMax; x += 15)
                Segment(mesh, new Vector2(x, y), new Vector2(Mathf.Min(x + 8, rect.xMax), y), 2.25f, color);
        }

        static void Segment(VertexHelper mesh, Vector2 start, Vector2 end, float width, Color32 color)
        {
            Vector2 direction = end - start;
            if (direction.sqrMagnitude <= 0.0001f) return;
            Vector2 normal = new Vector2(-direction.y, direction.x).normalized * (width * .5f);
            int index = mesh.currentVertCount;
            mesh.AddVert(start + normal, color, Vector2.zero);
            mesh.AddVert(end + normal, color, Vector2.zero);
            mesh.AddVert(end - normal, color, Vector2.zero);
            mesh.AddVert(start - normal, color, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }
    }
}
