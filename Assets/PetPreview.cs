using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Scripting;

public sealed class PetPreview : MonoBehaviour
{
    public enum Action
    {
        Idle, Wave, HeadShy, HeadAnnoyed, BodyHappy, BodyTicklish, Curious, Startled, Lifted, Walk, Step,
        IdleHum, IdleDaze, IdleSleep, IdleStretch, IdleDance
    }

    private const double LandingSeconds = 0.22;
    private const double AudioFadeSeconds = 0.05;

#pragma warning disable CS0649 // JSON deserialization fills these fields from the generated metadata.
    [Serializable]
    private sealed class ClipInfo
    {
        public int frameWidth;
        public int frameHeight;
        public int columns;
        public int rows;
        public int frameCount;
        public float fps;
        public int referenceTop;
        public int referenceBottom;
        public string[] pages;
        public float[] anchorTops;
    }

    [Serializable, Preserve]
    private sealed class RegionInfo
    {
        public float x;
        public float y;
        public float width;
        public float height;

        public Rect ToRect() => new(x, y, width, height);
    }

    [Serializable, Preserve]
    private sealed class ActionLibrary
    {
        public int schemaVersion;
        public Avatar[] avatars;
    }

    [Serializable, Preserve]
    private sealed class Avatar
    {
        public string id;
        public string name;
        public RegionInfo head;
        public RegionInfo body;
        public RegionInfo hair;
        public float idleMinSeconds;
        public float idleMaxSeconds;
        public ClipBinding[] clips;
    }

    [Serializable, Preserve]
    private sealed class ClipBinding
    {
        public string slot;
        public string resource;
        public string[] tags;
        public float idleWeight;
        public string audio;
        public float volume = 1f;
    }
#pragma warning restore CS0649

    private sealed class Clip
    {
        public readonly float Fps;
        public readonly Sprite[] Frames;
        public readonly AudioClip Audio;
        public readonly float Volume;

        public Clip(float fps, Sprite[] frames, AudioClip audio, float volume)
        {
            Fps = fps;
            Frames = frames;
            Audio = audio;
            Volume = volume;
        }

        public double Duration => Frames.Length / (double)Fps;
    }

    private SpriteRenderer pet;
    private Transform visual;
    private Material runtimeSpriteMaterial;
    private AudioSource actionAudio;
    private AudioSource fadingAudio;
    private double fadeStartedAt;
    private float fadeStartVolume;
    private string requestedAvatarId;
    [SerializeField] private bool desktopControls = true;
    [SerializeField] private Material spriteMaterial;
    [SerializeField, Min(0)] private float visibleWorldHeight;
    private Dictionary<Action, Clip> clips = new();
    private static Avatar[] avatars;
    private int avatarIndex;
    private Bounds restCanvas;
    private Clip current;
    private Action currentAction;
    private Action movement;
    private bool mirrorMovement;
    private double startedAt;
    private double landedAt = double.NegativeInfinity;
    private double nextIdleAt;
    private bool playingIdleVariant;
    private bool playingDialogue;
    private bool idleAllowed;
    private readonly Dictionary<string, IdleActionSelector> idleSelectors = new();
    private IdleActionSelector idleSelector;
    private bool viewerNearby;
    private float nextGreetingAt;

    public string AvatarId => avatars[avatarIndex].id;
    public string AvatarName => avatars[avatarIndex].name;
    internal int SceneNumber { get; set; }
    internal float AppearanceHeight => visibleWorldHeight;
    internal Material AppearanceMaterial => spriteMaterial;
    public Rect HeadRegion { get; private set; }
    public Rect BodyRegion { get; private set; }
    public Rect HairRegion { get; private set; }

    private void Awake()
    {
        visual = new GameObject("Sprite").transform;
        visual.SetParent(transform, false);
        pet = visual.gameObject.AddComponent<SpriteRenderer>();
        if (spriteMaterial != null)
        {
            // A SpriteRenderer property block can replace the sprite atlas binding on Quest.
            runtimeSpriteMaterial = new Material(spriteMaterial);
            pet.sharedMaterial = runtimeSpriteMaterial;
        }
        if (avatars == null)
        {
            var asset = Resources.Load<TextAsset>("PetAnimations/ActionLibrary");
            var library = asset == null ? null : JsonConvert.DeserializeObject<ActionLibrary>(asset.text);
            if (library == null || library.schemaVersion != 2 || library.avatars is not { Length: > 0 })
            {
                throw new InvalidOperationException("Missing or unsupported pet action library.");
            }
            avatars = library.avatars;
        }
        idleAllowed = desktopControls;
        int first = Array.FindIndex(avatars, avatar => avatar.id == requestedAvatarId);
        LoadAvatar(Math.Max(0, first));
    }

