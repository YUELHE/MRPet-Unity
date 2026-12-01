using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

internal enum PetPhysicalEvent { LiftedByHair, Landed, HeadPatted, BodyPoked, BodyTickled, RapidPoked, Approached }
internal delegate void PetTurnCompleted(DeepSeekVoiceClient.Decision decision, string error, string transcript);

internal sealed partial class QuestVoiceSession : MonoBehaviour
{
    private const int MaxSeconds = 12;
    private const int SampleRate = 16000;
    private const string ModelPreference = "mrpet.voice.model";
    private const double TouchCooldown = 1.2;
    private const double ApproachCooldown = 10;
    private const double IdleSpeechDelay = 180;
    private const double IdleSpeechCooldown = 420;
    private static readonly PetPreview.Action[] IdleSpeechGestures =
        { PetPreview.Action.IdleStretch, PetPreview.Action.Curious, PetPreview.Action.IdleDaze, PetPreview.Action.IdleDance };

    private readonly DeepSeekVoiceClient client = new();
    private readonly Dictionary<PetPreview, Dictionary<PetPhysicalEvent, double>> physicalEventReadyAt = new();
    private readonly Dictionary<PetPreview, PhysicalReaction> physicalReactions = new();
    private readonly Dictionary<PetPreview, QuestSpeechBubble> speechBubbles = new();
    private QuestVoicePanel panel;
    private QuestOcclusionPreview scene;
    private PetPreview pet;
    private PetPreview captureTarget;
    private PetPreview requestTarget;
    private PetPreview queuedTarget;
    private string key = "";
    private string model;
    private AudioClip recording;
    private double captureStartedAt;
    private bool micTest;
    private bool busy;
    private bool prompted;
    private bool permissionPending;
    private bool inputFocused = true;
    private double hudUntil;
    private string queuedAction;
    private double queuedUntil;
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
    private bool queuedByAdb;
#endif
    private double lastInteractionTime;
    private double nextIdleSpeechAt;

    private sealed class PhysicalReaction
    {
        public Coroutine Routine;
        public Action Abort;
        public PetTurnCompleted Completed;
        public double StartedAt;
    }

    public bool SettingsOpen => panel != null && panel.SettingsOpen;
    internal bool CanAutoWalk(bool test) =>
        (inputFocused || test) && !SettingsOpen && !busy && physicalReactions.Count == 0 &&
        recording == null && !permissionPending;
    public bool DefersIdle(PetPreview character) =>
        character == captureTarget || character == requestTarget || character == queuedTarget ||
        physicalReactions.ContainsKey(character);

    public void Initialize(QuestOcclusionPreview preview)
    {
        scene = preview;
        pet = preview.Pet;
        RecordInteraction();
        model = PlayerPrefs.GetString(ModelPreference, DeepSeekVoiceClient.DefaultModel);
        if (model != DeepSeekVoiceClient.ProModel)
        {
            model = DeepSeekVoiceClient.DefaultModel;
        }
        TryReadKey();
        panel = new QuestVoicePanel(preview.Head, PetPreview.Appearances(), SaveKey, ChangeModel, CheckConnection,
            () => BeginCapture(true), CloseSettings, AddCharacter, SelectCharacter, RemoveCharacter);
        RefreshSettings();
        RefreshCharacters();
        OVRManager.InputFocusLost += OnFocusLost;
        OVRManager.InputFocusAcquired += OnFocusAcquired;
        Debug.Log("MRPet Voice: Quest voice controls ready.");
    }

    public void FocusPet(PetPreview target)
    {
        pet = target;
        RecordInteraction();
        RefreshCharacters();
    }

    public void RefreshCharacters() => panel.SetCharacters(scene.Characters, scene.Pet);

    public void ForgetCharacter(PetPreview character)
    {
        RecordInteraction();
        CancelPhysicalReaction(character, "角色已移除或更换。");
        physicalEventReadyAt.Remove(character);
        if (speechBubbles.Remove(character, out QuestSpeechBubble bubble))
        {
            bubble.Dispose();
        }
        if (captureTarget == character)
        {
            CancelCapture();
        }
        if (queuedTarget == character)
        {
            ClearQueuedAction();
        }
    }

