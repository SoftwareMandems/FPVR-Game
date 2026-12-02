using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FPVR.Tutorials
{
    // Static, render-only scenery sits beyond the guided flight area.
    public sealed class TutorialScenery : MonoBehaviour
    {
        static readonly Color distantHills = new Color(.36f, .48f, .51f);
        static readonly Color nearHills = new Color(.37f, .50f, .33f);
        static readonly Color trunks = new Color(.33f, .27f, .20f);
        static readonly Color shadedPine = new Color(.20f, .34f, .27f);
        static readonly Color pine = new Color(.28f, .42f, .30f);

        Mesh mesh;

        internal static void Create(Transform parent, bool hangar, Func<Color, Material> paint)
        {
            var root = new GameObject("Tutorial scenery");
            root.transform.SetParent(parent, false);
            var scenery = root.AddComponent<TutorialScenery>();
            var geometry = new Geometry();
            if (hangar)
                BuildHangar(geometry);
            else
                BuildMeadow(geometry);

            scenery.mesh = geometry.Build(paint, out var materials);
            root.AddComponent<MeshFilter>().sharedMesh = scenery.mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        static void BuildMeadow(Geometry geometry)
        {
            geometry.Hill(-64, 109, 49, 23, 27, distantHills);
            geometry.Hill(10, 112, 55, 19, 21, distantHills);
            geometry.Hill(77, 104, 45, 23, 28, distantHills);
            geometry.Hill(-44, 79, 31, 18, 13, nearHills);
            geometry.Hill(49, 81, 30, 19, 15, nearHills);
            geometry.Hill(6, 88, 28, 15, 6, nearHills);

            // The meadow stripes end at x = +/-18, and the guided routes end by z = 36.
            // Offset each grove from its partner so the horizon does not resemble another gate.
            for (int i = 0; i < 7; i++)
            {
                geometry.Tree(-28 - i % 3 * 4, 27 + i * 5, 4.6f + i % 4 * .9f);
                geometry.Tree(30 + (i + 1) % 3 * 4, 18 + i * 6, 5.2f + (i + 2) % 4 * .9f);
            }
            geometry.Tree(-22, 59, 6.4f);
            geometry.Tree(-15, 65, 5.2f);
            geometry.Tree(-10, 68, 4.7f);
            geometry.Tree(17, 63, 5.5f);
            geometry.Tree(22, 59, 6.8f);
        }

        static void BuildHangar(Geometry geometry)
        {
            var steel = new Color(.24f, .31f, .37f);
            var panels = new Color(.13f, .20f, .26f);
            var window = new Color(.38f, .50f, .54f);
            var trim = new Color(.38f, .31f, .21f);
            for (int side = -1; side <= 1; side += 2)
            {
                geometry.Box(new Vector3(side * 22.46f, 1.1f, 22), new Vector3(.12f, 2, 79), panels);
                geometry.Box(new Vector3(side * 22.38f, 2.1f, 22), new Vector3(.07f, .13f, 79), trim);
                for (int z = -12; z <= 52; z += 8)
                {
                    geometry.Box(new Vector3(side * 22.32f, 6.9f, z), new Vector3(.38f, 13.8f, .42f), steel);
                    geometry.Box(new Vector3(side * 22.45f, 9.6f, z + 4), new Vector3(.14f, 2.1f, 5.6f), steel);
                    geometry.Box(new Vector3(side * 22.36f, 9.6f, z + 4), new Vector3(.08f, 1.6f, 4.95f), window);
                }
                geometry.Box(new Vector3(side * 20.7f, 13.45f, 22), new Vector3(2, .42f, 79), panels);
            }

            // A distant airfield is visible past the open end of the tutorial hangar at z = 62.
            geometry.Box(new Vector3(0, .025f, 98), new Vector3(116, .02f, 72), nearHills);
            geometry.Box(new Vector3(-2, .065f, 92), new Vector3(32, .02f, 60), steel);
            geometry.Hill(-35, 107, 40, 16, 16, distantHills);
            geometry.Hill(42, 111, 45, 20, 19, distantHills);
            geometry.Tree(-22, 77, 6.2f);
            geometry.Tree(-28, 81, 7.2f);
            geometry.Tree(20, 74, 5.6f);
            geometry.Tree(26, 78, 6.8f);
        }

        void OnDestroy()
        {
            if (mesh) Destroy(mesh);
        }

        // Combine the simple shapes into one renderer with a submesh for each shared material.
        sealed class Geometry
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly Dictionary<Color, List<int>> triangles = new Dictionary<Color, List<int>>();

            public Mesh Build(Func<Color, Material> paint, out Material[] materials)
            {
                var mesh = new Mesh { name = "Tutorial scenery" };
                mesh.SetVertices(vertices);
                mesh.subMeshCount = triangles.Count;
                materials = new Material[triangles.Count];
                int submesh = 0;
                foreach (var surface in triangles)
                {
                    mesh.SetTriangles(surface.Value, submesh, false);
                    materials[submesh] = paint(surface.Key);
                    submesh++;
                }
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }

            public void Box(Vector3 centre, Vector3 size, Color color)
            {
                Vector3 half = size * .5f;
                var corners = new[]
                {
                    new Vector3(-half.x, 0, -half.z), new Vector3(half.x, 0, -half.z),
                    new Vector3(half.x, 0, half.z), new Vector3(-half.x, 0, half.z)
                };
                for (int i = 0; i < corners.Length; i++)
                {
                    Vector3 a = centre + corners[i];
                    Vector3 b = centre + corners[(i + 1) % corners.Length];
                    Vector3 up = Vector3.up * half.y;
                    Quad(a - up, a + up, b + up, b - up, color);
                }
                Vector3 bottom = centre - Vector3.up * half.y;
                Vector3 top = centre + Vector3.up * half.y;
                Quad(bottom + corners[0], bottom + corners[1], bottom + corners[2], bottom + corners[3], color);
                Quad(top + corners[3], top + corners[2], top + corners[1], top + corners[0], color);
            }

            public void Hill(float x, float z, float width, float depth, float height, Color color)
            {
                var centre = new Vector3(x, -.3f, z);
                var footprint = new Vector2(width, depth);
                Slope(centre, footprint, height * .56f, .67f, 8, color, false);
                Slope(centre + Vector3.up * (height * .56f), footprint * .67f, height * .44f, .22f, 8, color);
            }

            public void Tree(float x, float z, float height)
            {
                var root = new Vector3(x, 0, z);
                Box(root + Vector3.up * (height * .15f), new Vector3(.32f, height * .3f, .32f), trunks);
                Slope(root + Vector3.up * (height * .21f), Vector2.one * (height * .27f),
                    height * .58f, .12f, 6, shadedPine);
                Slope(root + Vector3.up * (height * .46f), Vector2.one * (height * .20f),
                    height * .54f, .05f, 6, pine);
            }

            void Slope(Vector3 centre, Vector2 footprint, float height, float taper, int sides,
                Color color, bool cap = true)
            {
                Vector3 top = centre + Vector3.up * height;
                for (int i = 0; i < sides; i++)
                {
                    Vector3 a = RingPoint(footprint, i, sides);
                    Vector3 b = RingPoint(footprint, i + 1, sides);
                    Quad(centre + a, top + a * taper, top + b * taper, centre + b, color);
                    if (cap)
                        Face(top, top + b * taper, top + a * taper, color);
                }
            }

            static Vector3 RingPoint(Vector2 size, int index, int sides)
            {
                float angle = (index + .5f) * Mathf.PI * 2 / sides;
                return new Vector3(Mathf.Cos(angle) * size.x, 0, Mathf.Sin(angle) * size.y);
            }

            List<int> Surface(Color color)
            {
                if (!triangles.TryGetValue(color, out var surface))
                {
                    surface = new List<int>();
                    triangles.Add(color, surface);
                }
                return surface;
            }

            void Face(Vector3 a, Vector3 b, Vector3 c, Color color)
            {
                int start = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                var surface = Surface(color);
                surface.Add(start);
                surface.Add(start + 1);
                surface.Add(start + 2);
            }

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
            {
                int start = vertices.Count;
                Face(a, b, c, color);
                vertices.Add(d);
                var surface = Surface(color);
                surface.Add(start);
                surface.Add(start + 2);
                surface.Add(start + 3);
            }
        }
    }
}
