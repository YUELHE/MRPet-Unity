using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class QuestFootShadows
{
    private const float FadeHeight = 0.6f;
    private const float SurfaceOffset = 0.002f;
    private static readonly int Tint = Shader.PropertyToID("_Color");
    private static readonly int SurfaceHeight = Shader.PropertyToID("_MRPetSurfaceHeight");
    private readonly Mesh mesh;
    private readonly Texture2D texture;
    private readonly Material material;
    private readonly MaterialPropertyBlock properties = new();
    private readonly Dictionary<PetPreview, MeshRenderer> renderers = new();

    public QuestFootShadows(Shader shader)
    {
        mesh = new Mesh { name = "MRPet foot shadow quad" };
        mesh.vertices = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f),
            new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f) };
        mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        texture = CreateFeatheredTexture();
        material = new Material(shader)
        {
            name = "MRPet foot shadow",
            mainTexture = texture,
            renderQueue = (int)RenderQueue.Transparent - 1
        };
        material.SetFloat("_FootDepthBias", 0.012f);
        material.SetFloat("_MRPetGrounded", 1f);
    }

    public void Update(PetPreview pet, float height, float footClearance)
    {
        Vector3 position = pet.transform.position;
        float lifted = Mathf.Clamp01((position.y - footClearance - height) / FadeHeight);
        if (!renderers.TryGetValue(pet, out MeshRenderer renderer))
        {
            var shadow = new GameObject("FootShadow", typeof(MeshFilter), typeof(MeshRenderer));
            shadow.transform.SetParent(pet.transform, false);
            shadow.GetComponent<MeshFilter>().sharedMesh = mesh;
            renderer = shadow.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderers.Add(pet, renderer);
        }

        renderer.enabled = lifted < 1f;
        position.y = height + SurfaceOffset;
        Transform shadowTransform = renderer.transform;
        shadowTransform.SetPositionAndRotation(position, Quaternion.identity);
        float scale = pet.AppearanceHeight * Mathf.Lerp(1f, 1.4f, lifted);
        Vector3 parentScale = pet.transform.lossyScale;
        shadowTransform.localScale = new Vector3(0.78f * scale / parentScale.x, 1f / parentScale.y,
            0.48f * scale / parentScale.z);
        properties.SetColor(Tint, new Color(0f, 0f, 0f, 0.65f * (1f - lifted)));
        properties.SetFloat(SurfaceHeight, height);
        renderer.SetPropertyBlock(properties);
    }

    public void Forget(PetPreview pet) => renderers.Remove(pet);

    public void Dispose()
    {
        Object.Destroy(material);
        Object.Destroy(mesh);
        Object.Destroy(texture);
    }

    private static Texture2D CreateFeatheredTexture()
    {
        const int size = 64;
        float edge = Mathf.Exp(-3.5f);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var offset = new Vector2((x + 0.5f) * (2f / size) - 1f, (y + 0.5f) * (2f / size) - 1f);
                float alpha = Mathf.Clamp01((Mathf.Exp(-3.5f * offset.sqrMagnitude) - edge) / (1f - edge));
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
            }
        }
        var result = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
        {
            name = "MRPet feathered shadow",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        result.SetPixels32(pixels);
        result.Apply(false, true);
        return result;
    }
}