    internal bool NotifyPhysicalEvent(PetPreview character, PetPhysicalEvent evt, PetTurnCompleted completed = null)
    {
        RecordInteraction();
        bool passive = evt is PetPhysicalEvent.Approached or PetPhysicalEvent.Landed;
        if (!isActiveAndEnabled || panel == null || character == null || !character.isActiveAndEnabled ||
            (busy && passive) || recording != null || permissionPending || (!inputFocused && completed == null) ||
            SettingsOpen || key.Length == 0)
        {
            return false;
        }

        double now = Time.unscaledTimeAsDouble;
        if (!physicalEventReadyAt.TryGetValue(character, out var ready))
        {
            ready = new Dictionary<PetPhysicalEvent, double>();
            physicalEventReadyAt.Add(character, ready);
        }
        if (ready.TryGetValue(evt, out double readyAt) && now < readyAt)
        {
            return false;
        }

        bool alreadySpeaking = physicalReactions.ContainsKey(character);
        if ((alreadySpeaking && passive) || (!alreadySpeaking && physicalReactions.Count >= 2)) return false;

        CancelPhysicalReaction(character, "已收到更新的互动。");
        ready[evt] = now + (evt == PetPhysicalEvent.Approached ? ApproachCooldown : TouchCooldown);
        var reaction = new PhysicalReaction { Completed = completed, StartedAt = now };
        physicalReactions.Add(character, reaction);
        Debug.Log($"MRPet Voice: physical event {evt} for {character.AvatarId} #{character.SceneNumber}.");
        reaction.Routine = StartCoroutine(RunPhysicalReaction(character, evt, reaction));
        return true;
    }

    private void CancelPhysicalReaction(PetPreview character, string reason)
    {
        if (!physicalReactions.Remove(character, out PhysicalReaction reaction)) return;
        reaction.Abort?.Invoke();
        StopCoroutine(reaction.Routine);
        reaction.Completed?.Invoke(null, reason, null);
    }

    private IEnumerator RunPhysicalReaction(PetPreview target, PetPhysicalEvent evt, PhysicalReaction reaction)
    {
        PetTurnCompleted completed = reaction.Completed;
        string avatarId = target.AvatarId;
        string situation = evt switch
        {
            PetPhysicalEvent.LiftedByHair => "用户用手捏住你的头发把你拎到了半空中，你的双脚离开了支撑面。",
            PetPhysicalEvent.Landed => "用户松开了你的头发，你从空中落下，双脚刚站稳。",
            PetPhysicalEvent.HeadPatted => "用户用手指轻轻摸了你的头。",
            PetPhysicalEvent.BodyPoked => "用户用手指轻戳了你的身体。",
            PetPhysicalEvent.BodyTickled => "用户把手指持续按在你身上，你被挠得发痒。",
            PetPhysicalEvent.RapidPoked => "用户短时间内连续戳了你三次，你有点烦恼。",
            PetPhysicalEvent.Approached => "用户刚走近你，你发现对方就在你旁边。",
            _ => throw new ArgumentOutOfRangeException(nameof(evt))
        };
        DeepSeekVoiceClient.Decision result = null;
        string error = null;
        yield return client.Decide(key, model, situation, target, null,
            (decision, failure) =>
            {
                result = decision;
                error = failure;
            }, PetTurnKind.PhysicalReaction, abort => reaction.Abort = abort);
        physicalReactions.Remove(target);
        if (result == null)
        {
            Debug.Log($"MRPet Voice: no physical reply for {evt}.");
            completed?.Invoke(null, error ?? "没有收到情境回复。", null);
        }
        else if (target != null && target.isActiveAndEnabled && target.AvatarId == avatarId &&
            isActiveAndEnabled && (inputFocused || completed != null) && !SettingsOpen)
        {
            ShowSpeech(target, result.reply, 7, completed != null);
            double latency = Time.unscaledTimeAsDouble - reaction.StartedAt;
            Debug.Log($"MRPet Voice: physical reply displayed for {evt} ({avatarId} #{target.SceneNumber}) in {latency:F2}s.");
            completed?.Invoke(result, null, null);
        }
        else
        {
            completed?.Invoke(null, "角色或头显焦点已改变，字幕已取消。", null);
        }
    }

