using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class QuestComicBubbleGraphic : MaskableGraphic
{
    internal const float TailHeight = 13f;
    private const float CornerRadius = 17f;
    private const float Outline = 2.4f;
    private static readonly Color32 Ink = new(39, 48, 68, 255);
    private static readonly Color32 Paper = new(255, 253, 250, 255);
    private readonly List<Vector2> outline = new(24);

    private QuestComicBubbleGraphic()
    {
        useLegacyMeshGeneration = false;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        Rect rect = rectTransform.rect;
        rect.yMin += TailHeight;
        Rect shadow = rect;
        shadow.position += new Vector2(2.6f, -2.8f);
        AddPanel(mesh, shadow, 0f, Ink);
        AddPanel(mesh, rect, 0f, Ink);
        AddPanel(mesh, rect, Outline, Paper);
    }

    private void AddPanel(VertexHelper mesh, Rect rect, float inset, Color32 fill)
    {
        float left = rect.xMin + inset;
        float right = rect.xMax - inset;
        float bottom = rect.yMin + inset;
        float top = rect.yMax - inset;
        float radius = CornerRadius - inset;
        float middle = rect.center.x;
        outline.Clear();
        AddCorner(new Vector2(right - radius, bottom + radius), radius, -90);
        AddCorner(new Vector2(right - radius, top - radius), radius, 0);
        AddCorner(new Vector2(left + radius, top - radius), radius, 90);
        AddCorner(new Vector2(left + radius, bottom + radius), radius, 180);
        outline.Add(new Vector2(middle - 9f + inset, bottom));
        outline.Add(new Vector2(middle - 2f, rect.yMin - TailHeight + inset * 1.9f));
        outline.Add(new Vector2(middle + 10f - inset, bottom));

        int center = mesh.currentVertCount;
        mesh.AddVert(rect.center, fill, Vector2.zero);
        foreach (Vector2 point in outline)
        {
            mesh.AddVert(point, fill, Vector2.zero);
        }
        for (int i = 0; i < outline.Count; i++)
        {
            mesh.AddTriangle(center, center + 1 + (i + 1) % outline.Count, center + 1 + i);
        }
    }

    private void AddCorner(Vector2 center, float radius, int firstAngle)
    {
        for (int step = 0; step <= 5; step++)
        {
            float angle = (firstAngle + step * 18f) * Mathf.Deg2Rad;
            outline.Add(center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
        }
    }
}
