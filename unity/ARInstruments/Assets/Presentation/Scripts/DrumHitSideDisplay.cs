using UnityEngine;
using UnityEngine.UI;

public sealed class DrumHitSideDisplay : MonoBehaviour
{
    [SerializeField] private RectTransform viewport;
    [SerializeField, Range(0f, 0.2f)] private float simultaneousWindow = 0.055f;
    [SerializeField, Min(0.05f)] private float displayDuration = 0.45f;
    [SerializeField, Range(0f, 1f)] private float bukMediumThreshold = 0.18f;

    private Panel left;
    private Panel right;
    private Panel pending;
    private float pendingSince;
    private Font font;

    private void Awake()
    {
        font = Font.CreateDynamicFontFromOSFont(
            new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial" }, 32);
        left = new Panel("Head A", viewport.parent, font);
        right = new Panel("Head B", viewport.parent, font);
    }

    private void OnEnable()
    {
        GameEventBus.OnValidHit += OnHit;
        GameEventBus.OnContextVersionChanged += Clear;
        GameEventBus.OnSessionRunningChanged += OnSessionChanged;
    }

    private void OnDisable()
    {
        GameEventBus.OnValidHit -= OnHit;
        GameEventBus.OnContextVersionChanged -= Clear;
        GameEventBus.OnSessionRunningChanged -= OnSessionChanged;
        Clear(0);
    }

    private void OnDestroy()
    {
        if (font != null) Destroy(font);
    }

    private void OnSessionChanged(bool running) => Clear(0);

    private void Clear(long version)
    {
        pending = null;
        left?.Hide();
        right?.Hide();
    }

    private void OnHit(HitEvent hit)
    {
        if (!GameEventBus.IsActiveContext(hit.ContextVersion)) return;
        float now = Time.unscaledTime;
        switch (hit.InstrumentId)
        {
            case "janggu_head_a_inner": case "janggu_head_a_outer":
                Janggu(left, now);
                break;
            case "janggu_head_b_inner": case "janggu_head_b_outer":
                Janggu(right, now);
                break;
            case "buk_head_a_inner": case "buk_head_a_outer":
                left.Show(hit.HitForce >= bukMediumThreshold ? "둥" : "두", now + displayDuration);
                break;
            case "buk_head_b_inner": case "buk_head_b_outer":
                right.Show(hit.HitForce >= bukMediumThreshold ? "둥" : "두", now + displayDuration);
                break;
        }
    }

    private void Janggu(Panel side, float now)
    {
        if (pending != null && pending != side && now - pendingSince <= simultaneousWindow)
        {
            left.Show("덩", now + displayDuration);
            right.Show("덩", now + displayDuration);
            pending = null;
            return;
        }
        FlushSingle(now);
        pending = side;
        pendingSince = now;
    }

    private void FlushSingle(float now)
    {
        pending?.Show(pending == left ? "덕" : "쿵", now + displayDuration);
        pending = null;
    }

    private void LateUpdate()
    {
        float now = Time.unscaledTime;
        if (pending != null && now - pendingSince > simultaneousWindow) FlushSingle(now);
        Rect frame = ((RectTransform)viewport.parent).rect;
        float origin = viewport.localPosition.x;
        left.Layout(frame.xMin, origin + viewport.rect.xMin, frame, now);
        right.Layout(origin + viewport.rect.xMax, frame.xMax, frame, now);
    }

    private sealed class Panel
    {
        private readonly RectTransform root;
        private readonly DrumHitGlyph glyph;
        private readonly Text label;
        private float until;

        public Panel(string name, Transform parent, Font font)
        {
            root = CreateRect(name, parent, 144, 160);
            root.anchorMin = root.anchorMax = Vector2.zero;
            RectTransform icon = CreateRect("Symbol", root, 104, 104);
            icon.anchoredPosition = new Vector2(0, 23);
            glyph = icon.gameObject.AddComponent<DrumHitGlyph>();
            glyph.raycastTarget = false;
            RectTransform caption = CreateRect("Syllable", root, 144, 48);
            caption.anchoredPosition = new Vector2(0, -55);
            label = caption.gameObject.AddComponent<Text>();
            label.raycastTarget = false;
            label.font = font;
            label.fontSize = 32;
            label.alignment = TextAnchor.MiddleCenter;
            Hide();
        }

        private static RectTransform CreateRect(string name, Transform parent, int width, int height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        public void Show(string syllable, float expires)
        {
            until = expires;
            label.text = syllable;
            glyph.SetShape(syllable != "덕", syllable == "덕" || syllable == "덩");
            glyph.rectTransform.localScale = Vector3.one * (syllable == "두" ? 0.55f : 1f);
        }

        public void Hide()
        {
            until = 0;
            root.gameObject.SetActive(false);
        }

        public void Layout(float min, float max, Rect frame, float now)
        {
            if (now >= until || max <= min + 1f)
            {
                if (root.gameObject.activeSelf) root.gameObject.SetActive(false);
                return;
            }
            root.anchoredPosition = new Vector2((min + max) / 2 - frame.xMin, frame.height / 2);
            float scale = Mathf.Min(1f, Mathf.Min((max - min) / 144f, frame.height / 160f));
            root.localScale = Vector3.one * scale;
            if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
        }
    }
}
