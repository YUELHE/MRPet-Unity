using System;
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Meta.XR.EnvironmentDepth;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using UnityEngine.XR;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

public sealed partial class QuestOcclusionPreview : MonoBehaviour
{
    private const float DefaultHeight = 0.75f;
    private const float DefaultDistance = 1.35f;
    private const float PlacementSpeed = 0.5f;
    private const float TableNormalMinY = 0.9397f;
    private const float ViewerMoveDistance = 0.18f;
    private const double SurfaceSampleInterval = 0.20;
    private static readonly int SurfaceHeight = Shader.PropertyToID("_MRPetSurfaceHeight");
    private static readonly int Grounded = Shader.PropertyToID("_MRPetGrounded");

    public Transform Head;
    public Transform Objects;
    public PetPreview Pet;
    public EnvironmentDepthManager Depth;
    public OVRPassthroughLayer Passthrough;

    private Vector3 placementOrigin;
    private Vector3 placementForward = Vector3.forward;
    private float distance = DefaultDistance;
    private float height = DefaultHeight;
    private float lateralOffset;
    private bool placedFromHead;
    private bool reportedDepth;
    private EnvironmentRaycastManager raycaster;
    private QuestHandGrab handGrab;
    private Vector3 petHome;
    private bool probingSurface;
    private bool occlusionEnabled = true;
    private bool hasPoseSample;
    private Vector3 lastPetPosition;
    private Vector3 lastHeadPosition;
    private QuestVoiceSession voice;
    private readonly List<PetPreview> characters = new();
    private readonly Dictionary<PetPreview, SurfaceSample> surfaces = new();
    private QuestFootShadows footShadows;
    private MRUKRoom currentRoom;
    private double nextSurfaceSampleAt;
    private Coroutine depthSupportProbe;
    private double nextDepthSupportAt;
    private Vector3 viewerActivityPosition;
    private bool headTracked;
#if UNITY_ANDROID && !UNITY_EDITOR
    private GameObject ownedRoomModel;
    private bool roomLoadStarted;
#endif
    private float appearanceHeight;
    private Material appearanceMaterial;
    private int nextCharacterNumber = 1;

    private sealed class SurfaceSample
    {
        public Vector3? DepthContact;
        public QuestRoomContext.Surface Support;
        public Vector3? WalkHome;
    }

    public bool CanStartGrab => placedFromHead && !probingSurface && !(voice?.SettingsOpen ?? false);
    public float SurfaceClearance => petHome.y;
    internal IReadOnlyList<PetPreview> Characters => characters;
    internal void NotifyPhysicalEvent(PetPreview character, PetPhysicalEvent evt) =>
        voice?.NotifyPhysicalEvent(character, evt);
    internal void RecordInteraction()
    {
        PostponeWalk();
        voice?.RecordInteraction();
    }

    internal void InteractWithCharacter(PetPreview character)
    {
        RecordInteraction();
        if (CanStartGrab && character != null && characters.Contains(character))
        {
            FocusCharacter(character);
        }
    }

    internal void RecordSurfaceContact(PetPreview character, Vector3? contact)
    {
        if (character != null && surfaces.TryGetValue(character, out SurfaceSample sample))
        {
            sample.DepthContact = contact;
            sample.WalkHome = null;
            nextSurfaceSampleAt = 0;
        }
    }

    internal string DescribeEnvironment(PetPreview character)
    {
        if (!headTracked || character == null || !surfaces.TryGetValue(character, out SurfaceSample sample))
        {
            return null;
        }

        Vector3 feet = character.transform.position;
        MRUKRoom room = GetTrackedRoom();
        var support = QuestRoomContext.ResolveSupport(room, feet, sample.DepthContact);
        return QuestRoomContext.Describe(room, support, feet, character == handGrab?.MovingPet,
            character.AppearanceHeight, Head.position, Head.forward);
    }

    private void Awake()
    {
        handGrab = GetComponent<QuestHandGrab>();
        petHome = Pet.transform.localPosition;
        appearanceHeight = Pet.AppearanceHeight;
        appearanceMaterial = Pet.AppearanceMaterial;
        Pet.SceneNumber = nextCharacterNumber++;
        characters.Add(Pet);
        surfaces.Add(Pet, new SurfaceSample());
    }

