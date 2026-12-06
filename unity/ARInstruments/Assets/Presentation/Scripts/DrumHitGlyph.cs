using UnityEngine;
using UnityEngine.UI;

// Draw the stroke and ring independently so the combined sign stays legible at any size.
public sealed class DrumHitGlyph : MaskableGraphic
{
    private bool ring;
    private bool stroke;

    public void SetShape(bool showRing, bool showStroke)
    {
        ring = showRing;
        stroke = showStroke;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        float radius = rectTransform.rect.width * 0.48f;
        float thickness = radius * 0.12f;
        if (ring)
        {
            const int segments = 64;
            for (int i = 0; i <= segments; i++)
            {
                float angle = i * (2f * Mathf.PI / segments);
                Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                mesh.AddVert(direction * radius, color, Vector2.zero);
                mesh.AddVert(direction * (radius - thickness), color, Vector2.zero);
                if (i == 0) continue;
                int end = i * 2;
                mesh.AddTriangle(end - 2, end - 1, end);
                mesh.AddTriangle(end, end - 1, end + 1);
            }
        }
        if (stroke)
        {
            int start = mesh.currentVertCount;
            float half = thickness / 2;
            mesh.AddVert(new Vector2(-half, -radius), color, Vector2.zero);
            mesh.AddVert(new Vector2(-half, radius), color, Vector2.zero);
            mesh.AddVert(new Vector2(half, radius), color, Vector2.zero);
            mesh.AddVert(new Vector2(half, -radius), color, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