    internal static PetPreview CreateAppearance(string id, Vector3 position, float height, Material material)
    {
        if (Array.FindIndex(avatars, avatar => avatar.id == id) < 0)
        {
            return null;
        }
        var actor = new GameObject("MRPet " + id);
        actor.SetActive(false);
        actor.transform.position = position;
        var appearance = actor.AddComponent<PetPreview>();
        appearance.desktopControls = false;
        appearance.visibleWorldHeight = height;
        appearance.spriteMaterial = material;
        appearance.requestedAvatarId = id;
        actor.SetActive(true);
        if (appearance.current == null)
        {
            Destroy(actor);
            return null;
        }
        return appearance;
    }

    internal static IEnumerable<(string Id, string Name)> Appearances()
    {
        foreach (Avatar avatar in avatars)
        {
            yield return (avatar.id, avatar.name);
        }
    }

    internal void SetSurfaceProperties(int heightProperty, float height, int groundedProperty, bool grounded)
    {
        if (runtimeSpriteMaterial == null)
        {
            return;
        }
        runtimeSpriteMaterial.SetFloat(heightProperty, height);
        runtimeSpriteMaterial.SetFloat(groundedProperty, grounded ? 1f : 0f);
    }

    public void SwitchAvatar()
    {
        if (avatars.Length < 2 || IsHeld)
        {
            return;
        }

        int next = (avatarIndex + 1) % avatars.Length;
        try
        {
            LoadAvatar(next);
        }
        catch (Exception error)
        {
            Debug.LogError($"MRPet: could not load avatar {avatars[next].id}. {error}");
            return;
        }
        Debug.Log($"MRPet: switched avatar to {AvatarId}.");
        Resources.UnloadUnusedAssets();
    }

    private void LoadAvatar(int index)
    {
        Avatar avatar = avatars[index];
        var bindings = new Dictionary<Action, ClipBinding>();
        var idleCandidates = new List<IdleActionSelector.Candidate>();
        foreach (ClipBinding binding in avatar.clips)
        {
            if (!Enum.TryParse(binding.slot, out Action action) || string.IsNullOrWhiteSpace(binding.resource))
            {
                throw new InvalidOperationException($"Invalid animation binding for {avatar.id}: {binding.slot}.");
            }
            bindings.Add(action, binding);
            if (action is not (Action.Idle or Action.Walk or Action.Step))
            {
                float weight = binding.idleWeight > 0f ? binding.idleWeight : 1f;
                idleCandidates.Add(new IdleActionSelector.Candidate(action, weight, binding.tags ?? Array.Empty<string>()));
            }
        }
        if (!(avatar.idleMinSeconds > 0f && avatar.idleMaxSeconds >= avatar.idleMinSeconds))
        {
            throw new InvalidOperationException($"Invalid idle interval for {avatar.id}.");
        }

        Rect head = avatar.head.ToRect();
        Rect body = avatar.body.ToRect();
        Rect hair = avatar.hair.ToRect();
        ClipInfo idleInfo = ReadClipInfo(bindings[Action.Idle].resource);
        var pivot = new Vector2(0.5f, 0.5f);
        Vector3 scale = transform.localScale;
        if (visibleWorldHeight > 0f)
        {
            int artHeight = idleInfo.referenceBottom - idleInfo.referenceTop;
            if (artHeight <= 0 || idleInfo.referenceTop < 0 || idleInfo.referenceBottom > idleInfo.frameHeight)
            {
                throw new InvalidOperationException("Idle clip is missing its reference alpha bounds.");
            }

            pivot.y = 1f - idleInfo.referenceBottom / (float)idleInfo.frameHeight;
            scale = Vector3.one * (visibleWorldHeight * 100f / artHeight);
        }

        var loaded = new Dictionary<Action, Clip>();
        try
        {
            foreach (var pair in bindings)
            {
                Action action = pair.Key;
                ClipBinding binding = pair.Value;
                ClipInfo info = action == Action.Idle ? idleInfo : ReadClipInfo(binding.resource);
                loaded.Add(action, LoadClip(binding, info, idleInfo, pivot));
            }
        }
        catch
        {
            ReleaseClips(loaded);
            throw;
        }

        if (playingIdleVariant)
        {
            LogIdleEnd("interrupted by avatar switch", Time.unscaledTimeAsDouble - startedAt);
        }
        var previous = clips;
        clips = loaded;
        restCanvas = clips[Action.Idle].Frames[0].bounds;
        avatarIndex = index;
        HeadRegion = head;
        BodyRegion = body;
        HairRegion = hair;
        transform.localScale = scale;
        visual.localScale = Vector3.one;
        movement = Action.Idle;
        mirrorMovement = false;
        landedAt = double.NegativeInfinity;
        if (!idleSelectors.TryGetValue(avatar.id, out idleSelector))
        {
            idleSelector = new IdleActionSelector(idleCandidates);
            idleSelectors.Add(avatar.id, idleSelector);
        }
        Play(Action.Idle);
        ReleaseClips(previous);
    }

