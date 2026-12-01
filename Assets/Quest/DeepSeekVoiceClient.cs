using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

internal enum PetTurnKind { Dialogue, PhysicalReaction, IdleSpeech }

internal sealed class DeepSeekVoiceClient
{
    private const string BaseUrl = "https://api.deepseek.com";
    internal const string DefaultModel = "deepseek-flash";
    internal const string ProModel = "deepseek-v4-pro";

    private readonly List<Message> history = new();
    private PetPreview historyTarget;
    private string historyAvatar;

    private static readonly (string Id, PetPreview.Action Clip, string Meaning)[] Actions =
    {
        ("dance", PetPreview.Action.IdleDance, "跳舞"),
        ("wave", PetPreview.Action.Wave, "打招呼、挥手"),
        ("curious", PetPreview.Action.Curious, "好奇、四处张望"),
        ("happy", PetPreview.Action.BodyHappy, "开心、庆祝"),
        ("hum", PetPreview.Action.IdleHum, "哼歌"),
        ("stretch", PetPreview.Action.IdleStretch, "伸懒腰"),
        ("sleep", PetPreview.Action.IdleSleep, "小憩"),
        ("shy", PetPreview.Action.HeadShy, "害羞"),
        ("startled", PetPreview.Action.Startled, "惊讶"),
    };

#pragma warning disable CS0649 // Fields populated by JsonUtility.
    [Serializable] private sealed class Transcript { public string text; }
    [Serializable] private sealed class Choice { public Message message; }
    [Serializable] private sealed class Completion { public Choice[] choices; }
    [Serializable] private sealed class ModelList { public Model[] data; }
    [Serializable] private sealed class Model { public string id; }
#pragma warning restore CS0649
    [Serializable] private sealed class Message { public string role; public string content; }
    [Serializable] private sealed class OutputFormat { public string type = "json_object"; }
    [Serializable] private sealed class Thinking { public string type = "disabled"; }
    [Serializable] private sealed class ChatRequest
    {
        public string model;
        public Message[] messages;
        public int max_tokens = 256;
        public OutputFormat response_format = new();
        public Thinking thinking = new();
    }

    [Serializable] public sealed class Decision
    {
        public string reply;
        public string action;
    }

    public static IEnumerator CheckConnection(string key, string model, Action<string> done)
    {
        using var request = UnityWebRequest.Get(BaseUrl + "/models");
        Configure(request, key);
        yield return request.SendWebRequest();
        string error = Error(request, "连接");
        if (error == null)
        {
            var models = Parse<ModelList>(request.downloadHandler.text);
            if (models?.data == null || !Array.Exists(models.data, item => item?.id == model))
            {
                error = "连接成功，但当前账号未返回所选模型。";
            }
        }
        done(error);
    }

    public static IEnumerator Transcribe(string key, byte[] wav, Action<string, string> done)
    {
        var form = new List<IMultipartFormSection> {
            new MultipartFormFileSection("file", wav, "voice.wav", "audio/wav")
        };
        using var request = UnityWebRequest.Post(BaseUrl + "/v1/tools/asr", form);
        Configure(request, key);
        yield return request.SendWebRequest();
        string error = Error(request, "转写");
        string text = error == null ? Parse<Transcript>(request.downloadHandler.text)?.text?.Trim() : null;
        done(text, error ?? (string.IsNullOrWhiteSpace(text) ? "没有听清，请再说一次。" : null));
    }

    public IEnumerator Decide(string key, string model, string transcript, PetPreview pet, string environment,
        Action<Decision, string> done, PetTurnKind kind = PetTurnKind.Dialogue, Action<Action> registerAbort = null)
    {
        bool dialogue = kind == PetTurnKind.Dialogue;
        bool reaction = kind == PetTurnKind.PhysicalReaction;
        if (dialogue && (historyTarget != pet || historyAvatar != pet.AvatarId))
        {
            history.Clear();
            historyTarget = pet;
            historyAvatar = pet.AvatarId;
        }
        var available = new List<string>();
        if (dialogue)
        {
            foreach (var action in Actions)
            {
                if (pet.HasClip(action.Clip))
                {
                    available.Add(action.Id + "（" + action.Meaning + "）");
                }
            }
        }
        var messages = new List<Message> {
            new Message {
                role = "system",
                content = SystemPrompt(pet, available, environment, kind)
            }
        };
        if (dialogue)
        {
            messages.AddRange(history);
        }
        var turn = new Message { role = "user", content = transcript };
        messages.Add(turn);

        var payload = new ChatRequest
        {
            model = reaction ? DefaultModel : model,
            messages = messages.ToArray(),
            max_tokens = reaction ? 56 : dialogue ? 256 : 128
        };
        using var request = new UnityWebRequest(BaseUrl + "/chat/completions", UnityWebRequest.kHttpVerbPOST);
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        Configure(request, key);
        if (!dialogue) request.timeout = reaction ? 5 : 10;
        registerAbort?.Invoke(request.Abort);
        yield return request.SendWebRequest();
        registerAbort?.Invoke(null);
        string error = Error(request, "对话");
        if (error != null)
        {
            done(null, error);
            yield break;
        }

        var response = Parse<Completion>(request.downloadHandler.text);
        string content = response?.choices is { Length: > 0 } ? response.choices[0]?.message?.content : null;
        Decision decision = Parse<Decision>(content);
        if (reaction && decision != null) decision.reply = CleanPhysicalReply(decision.reply);
        if (decision == null || string.IsNullOrWhiteSpace(decision.reply))
        {
            done(null, "没有收到有效的对话结果，请再试一次。");
            yield break;
        }
        decision.reply = Limit(decision.reply.Trim(), reaction ? 24 : dialogue ? 120 : 56);
        if (!dialogue || !TryResolve(decision.action, pet, out _))
        {
            decision.action = null;
        }
        if (dialogue && pet != null && pet.AvatarId == historyAvatar)
        {
            history.Add(turn);
            history.Add(new Message { role = "assistant", content = JsonUtility.ToJson(decision) });
            if (history.Count > 6)
            {
                history.RemoveRange(0, history.Count - 6);
            }
        }
        done(decision, null);
    }

