using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Athi
{
    /// <summary>Tiny helpers to build uGUI from code.</summary>
    public static class UIKit
    {
        public static readonly Color Ink = new(0.09f, 0.1f, 0.16f, 1f);
        public static readonly Color Panel = new(0.12f, 0.13f, 0.21f, 0.92f);
        public static readonly Color Accent = new(1f, 0.33f, 0.38f, 1f);
        public static readonly Color Mint = new(0.42f, 0.92f, 0.72f, 1f);
        public static readonly Color Cream = new(1f, 0.96f, 0.88f, 1f);
        public static readonly Color Muted = new(0.55f, 0.58f, 0.7f, 1f);

        static Font _font;
        public static Font Font => _font != null ? _font : _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        public static Canvas Canvas(string name, int order, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = order;
            var s = go.AddComponent<CanvasScaler>();
            s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            s.referenceResolution = new Vector2(1920, 1080);
            s.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();
            return c;
        }

        public static RectTransform Rect(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        public static RectTransform Stretch(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        public static Image Image(Transform parent, string name, Sprite sprite, Color color, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var rt = Rect(name, parent, anchor, pos, size);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            if (sprite != null && sprite.border != Vector4.zero) img.type = UnityEngine.UI.Image.Type.Sliced;
            img.raycastTarget = false;
            return img;
        }

        public static Text Text(Transform parent, string name, string text, int size, Color color, Vector2 anchor, Vector2 pos, Vector2 box,
            TextAnchor align = TextAnchor.MiddleCenter, FontStyle style = FontStyle.Bold)
        {
            var rt = Rect(name, parent, anchor, pos, box);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Font;
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.fontStyle = style;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            return t;
        }

        public static Button Button(Transform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size, Color bg, UnityAction onClick,
            string label = null, Sprite icon = null, Color? iconColor = null, int fontSize = 34)
        {
            var img = Image(parent, name, Icons.RoundRect, bg, anchor, pos, size);
            img.raycastTarget = true;
            var b = img.gameObject.AddComponent<Button>();
            var colors = b.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
            colors.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.5f);
            colors.colorMultiplier = 1.2f;
            b.colors = colors;
            b.targetGraphic = img;
            if (onClick != null) b.onClick.AddListener(onClick);
            if (icon != null)
            {
                float s = Mathf.Min(size.x, size.y) * 0.56f;
                Image(img.transform, "Icon", icon, iconColor ?? Ink, new Vector2(0.5f, 0.5f), label != null ? new Vector2(-size.x * 0.5f + s * 0.9f, 0) : Vector2.zero, new Vector2(s, s));
            }
            if (label != null)
                Text(img.transform, "Label", label, fontSize, Ink, new Vector2(0.5f, 0.5f), icon != null ? new Vector2(IconShift(size), 0) : Vector2.zero, size);
            return b;
        }

        static float IconShift(Vector2 size) => Mathf.Min(size.x, size.y) * 0.3f;

        public static InputField Input(Transform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size, string placeholder)
        {
            var img = Image(parent, name, Icons.RoundRect, Cream, anchor, pos, size);
            img.raycastTarget = true;
            var field = img.gameObject.AddComponent<InputField>();
            var text = Text(img.transform, "Text", "", 40, Ink, new Vector2(0.5f, 0.5f), Vector2.zero, size - new Vector2(40, 10));
            text.supportRichText = false;
            var ph = Text(img.transform, "Placeholder", placeholder, 34, new Color(0.45f, 0.46f, 0.55f), new Vector2(0.5f, 0.5f), Vector2.zero, size - new Vector2(40, 10),
                TextAnchor.MiddleCenter, FontStyle.Italic);
            field.textComponent = text;
            field.placeholder = ph;
            field.characterLimit = 12;
            field.characterValidation = InputField.CharacterValidation.Alphanumeric;
            field.targetGraphic = img;
            field.caretColor = Ink;
            return field;
        }
    }
}