    private void Update()
    {
        if (desktopControls)
        {
            if (Input.GetKeyDown(KeyCode.Tab))
            {
                SwitchAvatar();
            }
            if (Input.GetKeyDown(KeyCode.Space))
            {
                Wave();
            }
        }

        double now = Time.unscaledTimeAsDouble;
        UpdateAudioFade(now);
        double elapsed = now - startedAt;
        if (!IsHeld && (playingIdleVariant || playingDialogue || Priority(currentAction) > 0) &&
            elapsed >= current.Duration)
        {
            if (playingIdleVariant)
            {
                LogIdleEnd("completed", elapsed);
            }
            double finishedAt = startedAt + current.Duration;
            Play(movement);
            startedAt = finishedAt;
            elapsed = now - startedAt;
        }

        if (idleAllowed && currentAction == Action.Idle && now >= nextIdleAt && now - landedAt >= LandingSeconds)
        {
            if (idleSelector.TryChoose(now, UnityEngine.Random.value, out var variant))
            {
                Play(variant.Action);
                playingIdleVariant = true;
                elapsed = 0;
                Debug.Log($"MRPet: idle variant {AvatarId}/{variant.Action} started ({current.Frames.Length} frames, " +
                    $"{current.Duration:F2}s).");
            }
            else
            {
                ScheduleIdleCheck(now);
            }
        }

        int frame = currentAction == Action.Lifted && !HasClip(Action.Lifted) ? 0 :
            Math.Min(current.Frames.Length - 1, (int)(elapsed % current.Duration * current.Fps));
        ShowFrame(current.Frames[frame]);

        float landingProgress = (float)((now - landedAt) / LandingSeconds);
        float squash = landingProgress < 1f ? 0.18f * Mathf.Sin(Mathf.PI * landingProgress) : 0f;
        float facing = currentAction == Action.Walk && mirrorMovement ? -1f : 1f;
        var scale = new Vector3(facing * (1f + 0.5f * squash), 1f - squash, 1f);
        if (visual.localScale != scale)
        {
            visual.localScale = scale;
        }
    }

    private void OnGUI()
    {
        if (!desktopControls)
        {
            return;
        }

        float left = (Screen.width - 312) / 2f;
        string label = currentAction == Action.Wave ? "Replay wave  [Space]" : "Wave  [Space]";
        if (GUI.Button(new Rect(left, Screen.height - 58, 152, 34), label))
        {
            Wave();
        }
        if (GUI.Button(new Rect(left + 160, Screen.height - 58, 152, 34), "Switch pet  [Tab]"))
        {
            SwitchAvatar();
        }
    }

    public void Wave() => PlayReaction(Action.Wave);

    internal bool Greet() => !playingIdleVariant && !playingDialogue && PlayReaction(Action.Wave);

