using System.Collections.Generic;
using UnityEngine;

namespace FPVR.PhysicsLab
{
    internal sealed class PhysicsLabRoom
    {
        const int GridExtent = 20;
        readonly Transform parent;
        readonly List<Object> assets = new List<Object>();

        public BoxCollider Ground { get; }
        public BoxCollider Wall { get; }
        public Camera Observation { get; }

        public PhysicsLabRoom(Transform parent)
        {
            this.parent = parent;
            var anchor = new GameObject("Observation mount");
            anchor.transform.SetParent(parent, false);
            anchor.transform.position = new Vector3(10.8f, 7.6f, -13.3f);
            anchor.transform.LookAt(new Vector3(0, 4.5f, 2));
            Observation = CreateCamera(anchor.transform, "Observation camera", .05f, 50);

            Material floor = ColorMaterial(new Color(.08f, .12f, .16f));
            Material grid = ColorMaterial(new Color(.16f, .25f, .31f));
            Material cyan = ColorMaterial(new Color(.17f, .69f, .76f));
            Material coral = ColorMaterial(new Color(.84f, .35f, .35f));
            Material amber = ColorMaterial(new Color(.92f, .50f, .18f));
            Ground = SolidBox("Ground • y = 0", new Vector3(0, -.1f, 0), new Vector3(42, .2f, 42), floor);
            Wall = SolidBox("Collision wall", new Vector3(0, 1.8f, 7), new Vector3(7, 3.6f, .45f), amber);

            BuildGrid(grid, cyan, coral);
            BuildHeightScale(cyan);
            AddLabel("COLLISION WALL   Z +7 m", new Vector3(0, 3.82f, 6.77f), .08f, Color.white);
            AddLabel("ORIGIN", new Vector3(.6f, .14f, -.45f), .08f, new Color(.7f, .9f, .96f));

            var light = new GameObject("Lab key light").AddComponent<Light>();
            light.transform.SetParent(parent, false);
            light.transform.rotation = Quaternion.Euler(52, -27, 0);
            light.type = LightType.Directional;
            light.intensity = 1.2f;
        }

        public static Camera CreateCamera(Transform mount, string name, float nearClip, float fieldOfView)
        {
            var view = new GameObject(name).AddComponent<Camera>();
            view.transform.SetParent(mount, false);
            view.gameObject.tag = "MainCamera";
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.12f, .18f, .24f);
            view.nearClipPlane = nearClip;
            view.farClipPlane = 160;
            view.fieldOfView = fieldOfView;
            view.gameObject.AddComponent<AudioListener>();
            return view;
        }

        void BuildGrid(Material grid, Material cyan, Material coral)
        {
            var lines = new List<Vector3>();
            for (int distance = -GridExtent; distance <= GridExtent; distance += 2)
            {
                if (distance == 0) continue;
                lines.Add(new Vector3(distance, .012f, -GridExtent));
                lines.Add(new Vector3(distance, .012f, GridExtent));
                lines.Add(new Vector3(-GridExtent, .012f, distance));
                lines.Add(new Vector3(GridExtent, .012f, distance));
            }
            AddLines("2 m reference grid", grid, lines);
            AddLines("X axis", coral, new[] { new Vector3(-GridExtent, .018f, 0), new Vector3(GridExtent, .018f, 0) });
            AddLines("Z axis", cyan, new[] { new Vector3(0, .018f, -GridExtent), new Vector3(0, .018f, GridExtent) });
            for (int distance = -8; distance <= 12; distance += 4)
            {
                if (distance == 0) continue;
                string mark = distance > 0 ? "+" + distance : distance.ToString();
                AddLabel("X " + mark + " m", new Vector3(distance, .16f, -1), .07f, new Color(1, .65f, .62f));
                AddLabel("Z " + mark + " m", new Vector3(-.75f, .16f, distance), .07f, new Color(.55f, .94f, 1));
            }
        }

        void BuildHeightScale(Material cyan)
        {
            const float x = -3.3f, z = 1.2f;
            var ticks = new List<Vector3> { new Vector3(x, 0, z), new Vector3(x, 12, z) };
            for (int height = 0; height <= 12; height++)
            {
                bool major = height % 2 == 0;
                ticks.Add(new Vector3(x, height, z));
                ticks.Add(new Vector3(x - (major ? .45f : .23f), height, z));
                if (major) AddLabel(height + " m", new Vector3(x - .85f, height + .06f, z), .09f, Color.white);
            }
            AddLines("Altitude scale", cyan, ticks);
        }

        void AddLines(string name, Material material, IList<Vector3> points)
        {
            var item = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            item.transform.SetParent(parent, false);
            var mesh = new Mesh { name = name };
            var vertices = new Vector3[points.Count];
            var indices = new int[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                vertices[i] = points[i];
                indices[i] = i;
            }
            mesh.vertices = vertices;
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            item.GetComponent<MeshFilter>().sharedMesh = mesh;
            item.GetComponent<MeshRenderer>().sharedMaterial = material;
            assets.Add(mesh);
        }

        BoxCollider SolidBox(string name, Vector3 position, Vector3 size, Material material)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(parent, false);
            cube.transform.SetLocalPositionAndRotation(position, Quaternion.identity);
            cube.transform.localScale = size;
            cube.GetComponent<MeshRenderer>().sharedMaterial = material;
            return cube.GetComponent<BoxCollider>();
        }

        Material ColorMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var material = new Material(shader) { color = color };
            assets.Add(material);
            return material;
        }

        void AddLabel(string value, Vector3 position, float size, Color color)
        {
            var label = new GameObject(value).AddComponent<TextMesh>();
            label.transform.SetParent(parent, false);
            label.transform.SetLocalPositionAndRotation(position, Observation.transform.rotation);
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.GetComponent<MeshRenderer>().sharedMaterial = label.font.material;
            label.text = value;
            label.characterSize = size;
            label.fontSize = 80;
            label.anchor = TextAnchor.MiddleCenter;
            label.color = color;
        }

        public void Dispose()
        {
            foreach (var asset in assets) Object.Destroy(asset);
        }
    }
}
