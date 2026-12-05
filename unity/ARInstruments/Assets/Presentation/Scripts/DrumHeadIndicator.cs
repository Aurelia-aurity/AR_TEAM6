using UnityEngine;
using UnityEngine.UI;

/// <summary>Draws the inner strike zone and outer ring of one drum head.</summary>
public sealed class DrumHeadIndicator : MaskableGraphic
{
    private const int Segments = 64;
    private static readonly Color32 InnerIdle = new Color32(111, 133, 151, 255);
    private static readonly Color32 OuterIdle = new Color32(66, 87, 105, 255);
    private static readonly Color32 Lit = new Color32(255, 207, 89, 255);
    private bool innerHit;
    private float litUntil;

    public void Flash(bool inner)
    {
        innerHit = inner;
        litUntil = Time.unscaledTime + 0.25f;
        SetVerticesDirty();
    }

    public void Clear()
    {
        litUntil = 0f;
        SetVerticesDirty();
    }

    private void Update()
    {
        if (litUntil > 0f && Time.unscaledTime >= litUntil) Clear();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        Rect bounds = rectTransform.rect;
        Vector2 center = bounds.center;
        float radius = Mathf.Min(bounds.width, bounds.height) * 0.5f;
        Color32 inner = litUntil > 0f && innerHit ? Lit : InnerIdle;
        Color32 outer = litUntil > 0f && !innerHit ? Lit : OuterIdle;
        mesh.AddVert(center, inner, Vector2.zero);
        for (int i = 0; i < Segments; i++)
        {
            float angle = -2f * Mathf.PI * i / Segments;
            Vector2 offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            mesh.AddVert(center + offset * 0.55f, inner, Vector2.zero);
            mesh.AddVert(center + offset * 0.62f, outer, Vector2.zero);
            mesh.AddVert(center + offset, outer, Vector2.zero);
        }

        for (int i = 0; i < Segments; i++)
        {
            int start = 1 + i * 3;
            int next = 1 + (i + 1) % Segments * 3;
            mesh.AddTriangle(0, start, next);
            mesh.AddTriangle(start + 1, start + 2, next + 2);
            mesh.AddTriangle(start + 1, next + 2, next + 1);
        }
    }
}
