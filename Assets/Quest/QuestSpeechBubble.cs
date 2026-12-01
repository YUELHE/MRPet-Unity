using System;
using UnityEngine;
using UnityEngine.UI;

internal sealed class QuestSpeechBubble : IDisposable
{
    private const float HorizontalPadding = 16f;
    private const float VerticalPadding = 10f;
    private const float PopDuration = 0.24f;
    private const float FadeDuration = 0.45f;
    private readonly RectTransform root;
    private readonly CanvasGroup group;
    private readonly Text label;
    private string speaker;
    private double shownAt;
    private double expiresAt;
    private bool allowUnfocused;

    internal bool Visible => root.gameObject.activeInHierarchy;

    internal QuestSpeechBubble(Transform owner, Font font)
    {
        var gameObject = new GameObject("角色气泡", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        root = (RectTransform)gameObject.transform;
        root.SetParent(owner, false);
        root.pivot = new Vector2(0.5f, 0f);
        var canvas = gameObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 9;
        canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.None;
        group = gameObject.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        var paper = new GameObject("漫画白泡", typeof(RectTransform), typeof(QuestComicBubbleGraphic))
            .GetComponent<QuestComicBubbleGraphic>();
        RectTransform plate = paper.rectTransform;
        plate.SetParent(root, false);
        plate.anchorMin = Vector2.zero;
        plate.anchorMax = Vector2.one;
        plate.offsetMin = plate.offsetMax = Vector2.zero;
        paper.raycastTarget = false;

        label = new GameObject("气泡字幕", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
        RectTransform text = label.rectTransform;
        text.SetParent(root, false);
        text.anchorMin = text.anchorMax = new Vector2(0.5f, 0f);
        text.pivot = new Vector2(0.5f, 0f);
        text.anchoredPosition = Vector2.up * (QuestComicBubbleGraphic.TailHeight + VerticalPadding);
        label.font = font;
        label.fontSize = 27;
        label.color = new Color32(35, 44, 65, 255);
        label.alignment = TextAnchor.MiddleCenter;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.supportRichText = false;
        label.raycastTarget = false;
        root.gameObject.SetActive(false);
    }

    internal void Show(PetPreview pet, string speech, double now, float seconds, bool unfocused)
    {
        speaker = pet.AvatarId;
        allowUnfocused = unfocused;
        shownAt = now;
        expiresAt = now + seconds;
        label.text = speech;
        float width = Mathf.Clamp(Mathf.Ceil(label.preferredWidth) + HorizontalPadding * 2f, 105f, 392f);
        RectTransform text = label.rectTransform;
        text.sizeDelta = new Vector2(width - HorizontalPadding * 2f, 0f);
        float textHeight = Mathf.Ceil(label.preferredHeight) + 2f;
        text.sizeDelta = new Vector2(text.sizeDelta.x, textHeight);
        root.sizeDelta = new Vector2(width, textHeight + VerticalPadding * 2f + QuestComicBubbleGraphic.TailHeight);
    }

    internal void UpdatePose(PetPreview pet, Transform head, double now, bool inputFocused, bool menuOpen)
    {
        bool active = !menuOpen && (inputFocused || allowUnfocused) && now < expiresAt &&
            pet != null && pet.isActiveAndEnabled && pet.AvatarId == speaker;
        if (active)
        {
            Vector3 anchor = pet.SpeechAnchor + Vector3.up * 0.014f;
            Vector3 towardBubble = anchor - head.position;
            active = Vector3.Dot(head.forward, towardBubble) > 0.08f;
            if (active)
            {
                float progress = Mathf.Clamp01((float)(now - shownAt) / PopDuration);
                float pop = progress < 0.72f
                    ? Mathf.Lerp(0.82f, 1.035f, 1f - Mathf.Pow(1f - progress / 0.72f, 2f))
                    : Mathf.Lerp(1.035f, 1f, (progress - 0.72f) / 0.28f);
                anchor += Vector3.up * Mathf.Lerp(-0.012f, 0f, progress);
                float scale = Mathf.Clamp(towardBubble.magnitude * 0.00052f, 0.00038f, 0.00115f);
                root.SetPositionAndRotation(anchor, Quaternion.LookRotation(towardBubble, head.up));
                root.localScale = Vector3.one * (scale * pop);
                group.alpha = Mathf.Clamp01((float)(expiresAt - now) / FadeDuration);
            }
        }
        if (root.gameObject.activeSelf != active)
        {
            root.gameObject.SetActive(active);
        }
    }

    public void Dispose()
    {
        if (root != null)
        {
            root.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(root.gameObject);
        }
    }
}
