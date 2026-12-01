using System;
using UnityEngine;

internal static class QuestWalkRoute
{
    internal delegate bool GroundProbe(Vector3 point, float level, out float height);
    internal const float WalkLength = 0.19f;
    internal const float HomeRadius = 0.43f;
    internal const float Footprint = 0.037f;
    private const float Spacing = 0.055f;
    private static readonly float[] DirectionOffsets = { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f };

    internal static bool TryFind(Vector3 start, Vector3 home, Vector3 heading, float level,
        GroundProbe ground, Func<Vector3, Vector3, float, bool> clear, out Vector3 destination)
    {
        foreach (float angle in DirectionOffsets)
        {
            Vector3 end = start + (Quaternion.AngleAxis(angle, Vector3.up) * heading) * WalkLength;
            Vector3 offset = end - home;
            offset.y = 0f;
            if (offset.sqrMagnitude <= HomeRadius * HomeRadius &&
                TrySegment(start, end, level, ground, clear, out float height))
            {
                end.y = height;
                destination = end;
                return true;
            }
        }
        destination = start;
        return false;
    }

    internal static bool TrySegment(Vector3 start, Vector3 end, float level, GroundProbe ground,
        Func<Vector3, Vector3, float, bool> clear, out float endHeight)
    {
        endHeight = level;
        Vector3 travel = end - start;
        travel.y = 0f;
        float distance = travel.magnitude;
        if (distance < 0.001f) return false;
        Vector3 direction = travel / distance;
        Vector3 margin = Vector3.Cross(Vector3.up, direction) * Footprint;
        Vector3 limit = end + direction * Footprint;
        if (!clear(start, limit, level)) return false;

        int samples = Mathf.CeilToInt(distance / Spacing);
        for (int i = 1; i <= samples; i++)
        {
            Vector3 point = start + travel * (i / (float)samples);
            if (!ground(point, level, out endHeight) || !ground(point + margin, level, out _) ||
                !ground(point - margin, level, out _)) return false;
        }
        return ground(limit, level, out _) && ground(limit + margin, level, out _) &&
            ground(limit - margin, level, out _);
    }
}
