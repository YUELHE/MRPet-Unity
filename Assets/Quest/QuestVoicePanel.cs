using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

internal sealed class QuestVoicePanel : IDisposable
{
    private static readonly Color Plate = new Color32(17, 27, 39, 255);
    private static readonly Color Surface = new Color32(33, 49, 64, 255);
    private static readonly Color Ink = new Color32(240, 247, 249, 255);
    private static readonly Color Muted = new Color32(176, 197, 207, 255);
    private static readonly Color Accent = new Color32(111, 231, 207, 255);
    private static readonly Color AccentInk = new Color32(14, 37, 38, 255);
    private static readonly Color RemoveSurface = new Color32(91, 42, 51, 255);
    private const int RosterPageSize = 4;
    private const int MaxKeyLength = 128;
    internal const string KeyFormatError = "Key 须为 1–128 位字母、数字、短横线或下划线。";

    private sealed class Control
    {
        public Image Image;
        public Color Color;
        public Action Click;
    }

    private sealed class RosterRow
    {
        public RectTransform Root;
        public Text Name;
        public Text Selection;
        public PetPreview Character;
    }

    private readonly Transform head;
    private readonly OVRCameraRig rig;
    private readonly Font font;
    private readonly RectTransform root;
    private readonly RectTransform overview;
    private readonly RectTransform characters;
    private readonly RectTransform roster;
    private readonly RectTransform keyboard;
    private readonly RectTransform cursor;
    private readonly RectTransform hud;
    private readonly Text keyLabel;
    private readonly Text modelLabel;
    private readonly Text characterLabel;
    private readonly Text rosterSummary;
    private readonly Text rosterPageLabel;
    private readonly Text tabVoice;
    private readonly Text tabCharacters;
    private readonly Text status;
    private readonly Text draftLabel;
    private readonly Text shiftLabel;
    private readonly Text hudLine;
    private readonly Text hudDetail;
    private readonly List<Control> controls = new();
    private readonly List<Sprite> portraits = new();
    private readonly List<(char Lower, Text Label)> letters = new();
    private readonly List<RosterRow> rosterRows = new();
    private readonly Func<string, bool> saveKey;
    private readonly Action close;
    private Control selected;
    private string draft = "";
    private bool shift;
    private bool showingCharacters;
    private bool showingRoster;
    private int rosterPage;
    private IReadOnlyList<PetPreview> sceneCharacters = Array.Empty<PetPreview>();
    private PetPreview controlledCharacter;

    public bool SettingsOpen => root.gameObject.activeSelf;
    internal Font SubtitleFont => font;
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
    internal bool AdbHudVisible => hud.gameObject.activeInHierarchy;
#endif

