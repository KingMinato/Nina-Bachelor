using System.Collections.Generic;
using UnityEngine;

// Applies the furnishing variant (Holz, the only one since 2026-12-18) in Awake, before the mirror worlds copy Room 1:
// shell materials and the variant's parts. Applying later would rebuild the mirror copies.
public class RoomVariants : MonoBehaviour
{
    [SerializeField] RoomVariant[] variants;
    [SerializeField] int startIndex;
    [Tooltip("The shell surfaces of both rooms (only the real rooms, not the mirror copies).")]
    [SerializeField] Transform[] rooms;
    [SerializeField] MirrorWorld[] mirrorWorlds;

    readonly List<RoomSurface> surfaces = new List<RoomSurface>();

    void Awake()
    {
        foreach (var room in rooms)
            surfaces.AddRange(room.GetComponentsInChildren<RoomSurface>(true));
        Apply(variants[startIndex]);
    }

    public void Apply(RoomVariant variant)
    {
        // Variants may share parts (e.g. the plain door leaf), so switch everything off first.
        foreach (var v in variants)
            v.SetPartsActive(false);
        variant.SetPartsActive(true);
        foreach (var surface in surfaces)
            surface.SetMaterial(variant.MaterialFor(surface.SurfaceKind));
        foreach (var world in mirrorWorlds)
            world.RebuildRoom();
    }
}
