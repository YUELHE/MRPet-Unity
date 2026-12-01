using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(QuestOcclusionPreview))]
public sealed class QuestHandGrab : MonoBehaviour
{
    private const float ContactDepth = 0.018f;
    private const float MaxPinchSpan = 0.075f;
    private const float PinchContactWindow = 0.28f;
    private const float ReleaseDebounce = 0.05f;
    private const float TrackingGrace = 0.18f;
    private const float DropProbeHeight = 0.045f;
    private const float DropSnapRange = 0.6f;
    private const float Gravity = 9.81f;

    public OVRHand LeftHand;
    public OVRHand RightHand;

    private enum GrabState { Resting, Held, Probing, Falling }

    private GrabState state;
    private QuestOcclusionPreview preview;
    private PetPreview grabbedPet;
    private TrackedHand left;
    private TrackedHand right;
    private TrackedHand holdingHand;
    private Vector3 localGrip;
    private float gripFraction;
    private float lastPinchTime;
    private float landingY;
    private float fallSpeed;
    private readonly Dictionary<PetPreview, QuestTouchReactions> touchReactions = new();

    public bool IsMoving => state != GrabState.Resting;
    public PetPreview MovingPet => grabbedPet;

    private void Awake()
    {
        preview = GetComponent<QuestOcclusionPreview>();
        left = new TrackedHand(LeftHand, "left");
        right = new TrackedHand(RightHand, "right");
    }

    private void OnDisable()
    {
        holdingHand = null;
        state = GrabState.Resting;
        if (grabbedPet != null)
        {
            grabbedPet.Land();
            grabbedPet = null;
        }
        foreach (QuestTouchReactions reactions in touchReactions.Values)
        {
            reactions.ResetContact();
        }
    }

    public void UpdateGrab()
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        GripSample leftSample = left.Read();
        GripSample rightSample = right.Read();
        switch (state)
        {
            case GrabState.Resting:
                if (preview.CanStartGrab && !TryGrab(left, leftSample))
                {
                    TryGrab(right, rightSample);
                }
                break;
            case GrabState.Held:
                UpdateHeld(holdingHand == left ? leftSample : rightSample);
                break;
            case GrabState.Falling:
                Fall();
                break;
        }

