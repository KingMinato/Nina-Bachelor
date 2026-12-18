using System;
using UnityEngine;

// Spawns the player avatar into the player rig, puts the camera at its eyes, hides it from the
// first-person camera (only its mirror clones are visible) and hands it to the mirror worlds.
// Spawning again replaces the current avatar (debug avatar switcher).
public class AvatarSpawner : MonoBehaviour
{
    [SerializeField] AvatarDatabase database;
    [SerializeField] PlayerActions playerActions;
    [SerializeField] Camera playerCamera;
    [SerializeField] MirrorWorld[] mirrorWorlds;

    AvatarBody current;
    Action<string> onActionStarted;

    public string[] SpeciesIds => database.Ids;
    public string SpeciesId { get; private set; }
    public string Gender { get; private set; }

    public AvatarBody Spawn(string speciesId, string gender)
    {
        if (current != null)
        {
            playerActions.Started -= onActionStarted;
            Destroy(current.gameObject);
        }

        var body = Instantiate(database.Get(speciesId, gender), playerActions.transform, false);
        playerCamera.transform.localPosition = new Vector3(0f, body.EyeHeight, 0f);
        playerCamera.GetComponent<CameraAim>().SetEyeHeight(body.EyeHeight);
        playerActions.JumpHeightScale = body.JumpHeightScale;
        // The NPC is of the player's race (thesis author, 2026-12-18); it sits in Room 4, which may be hidden.
        FindAnyObjectByType<NpcSkin>(FindObjectsInactive.Include)?.Set(body.Skin);

        onActionStarted = action =>
        {
            if (action == TutorialStep.Crouch)
                body.SetCrouch(true);
            else if (action == TutorialStep.StandUp || action == TutorialStep.CrouchJump)
                body.SetCrouch(false);
            if (action == TutorialStep.Jump || action == TutorialStep.CrouchJump)
                body.PlayJump(playerActions.JumpTotalSeconds);
        };
        playerActions.Started += onActionStarted;

        int hidden = LayerMask.NameToLayer(MirrorWorld.FirstPersonHiddenLayer);
        foreach (var t in body.GetComponentsInChildren<Transform>(true))
            t.gameObject.layer = hidden;
        foreach (var world in mirrorWorlds)
            world.SetAvatar(body.transform);

        current = body;
        SpeciesId = speciesId;
        Gender = gender;
        return body;
    }
}
