using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class BuildPetPreview
{
    [MenuItem("MRPet/Build Windows Preview")]
    public static void BuildWindows()
    {
        PlayerSettings.companyName = "MRPet";
        PlayerSettings.productName = "MRPet Preview";
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 960;
        PlayerSettings.defaultScreenHeight = 640;

        const string output = "Build/MRPet.exe";
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/PetPreview.unity" }, output,
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded)
        {
            throw new BuildFailedException($"Windows preview build returned {report.summary.result}.");
        }
    }
}
