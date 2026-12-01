using UnityEditor;
using UnityEngine;

public sealed class PetAtlasImporter : AssetPostprocessor
{
    private void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Resources/PetAnimations/", System.StringComparison.Ordinal))
        {
            return;
        }

        var atlas = (TextureImporter)assetImporter;
        atlas.textureType = TextureImporterType.Default;
        atlas.alphaSource = TextureImporterAlphaSource.FromInput;
        atlas.alphaIsTransparency = true;
        atlas.npotScale = TextureImporterNPOTScale.None;
        atlas.maxTextureSize = 2048;
        atlas.mipmapEnabled = false;
        atlas.wrapMode = TextureWrapMode.Clamp;
        atlas.filterMode = FilterMode.Bilinear;
        atlas.textureCompression = TextureImporterCompression.CompressedHQ;
    }
}