    internal bool CheckViewerApproach(Vector3 head)
    {
        float distance = Vector3.ProjectOnPlane(head - transform.position, Vector3.up).magnitude;
        if (distance > 1.15f)
        {
            viewerNearby = false;
        }
        else if (distance < 0.85f && !viewerNearby)
        {
            viewerNearby = true;
            if (Time.unscaledTime >= nextGreetingAt && Greet())
            {
                nextGreetingAt = Time.unscaledTime + 12f;
                Debug.Log($"MRPet Quest: {AvatarId} #{SceneNumber} greeted the approaching viewer.");
                return true;
            }
        }
        return false;
    }

    internal bool HasClip(Action action) => clips.ContainsKey(action);

#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
    internal Action AdbAction => currentAction;
    internal bool AdbAudioPlaying => actionAudio != null && actionAudio.isPlaying;

    internal bool AdbPlay(Action action)
    {
        if (action != Action.Idle)
        {
            return TryPlayDialogue(action);
        }
        if (IsHeld || movement != Action.Idle)
        {
            return false;
        }
        Play(Action.Idle, "ADB idle");
        return true;
    }
#endif

    internal bool CanPlayDialogue =>
        movement == Action.Idle && !playingDialogue && (playingIdleVariant || Priority(currentAction) == 0) &&
        Time.unscaledTimeAsDouble - landedAt >= LandingSeconds;

    internal bool CanStartAutoWalk => currentAction == Action.Idle && HasClip(Action.Walk) && CanPlayDialogue;
    internal bool CanContinueAutoWalk => !playingIdleVariant && currentAction is (Action.Idle or Action.Walk or Action.Step);
    private bool IsHeld => currentAction == Action.Lifted && !playingIdleVariant;

    internal bool TryPlayDialogue(Action action)
    {
        if (!CanPlayDialogue || !HasClip(action))
        {
            return false;
        }
        Play(action, "dialogue");
        playingDialogue = true;
        idleSelector.RecordPlayback(action, startedAt);
        Debug.Log($"MRPet Voice: {AvatarId}/{action} started.");
        return true;
    }

    public bool PlayReaction(Action action)
    {
        int priority = Priority(action);
        if (priority == 0 || action == Action.Lifted || !clips.ContainsKey(action) ||
            (playingIdleVariant && action == currentAction) ||
            (!playingIdleVariant && !playingDialogue && priority < Priority(currentAction)))
        {
            return false;
        }
        Play(action, $"reaction {action}");
        idleSelector.RecordPlayback(action, startedAt);
        return true;
    }

    internal void SetIdleAllowed(bool stationary) => idleAllowed = stationary;

    public void SetMovement(Vector2 stick)
    {
        movement = stick.sqrMagnitude < 0.04f ? Action.Idle
            : Mathf.Abs(stick.x) >= Mathf.Abs(stick.y) ? Action.Walk : Action.Step;
        if (movement == Action.Step && !HasClip(Action.Step))
        {
            movement = Action.Walk;
        }
        mirrorMovement = movement == Action.Walk && stick.x > 0f;
        if (playingIdleVariant || playingDialogue ? movement != Action.Idle : Priority(currentAction) == 0)
        {
            if (currentAction != movement)
            {
                Play(movement, "movement");
            }
        }
    }

    public void BeginLift()
    {
        movement = Action.Idle;
        mirrorMovement = false;
        landedAt = double.NegativeInfinity;
        visual.localScale = Vector3.one;
        Play(Action.Lifted, "lift");
    }

    public void Land()
    {
        if (currentAction == Action.Lifted || playingIdleVariant || playingDialogue)
        {
            Play(Action.Idle, "placement");
        }
        landedAt = Time.unscaledTimeAsDouble;
    }

    public bool IsInSpriteRegion(Vector3 point, Rect region, float depthTolerance)
    {
        return GetSpriteRegionVolume(region, depthTolerance).Contains(transform.InverseTransformPoint(point));
    }

    internal Vector3 HairCenter => transform.TransformPoint(GetSpriteRegionVolume(HairRegion, 0f).center);

    internal Vector3 SpeechAnchor
    {
        get
        {
            Vector3 anchor = HairCenter;
            anchor.y = transform.position.y + visibleWorldHeight;
            return anchor;
        }
    }

