using UnityEngine;

// Holds the UI style (Holz, the only one since 2026-12-18) and applies it to every UiSkin in the scene (also inactive ones) in Awake.
public class UiStyles : MonoBehaviour
{
    [SerializeField] UiStyle[] styles;
    [SerializeField] int startIndex;

    public static UiStyle Current { get; private set; }

    void Awake()
    {
        Apply(styles[startIndex]);
    }

    public void Apply(UiStyle style)
    {
        Current = style;
        foreach (var skin in FindObjectsByType<UiSkin>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            skin.Apply(style);
    }
}