    internal void RecordInteraction() => lastInteractionTime = Time.unscaledTimeAsDouble;

    internal bool UpdateIdleSpeech(bool canPlay, PetTurnCompleted completed = null)
    {
        double now = Time.unscaledTimeAsDouble;
        if (!canPlay || !isActiveAndEnabled || (!inputFocused && completed == null) || SettingsOpen || busy || recording != null ||
            permissionPending || physicalReactions.Count != 0 || queuedAction != null || pet == null || !pet.CanPlayDialogue ||
            now - lastInteractionTime < IdleSpeechDelay || now < nextIdleSpeechAt)
        {
            return false;
        }

        nextIdleSpeechAt = now + IdleSpeechCooldown;
        if (key.Length == 0)
        {
            PlayIdleSpeechGesture(pet);
            completed?.Invoke(null, null, null);
            return true;
        }

        busy = true;
        StartCoroutine(RunIdleSpeech(pet, lastInteractionTime, completed));
        return true;
    }

    private IEnumerator RunIdleSpeech(PetPreview target, double interactionAt, PetTurnCompleted completed)
    {
        string avatarId = target.AvatarId;
        const string situation = "[情境反馈：用户已经好几分钟没有和你说话或碰你了，可能正忙于别的事，你有些无聊。]";
        DeepSeekVoiceClient.Decision result = null;
        string error = null;
        yield return client.Decide(key, model, situation, target, scene.DescribeEnvironment(target),
            (decision, failure) =>
            {
                result = decision;
                error = failure;
            }, PetTurnKind.IdleSpeech);
        busy = false;
        if (target == null || target != pet || !target.isActiveAndEnabled || avatarId != target.AvatarId ||
            interactionAt != lastInteractionTime || !isActiveAndEnabled || (!inputFocused && completed == null) || SettingsOpen)
        {
            completed?.Invoke(null, "有新互动或头显焦点已改变，字幕已取消。", null);
            yield break;
        }

        PlayIdleSpeechGesture(target);
        if (result != null)
        {
            ShowSpeech(target, result.reply, 7, completed != null);
            Debug.Log($"MRPet Voice: idle speech reply displayed for {avatarId}.");
        }
        completed?.Invoke(result, error, null);
    }

    private static void PlayIdleSpeechGesture(PetPreview target)
    {
        foreach (var gesture in IdleSpeechGestures)
        {
            if (target.TryPlayDialogue(gesture))
            {
                Debug.Log($"MRPet Voice: idle speech gesture {target.AvatarId}/{gesture}.");
                break;
            }
        }
    }

    private void AddCharacter(string id)
    {
        panel.SetStatus(scene.AddCharacter(id) ? "角色已添加，并设为当前控制角色。" : "请先等桌宠落位，再添加角色。");
    }

    private void SelectCharacter(PetPreview character)
    {
        panel.SetStatus(scene.SelectCharacter(character) ? "已切换控制角色。" : "请等桌宠落位再切换控制角色。");
    }

    private void RemoveCharacter(PetPreview character)
    {
        if (scene.RemoveCharacter(character))
        {
            panel.SetStatus("角色已从场景移除。");
        }
    }

