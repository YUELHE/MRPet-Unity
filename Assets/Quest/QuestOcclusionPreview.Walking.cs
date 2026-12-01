using System;
using System.Collections;
using Meta.XR;
using Meta.XR.MRUtilityKit;
using UnityEngine;

public sealed partial class QuestOcclusionPreview
{
    private const float WalkSpeed = 0.11f;
    private const float WalkHeightTolerance = 0.028f;
    private const float NearbyPetClearance = 0.13f;
    private Coroutine walkRoutine;
    private PetPreview walkingPet;
    private bool walkUsesDepth;
    private double nextWalkAt = 10;
    private int nextWalkCharacter;
    private Action<bool, string> walkCompleted;

    private void PostponeWalk()
    {
        nextWalkAt = Time.unscaledTimeAsDouble + 8;
        StopWalk("Interaction interrupted the walk.");
    }

    private void UpdateAutomaticWalk(double now)
    {
        if (walkRoutine != null || now < nextWalkAt || depthSupportProbe != null ||
            !WalkingAllowed(false) || characters.Count == 0) return;

        nextWalkAt = now + 2;
        for (int i = 0; i < characters.Count; i++)
        {
            PetPreview candidate = characters[nextWalkCharacter++ % characters.Count];
            if (TryStartWalk(candidate, null)) return;
        }
    }

    private bool WalkingAllowed(bool test) =>
        placedFromHead && headTracked && !probingSurface && !(handGrab?.IsMoving ?? false) &&
        (voice?.CanAutoWalk(test) ?? true);

    private bool TryStartWalk(PetPreview character, Action<bool, string> completed)
    {
        if (character == null || !character.CanStartAutoWalk || walkRoutine != null ||
            depthSupportProbe != null || !WalkingAllowed(completed != null)) return false;
        bool depthAvailable = Depth.IsDepthAvailable && EnvironmentRaycastManager.IsSupported;
        MRUKRoom room = GetTrackedRoom();
        if (!depthAvailable && room == null) return false;

        walkingPet = character;
        walkCompleted = completed;
        walkUsesDepth = depthAvailable;
        if (depthAvailable) EnableDepthRaycaster();
        walkRoutine = StartCoroutine(Walk(character, room, completed != null));
        return true;
    }

    private void EnableDepthRaycaster()
    {
        if (raycaster == null && !Depth.TryGetComponent(out raycaster))
        {
            raycaster = Depth.gameObject.AddComponent<EnvironmentRaycastManager>();
        }
        raycaster.enabled = true;
    }

