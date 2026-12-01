using System.IO;
using System.Linq;
using Meta.XR.EnvironmentDepth;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;

public static class BuildQuestPreview
{
    private const string ScenePath = "Assets/Quest/QuestOcclusionPreview.unity";
    private const string QuestFolder = "Assets/Quest";
    private const string RigPath = "Packages/com.meta.xr.sdk.core/Prefabs/OVRCameraRig.prefab";
    internal static bool IncludeAdbTests { get; private set; }

    [MenuItem("MRPet/Build Quest Preview APK")]
    public static void BuildAndroid() => BuildAndroid(false);

    [MenuItem("MRPet/Build Quest ADB Test APK")]
    public static void BuildAdbTestAndroid() => BuildAndroid(true);

    private static void BuildAndroid(bool adbTests)
    {
        ConfigureAndroid(adbTests);
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
        {
            CreatePreviewScene();
        }
        else
        {
            EnsureHandGrabInScene();
        }

        Directory.CreateDirectory("Build");
        IncludeAdbTests = adbTests;
        try
        {
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = adbTests ? "Build/MRPet-Quest-M6-Test.apk" : "Build/MRPet-Quest-M6.apk",
                target = BuildTarget.Android,
                extraScriptingDefines = adbTests ? new[] { "MRPET_ADB_TEST" } : System.Array.Empty<string>()
            });
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new BuildFailedException($"Quest preview build returned {report.summary.result}.");
            }
        }
        finally
        {
            IncludeAdbTests = false;
        }
    }

    private static void ConfigureAndroid(bool adbTests)
    {
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.mrpet.quest");
        PlayerSettings.bundleVersion = adbTests ? "0.12.8-m6-test" : "0.12.8-m6";
        PlayerSettings.Android.bundleVersionCode = 26;
        PlayerSettings.Android.forceInternetPermission = true;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)32;
        PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)32;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        EditorUserBuildSettings.buildAppBundle = false;

        if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey,
                out XRGeneralSettingsPerBuildTarget xrSettings))
        {
            xrSettings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(xrSettings, $"{QuestFolder}/XR General Settings.asset");
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, xrSettings, true);
        }

        if (!xrSettings.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
        {
            xrSettings.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
        }

        var androidSettings = xrSettings.SettingsForBuildTarget(BuildTargetGroup.Android);
        androidSettings.InitManagerOnStart = true;
        var manager = androidSettings.Manager;
        if (!manager.activeLoaders.Any(loader => loader is Unity.XR.Oculus.OculusLoader) &&
            !XRPackageMetadataStore.AssignLoader(manager, "Unity.XR.Oculus.OculusLoader", BuildTargetGroup.Android))
        {
            throw new BuildFailedException("Unity could not assign the Oculus XR loader for Android.");
        }

        const string oculusSettingsKey = "Unity.XR.Oculus.Settings";
        if (!EditorBuildSettings.TryGetConfigObject(oculusSettingsKey, out Unity.XR.Oculus.OculusSettings oculus))
        {
            oculus = ScriptableObject.CreateInstance<Unity.XR.Oculus.OculusSettings>();
            AssetDatabase.CreateAsset(oculus, $"{QuestFolder}/Oculus Settings.asset");
            EditorBuildSettings.AddConfigObject(oculusSettingsKey, oculus, true);
        }

        oculus.m_StereoRenderingModeAndroid = Unity.XR.Oculus.OculusSettings.StereoRenderingModeAndroid.Multiview;
        oculus.TargetQuest2 = false;
        oculus.TargetQuestPro = false;
        oculus.TargetQuest3 = true;
        EditorUtility.SetDirty(oculus);
        EditorUtility.SetDirty(androidSettings);

        var metaConfig = OVRProjectConfig.CachedProjectConfig;
        metaConfig.targetDeviceTypes.Clear();
        metaConfig.targetDeviceTypes.Add(OVRProjectConfig.DeviceType.Quest3);
        metaConfig.targetDeviceTypes.Add(OVRProjectConfig.DeviceType.Quest3S);
        metaConfig.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Required;
        metaConfig.sceneSupport = OVRProjectConfig.FeatureSupport.Supported;
        metaConfig.handTrackingSupport = OVRProjectConfig.HandTrackingSupport.ControllersAndHands;
        metaConfig.handTrackingFrequency = OVRProjectConfig.HandTrackingFrequency.HIGH;
        OVRProjectConfig.CommitProjectConfig(metaConfig);
        AssetDatabase.SaveAssets();
    }

    private static void CreatePreviewScene()
    {
        var previous = EditorSceneManager.GetActiveScene();
        bool keepPrevious = previous.IsValid() && !string.IsNullOrEmpty(previous.path);
        if (!keepPrevious && previous.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            throw new BuildFailedException("Quest scene creation was cancelled.");
        }

        var mode = keepPrevious ? NewSceneMode.Additive : NewSceneMode.Single;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, mode);
        EditorSceneManager.SetActiveScene(scene);

        var rigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RigPath);
        var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab, scene);
        var tracking = rig.GetComponent<OVRManager>();
        var trackingSettings = new SerializedObject(tracking);
        trackingSettings.FindProperty("_trackingOriginType").intValue = (int)OVRManager.TrackingOrigin.FloorLevel;
        trackingSettings.FindProperty("isInsightPassthroughEnabled").boolValue = true;
        trackingSettings.FindProperty("requestScenePermissionOnStartup").boolValue = true;
        trackingSettings.ApplyModifiedPropertiesWithoutUndo();

        var head = rig.transform.Find("TrackingSpace/CenterEyeAnchor");
        var camera = head.GetComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.clear;
        camera.allowHDR = false;
        PrefabUtility.RecordPrefabInstancePropertyModifications(camera);

        var passthrough = rig.AddComponent<OVRPassthroughLayer>();
        passthrough.overlayType = OVROverlay.OverlayType.Underlay;
        var depth = rig.AddComponent<EnvironmentDepthManager>();
        depth.OcclusionShadersMode = OcclusionShadersMode.SoftOcclusion;

        var objects = new GameObject("Occlusion targets");
        objects.transform.position = new Vector3(0f, 0.75f, 1.35f);
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = "Occlusion reference cube";
        cube.transform.SetParent(objects.transform, false);
        cube.transform.localPosition = new Vector3(-0.19f, 0.084f, 0f);
        cube.transform.localScale = Vector3.one * 0.16f;
        Object.DestroyImmediate(cube.GetComponent<Collider>());
        var cubeMaterial = CreateMaterial("Reference Cube", new Color(1f, 0.58f, 0.08f), CullMode.Back);
        cube.GetComponent<Renderer>().sharedMaterial = cubeMaterial;
        cube.SetActive(false);

        var petObject = new GameObject("MRPet");
        petObject.transform.SetParent(objects.transform, false);
        petObject.transform.localPosition = new Vector3(0.15f, 0.004f, 0f);
        var pet = petObject.AddComponent<PetPreview>();
        var petSettings = new SerializedObject(pet);
        petSettings.FindProperty("desktopControls").boolValue = false;
        petSettings.FindProperty("visibleWorldHeight").floatValue = 0.18f;
        petSettings.FindProperty("spriteMaterial").objectReferenceValue = CreateMaterial("Pet Sprite", Color.white, CullMode.Off, 0.012f);
        petSettings.ApplyModifiedPropertiesWithoutUndo();

        var preview = objects.AddComponent<QuestOcclusionPreview>();
        preview.Head = head;
        preview.Objects = objects.transform;
        preview.Pet = pet;
        preview.Depth = depth;
        preview.Passthrough = passthrough;
        AddHandGrab(preview);
        EditorSceneManager.SaveScene(scene, ScenePath);
        if (keepPrevious)
        {
            EditorSceneManager.SetActiveScene(previous);
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    private static void EnsureHandGrabInScene()
    {
        var scene = SceneManager.GetSceneByPath(ScenePath);
        bool openedHere = !scene.isLoaded;
        var previous = SceneManager.GetActiveScene();
        bool canOpenAdditive = !string.IsNullOrEmpty(previous.path);
        if (openedHere)
        {
            if (!canOpenAdditive && previous.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                throw new BuildFailedException("Quest scene setup was cancelled.");
            }

            scene = EditorSceneManager.OpenScene(ScenePath, canOpenAdditive ? OpenSceneMode.Additive : OpenSceneMode.Single);
        }

        var preview = scene.GetRootGameObjects().Select(root => root.GetComponent<QuestOcclusionPreview>())
            .Single(component => component != null);
        if (!preview.TryGetComponent<QuestHandGrab>(out _))
        {
            AddHandGrab(preview);
            EditorSceneManager.SaveScene(scene);
        }

        if (openedHere && canOpenAdditive)
        {
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    private static void AddHandGrab(QuestOcclusionPreview preview)
    {
        Transform trackingSpace = preview.Head.parent;
        var grip = preview.gameObject.AddComponent<QuestHandGrab>();
        bool useOpenXrSkeleton = OVRRuntimeSettings.Instance.HandSkeletonVersion == OVRHandSkeletonVersion.OpenXR;
        grip.LeftHand = AddTrackedHand(trackingSpace.Find("LeftHandAnchor"), OVRHand.Hand.HandLeft,
            useOpenXrSkeleton ? OVRSkeleton.SkeletonType.XRHandLeft : OVRSkeleton.SkeletonType.HandLeft);
        grip.RightHand = AddTrackedHand(trackingSpace.Find("RightHandAnchor"), OVRHand.Hand.HandRight,
            useOpenXrSkeleton ? OVRSkeleton.SkeletonType.XRHandRight : OVRSkeleton.SkeletonType.HandRight);
    }

    private static OVRHand AddTrackedHand(Transform anchor, OVRHand.Hand handType, OVRSkeleton.SkeletonType skeletonType)
    {
        var tracker = new GameObject("Hand tracking data");
        SceneManager.MoveGameObjectToScene(tracker, anchor.gameObject.scene);
        tracker.transform.SetParent(anchor, false);

        var hand = tracker.AddComponent<OVRHand>();
        var handSettings = new SerializedObject(hand);
        handSettings.FindProperty("HandType").intValue = (int)handType;
        handSettings.ApplyModifiedPropertiesWithoutUndo();

        var skeleton = new SerializedObject(tracker.AddComponent<OVRSkeleton>());
        skeleton.FindProperty("_skeletonType").intValue = (int)skeletonType;
        skeleton.FindProperty("_updateRootScale").boolValue = true;
        skeleton.ApplyModifiedPropertiesWithoutUndo();
        return hand;
    }

    private static Material CreateMaterial(string name, Color color, CullMode cull, float footDepthBias = 0f)
    {
        string path = $"{QuestFolder}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
        {
            return material;
        }

        var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{QuestFolder}/PetEnvironmentOcclusion.shader");
        material = new Material(shader) { color = color };
        material.SetFloat("_Cull", (float)cull);
        material.SetFloat("_FootDepthBias", footDepthBias);
        AssetDatabase.CreateAsset(material, path);
        return material;
    }
}