    public QuestVoicePanel(Transform head, IEnumerable<(string Id, string Name)> appearances,
        Func<string, bool> saveKey, Action changeModel,
        Action testConnection, Action testMic, Action close, Action<string> addCharacter,
        Action<PetPreview> selectCharacter, Action<PetPreview> removeCharacter)
    {
        this.head = head;
        this.saveKey = saveKey;
        this.close = close;
        rig = head.GetComponentInParent<OVRCameraRig>();
        font = Resources.Load<Font>("Voice/NotoSansCJKsc-Regular") ??
            Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        root = CanvasRoot("MRPet 菜单", null, new Vector2(880, 565));
        Fill(root, Plate, new Rect(0, 0, 880, 565));
        Fill(root, Accent, new Rect(0, 0, 880, 5));
        Label(root, "MRPet", new Rect(36, 23, 180, 57), 39, Ink, FontStyle.Bold);
        tabCharacters = Button(root, "角色", new Rect(234, 29, 164, 46), () => ShowPage(true));
        tabVoice = Button(root, "语音设置", new Rect(410, 29, 164, 46), () => ShowPage(false));
        Button(root, "关闭", new Rect(726, 27, 118, 49), close);
        Fill(root, Surface, new Rect(36, 94, 808, 1));

        overview = Region(root, "Settings fields", new Rect(0, 115, 880, 365));
        Label(overview, "DeepSeek API Key", new Rect(38, 8, 420, 34), 23, Muted);
        keyLabel = Button(overview, "", new Rect(36, 45, 808, 61), BeginEditing);
        keyLabel.alignment = TextAnchor.MiddleLeft;
        keyLabel.rectTransform.anchoredPosition = new Vector2(18, -4);
        Label(overview, "对话模型", new Rect(38, 118, 250, 34), 23, Muted);
        modelLabel = Button(overview, "", new Rect(36, 156, 808, 60), changeModel);
        modelLabel.alignment = TextAnchor.MiddleLeft;
        modelLabel.rectTransform.anchoredPosition = new Vector2(18, -4);
        Button(overview, "测试连接", new Rect(36, 235, 398, 60), testConnection, true);
        Button(overview, "测试麦克风", new Rect(446, 235, 398, 60), testMic);

        characters = Region(root, "Character controls", new Rect(0, 115, 880, 365));
        characterLabel = Label(characters, "", new Rect(36, 5, 575, 44), 24, Ink, FontStyle.Bold);
        Button(characters, "场景管理", new Rect(640, 2, 204, 49), () => ShowRoster(true));
        int cell = 0;
        foreach (var appearance in appearances)
        {
            var bounds = new Rect(36 + cell % 3 * 273, 62 + cell / 3 * 99, 262, 91);
            var label = Button(characters, appearance.Name, bounds, () => addCharacter(appearance.Id));
            label.alignment = TextAnchor.MiddleLeft;
            label.rectTransform.anchoredPosition = new Vector2(77, -4);
            label.rectTransform.sizeDelta = new Vector2(174, 83);
            Texture2D picture = Resources.Load<Texture2D>($"PetPortraits/{appearance.Id}");
            if (picture != null)
            {
                var sprite = Sprite.Create(picture, new Rect(0, 0, picture.width, picture.height),
                    new Vector2(0.5f, 0.5f));
                portraits.Add(sprite);
                var icon = Fill((RectTransform)label.transform.parent, Color.white, new Rect(10, 6, 56, 79));
                icon.sprite = sprite;
                icon.preserveAspect = true;
            }
            cell++;
        }
        characters.gameObject.SetActive(false);

        roster = Region(root, "Scene character list", new Rect(0, 115, 880, 365));
        rosterSummary = Label(roster, "", new Rect(36, 5, 575, 44), 24, Ink, FontStyle.Bold);
        Button(roster, "返回添加", new Rect(640, 2, 204, 49), () => ShowRoster(false));
        for (int i = 0; i < RosterPageSize; i++)
        {
            var row = new RosterRow
            {
                Root = Fill(roster, Surface, new Rect(36, 63 + i * 60, 808, 54)).rectTransform
            };
            row.Name = Label(row.Root, "", new Rect(16, 0, 480, 54), 23, Ink);
            row.Selection = Button(row.Root, "设为控制", new Rect(522, 4, 144, 46),
                () => selectCharacter(row.Character));
            Button(row.Root, "删除", new Rect(678, 4, 118, 46),
                () => removeCharacter(row.Character), surfaceColor: RemoveSurface);
            rosterRows.Add(row);
        }
        Button(roster, "上一页", new Rect(36, 312, 139, 44), () => ChangeRosterPage(-1));
        rosterPageLabel = Label(roster, "", new Rect(190, 312, 500, 44), 23, Muted);
        rosterPageLabel.alignment = TextAnchor.MiddleCenter;
        Button(roster, "下一页", new Rect(705, 312, 139, 44), () => ChangeRosterPage(1));
        roster.gameObject.SetActive(false);

        keyboard = Region(root, "API key keyboard", new Rect(0, 115, 880, 365));
        Fill(keyboard, Surface, new Rect(36, 5, 808, 52));
        draftLabel = Label(keyboard, "", new Rect(54, 8, 772, 46), 25, Ink);
        string[] rows = { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm-_" };
        for (int row = 0; row < rows.Length; row++)
        {
            string keys = rows[row];
            float x = (880 - (keys.Length * 74 - 7)) / 2f;
            for (int index = 0; index < keys.Length; index++)
            {
                char character = keys[index];
                var label = Button(keyboard, character.ToString(), new Rect(x + index * 74, 72 + row * 54, 67, 46),
                    () => Append(shift ? char.ToUpperInvariant(character) : character));
                if (char.IsLetter(character))
                {
                    letters.Add((character, label));
                }
            }
        }
        Button(keyboard, "粘贴 Key", new Rect(36, 295, 164, 53), PasteKey);
        shiftLabel = Button(keyboard, "大写", new Rect(212, 295, 112, 53), ToggleShift);
        Button(keyboard, "退格", new Rect(336, 295, 112, 53), Backspace);
        Button(keyboard, "清空", new Rect(460, 295, 104, 53), () => { draft = ""; UpdateDraft(); });
        Button(keyboard, "取消", new Rect(576, 295, 112, 53), EndEditing);
        Button(keyboard, "保存", new Rect(700, 295, 144, 53), Commit, true);
        keyboard.gameObject.SetActive(false);

        Fill(root, Surface, new Rect(36, 478, 808, 1));
        status = Label(root, "用右手柄指向选项，按右扳机确认。", new Rect(38, 490, 806, 55), 24, Muted);
        cursor = Fill(root, Accent, new Rect(0, 0, 9, 9)).rectTransform;
        cursor.anchorMin = cursor.anchorMax = cursor.pivot = new Vector2(0.5f, 0.5f);
        cursor.gameObject.SetActive(false);
        root.gameObject.SetActive(false);

        hud = CanvasRoot("语音提示", head, new Vector2(860, 130));
        hud.localPosition = new Vector3(0, -0.31f, 1.12f);
        hud.localRotation = Quaternion.identity;
        Fill(hud, new Color32(17, 27, 39, 247), new Rect(0, 0, 860, 130));
        Fill(hud, Accent, new Rect(0, 0, 5, 130));
        hudLine = Label(hud, "", new Rect(25, 7, 810, 48), 23, Muted);
        hudDetail = Label(hud, "", new Rect(25, 52, 810, 73), 27, Ink);
        hud.gameObject.SetActive(false);
    }

    private static bool IsKeyCharacter(char value) =>
        value is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_';

    internal static bool IsValidKey(string value)
    {
        if (value.Length == 0 || value.Length > MaxKeyLength) return false;
        foreach (char character in value)
        {
            if (!IsKeyCharacter(character)) return false;
        }
        return true;
    }

    public void SetConfiguration(bool hasKey, string model)
    {
        keyLabel.text = hasKey ? "••••••••••••     已保存 · 编辑" : "点击录入 API Key";
        modelLabel.text = model + "     ·     点击切换";
    }

    public void SetStatus(string message) => status.text = message;

    public void SetCharacters(IReadOnlyList<PetPreview> entries, PetPreview controlled)
    {
        sceneCharacters = entries;
        controlledCharacter = controlled;
        characterLabel.text = controlled == null ? "场景里还没有角色" :
            $"场景内 {entries.Count} 个 · 控制 #{controlled.SceneNumber} {controlled.AvatarName}";
        rosterSummary.text = entries.Count == 0 ? "场景里还没有角色" : $"场景角色 · 共 {entries.Count} 个";
        UpdateRoster();
    }

    private void ChangeRosterPage(int delta)
    {
        rosterPage += delta;
        UpdateRoster();
    }

    private void UpdateRoster()
    {
        int pages = Mathf.Max(1, (sceneCharacters.Count + RosterPageSize - 1) / RosterPageSize);
        rosterPage = Mathf.Clamp(rosterPage, 0, pages - 1);
        rosterPageLabel.text = $"{rosterPage + 1} / {pages}";
        for (int i = 0; i < rosterRows.Count; i++)
        {
            int index = rosterPage * RosterPageSize + i;
            RosterRow row = rosterRows[i];
            row.Character = index < sceneCharacters.Count ? sceneCharacters[index] : null;
            row.Root.gameObject.SetActive(row.Character != null);
            if (row.Character != null)
            {
                row.Name.text = $"#{row.Character.SceneNumber}  {row.Character.AvatarName}";
                bool selected = row.Character == controlledCharacter;
                row.Selection.text = selected ? "控制中" : "设为控制";
                row.Selection.color = selected ? Accent : Ink;
            }
        }
    }

    public void Open(bool showCharacters)
    {
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (forward.sqrMagnitude < 0.01f)
        {
            forward = Vector3.forward;
        }
        forward.Normalize();
        root.SetPositionAndRotation(head.position + forward * 1.05f + Vector3.down * 0.04f,
            Quaternion.LookRotation(forward, Vector3.up));
        root.gameObject.SetActive(true);
        ShowPage(showCharacters);
        ShowHud(false);
    }

    public void Close()
    {
        EndEditing();
        PointAt(null);
        root.gameObject.SetActive(false);
    }

    public void SetHud(string line, string detail)
    {
        hudLine.text = DeepSeekVoiceClient.Limit(line, 95);
        hudDetail.text = detail == null ? "" : DeepSeekVoiceClient.Limit(detail, 95);
        hudLine.rectTransform.anchoredPosition = detail == null ? new Vector2(25, -40) : new Vector2(25, -7);
    }

    public void ShowHud(bool visible) => hud.gameObject.SetActive(visible && !SettingsOpen);

    public void UpdatePointer(bool rightTouch)
    {
        if (keyboard.gameObject.activeSelf)
        {
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (control && Input.GetKeyDown(KeyCode.V))
            {
                PasteKey();
            }
            else
            {
                foreach (char input in Input.inputString)
                {
                    if (input == '\b') Backspace();
                    else if (input == '\n' || input == '\r') { Commit(); break; }
                    else Append(input);
                }
            }
        }
        if (!rightTouch)
        {
            PointAt(null);
            cursor.gameObject.SetActive(false);
            return;
        }
        if (OVRInput.GetDown(OVRInput.RawButton.B, OVRInput.Controller.RTouch))
        {
            if (keyboard.gameObject.activeSelf) EndEditing();
            else close();
            return;
        }

        Transform pointer = rig != null ? rig.rightControllerAnchor : null;
        var plane = new Plane(root.forward, root.position);
        bool hit = false;
        Vector3 point = default;
        if (pointer != null)
        {
            var ray = new Ray(pointer.position, pointer.forward);
            if (plane.Raycast(ray, out float distance))
            {
                point = ray.GetPoint(distance);
                hit = root.rect.Contains(root.InverseTransformPoint(point));
            }
        }
        cursor.gameObject.SetActive(hit);
        if (hit)
        {
            cursor.position = point;
        }
        Control underPointer = null;
        if (hit)
        {
            foreach (Control control in controls)
            {
                RectTransform rect = control.Image.rectTransform;
                if (rect.gameObject.activeInHierarchy && rect.rect.Contains(rect.InverseTransformPoint(point)))
                {
                    underPointer = control;
                    break;
                }
            }
        }
        PointAt(underPointer);
        if (selected != null && OVRInput.GetDown(OVRInput.RawButton.RIndexTrigger, OVRInput.Controller.RTouch))
        {
            selected.Click();
        }
    }

    public void Dispose()
    {
        if (root != null) UnityEngine.Object.Destroy(root.gameObject);
        if (hud != null) UnityEngine.Object.Destroy(hud.gameObject);
        foreach (Sprite portrait in portraits)
        {
            UnityEngine.Object.Destroy(portrait);
        }
    }

    private void BeginEditing()
    {
        draft = "";
        shift = false;
        UpdateLetters();
        UpdateDraft();
        overview.gameObject.SetActive(false);
        keyboard.gameObject.SetActive(true);
        SetStatus("在头显中复制 Key 后，点「粘贴 Key」，再保存。");
    }

    private void EndEditing()
    {
        draft = "";
        keyboard.gameObject.SetActive(false);
        overview.gameObject.SetActive(!showingCharacters);
    }

    private void ShowPage(bool showCharacters)
    {
        showingCharacters = showCharacters;
        EndEditing();
        if (showCharacters)
        {
            ShowRoster(showingRoster);
        }
        else
        {
            characters.gameObject.SetActive(false);
            roster.gameObject.SetActive(false);
            SetStatus("用右手柄指向选项，按右扳机确认。");
        }
        tabCharacters.color = showCharacters ? Accent : Ink;
        tabVoice.color = showCharacters ? Ink : Accent;
    }

    private void ShowRoster(bool visible)
    {
        showingRoster = visible;
        characters.gameObject.SetActive(!visible);
        roster.gameObject.SetActive(visible);
        if (visible) UpdateRoster();
        SetStatus(visible ? "控制角色用于摇杆和语音。手部动作直接作用于碰到的角色。" : "用右扳机点击卡片即可添加角色。");
    }

    private void Append(char input)
    {
        if (draft.Length < MaxKeyLength && IsKeyCharacter(input))
        {
            draft += input;
            UpdateDraft();
        }
    }

    private void PasteKey()
    {
        string text;
        try
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var clipboard = new AndroidJavaClass("com.mrpet.voice.VoiceClipboard");
            text = clipboard.CallStatic<string>("readText", activity);
#else
            text = GUIUtility.systemCopyBuffer;
#endif
        }
        catch (Exception)
        {
            SetStatus("暂时无法读取剪贴板。请复制 Key，返回此页再试。");
            return;
        }
        ApplyClipboardText(text);
    }