    private Bounds GetSpriteRegionVolume(Rect region, float depthTolerance)
    {
        Bounds canvas = restCanvas;
        float depth = depthTolerance / Mathf.Abs(transform.lossyScale.z);
        var volume = new Bounds();
        volume.SetMinMax(new Vector3(canvas.min.x + region.xMin * canvas.size.x,
                canvas.max.y - region.yMax * canvas.size.y, -depth),
            new Vector3(canvas.min.x + region.xMax * canvas.size.x,
                canvas.max.y - region.yMin * canvas.size.y, depth));
        return volume;
    }

    public bool TryGetSpriteGrip(Vector3 thumb, Vector3 index, Rect region, float depthTolerance, out float fraction)
    {
        Bounds volume = GetSpriteRegionVolume(region, depthTolerance);
        Vector3 from = transform.InverseTransformPoint(thumb);
        Vector3 to = transform.InverseTransformPoint(index);
        Vector3 span = to - from;
        fraction = 0.5f;
        if (volume.Contains(from + span * fraction))
        {
            return true;
        }

        if (volume.Contains(from))
        {
            fraction = 0f;
            return true;
        }

        float length = span.magnitude;
        if (length <= Mathf.Epsilon || !volume.IntersectRay(new Ray(from, span), out float distance) || distance > length)
        {
            return false;
        }

        fraction = Mathf.Clamp01(distance / length);
        return true;
    }

    private static int Priority(Action action) => action switch
    {
        Action.Lifted => 4,
        Action.HeadAnnoyed or Action.BodyTicklish => 3,
        Action.HeadShy or Action.BodyHappy or Action.Startled => 2,
        Action.Wave or Action.Curious => 1,
        _ => 0
    };

    private void Play(Action action, string interruptReason = null)
    {
        if (playingIdleVariant && interruptReason != null)
        {
            LogIdleEnd($"interrupted by {interruptReason}", Time.unscaledTimeAsDouble - startedAt);
        }
        currentAction = action;
        bool liftedWithoutClip = action == Action.Lifted && !HasClip(Action.Lifted);
        current = liftedWithoutClip ? clips[Action.Idle] : clips[action];
        startedAt = Time.unscaledTimeAsDouble;
        playingIdleVariant = false;
        playingDialogue = false;
        if (action == Action.Idle)
        {
            ScheduleIdleCheck(startedAt);
        }
        ShowFrame(current.Frames[0]);
        PlayAudio(liftedWithoutClip ? null : current);
    }

    private void PlayAudio(Clip clip)
    {
        if (actionAudio != null && actionAudio.isPlaying)
        {
            (actionAudio, fadingAudio) = (fadingAudio, actionAudio);
            fadeStartedAt = startedAt;
            fadeStartVolume = fadingAudio.volume;
        }
        StopAudio(actionAudio);
        if (clip?.Audio == null || clip.Volume <= 0f || !isActiveAndEnabled)
        {
            return;
        }
        if (actionAudio == null)
        {
            actionAudio = AddActionAudioSource();
            fadingAudio = AddActionAudioSource();
        }
        actionAudio.clip = clip.Audio;
        actionAudio.volume = clip.Volume;
        actionAudio.loop = currentAction == Action.Idle;
        actionAudio.Play();
    }

    private AudioSource AddActionAudioSource()
    {
        var source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = desktopControls ? 0f : 1f;
        source.dopplerLevel = 0f;
        source.minDistance = 0.65f;
        source.maxDistance = 6f;
        return source;
    }

    private void UpdateAudioFade(double now)
    {
        if (fadingAudio == null || fadingAudio.clip == null)
        {
            return;
        }
        float progress = (float)((now - fadeStartedAt) / AudioFadeSeconds);
        if (progress >= 1f || !fadingAudio.isPlaying)
        {
            StopAudio(fadingAudio);
            return;
        }
        fadingAudio.volume = fadeStartVolume * (1f - Mathf.Clamp01(progress));
    }

    private static void StopAudio(AudioSource source)
    {
        if (source != null && source.clip != null)
        {
            source.Stop();
            source.clip = null;
        }
    }

    private void ShowFrame(Sprite frame)
    {
        if (pet.sprite == frame)
        {
            return;
        }
        pet.sprite = frame;
        if (runtimeSpriteMaterial != null && runtimeSpriteMaterial.mainTexture != frame.texture)
        {
            runtimeSpriteMaterial.mainTexture = frame.texture;
        }
    }

    private void LogIdleEnd(string result, double elapsed) =>
        Debug.Log($"MRPet: idle variant {AvatarId}/{currentAction} {result} at {elapsed:F2}/{current.Duration:F2}s.");