    private IEnumerator Walk(PetPreview character, MRUKRoom room, bool test)
    {
        yield return null;
        Vector3 start = character.transform.position;
        double deadline = Time.unscaledTimeAsDouble + 0.55;
        bool depthReady = IsWalkDepthReady(start);
        while (walkUsesDepth && !depthReady && Time.unscaledTimeAsDouble < deadline && WalkingAllowed(test))
        {
            yield return null;
            depthReady = IsWalkDepthReady(start);
        }

        float level = start.y - SurfaceClearance;
        string source = depthReady ? "depth" : "room";
        if (!WalkingAllowed(test) || !TryWalkGround(room, start, level, out level))
        {
            WalkFinished(false, "The character is not standing on a measured surface.");
            yield break;
        }

        SurfaceSample sample = surfaces[character];
        Vector3 home = sample.WalkHome ?? start;
        sample.WalkHome = home;
        Vector3 preferred = Quaternion.AngleAxis(UnityEngine.Random.Range(0, 8) * 45f, Vector3.up) *
            Vector3.Cross(Vector3.up, HorizontalLook());
        QuestWalkRoute.GroundProbe ground = (Vector3 point, float reference, out float actual) =>
            TryWalkGround(room, point, reference, out actual);
        Func<Vector3, Vector3, float, bool> clear = (from, to, reference) =>
            WalkClear(character, room, from, to, reference);
        if (!QuestWalkRoute.TryFind(start, home, preferred, level, ground, clear, out Vector3 destination))
        {
            WalkFinished(false, "No confirmed route around obstacles or edges.");
            yield break;
        }

        Vector3 target = destination + Vector3.up * SurfaceClearance;
        Vector3 direction = target - start;
        direction.y = 0f;
        direction.Normalize();
        Vector3 facing = HorizontalLook();
        var movement = new Vector2(Vector3.Dot(direction, Vector3.Cross(Vector3.up, facing)),
            Vector3.Dot(direction, facing));
        double verifyAt = Time.unscaledTimeAsDouble;
        Debug.Log($"MRPet Walk: {character.AvatarId} #{character.SceneNumber} started ({source}).");
        while ((target - character.transform.position).sqrMagnitude > 0.000004f)
        {
            if (!WalkingAllowed(test) || !character.CanContinueAutoWalk)
            {
                WalkFinished(false, "Interaction interrupted the walk.");
                yield break;
            }
            Vector3 position = character.transform.position;
            double now = Time.unscaledTimeAsDouble;
            if (now >= verifyAt)
            {
                Vector3 horizontalTarget = new(target.x, position.y, target.z);
                Vector3 ahead = Vector3.MoveTowards(position, horizontalTarget, 0.055f);
                if ((ahead - position).sqrMagnitude > 0.000004f &&
                    !QuestWalkRoute.TrySegment(position, ahead, level, ground, clear, out _))
                {
                    WalkFinished(false, "Route changed or left the measured surface.");
                    yield break;
                }
                verifyAt = now + 0.20;
            }
            character.SetMovement(movement);
            Vector3 next = Vector3.MoveTowards(position, target, WalkSpeed * Mathf.Min(Time.deltaTime, 0.05f));
            Vector3 delta = next - position;
            if (character == Pet)
            {
                placementOrigin += new Vector3(delta.x, 0f, delta.z);
                height += delta.y;
                Objects.position += delta;
            }
            else
            {
                character.transform.position = next;
            }
            sample.DepthContact = next - Vector3.up * SurfaceClearance;
            yield return null;
        }
        float metres = Vector3.Distance(start, character.transform.position);
        WalkFinished(true, FormattableString.Invariant($"Walked {metres:F3} m on {source} support."));
    }

    private bool IsWalkDepthReady(Vector3 position)
    {
        if (!walkUsesDepth) return false;
        raycaster.Raycast(new Ray(position + Vector3.up * 0.05f, Vector3.down),
            out EnvironmentRaycastHit hit, 0.10f);
        return hit.status != EnvironmentRaycastHitStatus.NotReady;
    }

    private bool TryWalkGround(MRUKRoom room, Vector3 point, float level, out float height)
    {
        height = level;
        point.y = level + 0.08f;
        var ray = new Ray(point, Vector3.down);
        const float range = 0.125f;
        if (walkUsesDepth)
        {
            if (raycaster.Raycast(ray, out EnvironmentRaycastHit depth, range))
            {
                height = depth.point.y;
                return depth.normal.y >= TableNormalMinY && Mathf.Abs(height - level) <= WalkHeightTolerance;
            }
            if (depth.status == EnvironmentRaycastHitStatus.NoHit) return false;
        }
        if (!QuestRoomContext.TryHitLevelSurface(room, ray, range, out RaycastHit hit, out _)) return false;
        height = hit.point.y;
        return Mathf.Abs(height - level) <= WalkHeightTolerance;
    }

