using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// Builds everything the avatar system needs from the asset store packs:
// the shared Animator Controller, one prefab per avatar, the NPC prefab and the AvatarDatabase.
// Run "Mirror Game/Build Humanoid Clips" first. Menu: Mirror Game/Build Avatars.
// Requires the licensed Synty packs (Generic, Dungeon, Modular Fantasy Hero), which are not in the repository.
//
// Study design (thesis author, 2026-12-18): 6 avatar types x 2 sizes = s 1-12, each male and female.
// Humans: the Generic street character with three skin tones (atlas swatches of the pack's texture).
// Non-humans: Dungeon goblin (stands for the orc), dark elf and tiefling assembled from Fantasy Hero parts.
// "_big" / "_small": eyes one head above / below the NPC's. The NPC takes the player's skin colour (AvatarBody.Skin).
public static class AvatarBuilder
{
    const string Gen = "Assets/Synty/PolygonGeneric/Prefabs/Characters/";
    const string Dungeon = "Assets/Synty/PolygonDungeon/Prefabs/Characters/";
    const string ModularHero = "Assets/Synty/PolygonFantasyHeroCharacters/Prefabs/ModularCharacters.prefab";
    const string HeroMaterial = "Assets/Synty/PolygonFantasyHeroCharacters/Materials/FantasyHero.mat";
    // Meshes derived from the licensed packs stay inside the git-ignored pack folder.
    const string DerivedFolder = "Assets/Synty/_MirrorGame";

    const string Anim = "Assets/Animations/";
    const string PrefabFolder = "Assets/Prefabs/Avatars/";
    const string MaterialFolder = "Assets/Art/Avatars/";
    const string Controller = Anim + "Avatar.controller";
    const string Database = "Assets/Data/AvatarDatabase.asset";

    // Humanoid eye position relative to the head bone (Synty rig).
    static readonly Vector3 HumanEyeOffset = new Vector3(0f, 0.1f, 0.08f);

    // The NPC shares the Synty rig, eyes at 1.67 m.
    const float NpcEyes = 1.67f, Head = 0.25f, Big = NpcEyes + Head, Small = NpcEyes - Head;

    class Spec
    {
        public string id;
        public string male, female;      // pack prefabs; null = assembled from Fantasy Hero parts
        public int[] swatch;             // humans: atlas texels (x, y) for lips, skin, stubble in Generic_01_A (4096 px)
        public string[] heroParts;       // Fantasy Hero: race parts on top of the shared body (ears, horns)
        public string skin;              // skin colour: Fantasy Hero material and the NPC
    }

    // Order = config.json species order within each size.
    static readonly Spec[] Specs =
    {
        new Spec { id = "humanWhite", male = Gen + "SM_Gen_Chr_Street_Male_02.prefab", female = Gen + "SM_Gen_Chr_Street_Female_02.prefab",
            skin = "#FFCCAE" },
        new Spec { id = "humanTan", male = Gen + "SM_Gen_Chr_Street_Male_02.prefab", female = Gen + "SM_Gen_Chr_Street_Female_02.prefab",
            swatch = new[] { 36, 3470, 36, 3514, 36, 3556 }, skin = "#C7986A" },
        new Spec { id = "humanBrown", male = Gen + "SM_Gen_Chr_Street_Male_02.prefab", female = Gen + "SM_Gen_Chr_Street_Female_02.prefab",
            swatch = new[] { 110, 3470, 110, 3514, 110, 3556 }, skin = "#906850" },
        new Spec { id = "goblin", male = Dungeon + "SM_Chr_Goblin_Male_01.prefab", female = Dungeon + "SM_Chr_Goblin_Female_01.prefab",
            skin = "#91945D" },
        new Spec { id = "darkelf", heroParts = new[] { "Chr_Ear_Ear_02" }, skin = "#547D91" },
        new Spec { id = "tiefling", heroParts = new[] { "Chr_HelmetAttachment_07" }, skin = "#BF4530" },
    };

    static readonly (string suffix, float eyes)[] Sizes = { ("_big", Big), ("_small", Small) };

    // Shared Fantasy Hero body of dark elf and tiefling: outfit set 14 (tunic, trousers), head 01, hair 01 (m) / 26 (w).
    static List<string> HeroBody(string gender)
    {
        string g = gender == "w" ? "Female" : "Male";
        var parts = new List<string> { $"Chr_Head_{g}_01", $"Chr_Eyebrow_{g}_01", gender == "w" ? "Chr_Hair_26" : "Chr_Hair_01" };
        foreach (var n in new[] { "Torso", "ArmUpperLeft", "ArmUpperRight", "ArmLowerLeft", "ArmLowerRight", "HandLeft", "HandRight", "Hips", "LegLeft", "LegRight" })
            parts.Add($"Chr_{n}_{g}_14");
        return parts;
    }

