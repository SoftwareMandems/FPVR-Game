using System;
using UnityEngine;
using UnityEngine.UI;
using static FPVR.PhysicsLab.PhysicsLabUi;

namespace FPVR.PhysicsLab
{
    // One batched mesh for the plot grid and measured/reference series. Results plots
    // stay static until the operator selects a different graph or completes a new run.
    [RequireComponent(typeof(CanvasRenderer))]
    sealed class PhysicsResultChart : Graphic
    {
        static readonly Color32[] Palette =
        {
            Cyan, Green, Amber, new Color32(194, 161, 250, 255), new Color32(248, 154, 168, 255),
            new Color32(138, 188, 255, 255), new Color32(255, 178, 114, 255), new Color32(178, 227, 119, 255)
        };

        PhysicsExperimentPlot plot;
        public Vector2 Minimum { get; private set; }
        public Vector2 Maximum { get; private set; }

        public static Color32 SeriesColor(int index) => Palette[index % Palette.Length];

        public void Bind(PhysicsExperimentPlot value)
        {
            plot = value;
            var minimum = Vector2.one * float.PositiveInfinity;
            var maximum = Vector2.one * float.NegativeInfinity;
            foreach (var series in plot.Series)
            {
                foreach (var inBounds in series.Points)
                {
                    if (!Finite(inBounds)) continue;
                    minimum = Vector2.Min(minimum, inBounds);
                    maximum = Vector2.Max(maximum, inBounds);
                }
            }

            if (!Finite(minimum)) { minimum = Vector2.zero; maximum = Vector2.one; }
            if (minimum.x == maximum.x) { minimum.x -= .5f; maximum.x += .5f; }
            float pad = Mathf.Max(.00001f, Mathf.Max((maximum.y - minimum.y) * .06f, Mathf.Abs(minimum.y) * .000001f));
            Minimum = new Vector2(minimum.x, minimum.y - pad);
            Maximum = new Vector2(maximum.x, maximum.y + pad);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            Rect rect = rectTransform.rect;
            for (int i = 0; i <= 4; i++)
            {
                float x = Mathf.Lerp(rect.xMin, rect.xMax, .25f * i);
                float y = Mathf.Lerp(rect.yMin, rect.yMax, .25f * i);
                PhysicsLabGraphics.Segment(vertices, new Vector2(x, rect.yMin), new Vector2(x, rect.yMax), 1f, Border);
                PhysicsLabGraphics.Segment(vertices, new Vector2(rect.xMin, y), new Vector2(rect.xMax, y), 1f, Border);
            }
            if (plot == null) return;

            for (int index = 0; index < plot.Series.Count; index++)
            {
                var series = plot.Series[index];
                var points = series.Points;
                Color32 color = SeriesColor(index);
                int stride = Math.Max(1, (points.Count - 1) / 420);
                bool connected = false;
                Vector2 previous = Vector2.zero;
                float dashPhase = 0;
                for (int i = 0; i < points.Count; i = Math.Min(i + stride, points.Count - 1))
                {
                    Vector2 sample = points[i];
                    if (Finite(sample))
                    {
                        Vector2 point = Scale(sample, rect);
                        if (connected)
                        {
                            if (series.IsReference) Dash(vertices, previous, point, color, ref dashPhase);
                            else PhysicsLabGraphics.Segment(vertices, previous, point, 2, color);
                        }
                        else PhysicsLabGraphics.Fill(vertices, new Rect(point.x - 1.5f, point.y - 1.5f, 3, 3), color);
                        previous = point;
                        connected = true;
                    }
                    else connected = false;
                    if (i == points.Count - 1) break;
                }
            }
        }

        Vector2 Scale(Vector2 sample, Rect rect) => new Vector2(
            Mathf.Lerp(rect.xMin, rect.xMax, Mathf.InverseLerp(Minimum.x, Maximum.x, sample.x)),
            Mathf.Lerp(rect.yMin, rect.yMax, Mathf.InverseLerp(Minimum.y, Maximum.y, sample.y)));

        static bool Finite(Vector2 value) => !float.IsNaN(value.x) && !float.IsNaN(value.y) &&
            !float.IsInfinity(value.x) && !float.IsInfinity(value.y);

        static void Dash(VertexHelper vertices, Vector2 a, Vector2 b, Color32 color, ref float phase)
        {
            const float dash = 7, period = 13;
            Vector2 delta = b - a;
            float length = delta.magnitude;
            if (length <= .0001f) return;
            Vector2 direction = delta / length;
            float travelled = 0;
            while (travelled < length)
            {
                bool drawing = phase < dash;
                float step = Mathf.Min(length - travelled, (drawing ? dash : period) - phase);
                if (drawing) PhysicsLabGraphics.Segment(vertices, a + direction * travelled, a + direction * (travelled + step), 2, color);
                travelled += step;
                phase += step;
                if (phase >= period - .0001f) phase = 0;
            }
        }
    }
}