    private bool WalkClear(PetPreview character, MRUKRoom room, Vector3 from, Vector3 end, float level)
    {
        Vector3 travel = end - from;
        travel.y = 0;
        float length = travel.magnitude;
        Vector3 direction = travel / length;
        foreach (PetPreview other in characters)
        {
            if (other == character || Mathf.Abs(other.transform.position.y - from.y) > 0.13f) continue;
            Vector3 offset = other.transform.position - from;
            offset.y = 0;
            Vector3 nearest = direction * Mathf.Clamp(Vector3.Dot(offset, direction), 0, length);
            if ((offset - nearest).sqrMagnitude < NearbyPetClearance * NearbyPetClearance) return false;
        }

        from.y = level + 0.055f;
        Vector3 margin = Vector3.Cross(Vector3.up, direction) * QuestWalkRoute.Footprint;
        return WalkRayClear(room, new Ray(from + margin, direction), length) &&
            WalkRayClear(room, new Ray(from - margin, direction), length) &&
            WalkRayClear(room, new Ray(from + Vector3.up * 0.07f, direction), length);
    }

    private bool WalkRayClear(MRUKRoom room, Ray ray, float length)
    {
        if (room != null && room.Raycast(ray, length, out _)) return false;
        if (!walkUsesDepth) return room != null;
        raycaster.Raycast(ray, out EnvironmentRaycastHit hit, length);
        return hit.status == EnvironmentRaycastHitStatus.NoHit ||
            (hit.status == EnvironmentRaycastHitStatus.NotReady && room != null);
    }

    private void StopWalk(string reason)
    {
        if (walkRoutine == null) return;
        StopCoroutine(walkRoutine);
        WalkFinished(false, reason);
    }

    private void WalkFinished(bool walked, string detail)
    {
        walkRoutine = null;
        if (walkUsesDepth && raycaster != null) raycaster.enabled = false;
        walkUsesDepth = false;
        if (walkingPet != null) walkingPet.SetMovement(Vector2.zero);
        walkingPet = null;
        nextWalkAt = Time.unscaledTimeAsDouble + (walked ? UnityEngine.Random.Range(10f, 18f) : 8f);
        var completed = walkCompleted;
        walkCompleted = null;
        if (walked || completed != null) Debug.Log($"MRPet Walk: {detail}");
        completed?.Invoke(walked, detail);
    }

#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
    internal void RunWalkTest(string argument, Action<bool, string> completed)
    {
        if (argument == "place" && Pet != null && CanStartGrab && headTracked)
        {
            StartCoroutine(PlaceWalkTestPet(Pet, completed));
            return;
        }
        else if (argument.Length == 0 && TryStartWalk(Pet, completed))
        {
            return;
        }
        completed(false, "The pet or surface detector is not ready.");
    }

    private IEnumerator PlaceWalkTestPet(PetPreview character, Action<bool, string> completed)
    {
        Vector3 viewer = Head.position;
        Vector3 forward = HorizontalLook();
        Vector3 center = character.transform.position + Vector3.up * 0.10f;
        var rays = new[]
        {
            new Ray(center, Vector3.down),
            new Ray(viewer, (forward - Vector3.up * 0.65f).normalized),
            new Ray(viewer, (forward - Vector3.up * 0.95f).normalized),
            new Ray(viewer, (forward - Vector3.up * 0.38f).normalized),
            new Ray(viewer, (Quaternion.AngleAxis(-24f, Vector3.up) * forward - Vector3.up * 0.72f).normalized),
            new Ray(viewer, (Quaternion.AngleAxis(24f, Vector3.up) * forward - Vector3.up * 0.72f).normalized)
        };
        foreach (Ray ray in rays)
        {
            if (character == null || !CanStartGrab || !headTracked) break;
            Vector3? hit = null;
            bool finished = false;
            if (!TryProbeSurface(ray, 2.2f, result =>
                {
                    hit = result;
                    finished = true;
                })) continue;
            yield return new WaitUntil(() => finished);
            if (!hit.HasValue || character == null) continue;
            PlaceCharacterOnSurface(character, hit);
            completed(true, "Placed on measured support.");
            yield break;
        }
        completed(false, "No visible level surface could be measured.");
    }
#endif
}
