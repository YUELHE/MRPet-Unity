using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using Labels = Meta.XR.MRUtilityKit.MRUKAnchor.SceneLabels;

internal static class QuestRoomContext
{
    private const float FlatNormalMinY = 0.9397f;
    private const float SupportProbeLift = 0.035f;
    private const float DepthContactRadius = 0.14f;
    private const float AnchorHeightTolerance = 0.07f;
    private static readonly LabelFilter SupportFilter = new(
        Labels.FLOOR | Labels.TABLE | Labels.COUCH | Labels.BED | Labels.STORAGE | Labels.OTHER);

    internal readonly struct Surface
    {
        public readonly float Height;
        public readonly Labels? Label;

        public Surface(float height, Labels? label)
        {
            Height = height;
            Label = label;
        }
    }

    internal static bool TryHitLevelSurface(MRUKRoom room, Ray ray, float range, out RaycastHit hit,
        out MRUKAnchor anchor)
    {
        hit = default;
        anchor = null;
        return room != null && room.Raycast(ray, range, SupportFilter, out hit, out anchor) &&
            hit.normal.y >= FlatNormalMinY;
    }

    internal static Surface ResolveSupport(MRUKRoom room, Vector3 feet, Vector3? depthContact)
    {
        var ray = new Ray(feet + Vector3.up * SupportProbeLift, Vector3.down);
        bool found = TryHitLevelSurface(room, ray, 3.5f, out RaycastHit hit, out MRUKAnchor anchor);
        if (depthContact is { } depth && depth.y <= feet.y + SupportProbeLift &&
            Vector3.ProjectOnPlane(depth - feet, Vector3.up).sqrMagnitude <= DepthContactRadius * DepthContactRadius &&
            (!found || depth.y >= hit.point.y - AnchorHeightTolerance))
        {
            Labels? label = found && Mathf.Abs(depth.y - hit.point.y) <= AnchorHeightTolerance ? anchor.Label : null;
            return new Surface(depth.y, label);
        }

        return found ? new Surface(hit.point.y, anchor.Label) : new Surface(0f, Labels.FLOOR);
    }

    internal static string Describe(MRUKRoom room, Surface surface, Vector3 feet, bool held, float petHeight,
        Vector3 viewer, Vector3 viewerForward)
    {
        Vector3 toPet = feet + Vector3.up * (0.5f * petHeight) - viewer;
        Vector3 horizontal = Vector3.ProjectOnPlane(toPet, Vector3.up);
        float alignment = Vector3.Dot(horizontal.normalized, Vector3.ProjectOnPlane(viewerForward, Vector3.up).normalized);
        string facing = alignment > 0.75f ? "用户大致朝向你" : alignment < -0.55f ? "用户大致背向你" : "你在用户的侧方";
        string location = SurfaceName(surface.Label) switch
        {
            "地面" => "地面",
            string name => FormattableString.Invariant($"离追踪地面约 {Mathf.Max(0f, surface.Height):0.00} 米的{name}")
        };
        string position = held || feet.y - surface.Height > 0.05f
            ? $"你在{location}上方"
            : $"你站在{location}上";
        string description = FormattableString.Invariant($"{position}，离用户约 {toPet.magnitude:0.00} 米。{facing}。");

        if (room == null)
        {
            return description;
        }

        Labels labels = 0;
        foreach (MRUKAnchor anchor in room.Anchors)
        {
            labels |= anchor.Label;
        }
        var furnishings = new List<string>(4);
        if ((labels & Labels.TABLE) != 0) furnishings.Add("桌面");
        if ((labels & Labels.COUCH) != 0) furnishings.Add("沙发");
        if ((labels & Labels.BED) != 0) furnishings.Add("床");
        if ((labels & Labels.WALL_FACE) != 0) furnishings.Add("墙面");
        return furnishings.Count == 0 ? description : description + "这个空间可识别到" + string.Join("、", furnishings) + "。";
    }

    private static string SurfaceName(Labels? label)
    {
        if (label is null) return "水平表面";
        Labels value = label.Value;
        if ((value & Labels.FLOOR) != 0) return "地面";
        if ((value & Labels.TABLE) != 0) return "桌面";
        if ((value & Labels.COUCH) != 0) return "沙发座面";
        if ((value & Labels.BED) != 0) return "床面";
        if ((value & Labels.STORAGE) != 0) return "柜面";
        return "水平表面";
    }
}