    private void OnEnable()
    {
        Passthrough.passthroughLayerResumed.AddListener(OnPassthroughReady);
        OVRManager.InputFocusLost += OnInputFocusLost;
        OVRManager.InputFocusAcquired += OnInputFocusAcquired;
        ApplyOcclusion();
    }

    private void Start()
    {
        if (appearanceMaterial != null)
        {
            footShadows = new QuestFootShadows(appearanceMaterial.shader);
        }
        voice = gameObject.AddComponent<QuestVoiceSession>();
        voice.Initialize(this);
#if MRPET_ADB_TEST && UNITY_ANDROID && !UNITY_EDITOR
        gameObject.AddComponent<QuestAdbTest>().Initialize(this, voice);
#endif
        Debug.Log($"MRPet Quest: diagnostic build {Application.version} started.");
        if (OVRManager.display != null)
        {
            OVRManager.display.RecenteredPose += OnTrackingRecentered;
        }
    }

    private void OnDestroy()
    {
        footShadows?.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR
        if (ownedRoomModel != null)
        {
            Destroy(ownedRoomModel);
        }
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private async void LoadRoomModel()
    {
        roomLoadStarted = true;
        try
        {
            MRUK model = MRUK.Instance;
            if (model == null)
            {
                ownedRoomModel = new GameObject("MRPet room model");
                ownedRoomModel.SetActive(false);
                model = ownedRoomModel.AddComponent<MRUK>();
                model.SceneSettings = new MRUK.MRUKSettings { LoadSceneOnStartup = false };
                model.EnableWorldLock = false;
                ownedRoomModel.SetActive(true);
            }
            if (!model.IsInitialized)
            {
                var result = await model.LoadSceneFromDevice(requestSceneCaptureIfNoDataFound: false);
                if (this != null)
                {
                    nextSurfaceSampleAt = 0;
                    Debug.Log($"MRPet Quest: room model {result}; {model.Rooms.Count} rooms.");
                }
            }
        }
        catch (Exception error)
        {
            Debug.LogWarning($"MRPet Quest: room model unavailable ({error.GetType().Name}).");
        }
    }
#endif

    private void OnDisable()
    {
        Passthrough.passthroughLayerResumed.RemoveListener(OnPassthroughReady);
        OVRManager.InputFocusLost -= OnInputFocusLost;
        OVRManager.InputFocusAcquired -= OnInputFocusAcquired;
        if (OVRManager.display != null)
        {
            OVRManager.display.RecenteredPose -= OnTrackingRecentered;
        }
        StopWalk("Scene disabled.");
        StopAllCoroutines();
        depthSupportProbe = null;
        if (raycaster != null)
        {
            raycaster.enabled = false;
        }
        probingSurface = false;
    }

    private static void OnInputFocusLost() => Debug.Log("MRPet Quest: XR input focus lost.");
    private static void OnInputFocusAcquired() => Debug.Log("MRPet Quest: XR input focus acquired.");
    private static void OnTrackingRecentered() => Debug.Log("MRPet Quest: XR tracking recentered.");

    private static void OnPassthroughReady(OVRPassthroughLayer layer)
    {
        Debug.Log("MRPet Quest: passthrough layer started.", layer);
    }

    private void Update()
    {
        if (!reportedDepth && Depth.IsDepthAvailable)
        {
            reportedDepth = true;
            Debug.Log("MRPet Quest: environment depth is available.");
        }

        var active = OVRInput.GetActiveController();
        bool rightTouchActive = IsTouchInUse(active, OVRInput.Controller.RTouch, OVRInput.Hand.HandRight,
            handGrab != null && handGrab.RightHand.IsTracked);
        bool leftTouchActive = IsTouchInUse(active, OVRInput.Controller.LTouch, OVRInput.Hand.HandLeft,
            handGrab != null && handGrab.LeftHand.IsTracked);
        bool isMoving = handGrab != null && handGrab.IsMoving;
        headTracked = InputDevices.GetDeviceAtXRNode(XRNode.Head)
            .TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;
#if UNITY_ANDROID && !UNITY_EDITOR
        if (headTracked && !roomLoadStarted && Permission.HasUserAuthorizedPermission(OVRPermissionsRequester.ScenePermission))
        {
            LoadRoomModel();
        }
#endif
        if (!placedFromHead && headTracked)
        {
            ResetCharacter(Pet);
            placedFromHead = true;
            viewerActivityPosition = Head.position;
            Debug.Log("MRPet Quest: initial placement after head tracking started.");
        }
        if (voice != null && voice.HandleInput(leftTouchActive, rightTouchActive, placedFromHead))
        {
            return;
        }
        if (placedFromHead && !probingSurface)
        {
            if (Pet != null && Pet != handGrab?.MovingPet)
            {
                MoveControlledCharacter(rightTouchActive, leftTouchActive);
            }
            if (!isMoving)
            {
                if (leftTouchActive && OVRInput.GetDown(OVRInput.RawButton.X, OVRInput.Controller.LTouch))
                {
                    SwitchSoloAppearance();
                }
                if (rightTouchActive)
                {
                    HandlePointedCharacterButtons();
                }
            }
        }

        if (leftTouchActive && OVRInput.GetDown(OVRInput.RawButton.Y, OVRInput.Controller.LTouch))
        {
            RecordInteraction();
            occlusionEnabled = !occlusionEnabled;
            ApplyOcclusion();
        }
    }

    private static bool IsTouchInUse(OVRInput.Controller active, OVRInput.Controller touch, OVRInput.Hand hand,
        bool trackingBareHand)
    {
        if ((active & touch) == 0)
        {
            return false;
        }

        var inHand = OVRInput.GetControllerIsInHandState(hand);
        return inHand == OVRInput.ControllerInHandState.ControllerInHand ||
            (inHand == OVRInput.ControllerInHandState.NoHand && !trackingBareHand);
    }

    private void MoveControlledCharacter(bool rightTouchActive, bool leftTouchActive)
    {
        Vector2 rightStick = rightTouchActive
            ? OVRInput.Get(OVRInput.RawAxis2D.RThumbstick, OVRInput.Controller.RTouch) : Vector2.zero;
        Vector2 leftStick = leftTouchActive
            ? OVRInput.Get(OVRInput.RawAxis2D.LThumbstick, OVRInput.Controller.LTouch) : Vector2.zero;
        if (rightStick.sqrMagnitude >= 0.04f || Mathf.Abs(leftStick.y) >= 0.2f)
        {
            RecordInteraction();
            surfaces[Pet].WalkHome = null;
        }
        else if (walkingPet == Pet)
        {
            return;
        }
        Pet.SetMovement(rightStick);
        float step = Time.deltaTime * PlacementSpeed;
        distance = Mathf.Clamp(distance + rightStick.y * step, 0.4f, 3.5f);
        lateralOffset = Mathf.Clamp(lateralOffset + rightStick.x * step, -1.5f, 1.5f);
        if (leftStick.y != 0f)
        {
            height = Mathf.Clamp(height + leftStick.y * step, 0f, 2.2f);
        }

        Vector3 right = Vector3.Cross(Vector3.up, placementForward);
        Objects.position = placementOrigin + placementForward * distance + right * lateralOffset + Vector3.up * height;
    }

    private void HandlePointedCharacterButtons()
    {
        if (OVRInput.GetDown(OVRInput.RawButton.A, OVRInput.Controller.RTouch))
        {
            PetPreview target = FindLookTarget(0.96f);
            if (target != null)
            {
                InteractWithCharacter(target);
                ResetCharacter(target);
            }
        }
        if (OVRInput.GetDown(OVRInput.RawButton.B, OVRInput.Controller.RTouch))
        {
            PetPreview target = FindLookTarget(0.96f);
            InteractWithCharacter(target);
            target?.Wave();
        }
        if (OVRInput.GetDown(OVRInput.RawButton.RIndexTrigger, OVRInput.Controller.RTouch))
        {
            PetPreview target = FindLookTarget(0.87f);
            InteractWithCharacter(target);
            if (target != null &&
                !TryProbeSurface(new Ray(Head.position, Head.forward), 3.5f, hit => PlaceCharacterOnSurface(target, hit)))
            {
                Debug.Log("MRPet Quest: surface placement needs environment depth.");
            }
        }
    }

    private PetPreview FindLookTarget(float minimumAlignment)
    {
        if (characters.Count == 1)
        {
            return characters[0];
        }

        PetPreview nearest = null;
        foreach (PetPreview character in characters)
        {
            Vector3 direction = (character.HairCenter - Head.position).normalized;
            float alignment = Vector3.Dot(Head.forward, direction);
            if (alignment > minimumAlignment)
            {
                minimumAlignment = alignment;
                nearest = character;
            }
        }
        return nearest;
    }

    private void ApplyOcclusion()
    {
        Depth.OcclusionShadersMode = occlusionEnabled ? OcclusionShadersMode.SoftOcclusion : OcclusionShadersMode.None;
        Debug.Log($"MRPet Quest: environment occlusion is {occlusionEnabled}.");
    }

    private void PlaceCharacterOnSurface(PetPreview character, Vector3? hit)
    {
        if (character == null || !hit.HasValue)
        {
            return;
        }
        PositionCharacter(character, hit.Value + Vector3.up * SurfaceClearance, HorizontalLook());
        RecordSurfaceContact(character, hit);
        character.Land();
        Debug.Log("MRPet Quest: placed on a level surface.");
    }

    public bool TryProbeSurface(Ray ray, float range, Action<Vector3?> onComplete)
    {
        if (probingSurface)
        {
            return false;
        }
        StopWalk("Surface placement interrupted the walk.");
        if (!Depth.IsDepthAvailable || !EnvironmentRaycastManager.IsSupported)
        {
            if (!QuestRoomContext.TryHitLevelSurface(GetTrackedRoom(), ray, range, out RaycastHit hit, out _))
            {
                return false;
            }
            onComplete(hit.point);
            return true;
        }

        if (depthSupportProbe != null)
        {
            StopCoroutine(depthSupportProbe);
            depthSupportProbe = null;
        }
        StartCoroutine(ProbeSurface(ray, range, onComplete, true));
        return true;
    }

    private IEnumerator ProbeSurface(Ray ray, float range, Action<Vector3?> onComplete, bool manual)
    {
        probingSurface = manual;
        EnableDepthRaycaster();
        try
        {
            float deadline = Time.unscaledTime + 0.6f;
            EnvironmentRaycastHit hit;
            do
            {
                yield return null;
                if (raycaster.Raycast(ray, out hit, range) && hit.normal.y >= TableNormalMinY)
                {
                    onComplete(hit.point);
                    yield break;
                }
            } while (hit.status == EnvironmentRaycastHitStatus.NotReady && Time.unscaledTime < deadline);

            if (manual)
            {
                Debug.Log(hit.status == EnvironmentRaycastHitStatus.Hit
                    ? "MRPet Quest: placement rejected because the surface is too steep."
                    : $"MRPet Quest: surface placement missed ({hit.status}).");
            }
            onComplete(QuestRoomContext.TryHitLevelSurface(GetTrackedRoom(), ray, range, out RaycastHit anchorHit, out _)
                ? anchorHit.point : null);
        }
        finally
        {
            raycaster.enabled = false;
            probingSurface = false;
            if (!manual)
            {
                depthSupportProbe = null;
            }
        }
    }

    private void TrySampleDepthSupport(double now)
    {
        PetPreview character = Pet;
        if (character == null || currentRoom != null || walkRoutine != null || depthSupportProbe != null || now < nextDepthSupportAt ||
            !Depth.IsDepthAvailable || !EnvironmentRaycastManager.IsSupported)
        {
            return;
        }

        Vector3 feet = character.transform.position;
        if (Vector3.Dot(Head.forward, (feet - Head.position).normalized) < 0.75f ||
            (surfaces[character].DepthContact is { } previous &&
             Vector3.ProjectOnPlane(previous - feet, Vector3.up).sqrMagnitude < 0.08f * 0.08f))
        {
            return;
        }

        nextDepthSupportAt = now + 4;
        var ray = new Ray(feet + Vector3.up * 0.035f, Vector3.down);
        depthSupportProbe = StartCoroutine(ProbeSurface(ray, 0.85f, hit =>
        {
            if (hit.HasValue && character != null && character == Pet && character != handGrab?.MovingPet &&
                (character.transform.position - feet).sqrMagnitude < 0.06f * 0.06f)
            {
                RecordSurfaceContact(character, hit);
                Debug.Log($"MRPet Quest: measured depth support for {character.AvatarId}.");
            }
        }, false));
    }

    private MRUKRoom GetTrackedRoom()
    {
        MRUK model = MRUK.Instance;
        MRUKRoom room = model != null && model.IsInitialized ? model.GetCurrentRoom() : null;
        return room != null && room.IsPositionInRoom(Head.position, false) ? room : null;
    }

    private void LateUpdate()
    {
        if (handGrab != null)
        {
            handGrab.UpdateGrab();
        }
        Vector3 petPosition = Pet != null ? Pet.transform.position : lastPetPosition;
        float petJump = Vector3.Distance(petPosition, lastPetPosition);
        bool handMoving = handGrab != null && handGrab.IsMoving;
        bool interactionAllowed = placedFromHead && !probingSurface && !(voice?.SettingsOpen ?? false);
        if (handMoving || probingSurface || !headTracked)
        {
            RecordInteraction();
        }
        if (headTracked && (Head.position - viewerActivityPosition).sqrMagnitude >= ViewerMoveDistance * ViewerMoveDistance)
        {
            viewerActivityPosition = Head.position;
            RecordInteraction();
        }
        double now = Time.unscaledTimeAsDouble;
        bool sampleSurfaces = now >= nextSurfaceSampleAt;
        if (sampleSurfaces)
        {
            currentRoom = GetTrackedRoom();
            nextSurfaceSampleAt = now + SurfaceSampleInterval;
        }
        if (interactionAllowed && headTracked && !handMoving)
        {
            TrySampleDepthSupport(now);
        }
        foreach (PetPreview character in characters)
        {
            bool active = character == Pet;
            bool grounded = character != handGrab?.MovingPet;
            character.SetIdleAllowed(grounded && interactionAllowed &&
                (!active || (hasPoseSample && petJump <= 0.00025f)) && !(voice?.DefersIdle(character) ?? false));
            if (grounded && interactionAllowed && character.CheckViewerApproach(Head.position))
            {
                NotifyPhysicalEvent(character, PetPhysicalEvent.Approached);
            }
            character.SetSurfaceProperties(SurfaceHeight, character.transform.position.y - SurfaceClearance,
                Grounded, grounded);
            Vector3 view = character.transform.position - Head.position;
            Vector3 horizontalView = Vector3.ProjectOnPlane(view, Vector3.up);
            if (horizontalView.sqrMagnitude > 0.001f)
            {
                Vector3 facing = Vector3.Slerp(horizontalView.normalized, view.normalized, 0.45f);
                Quaternion target = Quaternion.LookRotation(facing, Vector3.up);
                character.transform.rotation = Quaternion.Slerp(character.transform.rotation, target,
                    1f - Mathf.Exp(-10f * Time.deltaTime));
            }
            SurfaceSample sample = surfaces[character];
            if (sampleSurfaces)
            {
                sample.Support = QuestRoomContext.ResolveSupport(currentRoom, character.transform.position, sample.DepthContact);
            }
            footShadows?.Update(character, sample.Support.Height, SurfaceClearance);
        }
        voice?.UpdateIdleSpeech(interactionAllowed && headTracked && !handMoving);
        UpdateAutomaticWalk(now);
        float headJump = Vector3.Distance(Head.position, lastHeadPosition);
        if (hasPoseSample && (petJump > 0.15f || headJump > 0.2f))
        {
            Debug.Log($"MRPet Quest: pose jump pet={petJump:F2}m head={headJump:F2}m, " +
                $"probing={probingSurface} moving={handMoving}.");
        }
        hasPoseSample = true;
        lastPetPosition = petPosition;
        lastHeadPosition = Head.position;
    }

    internal PetPreview FindGripTarget(Vector3 thumb, Vector3 index, float depth, out float fraction)
    {
        PetPreview target = null;
        fraction = 0.5f;
        float closest = float.PositiveInfinity;
        foreach (PetPreview character in characters)
        {
            if (!character.TryGetSpriteGrip(thumb, index, character.HairRegion, depth, out float candidateFraction))
            {
                continue;
            }
            Vector3 contact = Vector3.Lerp(thumb, index, candidateFraction);
            float distance = (contact - character.HairCenter).sqrMagnitude;
            if (distance < closest)
            {
                closest = distance;
                target = character;
                fraction = candidateFraction;
            }
        }
        return target;
    }

    internal bool AddCharacter(string avatarId)
    {
        if (!CanChangeCharacter()) return false;
        Vector3 side = Vector3.Cross(Vector3.up, placementForward).normalized * 0.24f;
        if (Pet == null)
        {
            ResetCharacter(null);
        }
        Vector3 position = Pet != null ? Pet.transform.position + side : Objects.TransformPoint(petHome);
        while (characters.Exists(actor => (actor.transform.position - position).sqrMagnitude < 0.19f * 0.19f))
        {
            position += side;
        }
        PetPreview character = PetPreview.CreateAppearance(avatarId, position, appearanceHeight, appearanceMaterial);
        if (character == null) return false;
        character.SceneNumber = nextCharacterNumber++;
        characters.Add(character);
        surfaces.Add(character, new SurfaceSample());
        nextSurfaceSampleAt = 0;
        FocusCharacter(character);
        Debug.Log($"MRPet Quest: added {avatarId}; {characters.Count} characters in scene.");
        return true;
    }

    internal bool SelectCharacter(PetPreview character)
    {
        if (character == null || !characters.Contains(character) || !CanChangeCharacter()) return false;
        FocusCharacter(character);
        return true;
    }

    internal bool RemoveCharacter(PetPreview character)
    {
        int index = characters.IndexOf(character);
        if (index < 0) return false;
        if (walkingPet == character) StopWalk("Walking character was removed.");
        characters.RemoveAt(index);
        surfaces.Remove(character);
        footShadows?.Forget(character);
        handGrab?.ForgetCharacter(character);
        voice?.ForgetCharacter(character);
        if (character == Pet)
        {
            FocusCharacter(characters.Count == 0 ? null : characters[Mathf.Min(index, characters.Count - 1)]);
        }
        else
        {
            voice?.RefreshCharacters();
        }
        character.gameObject.SetActive(false);
        Destroy(character.gameObject);
        Resources.UnloadUnusedAssets();
        Debug.Log($"MRPet Quest: removed {character.AvatarId} #{character.SceneNumber}; {characters.Count} remaining.");
        return true;
    }

    private bool SwitchSoloAppearance()
    {
        if (characters.Count != 1 || !CanChangeCharacter()) return false;
        RecordInteraction();
        string previous = Pet.AvatarId;
        Pet.SwitchAvatar();
        if (Pet.AvatarId != previous)
        {
            voice?.ForgetCharacter(Pet);
        }
        voice?.RefreshCharacters();
        return true;
    }

    private bool CanChangeCharacter() => placedFromHead && !probingSurface && !(handGrab?.IsMoving ?? false);

    private void FocusCharacter(PetPreview character)
    {
        if (character == Pet) return;
        PostponeWalk();
        if (Pet != null)
        {
            Pet.SetMovement(Vector2.zero);
            Pet.transform.SetParent(null, true);
        }
        Pet = character;
        if (Pet != null)
        {
            Vector3 position = Pet.transform.position;
            Pet.transform.SetParent(Objects, true);
            PositionCharacter(Pet, position, placementForward);
            lastPetPosition = position;
        }
        voice?.FocusPet(Pet);
    }

    private Vector3 HorizontalLook()
    {
        Vector3 horizontalLook = Vector3.ProjectOnPlane(Head.forward, Vector3.up);
        return horizontalLook.sqrMagnitude > 0.001f ? horizontalLook.normalized : placementForward;
    }

    private void ResetCharacter(PetPreview character)
    {
        Vector3 forward = HorizontalLook();
        Vector3 origin = new Vector3(Head.position.x, 0f, Head.position.z);
        Vector3 basePoint = origin + forward * DefaultDistance + Vector3.up * DefaultHeight;
        PositionCharacter(character, basePoint + Quaternion.LookRotation(forward, Vector3.up) * petHome, forward);
        RecordSurfaceContact(character, null);
    }

    private void PositionCharacter(PetPreview character, Vector3 position, Vector3 forward)
    {
        if (character != Pet)
        {
            character.transform.position = position;
            return;
        }

        var rotation = Quaternion.LookRotation(forward, Vector3.up);
        Vector3 basePoint = position - rotation * petHome;
        placementForward = forward;
        distance = DefaultDistance;
        height = basePoint.y;
        lateralOffset = 0f;
        placementOrigin = new Vector3(basePoint.x, 0f, basePoint.z) - forward * distance;
        Objects.SetPositionAndRotation(basePoint, rotation);
        if (Pet != null)
        {
            Pet.transform.localPosition = petHome;
        }
    }
}