    public bool HandleInput(bool leftTouch, bool rightTouch, bool canPlay)
    {
        if (!inputFocused)
        {
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
            if (queuedByAdb && !SettingsOpen)
            {
                UpdateQueuedDialogue(canPlay);
            }
            panel.ShowHud(recording != null || Time.unscaledTimeAsDouble < hudUntil);
#endif
            return SettingsOpen;
        }

        if (leftTouch && OVRInput.GetDown(OVRInput.RawButton.LThumbstick, OVRInput.Controller.LTouch))
        {
            if (SettingsOpen) CloseSettings();
            else OpenSettings(true);
            return true;
        }

        if (!prompted && canPlay)
        {
            prompted = true;
            Notice("按下左摇杆打开角色菜单和语音设置", null, 9);
        }

        if (SettingsOpen)
        {
            panel.UpdatePointer(rightTouch);
            if (recording != null && micTest && Time.unscaledTimeAsDouble - captureStartedAt >= 2.5)
            {
                FinishCapture();
            }
            return true;
        }

        if (recording != null && !micTest)
        {
            if (!leftTouch)
            {
                CancelCapture();
                Notice("录音已取消", null);
            }
            else if (!OVRInput.Get(OVRInput.RawButton.LIndexTrigger, OVRInput.Controller.LTouch) ||
                Time.unscaledTimeAsDouble - captureStartedAt >= MaxSeconds)
            {
                FinishCapture();
            }
        }
        else if (leftTouch && OVRInput.GetDown(OVRInput.RawButton.LIndexTrigger, OVRInput.Controller.LTouch))
        {
            RecordInteraction();
            if (string.IsNullOrEmpty(key)) OpenSettings(false);
            else BeginCapture(false);
        }

        UpdateQueuedDialogue(canPlay);
        panel.ShowHud(recording != null || Time.unscaledTimeAsDouble < hudUntil);
        return SettingsOpen;
    }

    private void UpdateQueuedDialogue(bool canPlay)
    {
        if (queuedAction != null)
        {
            if (queuedTarget == null || Time.unscaledTimeAsDouble > queuedUntil)
            {
                ClearQueuedAction();
            }
            else if (canPlay && DeepSeekVoiceClient.TryResolve(queuedAction, queuedTarget, out var action) &&
                queuedTarget.TryPlayDialogue(action))
            {
                ClearQueuedAction();
            }
        }
    }

    private void OpenSettings(bool showCharacters)
    {
        RecordInteraction();
        CancelCapture();
        prompted = true;
        RefreshSettings();
        RefreshCharacters();
        panel.Open(showCharacters);
        Debug.Log("MRPet Voice: settings opened.");
    }

    private void CloseSettings()
    {
        RecordInteraction();
        CancelCapture();
        panel.Close();
    }

    private void RefreshSettings() => panel.SetConfiguration(!string.IsNullOrEmpty(key), model);

    private bool SaveKey(string candidate)
    {
        if (busy || physicalReactions.Count != 0)
        {
            panel.SetStatus("请等当前请求完成。");
            return false;
        }
        candidate = candidate.Trim();
        if (candidate.Length != 0 && !QuestVoicePanel.IsValidKey(candidate))
        {
            panel.SetStatus(QuestVoicePanel.KeyFormatError);
            return false;
        }
        try
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var store = new AndroidJavaClass("com.mrpet.voice.VoiceKeyStore");
            bool saved = candidate.Length == 0 ? store.CallStatic<bool>("clear", activity)
                : store.CallStatic<bool>("save", activity, candidate);
            if (!saved)
            {
                panel.SetStatus("头显未能保存 Key，请重试。");
                return false;
            }
#endif
        }
        catch (Exception)
        {
            panel.SetStatus("头显加密存储不可用，Key 未保存。");
            Debug.LogWarning("MRPet Voice: secure key save failed.");
            return false;
        }
        key = candidate;
        ClearQueuedAction();
        client.Clear();
        RefreshSettings();
        panel.SetStatus(key.Length > 0 ? "API Key 已保存。" : "API Key 已清除。");
        return true;
    }

    private void TryReadKey()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var store = new AndroidJavaClass("com.mrpet.voice.VoiceKeyStore");
            key = store.CallStatic<string>("read", activity) ?? "";
        }
        catch (Exception)
        {
            Debug.LogWarning("MRPet Voice: secure key read failed.");
        }