    private static string SystemPrompt(PetPreview pet, List<string> available, string environment, PetTurnKind kind)
    {
        string personality = pet.AvatarId switch
        {
            "dsh" => "蓝毛小女仆。待人认真，害羞时会小声抗议，受惊会结巴。",
            "dsh1" => "元气蓝毛小女仆。喜欢跳舞，藏不住开心，慌张时说话像连珠炮。",
            "gpt" => "乐天的绿发桌宠。爱鼓掌捧场，遇到尴尬事也能马上笑出来。",
            "claude" => "温和腼腆的桌宠。说话轻声细语，生气时会认真又礼貌地划界线。",
            "gemini" => "坐不住的猫耳少女。好奇心旺盛，吓到时会炸毛，偶尔带一句喵。",
            "glm" => "嘴硬的蓝狐耳少女。有点傲娇，被关心时会害羞，被戳烦了会直说。",
            "grok" => "爱捉弄人的金发小魔女。嘴快、爱调侃，被吓到时也会逞强。",
            "kimi" => "星芒小女仆。语气轻快，心思细腻，很会把小窘迫说成俏皮话。",
            "qwen" => "爱较真的元气桌宠。反应快，忍不住吐槽，被挠痒时边笑边抗议。",
            _ => "有好奇心、会表达喜欢和不满的桌宠。"
        };
        string role = $"你是名叫「{pet.AvatarName}」的 MR 桌宠。{personality}";
        if (kind == PetTurnKind.PhysicalReaction)
        {
            return role + "收到触碰等互动时，用第一人称直接回应。只说一句，最多 20 字。不要括号、动作描写或旁白。输出 JSON 对象，例如 {\"reply\":\"轻一点呀！\"}。";
        }
        string prompt = role +
            "用第一人称说一两句自然、生动的中文台词，reply 最多 56 个字。可以偶尔用短括号写一个即时小动作或表情。";
        if (!string.IsNullOrEmpty(environment))
        {
            prompt += "【所处物理环境】" + environment + "回应空间问题时只引用已知信息，未知细节保持不确定。";
        }
        if (kind == PetTurnKind.IdleSpeech)
        {
            return prompt + "用户消息里的情境反馈描述一段安静的空闲时间。轻松地搭一句话，给用户留出继续做事的空间。" +
                "action 填 null。输出 JSON 对象，例如 {\"reply\":\"（眨眨眼）嘿，你还在忙吗？\",\"action\":null}。";
        }
        return prompt + "输出 JSON 对象，例如 {\"reply\":\"好呀！\",\"action\":\"dance\"}。" +
            "只可从当前动作中选一个：" + string.Join("、", available) +
            "。普通聊天时 action 可为 null。用户说再来一次时，参考此前最近一个动作。";
    }

    internal static string CleanPhysicalReply(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var line = new StringBuilder(text.Length);
        int depth = 0;
        foreach (char character in text)
        {
            if ("(（[［【〔{｛".IndexOf(character) >= 0)
            {
                depth++;
            }
            else if (")）]］】〕}｝".IndexOf(character) >= 0)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                line.Append(char.IsWhiteSpace(character) ? ' ' : character);
            }
        }
        return line.ToString().Trim();
    }

    public void Clear()
    {
        history.Clear();
        historyTarget = null;
        historyAvatar = null;
    }

    public static bool TryResolve(string id, PetPreview pet, out PetPreview.Action clip)
    {
        if (pet == null)
        {
            clip = default;
            return false;
        }
        foreach (var action in Actions)
        {
            if (action.Id == id && pet.HasClip(action.Clip))
            {
                clip = action.Clip;
                return true;
            }
        }
        clip = default;
        return false;
    }

    public static string Limit(string text, int length) => text.Length <= length ? text : text.Substring(0, length);

    private static void Configure(UnityWebRequest request, string key)
    {
        request.timeout = 20;
        request.redirectLimit = 0;
        request.SetRequestHeader("Authorization", "Bearer " + key);
    }

    private static string Error(UnityWebRequest request, string operation)
    {
        if (request.result == UnityWebRequest.Result.Success)
        {
            return null;
        }
        Debug.Log($"MRPet Voice: {operation} request returned {request.result} ({request.responseCode}).");
        return request.responseCode switch
        {
            401 => "DeepSeek 拒绝了当前 Key（401）。请重新复制有效的 API Key。",
            403 => "DeepSeek 拒绝了此请求（403）。请检查账户或 Key 的访问权限。",
            402 => "DeepSeek 账户余额不足。",
            408 or 504 => operation + "超时，请重试。",
            429 or 503 => "DeepSeek 服务繁忙，请稍后重试。",
            0 => "无法连接 DeepSeek，请检查头显网络。",
            _ => operation + $"失败（HTTP {request.responseCode}）。"
        };
    }

    private static T Parse<T>(string json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JsonUtility.FromJson<T>(json);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
