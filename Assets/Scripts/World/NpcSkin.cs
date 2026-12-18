using UnityEngine;

// Gives the NPC the skin colour of the player's avatar, so it is of the player's race (thesis author, 2026-12-18).
// Hood and face cloth stay, so mostly the hands and the eyes show it. Sits on the NPC root (AvatarBuilder).
public class NpcSkin : MonoBehaviour
{
    // The Fantasy Hero shader paints these masks with the skin colour.
    static readonly int[] SkinProperties =
        { Shader.PropertyToID("_Color_Skin"), Shader.PropertyToID("_Color_Stubble"), Shader.PropertyToID("_Color_Scar") };

    Material material;

    public void Set(Color skin)
    {
        if (material == null)
        {
            // One copy for all parts: they share the NPC material.
            var renderers = GetComponentsInChildren<Renderer>(true);
            material = new Material(renderers[0].sharedMaterial);
            foreach (var r in renderers)
                r.sharedMaterial = material;
        }
        foreach (var id in SkinProperties)
            material.SetColor(id, skin);
    }
}
