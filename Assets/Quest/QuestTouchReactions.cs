using UnityEngine;
using Action = PetPreview.Action;
using GripSample = QuestHandGrab.GripSample;

internal sealed class QuestTouchReactions
{
    private const float TouchDepth = 0.018f;
    private const float ReleaseDepth = 0.028f;
    private const float Dwell = 0.08f;
    private const float ReleaseDwell = 0.10f;
    private const float LongTouch = 0.55f;
    private const float RepeatWindow = 3f;

    private readonly PetPreview pet;
    private readonly System.Action<PetPreview, PetPhysicalEvent> notify;
    private readonly System.Action<PetPreview> focus;
    private readonly System.Action recordInteraction;
    private readonly Rect head;
    private readonly Rect body;
    private HandContact left;
    private HandContact right;
    private int taps;
    private float firstTapAt;
    private float nextHeadAt;
    private float nextBodyAt;
    private float nextAnnoyedAt;
    private float nextTicklishAt;
    private float nextCuriousAt;
    private float nextStartledAt;
    public string AvatarId { get; }

    public QuestTouchReactions(PetPreview pet, Rect hair, System.Action<PetPreview, PetPhysicalEvent> notify,
        System.Action<PetPreview> focus, System.Action recordInteraction)
    {
        this.pet = pet;
        this.notify = notify;
        this.focus = focus;
        this.recordInteraction = recordInteraction;
        AvatarId = pet.AvatarId;
        Rect authoredHead = pet.HeadRegion;
        head = Rect.MinMaxRect(Mathf.Min(authoredHead.xMin, hair.xMin), Mathf.Min(authoredHead.yMin, hair.yMin),
            Mathf.Max(authoredHead.xMax, hair.xMax), Mathf.Max(authoredHead.yMax, hair.yMax));
        body = pet.BodyRegion;
    }

    public void ResetContact()
    {
        left = right = default;
        taps = 0;
    }

    public void Update(GripSample leftHand, GripSample rightHand, bool allowed, bool leftTarget, bool rightTarget, float now)
    {
        if (!allowed)
        {
            ResetContact();
            return;
        }

        Sample leftSample = ReadHand(ref left, leftHand, leftTarget, now);
        Sample rightSample = ReadHand(ref right, rightHand, rightTarget, now);
        if (leftSample.Touching || rightSample.Touching)
        {
            recordInteraction();
        }
        bool headTap = leftSample.HeadTap || rightSample.HeadTap;
        bool bodyTap = leftSample.Body == ContactEvent.Tap || rightSample.Body == ContactEvent.Tap;
        if (headTap || bodyTap)
        {
            focus(pet);
        }

        if (taps > 0 && now - firstTapAt > RepeatWindow)
        {
            taps = 0;
        }

        if (headTap || bodyTap)
        {
            if (taps == 0)
            {
                firstTapAt = now;
            }
            taps++;
            if (taps == 3)
            {
                notify(pet, PetPhysicalEvent.RapidPoked);
            }
            else
            {
                notify(pet, headTap ? PetPhysicalEvent.HeadPatted : PetPhysicalEvent.BodyPoked);
            }
            if (taps >= 3 && React(Action.HeadAnnoyed, now, ref nextAnnoyedAt, 15f))
            {
                taps = 0;
                return;
            }
        }

        if (leftSample.Body == ContactEvent.Hold || rightSample.Body == ContactEvent.Hold)
        {
            notify(pet, PetPhysicalEvent.BodyTickled);
            if (React(Action.BodyTicklish, now, ref nextTicklishAt, 8f))
            {
                return;
            }
        }

        if (headTap)
        {
            React(Action.HeadShy, now, ref nextHeadAt, 5f);
        }
        else if (bodyTap)
        {
            React(Action.BodyHappy, now, ref nextBodyAt, 3f);
        }
        else if (leftSample.Startled || rightSample.Startled)
        {
            React(Action.Startled, now, ref nextStartledAt, 12f);
        }
        else if (leftSample.Hover || rightSample.Hover)
        {
            React(Action.Curious, now, ref nextCuriousAt, 10f);
        }
    }