        UpdateTouchReactions(leftSample, rightSample, preview.CanStartGrab, Time.unscaledTime);
    }

    internal void ForgetCharacter(PetPreview character)
    {
        touchReactions.Remove(character);
        if (grabbedPet == character)
        {
            holdingHand = null;
            grabbedPet = null;
            state = GrabState.Resting;
        }
    }

    private void UpdateTouchReactions(GripSample left, GripSample right, bool allowed, float now)
    {
        foreach (PetPreview character in preview.Characters)
        {
            if (!touchReactions.TryGetValue(character, out QuestTouchReactions reactions) ||
                reactions.AvatarId != character.AvatarId)
            {
                touchReactions[character] = new QuestTouchReactions(character, character.HairRegion,
                    preview.NotifyPhysicalEvent, preview.InteractWithCharacter, preview.RecordInteraction);
            }
        }
        PetPreview leftTarget = allowed ? FindTouchTarget(left) : null;
        PetPreview rightTarget = allowed ? FindTouchTarget(right) : null;
        foreach (PetPreview character in preview.Characters)
        {
            touchReactions[character].Update(left, right, allowed && character != grabbedPet,
                character == leftTarget, character == rightTarget, now);
        }
    }

    private PetPreview FindTouchTarget(GripSample hand)
    {
        PetPreview target = null;
        int bestPriority = 0;
        float closest = float.PositiveInfinity;
        foreach (PetPreview character in preview.Characters)
        {
            if (character == grabbedPet) continue;
            int priority = touchReactions[character].ContactPriority(hand);
            if (priority == 0 || priority < bestPriority) continue;
            float distance = (hand.Index - character.HairCenter).sqrMagnitude;
            if (priority > bestPriority || distance < closest)
            {
                target = character;
                bestPriority = priority;
                closest = distance;
            }
        }
        return target;
    }

    private bool TryGrab(TrackedHand hand, GripSample sample)
    {
        if (!sample.CanGrab)
        {
            return false;
        }

        float separation = Vector3.Distance(sample.Thumb, sample.Index);
        PetPreview target = separation <= MaxPinchSpan
            ? preview.FindGripTarget(sample.Thumb, sample.Index, ContactDepth, out gripFraction) : null;
        if (target == null)
        {
            if (sample.JustPinched)
            {
                Debug.Log($"MRPet Quest: {hand.Side} pinch has no hair contact (tipGap={separation:F3}m).");
            }
            return false;
        }

        preview.InteractWithCharacter(target);
        grabbedPet = target;
        localGrip = target.transform.InverseTransformPoint(Vector3.Lerp(sample.Thumb, sample.Index, gripFraction));
        target.BeginLift();
        holdingHand = hand;
        lastPinchTime = Time.unscaledTime;
        state = GrabState.Held;
        Debug.Log($"MRPet Quest: grabbed {target.AvatarId} by the hair ({hand.Side}, tipGap={separation:F3}m, " +
            $"controller focus {preview.Pet?.AvatarId ?? "none"}).");
        preview.NotifyPhysicalEvent(target, PetPhysicalEvent.LiftedByHair);
        return true;
    }

    private void UpdateHeld(GripSample sample)
    {
        float now = Time.unscaledTime;
        if (sample.Pinched)
        {
            Transform pet = grabbedPet.transform;
            lastPinchTime = now;
            Vector3 gripPosition = Vector3.Lerp(sample.Thumb, sample.Index, gripFraction) - pet.TransformVector(localGrip);
            pet.position = Vector3.Lerp(pet.position, gripPosition, 1f - Mathf.Exp(-32f * Time.deltaTime));
            return;
        }

        float grace = sample.Tracked ? ReleaseDebounce : TrackingGrace;
        if (now - lastPinchTime >= grace)
        {
            Release();
        }
    }

    private void Release()
    {
        holdingHand = null;
        state = GrabState.Probing;
        var ray = new Ray(grabbedPet.transform.position + Vector3.up * DropProbeHeight, Vector3.down);
        if (!preview.TryProbeSurface(ray, DropSnapRange + DropProbeHeight, BeginFall))
        {
            BeginFall(null);
        }
    }

    private void BeginFall(Vector3? surface)
    {
        if (state != GrabState.Probing)
        {
            return;
        }

        landingY = Mathf.Max(0f, surface?.y ?? 0f) + preview.SurfaceClearance;
        preview.RecordSurfaceContact(grabbedPet, surface);
        fallSpeed = 0f;
        state = GrabState.Falling;
        Debug.Log(surface.HasValue ? "MRPet Quest: released above a detected surface." :
            "MRPet Quest: no nearby level surface at release, using the tracking floor.");
    }

    private void Fall()
    {
        Transform pet = grabbedPet.transform;
        float step = Time.deltaTime;
        Vector3 position = pet.position;
        position.y = Mathf.Max(landingY, position.y - fallSpeed * step - 0.5f * Gravity * step * step);
        fallSpeed += Gravity * step;
        pet.position = position;
        if (position.y <= landingY)
        {
            state = GrabState.Resting;
            grabbedPet.Land();
            Debug.Log($"MRPet Quest: {grabbedPet.AvatarId} landed.");
            preview.NotifyPhysicalEvent(grabbedPet, PetPhysicalEvent.Landed);
            grabbedPet = null;
        }
    }

    internal readonly struct GripSample
    {
        public readonly bool Tracked;
        public readonly bool Pinched;
        public readonly bool JustPinched;
        public readonly bool CanGrab;
        public readonly bool OpenForTouch;
        public readonly Vector3 Thumb;
        public readonly Vector3 Index;
        public readonly Vector3 IndexVelocity;

        public GripSample(bool pinched, bool justPinched, bool canGrab, bool openForTouch, Vector3 thumb, Vector3 index,
            Vector3 indexVelocity)
        {
            Tracked = true;
            Pinched = pinched;
            JustPinched = justPinched;
            CanGrab = canGrab;
            OpenForTouch = openForTouch;
            Thumb = thumb;
            Index = index;
            IndexVelocity = indexVelocity;
        }
    }

    private sealed class TrackedHand
    {
        private readonly OVRHand hand;
        private readonly OVRSkeleton skeleton;
        private bool armed;
        private bool wasRawPinching;
        private bool wasTracked;
        private float contactDeadline = float.NegativeInfinity;
        private Vector3 lastIndex;
        private float lastIndexAt = float.NegativeInfinity;
        public readonly string Side;

        public TrackedHand(OVRHand hand, string side)
        {
            this.hand = hand;
            skeleton = hand.GetComponent<OVRSkeleton>();
            Side = side;
        }

        public GripSample Read()
        {
            bool pinched = hand.GetFingerIsPinching(OVRHand.HandFinger.Index);
            if (pinched != wasRawPinching || (pinched && hand.IsTracked != wasTracked))
            {
                Debug.Log($"MRPet Quest: {Side} hand pinch={pinched} tracked={hand.IsTracked} " +
                    $"highConfidence={hand.IsDataHighConfidence} skeleton={skeleton.IsDataValid} " +
                    $"systemGesture={hand.IsSystemGestureInProgress} armed={armed}.");
            }
            wasRawPinching = pinched;
            wasTracked = hand.IsTracked;

            if (!hand.IsTracked || !hand.IsDataHighConfidence || hand.IsSystemGestureInProgress ||
                !skeleton.IsDataValid || !TryReadTips(out Vector3 thumb, out Vector3 index))
            {
                armed = false;
                contactDeadline = float.NegativeInfinity;
                lastIndexAt = float.NegativeInfinity;
                return default;
            }

            bool justPinched = armed && pinched;
            armed = !pinched;
            float now = Time.unscaledTime;
            if (justPinched)
            {
                contactDeadline = now + PinchContactWindow;
            }
            bool openForTouch = !pinched && hand.GetFingerPinchStrength(OVRHand.HandFinger.Index) < 0.5f;
            float sampleInterval = now - lastIndexAt;
            Vector3 velocity = sampleInterval > 0f && sampleInterval < 0.08f
                ? (index - lastIndex) / sampleInterval : Vector3.zero;
            lastIndex = index;
            lastIndexAt = now;
            return new GripSample(pinched, justPinched, pinched && now <= contactDeadline, openForTouch, thumb, index,
                velocity);
        }

        private bool TryReadTips(out Vector3 thumb, out Vector3 index)
        {
            thumb = index = default;
            bool thumbFound = false;
            bool indexFound = false;
            var bones = skeleton.Bones;
            for (int i = 0; i < bones.Count && !(thumbFound && indexFound); i++)
            {
                var bone = bones[i];
                if (bone.Id == OVRSkeleton.BoneId.Hand_ThumbTip || bone.Id == OVRSkeleton.BoneId.XRHand_ThumbTip)
                {
                    thumb = bone.Transform.position;
                    thumbFound = true;
                }
                else if (bone.Id == OVRSkeleton.BoneId.Hand_IndexTip || bone.Id == OVRSkeleton.BoneId.XRHand_IndexTip)
                {
                    index = bone.Transform.position;
                    indexFound = true;
                }
            }

            return thumbFound && indexFound;
        }
    }
}