    // NPC "V": grey hood with face cloth and a long robe from the Modular Fantasy Hero kit.
    static readonly string[] NpcParts =
    {
        "Chr_Head_Male_01", "Chr_HeadCoverings_No_Hair_06", "Chr_HeadCoverings_No_FacialHair_04",
        "Chr_Torso_Male_08", "Chr_ArmUpperRight_Male_08", "Chr_ArmUpperLeft_Male_08", "Chr_ArmLowerRight_Male_08",
        "Chr_ArmLowerLeft_Male_08", "Chr_HandRight_Male_08", "Chr_HandLeft_Male_08", "Chr_Hips_Male_08",
        "Chr_LegRight_Male_08", "Chr_LegLeft_Male_08",
    };

    static readonly Dictionary<string, string> NpcColors = new Dictionary<string, string>
    {
        ["_Color_Primary"] = "#6b6e72", ["_Color_Secondary"] = "#55585c", ["_Color_Leather_Primary"] = "#4a4c50",
        ["_Color_Leather_Secondary"] = "#3e4044", ["_Color_Metal_Primary"] = "#77797c", ["_Color_Metal_Secondary"] = "#636568",
        ["_Color_Metal_Dark"] = "#3a3c3f", ["_Color_Hair"] = "#3a3a3a", ["_Color_Skin"] = "#d9b8a0", ["_Color_Eyes"] = "#3d3a36",
        ["_Color_Stubble"] = "#d9b8a0",
    };

    // The shader paints these masks with the skin colour; all three are needed, otherwise parts of the face keep the default.
    static readonly string[] SkinProperties = { "_Color_Skin", "_Color_Stubble", "_Color_Scar" };