    private void ScheduleIdleCheck(double now)
    {
        Avatar avatar = avatars[avatarIndex];
        nextIdleAt = now + UnityEngine.Random.Range(avatar.idleMinSeconds, avatar.idleMaxSeconds);
    }

    private static ClipInfo ReadClipInfo(string directory)
    {
        TextAsset metadata = Resources.Load<TextAsset>($"{directory}/clip");
        if (metadata == null)
        {
            throw new InvalidOperationException($"Missing clip metadata: {directory}/clip.json");
        }

        ClipInfo info = JsonUtility.FromJson<ClipInfo>(metadata.text);
        int framesPerPage = info.columns * info.rows;
        if (info.frameWidth <= 0 || info.frameHeight <= 0 || info.columns <= 0 || info.rows <= 0 ||
            info.frameCount <= 0 || info.fps <= 0 || info.pages == null ||
            info.pages.Length != (info.frameCount - 1) / framesPerPage + 1)
        {
            throw new InvalidOperationException($"Invalid clip metadata: {directory}/clip.json");
        }

        return info;
    }

    private static Clip LoadClip(ClipBinding binding, ClipInfo info, ClipInfo reference, Vector2 pivot)
    {
        string directory = binding.resource;
        int framesPerPage = info.columns * info.rows;
        var frames = new Sprite[info.frameCount];
        float pixelsPerUnit = 100f * info.frameHeight / reference.frameHeight;
        if (info.anchorTops is { Length: > 0 } && info.anchorTops.Length != info.frameCount)
        {
            throw new InvalidOperationException($"Incomplete suspension anchors for {directory}.");
        }

        var textures = new Texture2D[info.pages.Length];
        for (int pageIndex = 0; pageIndex < info.pages.Length; pageIndex++)
        {
            var texture = Resources.Load<Texture2D>($"{directory}/{info.pages[pageIndex]}");
            if (texture == null || texture.width != info.columns * info.frameWidth ||
                texture.height != info.rows * info.frameHeight)
            {
                throw new InvalidOperationException($"Missing or resized atlas: {directory}/{info.pages[pageIndex]}");
            }
            textures[pageIndex] = texture;
        }

        for (int pageIndex = 0; pageIndex < textures.Length; pageIndex++)
        {
            Texture2D texture = textures[pageIndex];
            int firstFrame = pageIndex * framesPerPage;
            int frameCount = Math.Min(framesPerPage, frames.Length - firstFrame);
            for (int cell = 0; cell < frameCount; cell++)
            {
                int x = cell % info.columns * info.frameWidth;
                // The PNG starts at the top; Sprite.Create measures Y from the bottom.
                int y = texture.height - (cell / info.columns + 1) * info.frameHeight;
                var rect = new Rect(x, y, info.frameWidth, info.frameHeight);
                int index = firstFrame + cell;
                Vector2 framePivot = pivot;
                if (info.anchorTops is { Length: > 0 })
                {
                    framePivot.y += reference.referenceTop / (float)reference.frameHeight - info.anchorTops[index];
                }
                frames[index] = Sprite.Create(texture, rect, framePivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
            }
        }

        AudioClip audio = null;
        if (!string.IsNullOrWhiteSpace(binding.audio))
        {
            audio = Resources.Load<AudioClip>(binding.audio);
            if (audio == null || (audio.loadState != AudioDataLoadState.Loaded && !audio.LoadAudioData()))
            {
                Debug.LogWarning($"MRPet: could not load action audio {binding.audio}.");
                audio = null;
            }
        }
        return new Clip(info.fps, frames, audio, Mathf.Clamp01(binding.volume));
    }

    private void OnDisable()
    {
        StopAudio(actionAudio);
        StopAudio(fadingAudio);
    }

    private void OnDestroy()
    {
        ReleaseClips(clips);
        if (runtimeSpriteMaterial != null)
        {
            Destroy(runtimeSpriteMaterial);
        }
    }

    private static void ReleaseClips(Dictionary<Action, Clip> loaded)
    {
        foreach (Clip clip in loaded.Values)
        {
            foreach (Sprite frame in clip.Frames)
            {
                Destroy(frame);
            }
        }
    }
}