    private bool React(Action action, float now, ref float next, float cooldown)
    {
        if (now < next || !pet.PlayReaction(action))
        {
            return false;
        }

        next = now + cooldown;
        Debug.Log($"MRPet Quest: {pet.AvatarId} #{pet.SceneNumber} hand reaction {action}.");
        return true;
    }

    public int ContactPriority(GripSample hand)
    {
        if (!hand.OpenForTouch) return 0;
        if (pet.IsInSpriteRegion(hand.Index, head, TouchDepth) ||
            pet.IsInSpriteRegion(hand.Index, body, TouchDepth)) return 4;
        if (pet.IsInSpriteRegion(hand.Index, head, ReleaseDepth) ||
            pet.IsInSpriteRegion(hand.Index, body, ReleaseDepth)) return 3;
        if (pet.IsInSpriteRegion(hand.Index, head, 0.10f)) return 2;
        return IsApproachingFast(hand) ? 1 : 0;
    }

    private Sample ReadHand(ref HandContact contact, GripSample hand, bool target, float now)
    {
        if (!hand.OpenForTouch)
        {
            contact = default;
            return default;
        }

        bool onHead = target && pet.IsInSpriteRegion(hand.Index, head, TouchDepth);
        bool onBody = target && pet.IsInSpriteRegion(hand.Index, body, TouchDepth);
        var headEvent = contact.Head.Update(onHead, target && pet.IsInSpriteRegion(hand.Index, head, ReleaseDepth), now);
        var bodyEvent = contact.Body.Update(onBody, target && pet.IsInSpriteRegion(hand.Index, body, ReleaseDepth), now);

        bool hover = target && !onHead && !onBody && pet.IsInSpriteRegion(hand.Index, head, 0.10f);
        contact.HoverSince = hover ? contact.HoverSince ?? now : null;
        bool noticed = contact.HoverSince.HasValue && now - contact.HoverSince.Value >= 3f;
        if (noticed)
        {
            contact.HoverSince = float.PositiveInfinity;
        }

        bool startled = target && !onHead && !onBody && IsApproachingFast(hand);
        return new Sample(headEvent == ContactEvent.Tap, bodyEvent, noticed, startled, onHead || onBody);
    }

    private bool IsApproachingFast(GripSample hand)
    {
        Vector3 toPet = pet.transform.position + Vector3.up * 0.12f - hand.Index;
        float distance = toPet.magnitude;
        return distance is > 0.085f and < 0.22f &&
            Vector3.Dot(hand.IndexVelocity, toPet / distance) > 1.1f;
    }

    private readonly struct Sample
    {
        public readonly bool HeadTap;
        public readonly ContactEvent Body;
        public readonly bool Hover;
        public readonly bool Startled;
        public readonly bool Touching;

        public Sample(bool headTap, ContactEvent body, bool hover, bool startled, bool touching)
        {
            HeadTap = headTap;
            Body = body;
            Hover = hover;
            Startled = startled;
            Touching = touching;
        }
    }

    private struct HandContact
    {
        public Contact Head;
        public Contact Body;
        public float? HoverSince;
    }

    private enum ContactEvent { None, Tap, Hold }

    private struct Contact
    {
        private bool armed;
        private bool tapped;
        private bool held;
        private float? clearSince;
        private float? touchSince;

        public ContactEvent Update(bool touching, bool nearby, float now)
        {
            if (!nearby)
            {
                clearSince ??= now;
                touchSince = null;
                if (now - clearSince.Value >= ReleaseDwell)
                {
                    armed = true;
                    tapped = held = false;
                }
                return ContactEvent.None;
            }

            clearSince = null;
            if (!touching || !armed)
            {
                touchSince = null;
                return ContactEvent.None;
            }

            touchSince ??= now;
            float elapsed = now - touchSince.Value;
            if (!tapped && elapsed >= Dwell)
            {
                tapped = true;
                return ContactEvent.Tap;
            }
            if (!held && elapsed >= LongTouch)
            {
                held = true;
                return ContactEvent.Hold;
            }
            return ContactEvent.None;
        }
    }
}