    [MenuItem("Mirror Game/Build Avatars")]
    public static void Build()
    {
        var controller = BuildController();
        var meshes = new Dictionary<string, Mesh>();
        var entries = new List<AvatarDatabase.Species>();
        foreach (var spec in Specs)
            foreach (var (suffix, eyes) in Sizes)
            {
                string id = spec.id + suffix;
                entries.Add(new AvatarDatabase.Species
                {
                    id = id,
                    male = BuildAvatar(spec, "m", id + "_m", eyes, controller, meshes),
                    female = BuildAvatar(spec, "w", id + "_w", eyes, controller, meshes),
                });
            }

        // Prefabs of avatars that are no longer built.
        var built = new HashSet<string>(entries.SelectMany(e => new[] { e.male, e.female }).Select(AssetDatabase.GetAssetPath));
        foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabFolder.TrimEnd('/') }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!built.Contains(path))
                AssetDatabase.DeleteAsset(path);
        }

        var db = AssetDatabase.LoadAssetAtPath<AvatarDatabase>(Database);
        if (db == null)
        {
            db = ScriptableObject.CreateInstance<AvatarDatabase>();
            AssetDatabase.CreateAsset(db, Database);
        }
        var so = new SerializedObject(db);
        var list = so.FindProperty("species");
        list.arraySize = entries.Count;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = list.GetArrayElementAtIndex(i);
            e.FindPropertyRelative("id").stringValue = entries[i].id;
            e.FindPropertyRelative("male").objectReferenceValue = entries[i].male;
            e.FindPropertyRelative("female").objectReferenceValue = entries[i].female;
        }
        so.ApplyModifiedPropertiesWithoutUndo();

        BuildNpc(controller);
        AssetDatabase.SaveAssets();
        Debug.Log("Avatars built: " + string.Join(", ", entries.Select(e => e.id)));
    }

    // Idle -> Jump (trigger, speed from JumpSpeed) -> Idle, Idle <-> Crouch (bool), Crouch -> Jump, Idle <-> Walk (bool).
    // Shared by all avatars and the NPC.
    static AnimatorController BuildController()
    {
        // Rebuilt in place so the asset keeps its GUID.
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(Controller)
                         ?? AnimatorController.CreateAnimatorControllerAtPath(Controller);
        foreach (var p in controller.parameters)
            controller.RemoveParameter(p);
        var states = controller.layers[0].stateMachine;
        foreach (var child in states.states)
            states.RemoveState(child.state);
        controller.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
        controller.AddParameter("JumpSpeed", AnimatorControllerParameterType.Float);
        controller.AddParameter("Crouch", AnimatorControllerParameterType.Bool);
        controller.AddParameter("Walk", AnimatorControllerParameterType.Bool);
        controller.parameters = controller.parameters.Select(p =>
        {
            if (p.name == "JumpSpeed") p.defaultFloat = 1f;
            return p;
        }).ToArray();

        // IK pass for the NPC's head look-at (NpcLookAt); avatars without IK targets are unaffected.
        var layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;
        var sm = controller.layers[0].stateMachine;
        var idle = sm.AddState("Idle");
        idle.motion = Clip(Anim + "Humanoid_Idle.anim");
        var jump = sm.AddState("Jump");
        jump.motion = Clip(Anim + "Humanoid_Jump.anim");
        jump.speedParameterActive = true;
        jump.speedParameter = "JumpSpeed";
        sm.defaultState = idle;

        var toJump = idle.AddTransition(jump);
        toJump.AddCondition(AnimatorConditionMode.If, 0, "Jump");
        toJump.hasExitTime = false;
        toJump.duration = 0.05f;
        var back = jump.AddTransition(idle);
        back.hasExitTime = true;
        back.exitTime = 0.95f;
        back.duration = 0.05f;

        var crouch = sm.AddState("Crouch");
        crouch.motion = Clip(Anim + "Humanoid_Crouch.anim");
        // Jumping out of the crouch comes first, it also clears Crouch.
        var crouchJump = crouch.AddTransition(jump);
        crouchJump.AddCondition(AnimatorConditionMode.If, 0, "Jump");
        crouchJump.hasExitTime = false;
        crouchJump.duration = 0.15f;
        var down = idle.AddTransition(crouch);
        down.AddCondition(AnimatorConditionMode.If, 0, "Crouch");
        down.hasExitTime = false;
        down.duration = 0.3f;
        var up = crouch.AddTransition(idle);
        up.AddCondition(AnimatorConditionMode.IfNot, 0, "Crouch");
        up.hasExitTime = false;
        up.duration = 0.3f;

        var walk = sm.AddState("Walk");
        walk.motion = Clip(Anim + "Humanoid_Walk.anim");
        Between(idle, walk, (AnimatorConditionMode.If, 0, "Walk"), (AnimatorConditionMode.IfNot, 0, "Walk"), 0.2f);
        return controller;
    }

    static void Between(AnimatorState from, AnimatorState to, (AnimatorConditionMode, float, string) there,
        (AnimatorConditionMode, float, string) back, float seconds)
    {
        foreach (var (a, b, c) in new[] { (from, to, there), (to, from, back) })
        {
            var t = a.AddTransition(b);
            t.AddCondition(c.Item1, c.Item2, c.Item3);
            t.hasExitTime = false;
            t.duration = seconds;
        }
    }

    static AvatarBody BuildAvatar(Spec spec, string gender, string name, float eyeHeight, RuntimeAnimatorController controller,
        Dictionary<string, Mesh> meshes)
    {
        var root = new GameObject("Avatar_" + name);
        try
        {
            GameObject model;
            if (spec.heroParts != null)
            {
                model = Modular(HeroBody(gender).Concat(spec.heroParts), HeroSkin(spec));
                model.transform.SetParent(root.transform, false);
            }
            else
            {
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(gender == "w" ? spec.female : spec.male);
                model = (GameObject)PrefabUtility.InstantiatePrefab(source, root.transform);
                if (spec.swatch != null)
                    Reskin(model, spec, gender, meshes);
            }

            var animator = model.GetComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            // The player's own body is never rendered by the main camera, but must keep animating for the mirrors.
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            // The model sits at the origin, so its eye position scales with it.
            var eyes = animator.GetBoneTransform(HumanBodyBones.Head).position + HumanEyeOffset;
            float k = eyeHeight / eyes.y;
            model.transform.localScale *= k;
            eyes *= k;

            // Root on the ground below the eyes.
            model.transform.localPosition = new Vector3(-eyes.x, 0f, -eyes.z);
            var eyesMarker = new GameObject("Eyes").transform;
            eyesMarker.SetParent(root.transform, false);
            eyesMarker.localPosition = new Vector3(0f, eyes.y, 0f);

            ColorUtility.TryParseHtmlString(spec.skin, out var skin);
            var body = root.AddComponent<AvatarBody>();
            var so = new SerializedObject(body);
            so.FindProperty("animator").objectReferenceValue = animator;
            so.FindProperty("eyes").objectReferenceValue = eyesMarker;
            so.FindProperty("jumpClipSeconds").floatValue = Clip(Anim + "Humanoid_Jump.anim").length;
            so.FindProperty("skin").colorValue = skin;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabFolder + root.name + ".prefab");
            return prefab.GetComponent<AvatarBody>();
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    // Moves the skin of the Generic character to another skin swatch of the same texture atlas (copy of the mesh with new UVs).
    static void Reskin(GameObject model, Spec spec, string gender, Dictionary<string, Mesh> meshes)
    {
        var r = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).First(x => x.gameObject.activeSelf);
        string key = spec.id + "_" + gender;
        if (!meshes.TryGetValue(key, out var mesh))
        {
            mesh = Object.Instantiate(r.sharedMesh);
            mesh.name = r.sharedMesh.name + "_" + spec.id;
            Vector2 Uv(int i) => new Vector2((spec.swatch[i] + 0.5f) / 4096f, 1f - (spec.swatch[i + 1] + 0.5f) / 4096f);
            Vector2 lips = Uv(0), body = Uv(2), stubble = Uv(4);
            var uvs = mesh.uv;
            for (int i = 0; i < uvs.Length; i++)
            {
                // The light skin block the pack's characters use: lips, skin, stubble rows.
                float x = uvs[i].x * 4096f, y = (1f - uvs[i].y) * 4096f;
                if (x < 64f || x > 171f || y < 3204f || y > 3454f) continue;
                uvs[i] = y < 3277f ? lips : y < 3382f ? body : stubble;
            }
            mesh.uv = uvs;
            if (!AssetDatabase.IsValidFolder(DerivedFolder))
                AssetDatabase.CreateFolder("Assets/Synty", "_MirrorGame");
            string path = $"{DerivedFolder}/{key}.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            meshes[key] = mesh;
        }
        r.sharedMesh = mesh;
    }

    // Fantasy Hero material with the race's skin colour, everything else as in the pack.
    static Material HeroSkin(Spec spec)
    {
        string path = MaterialFolder + "FantasyHero_" + spec.id + ".mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            if (!AssetDatabase.IsValidFolder(MaterialFolder.TrimEnd('/')))
                AssetDatabase.CreateFolder("Assets/Art", "Avatars");
            mat = new Material(AssetDatabase.LoadAssetAtPath<Material>(HeroMaterial));
            AssetDatabase.CreateAsset(mat, path);
        }
        ColorUtility.TryParseHtmlString(spec.skin, out var skin);
        foreach (var property in SkinProperties)
            mat.SetColor(property, skin);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    // Unpacked copy of the modular Fantasy Hero character with only the given parts, all in one material.
    static GameObject Modular(IEnumerable<string> parts, Material mat)
    {
        var keep = new HashSet<string>(parts);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ModularHero));
        PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        // The kit ships a demo randomizer (with on-screen help text and keyboard input).
        foreach (var script in go.GetComponentsInChildren<MonoBehaviour>(true))
            Object.DestroyImmediate(script);
        foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!keep.Remove(r.name))
            {
                Object.DestroyImmediate(r.gameObject);
                continue;
            }
            for (var t = r.transform; t != go.transform; t = t.parent)
                t.gameObject.SetActive(true);
            r.sharedMaterial = mat;
        }
        if (keep.Count > 0)
            throw new System.Exception("Fantasy Hero parts not found: " + string.Join(", ", keep));
        // Empty category groups left over from the modular kit.
        foreach (var t in go.GetComponentsInChildren<Transform>(true).Reverse())
            if (t != null && t != go.transform && t.childCount == 0 && t.GetComponents<Component>().Length == 1 && !IsBone(go, t))
                Object.DestroyImmediate(t.gameObject);
        return go;
    }

    // NPC: the modular character with only the NPC parts, in a grey material. NpcSkin gives it the player's skin colour.
    static void BuildNpc(AnimatorController controller)
    {
        string matPath = "Assets/Art/NPC/NPC_Grey.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            mat = new Material(AssetDatabase.LoadAssetAtPath<Material>(HeroMaterial));
            AssetDatabase.CreateAsset(mat, matPath);
        }
        foreach (var pair in NpcColors)
        {
            ColorUtility.TryParseHtmlString(pair.Value, out var color);
            mat.SetColor(pair.Key, color);
        }
        EditorUtility.SetDirty(mat);

        var go = Modular(NpcParts, mat);
        try
        {
            go.name = "NPC";
            var animator = go.GetComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            var lookAt = go.AddComponent<NpcLookAt>();
            var so = new SerializedObject(lookAt);
            so.FindProperty("animator").objectReferenceValue = animator;
            so.ApplyModifiedPropertiesWithoutUndo();
            go.AddComponent<NpcSkin>();
            PrefabUtility.SaveAsPrefabAsset(go, "Assets/Prefabs/NPC.prefab");
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    static bool IsBone(GameObject root, Transform t)
    {
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (r.bones.Contains(t) || r.rootBone == t)
                return true;
        return false;
    }

    static AnimationClip Clip(string path, string name = null)
    {
        var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
            .FirstOrDefault(c => !c.name.StartsWith("__preview") && (name == null || c.name == name));
        if (clip == null)
            throw new System.Exception($"Clip not found: {path} {name}");
        return clip;
    }
}
