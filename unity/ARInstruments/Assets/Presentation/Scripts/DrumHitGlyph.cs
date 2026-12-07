using UnityEngine;
using UnityEngine.UI;

public sealed class DrumHitGlyph : MonoBehaviour
{
    private RawImage ring;
    private Image stroke;

    public void Initialize(Texture ringTexture)
    {
        ring = gameObject.AddComponent<RawImage>();
        ring.texture = ringTexture;
        ring.raycastTarget = false;

        var line = (RectTransform)new GameObject("Stroke", typeof(RectTransform)).transform;
        line.SetParent(transform, false);
        line.anchorMin = new Vector2(0.47f, 0.02f);
        line.anchorMax = new Vector2(0.53f, 0.98f);
        line.offsetMin = line.offsetMax = Vector2.zero;
        stroke = line.gameObject.AddComponent<Image>();
        stroke.color = Color.black;
        stroke.raycastTarget = false;
    }

    public void SetShape(bool showRing, bool showStroke)
    {
        ring.enabled = showRing;
        stroke.enabled = showStroke;
    }
}
