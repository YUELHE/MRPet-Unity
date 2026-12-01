#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Linq;
using UnityEngine;

internal sealed class QuestAdbTest : MonoBehaviour
{
#pragma warning disable CS0649 // Received from the Android content provider.
    [Serializable]
    private sealed class Request
    {
        public int id;
        public string command;
        public string argument;
    }
#pragma warning restore CS0649

    [Serializable]
    private sealed class Status
    {
        public string version;
        public bool sceneReady;
        public string avatar;
        public int controlledSceneNumber;
        public string action;
        public bool actionAudio;
        public int characters;
        public string environment;
        public QuestVoiceSession.AdbVoiceState voice;
    }

    [Serializable]
    private sealed class Result
    {
        public string detail;
        public string reply;
        public string action;
        public string requestedAction;
        public bool actionAudio;
        public string transcript;
        public bool hudVisible;
        public int[] bubbleOwners;
    }

    private AndroidJavaClass provider;
    private QuestOcclusionPreview scene;
    private QuestVoiceSession voice;
    private double nextTick;

    internal void Initialize(QuestOcclusionPreview preview, QuestVoiceSession session)
    {
        scene = preview;
        voice = session;
        try
        {
            provider = new AndroidJavaClass("com.mrpet.test.QuestTestProvider");
        }
        catch (AndroidJavaException)
        {
            Debug.LogError("MRPet ADB: test provider unavailable.");
            enabled = false;
        }
    }

    private void Update()
    {
        double now = Time.unscaledTimeAsDouble;
        if (provider == null || voice == null || now < nextTick)
        {
            return;
        }
        nextTick = now + 0.25;

        string pending = provider.CallStatic<string>("tick", Snapshot());
        if (!string.IsNullOrEmpty(pending))
        {
            var request = JsonUtility.FromJson<Request>(pending);
            try
            {
                Run(request);
            }
            catch (Exception error)
            {
                Debug.LogError($"MRPet ADB: test command failed ({error.GetType().Name}).");
                Complete(request.id, false, "Test command failed.");
            }
        }
    }

    private string Snapshot()
    {
        PetPreview pet = scene.Pet;
        return JsonUtility.ToJson(new Status
        {
            version = Application.version,
            sceneReady = scene.CanStartGrab,
            avatar = pet != null ? pet.AvatarId : null,
            controlledSceneNumber = pet != null ? pet.SceneNumber : 0,
            action = pet != null ? pet.AdbAction.ToString() : null,
            actionAudio = pet != null && pet.AdbAudioPlaying,
            characters = scene.Characters.Count,
            environment = scene.DescribeEnvironment(pet),
            voice = voice.GetAdbVoiceState()
        });
    }

    private void Run(Request request)
    {
        int id = request.id;
        string argument = request.argument;
        switch (request.command)
        {
            case "avatar":
                var actor = scene.Characters.FirstOrDefault(character => character.AvatarId == argument);
                bool selected = actor != null ? scene.SelectCharacter(actor) : scene.AddCharacter(argument);
                Complete(id, selected, selected ? $"Selected {argument}." : "Avatar unavailable or scene is still moving.");
                break;
            case "play":
                bool played = scene.Pet != null && Enum.TryParse(argument, out PetPreview.Action action) &&
                    action.ToString() == argument && action is not (PetPreview.Action.Lifted or PetPreview.Action.Walk or PetPreview.Action.Step) &&
                    scene.Pet.AdbPlay(action);
                if (played) voice.RecordInteraction();
                Complete(id, played, played ? $"Playing {argument}." : "Unknown action or avatar is busy.");
                break;
            case "close-menu":
                voice.AdbCloseSettings();
                Complete(id, true, "Menu closed.");
                break;
            case "hud":
                bool shown = voice.AdbShowHud();
                Complete(id, shown, shown ? "Test subtitle displayed." : "Close the settings menu first.");
                break;
            case "walk":
                scene.RunWalkTest(argument, (ok, detail) => Complete(id, ok, detail));
                break;
            case "connect":
            case "ask":
            case "event":
            case "idle":
            case "asr":
                voice.RunAdbVoiceTest(request.command, argument, (decision, error, transcript) =>
                    Complete(id, error == null, error ?? "Test completed.", decision, transcript));
                break;
            default:
                Complete(id, false, "Unknown test command.");
                break;
        }
    }

    private void Complete(int id, bool ok, string detail, DeepSeekVoiceClient.Decision decision = null, string transcript = null)
    {
        PetPreview pet = scene.Pet;
        provider?.CallStatic("complete", id, ok, JsonUtility.ToJson(new Result
        {
            detail = detail,
            reply = decision?.reply,
            action = pet != null ? pet.AdbAction.ToString() : null,
            requestedAction = decision?.action,
            actionAudio = pet != null && pet.AdbAudioPlaying,
            transcript = transcript,
            hudVisible = voice.GetAdbVoiceState().hudVisible,
            bubbleOwners = voice.AdbBubbleOwners()
        }), Snapshot());
    }

    private void OnDestroy()
    {
        provider?.CallStatic("detach");
        provider?.Dispose();
        provider = null;
    }
}
#endif