    private void ApplyClipboardText(string text)
    {
        string candidate = text?.Trim() ?? "";
        if (candidate.Length == 0)
        {
            SetStatus("剪贴板无可读文本。请在头显中复制 Key 后再试。");
            return;
        }
        if (!IsValidKey(candidate))
        {
            SetStatus(KeyFormatError);
            return;
        }
        draft = candidate;
        UpdateDraft();
        SetStatus("已粘贴 Key。点「保存」后可测试连接。");
    }

    private void Backspace()
    {
        if (draft.Length == 0) return;
        draft = draft.Substring(0, draft.Length - 1);
        UpdateDraft();
    }

    private void Commit()
    {
        if (saveKey(draft)) EndEditing();
    }

    private void ToggleShift()
    {
        shift = !shift;
        UpdateLetters();
    }

    private void UpdateLetters()
    {
        foreach (var letter in letters)
        {
            letter.Label.text = (shift ? char.ToUpperInvariant(letter.Lower) : letter.Lower).ToString();
        }
        shiftLabel.text = shift ? "小写" : "大写";
    }

    private void UpdateDraft() =>
        draftLabel.text = draft.Length == 0 ? "粘贴或输入新 Key，留空保存可清除旧 Key" :
            $"{new string('•', Mathf.Min(36, draft.Length))}  {draft.Length} 字符";

