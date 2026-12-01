#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

internal sealed partial class QuestVoiceSession
{
    private const string TestWav = "mrpet-test.wav";
    private const int MaxTestWavBytes = 1024 * 1024;

    [Serializable]
    internal sealed class AdbVoiceState
    {
        public bool keyConfigured;
        public string selectedModel;
        public bool busy;
        public bool focused;
        public bool menuOpen;
        public bool hudVisible;
        public int[] bubbleOwners;
    }

    internal int[] AdbBubbleOwners() => speechBubbles.Where(entry => entry.Value.Visible)
        .Select(entry => entry.Key.SceneNumber).OrderBy(number => number).ToArray();

    internal AdbVoiceState GetAdbVoiceState() => new()
    {
        keyConfigured = key.Length > 0,
        selectedModel = model,
        busy = busy || physicalReactions.Count != 0 || recording != null,
        focused = inputFocused,
        menuOpen = SettingsOpen,
        hudVisible = panel != null && panel.AdbHudVisible,
        bubbleOwners = AdbBubbleOwners()
    };

    internal void AdbCloseSettings()
    {
        if (SettingsOpen) CloseSettings();
    }

    internal bool AdbShowHud()
    {
        if (SettingsOpen) return false;
        if (pet != null)
        {
            ShowSpeech(pet, "这是一条本地字幕。", 12, true);
            return speechBubbles[pet].Visible;
        }
        Notice("MRPet USB 测试", "这是一条本地字幕。", 12);
        return panel.AdbHudVisible;
    }

    internal void RunAdbVoiceTest(string command, string argument, PetTurnCompleted completed)
    {
        if (SettingsOpen || busy || recording != null || permissionPending)
        {
            completed(null, "头显需要保持在应用内，且当前没有录音、请求或打开的菜单。", null);
            return;
        }
        if (command != "idle" && key.Length == 0)
        {
            completed(null, "请在头显的语音设置中保存 API Key。", null);
            return;
        }
        if (command == "connect")
        {
            busy = true;
            RecordInteraction();
            StartCoroutine(DeepSeekVoiceClient.CheckConnection(key, model, error =>
            {
                busy = false;
                completed(null, error, null);
            }));
            return;
        }
        if (pet == null)
        {
            completed(null, "请先选择一个角色。", null);
            return;
        }

        int separator = argument.IndexOf('-');
        PetPreview other = null;
        if (separator >= 0 && command is "ask" or "event")
        {
            string avatar = argument.Substring(separator + 1);
            other = scene.Characters.FirstOrDefault(character => character.AvatarId == avatar && character != pet);
            if (other == null || !scene.CanStartGrab)
            {
                completed(null, "另一个角色尚未准备好。", null);
                return;
            }
            argument = argument.Substring(0, separator);
        }
        switch (command)
        {
            case "ask":
                string prompt = argument switch
                {
                    "greet" => "你好，请用一句话打个招呼。",
                    "room" => "你现在在哪里？离我多远？只说你知道的情况。",
                    "wave" => "请挥手和我打招呼。",
                    "dance" => "请跳一小段舞。",
                    _ => null
                };
                if (prompt == null)
                {
                    completed(null, "可用问句是 greet、room、wave、dance。", null);
                    return;
                }
                RecordInteraction();
                busy = true;
                requestTarget = pet;
                StartCoroutine(RunDialogue(prompt, pet, completed));
                if (other != null) scene.InteractWithCharacter(other);
                break;
            case "asr":
                if (!TryReadTestWav(out byte[] wav))
                {
                    completed(null, "请将有效 WAV 放到应用外部数据目录的 mrpet-test.wav，文件限 1 MB。", null);
                    return;
                }
                RecordInteraction();
                busy = true;
                requestTarget = pet;
                StartCoroutine(RunTurn(wav, pet, completed));
                break;
            case "event":
                if (!Enum.TryParse(argument, out PetPhysicalEvent evt) ||
                    !Enum.IsDefined(typeof(PetPhysicalEvent), evt) || evt.ToString() != argument)
                {
                    completed(null, "未知的物理事件。", null);
                    return;
                }
                PetPreview target = other ?? pet;
                if (evt is not (PetPhysicalEvent.Approached or PetPhysicalEvent.Landed))
                {
                    scene.InteractWithCharacter(target);
                }
                PlayAdbReaction(target, evt);
                if (!NotifyPhysicalEvent(target, evt, completed))
                {
                    completed(null, "当前不能发送该事件，或该事件仍在冷却。", null);
                }
                break;
            case "idle":
                double previousInteraction = lastInteractionTime;
                lastInteractionTime = Time.unscaledTimeAsDouble - IdleSpeechDelay;
                if (!UpdateIdleSpeech(true, completed))
                {
                    lastInteractionTime = previousInteraction;
                    completed(null, "角色当前不可搭话，或主动搭话仍在冷却。", null);
                }
                break;
        }
    }

    private static void PlayAdbReaction(PetPreview pet, PetPhysicalEvent evt)
    {
        switch (evt)
        {
            case PetPhysicalEvent.LiftedByHair: pet.BeginLift(); break;
            case PetPhysicalEvent.Landed: pet.Land(); break;
            case PetPhysicalEvent.HeadPatted: pet.PlayReaction(PetPreview.Action.HeadShy); break;
            case PetPhysicalEvent.BodyPoked: pet.PlayReaction(PetPreview.Action.BodyHappy); break;
            case PetPhysicalEvent.BodyTickled: pet.PlayReaction(PetPreview.Action.BodyTicklish); break;
            case PetPhysicalEvent.RapidPoked: pet.PlayReaction(PetPreview.Action.HeadAnnoyed); break;
            case PetPhysicalEvent.Approached: pet.Greet(); break;
        }
    }

    private static bool TryReadTestWav(out byte[] wav)
    {
        wav = null;
        try
        {
            using var file = File.OpenRead(Path.Combine(Application.persistentDataPath, TestWav));
            if (file.Length is <= 44 or > MaxTestWavBytes) return false;
            using var reader = new BinaryReader(file);
            wav = reader.ReadBytes((int)file.Length);
            return wav.Length > 44 && Encoding.ASCII.GetString(wav, 0, 4) == "RIFF" &&
                Encoding.ASCII.GetString(wav, 8, 4) == "WAVE";
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
#endif
