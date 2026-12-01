using System.IO;
using System.Xml;
using UnityEditor.Android;

internal sealed class VoiceAndroidManifest : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => int.MaxValue;

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        const string android = "http://schemas.android.com/apk/res/android";
        const string microphone = "android.permission.RECORD_AUDIO";
        // The Oculus callbacks can rewrite unityLibrary. Declare the permission in the app module.
        string manifest = Path.Combine(path, "..", "launcher", "src", "main", "AndroidManifest.xml");
        var document = new XmlDocument();
        document.Load(manifest);
        XmlElement root = document.DocumentElement;
        var permissions = root.SelectNodes("uses-permission");
        bool microphoneDeclared = false;
        foreach (XmlElement permission in permissions)
        {
            microphoneDeclared |= permission.GetAttribute("name", android) == microphone;
        }
        if (!microphoneDeclared)
        {
            XmlElement node = document.CreateElement("uses-permission");
            node.SetAttribute("name", android, microphone);
            root.PrependChild(node);
        }
        const string providerClass = "com.mrpet.test.QuestTestProvider";
        XmlNode application = root.SelectSingleNode("application");
        foreach (XmlElement provider in application.SelectNodes("provider"))
        {
            if (provider.GetAttribute("name", android) == providerClass)
            {
                application.RemoveChild(provider);
                break;
            }
        }
        if (BuildQuestPreview.IncludeAdbTests)
        {
            XmlElement provider = document.CreateElement("provider");
            provider.SetAttribute("name", android, providerClass);
            provider.SetAttribute("authorities", android, "com.mrpet.quest.test");
            provider.SetAttribute("exported", android, "true");
            provider.SetAttribute("grantUriPermissions", android, "false");
            provider.SetAttribute("permission", android, "android.permission.DUMP");
            application.AppendChild(provider);
        }
        document.Save(manifest);
    }
}