    private void PointAt(Control current)
    {
        if (selected == current) return;
        if (selected != null) selected.Image.color = selected.Color;
        selected = current;
        if (selected != null) selected.Image.color = Color.Lerp(selected.Color, Ink, 0.24f);
    }

    private RectTransform CanvasRoot(string name, Transform parent, Vector2 size)
    {
        var canvasObject = new GameObject(name, typeof(RectTransform), typeof(Canvas));
        var rect = (RectTransform)canvasObject.transform;
        rect.SetParent(parent, false);
        rect.sizeDelta = size;
        rect.localScale = Vector3.one * 0.00095f;
        var canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = head.GetComponent<Camera>();
        canvas.sortingOrder = 10;
        return rect;
    }

    private static RectTransform Region(RectTransform parent, string name, Rect bounds)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(bounds.x, -bounds.y);
        rect.sizeDelta = bounds.size;
        return rect;
    }

    private static Image Fill(RectTransform parent, Color color, Rect bounds)
    {
        var image = Region(parent, "Panel", bounds).gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private Text Label(RectTransform parent, string value, Rect bounds, int size, Color color,
        FontStyle style = FontStyle.Normal)
    {
        var label = Region(parent, "Text", bounds).gameObject.AddComponent<Text>();
        label.font = font;
        label.fontSize = size;
        label.fontStyle = style;
        label.color = color;
        label.text = value;
        label.alignment = TextAnchor.MiddleLeft;
        label.supportRichText = false;
        label.raycastTarget = false;
        return label;
    }

    private Text Button(RectTransform parent, string value, Rect bounds, Action click, bool primary = false,
        Color? surfaceColor = null)
    {
        Color color = surfaceColor ?? (primary ? Accent : Surface);
        var image = Fill(parent, color, bounds);
        controls.Add(new Control { Image = image, Color = color, Click = click });
        var label = Label(image.rectTransform, value, new Rect(8, 4, bounds.width - 16, bounds.height - 8),
            24, primary ? AccentInk : Ink, FontStyle.Bold);
        label.alignment = TextAnchor.MiddleCenter;
        return label;
    }
}