#endif
    }

    private void ChangeModel()
    {
        if (busy) return;
        model = model == DeepSeekVoiceClient.DefaultModel ? DeepSeekVoiceClient.ProModel : DeepSeekVoiceClient.DefaultModel;
        PlayerPrefs.SetString(ModelPreference, model);
        PlayerPrefs.Save();
        RefreshSettings();
    }

    private void CheckConnection()
    {
        if (busy || recording != null) return;
        if (key.Length == 0)
        {
            panel.SetStatus("请先填写 API Key。");
            return;
        }
        busy = true;
        panel.SetStatus("正在测试连接…");
        StartCoroutine(DeepSeekVoiceClient.CheckConnection(key, model, error =>
        {
            busy = false;
            panel.SetStatus(error ?? "DeepSeek 连接正常，所选模型可用。");
        }));
    }

    private void BeginCapture(bool test)
    {
        if (busy || recording != null || permissionPending) return;
        if (!test && pet == null)
        {
            Notice("请先在角色菜单里添加一个角色。", null);
            return;
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
        {
            permissionPending = true;
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ =>
            {
                permissionPending = false;
                ShowCaptureMessage("已允许麦克风，请再按一次。", test);
            };
            callbacks.PermissionDenied += _ =>
            {
                permissionPending = false;
                ShowCaptureMessage("麦克风未授权，可在头显应用权限中打开。", test);
            };
            callbacks.PermissionDeniedAndDontAskAgain += _ =>
            {
                permissionPending = false;
                ShowCaptureMessage("请在头显应用权限中打开麦克风。", test);
            };
            Permission.RequestUserPermission(Permission.Microphone, callbacks);
            ShowCaptureMessage("请允许 MRPet 使用麦克风。", test);
            return;
        }
#endif
        try
        {
            recording = Microphone.Start(null, false, MaxSeconds + 1, SampleRate);
        }
        catch (Exception)
        {
            recording = null;
        }
        if (recording == null)
        {
            ShowCaptureMessage("麦克风无法启动。", test);
            return;
        }
        micTest = test;
        captureTarget = test ? null : pet;
        captureStartedAt = Time.unscaledTimeAsDouble;
        if (!test) CancelPhysicalReaction(pet, "开始语音录音。");
        ShowCaptureMessage(test ? "正在测试，请说一句话…" : "正在听…", test);
        Debug.Log(test ? "MRPet Voice: local microphone test started." : "MRPet Voice: recording started.");
    }

    private void FinishCapture()
    {
        RecordInteraction();
        bool wasTest = micTest;
        PetPreview target = captureTarget;
        int frames = Microphone.GetPosition(null);
        int channels = recording.channels;
        int frequency = recording.frequency;
        float[] samples = frames > 0 ? new float[frames * channels] : null;
        bool captured = samples != null && recording.GetData(samples, 0);
        CancelCapture();
        if (!captured || frames < frequency / 5)
        {
            ShowCaptureMessage("录音太短或没有声音，请重试。", wasTest);
            return;
        }
        byte[] wav = QuestVoiceWav.Encode(samples, channels, frequency, out float peak);
        int durationMs = frames * 1000 / frequency;
        Debug.Log($"MRPet Voice: microphone capture {durationMs}ms at {frequency}Hz, signal={peak >= 0.008f}.");
        if (peak < 0.008f)
        {
            ShowCaptureMessage("没有检测到声音，请靠近后重试。", wasTest);
            return;
        }
        if (wasTest)
        {
            panel.SetStatus($"麦克风正常，检测到 {durationMs / 1000f:F1} 秒录音。");
            return;
        }
        if (target == null)
        {
            return;
        }
        busy = true;
        requestTarget = target;
        StartCoroutine(RunTurn(wav, target));
    }

    private IEnumerator RunTurn(byte[] wav, PetPreview target, PetTurnCompleted completed = null)
    {
        string speaker = target.AvatarId;
        ShowSpeech(target, "正在转写…", 22, completed != null);
        string transcript = null;
        string error = null;
        yield return DeepSeekVoiceClient.Transcribe(key, wav, (text, failure) =>
        {
            transcript = text;
            error = failure;
        });
        bool targetValid = IsSameSpeaker(target, speaker);
        if (error != null || !targetValid)
        {
            busy = false;
            requestTarget = null;
            string failure = targetValid ? error : "这次对话的角色已移除或更换。";
            if (targetValid) ShowSpeech(target, failure, 7, completed != null);
            else Notice(failure, null);
            completed?.Invoke(null, failure, null);
            yield break;
        }
        yield return RunDialogue(transcript, target, completed);
    }

    private IEnumerator RunDialogue(string transcript, PetPreview target, PetTurnCompleted completed)
    {
        string speaker = target.AvatarId;
        transcript = DeepSeekVoiceClient.Limit(transcript, 400);
        ShowSpeech(target, "你：" + DeepSeekVoiceClient.Limit(transcript, 95) + "\n正在想…", 22, completed != null);
        DeepSeekVoiceClient.Decision result = null;
        string error = null;
        yield return client.Decide(key, model, transcript, target, scene.DescribeEnvironment(target), (decision, failure) =>
        {
            result = decision;
            error = failure;
        });
        busy = false;
        requestTarget = null;
        bool targetValid = IsSameSpeaker(target, speaker);
        if (error != null || !targetValid)
        {
            string failure = targetValid ? error : "这次对话的角色已移除或更换。";
            if (targetValid) ShowSpeech(target, failure, 7, completed != null);
            else Notice(failure, null);
            completed?.Invoke(null, failure, transcript);
            yield break;
        }
        queuedAction = result.action;
        queuedTarget = queuedAction == null ? null : target;
        queuedUntil = Time.unscaledTimeAsDouble + 15;
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
        queuedByAdb = completed != null && queuedAction != null;
#endif
        ShowSpeech(target, result.reply, Mathf.Clamp(7f + result.reply.Length / 12f, 8f, 15f), completed != null);
        Debug.Log(result.action == null ? "MRPet Voice: dialogue reply ready." :
            $"MRPet Voice: dialogue selected {result.action}.");
        completed?.Invoke(result, null, transcript);
    }

    private static bool IsSameSpeaker(PetPreview target, string avatarId) =>
        target != null && target.isActiveAndEnabled && target.AvatarId == avatarId;

    private void ShowSpeech(PetPreview target, string text, float seconds, bool allowUnfocused)
    {
        if (target == null || string.IsNullOrWhiteSpace(text)) return;
        if (!speechBubbles.TryGetValue(target, out QuestSpeechBubble bubble))
        {
            bubble = new QuestSpeechBubble(transform, panel.SubtitleFont);
            speechBubbles.Add(target, bubble);
        }
        double now = Time.unscaledTimeAsDouble;
        bubble.Show(target, text, now, seconds, allowUnfocused);
        bubble.UpdatePose(target, scene.Head, now, inputFocused, SettingsOpen);
        hudUntil = 0;
        panel.ShowHud(false);
    }

    private void LateUpdate()
    {
        double now = Time.unscaledTimeAsDouble;
        foreach (var entry in speechBubbles)
        {
            entry.Value.UpdatePose(entry.Key, scene.Head, now, inputFocused, SettingsOpen);
        }
    }

    private void ShowCaptureMessage(string message, bool test)
    {
        if (test && SettingsOpen) panel.SetStatus(message);
        else Notice(message, null);
    }

    private void Notice(string line, string detail, float seconds = 7)
    {
        panel.SetHud(line, detail);
        hudUntil = Time.unscaledTimeAsDouble + seconds;
        panel.ShowHud(true);
    }

    private void CancelCapture()
    {
        if (recording == null) return;
        Microphone.End(null);
        Destroy(recording);
        recording = null;
        captureTarget = null;
        micTest = false;
    }

    private void ClearQueuedAction()
    {
        queuedAction = null;
        queuedTarget = null;
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
        queuedByAdb = false;
#endif
    }

    private void OnFocusLost()
    {
        inputFocused = false;
        RecordInteraction();
        if (recording != null)
        {
            bool test = micTest;
            CancelCapture();
            ShowCaptureMessage("焦点切换，录音已取消。", test);
        }
    }

    private void OnFocusAcquired()
    {
        inputFocused = true;
        RecordInteraction();
    }

    private void OnApplicationPause(bool paused) => RecordInteraction();

    private void OnDestroy()
    {
        OVRManager.InputFocusLost -= OnFocusLost;
        OVRManager.InputFocusAcquired -= OnFocusAcquired;
        CancelCapture();
        foreach (PhysicalReaction reaction in physicalReactions.Values)
        {
            reaction.Abort?.Invoke();
        }
        foreach (QuestSpeechBubble bubble in speechBubbles.Values)
        {
            bubble.Dispose();
        }
        panel?.Dispose();
    }
}
