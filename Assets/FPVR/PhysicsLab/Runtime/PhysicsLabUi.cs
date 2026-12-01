using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace FPVR.PhysicsLab
{
    // Shared styling and stereo layout for the lab controls and flight readouts.
    sealed class PhysicsLabUi
    {
        public static readonly Color32 Background = new Color32(11, 23, 34, 244);
        public static readonly Color32 Surface = new Color32(19, 40, 53, 241);
        public static readonly Color32 Border = new Color32(52, 82, 96, 220);
        public static readonly Color32 Cyan = new Color32(102, 229, 246, 255);
        public static readonly Color32 Green = new Color32(116, 242, 184, 255);
        public static readonly Color32 Amber = new Color32(255, 205, 128, 255);
        public static readonly Color32 Red = new Color32(255, 136, 148, 255);
        public static readonly Color32 Primary = new Color32(237, 246, 250, 255);
        public static readonly Color32 Secondary = new Color32(168, 197, 211, 255);
        public static readonly Vector2 ScreenSize = new Vector2(1760, 990);

        readonly Transform host;
        readonly Font font;
        Camera appliedCamera;
        bool headset, laidOut;

        public Canvas Canvas { get; }
        public RectTransform Root => (RectTransform)Canvas.transform;
        public Material Material { get; }

        public PhysicsLabUi(Transform host, string name, int order)
        {
            this.host = host;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var shader = Resources.Load<Shader>("TutorialOverlay");
            if (shader) Material = new Material(shader) { name = name + " material" };
            Canvas = new GameObject(name, typeof(RectTransform)).AddComponent<Canvas>();
            Root.SetParent(host, false);
            Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            Canvas.sortingOrder = order;
            var scaler = Canvas.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            scaler.referenceResolution = ScreenSize;
            scaler.dynamicPixelsPerUnit = 1.5f;
        }

        public void Layout(Camera camera, Vector2 size, Vector3 position, float scale)
        {
            bool inXr = camera && XRSettings.isDeviceActive;
            if (laidOut && headset == inXr && appliedCamera == camera) return;
            laidOut = true;
            headset = inXr;
            appliedCamera = camera;
            if (inXr)
            {
                Canvas.renderMode = RenderMode.WorldSpace;
                Canvas.worldCamera = camera;
                Root.SetParent(camera.transform, false);
                Root.anchorMin = Root.anchorMax = Root.pivot = Vector2.one * .5f;
                Root.sizeDelta = size;
                Root.SetLocalPositionAndRotation(position, Quaternion.identity);
                Root.localScale = Vector3.one * scale;
                Canvas.overrideSorting = true;
            }
            else
            {
                Root.SetParent(host, false);
                Root.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                Root.localScale = Vector3.one;
                Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                Canvas.worldCamera = null;
                Canvas.overrideSorting = false;
            }
        }

        public static RectTransform Rect(Transform parent, string name, float x, float y, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        public Image Box(Transform parent, string name, float x, float y, float width, float height, Color color)
        {
            var element = Rect(parent, name, x, y, width, height).gameObject.AddComponent<Image>();
            element.color = color;
            element.material = Material;
            element.raycastTarget = false;
            return element;
        }

        public Text Text(Transform parent, string value, float x, float y, float width, float height, int size,
            Color color, FontStyle style = FontStyle.Normal, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var element = Rect(parent, string.IsNullOrEmpty(value) ? "Readout" : value, x, y, width, height).gameObject.AddComponent<Text>();
            element.text = value;
            element.font = font;
            element.fontSize = size;
            element.fontStyle = style;
            element.color = color;
            element.alignment = alignment;
            element.material = Material;
            element.raycastTarget = false;
            element.supportRichText = false;
            return element;
        }

        public Button Button(Transform parent, string value, float x, float y, float width, float height,
            UnityEngine.Events.UnityAction onClick, int size = 17)
        {
            var image = Box(parent, value, x, y, width, height, Surface);
            image.raycastTarget = true;
            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.colors = new ColorBlock
            {
                normalColor = Color.white, highlightedColor = new Color(.7f, .9f, 1f), pressedColor = new Color(.5f, .8f, .9f),
                disabledColor = new Color(.6f, .65f, .68f, .75f), selectedColor = Color.white, colorMultiplier = 1, fadeDuration = .1f
            };
            button.onClick.AddListener(onClick);
            Text(image.transform, value, 3, 1, width - 6, height - 2, size, Primary, FontStyle.Bold, TextAnchor.MiddleCenter);
            return button;
        }

        public void Destroy()
        {
            if (Canvas) Object.Destroy(Canvas.gameObject);
            if (Material) Object.Destroy(Material);
        }
    }

    static class PhysicsLabGraphics
    {
        public static void Fill(VertexHelper vertices, Rect rect, Color32 color)
        {
            Quad(vertices, new Vector2(rect.xMin, rect.yMin), new Vector2(rect.xMin, rect.yMax),
                new Vector2(rect.xMax, rect.yMax), new Vector2(rect.xMax, rect.yMin), color);
        }

        public static void Segment(VertexHelper vertices, Vector2 a, Vector2 b, float width, Color32 color)
        {
            Vector2 delta = b - a;
            if (delta.sqrMagnitude < .000001f) return;
            var normal = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
            Quad(vertices, a + normal, b + normal, b - normal, a - normal, color);
        }

        static void Quad(VertexHelper vertices, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 color)
        {
            int index = vertices.currentVertCount;
            vertices.AddVert(a, color, Vector2.zero);
            vertices.AddVert(b, color, Vector2.zero);
            vertices.AddVert(c, color, Vector2.zero);
            vertices.AddVert(d, color, Vector2.zero);
            vertices.AddTriangle(index, index + 1, index + 2);
            vertices.AddTriangle(index, index + 2, index + 3);
        }
    }
}
