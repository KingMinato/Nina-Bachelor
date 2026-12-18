# Ultimatum Mirror Game: Project Handover

Research mini-game for a bachelor thesis. Players come from a Qualtrics survey, play a ~5 minute first-person sequence in the browser, and are redirected back to Qualtrics with their results. Built in Unity 6, WebGL, PC and mobile browsers. No download.

Developer works with Unity CLI and Claude Code. Keep scripts small, separated, and readable. No third-party packages unless explicitly approved (asset store characters are the exception, see Avatars).

---

## 1. Overall Flow

```
Qualtrics Survey A  ->  Game (WebGL)  ->  Qualtrics Survey B
(consent, gender,       (mirror tutorial,  (follow-up questions,
 species randomizer)     ultimatum game)    receives results via URL)
                              |
                              +-> Google Sheet (backup POST)
```

Data is linked across all three via `pid` (Qualtrics ResponseID from Survey A).

---

## 2. URL Parameters

### Incoming (Survey A -> Game)

| Param | Values | Meaning |
|---|---|---|
| `pid` | string | Qualtrics ResponseID |
| `g` | `m`, `w`, anything else | Gender from survey. `m`/`w` used directly, anything else or missing -> random 50/50 |
| `s` | `1`-`12` | Condition (avatar type x size, see section 4), assigned and balanced by Qualtrics. Missing/invalid -> random |
| `debug` | `1` | Skips tutorial, shows the debug overlay, does NOT post to Google Sheet. The debug switchers (one column top right: the overlay card with state and parameters, then rows "Avatar", "Raum", "UI" showing the current value; a row opens a panel of titled groups, Avatar: study avatars s = 1-12, gender, jump) are shown in every test run (no `pid` or `debug=1`), always in the Unity Editor and, while `debugTools` is `true` in config.json, also in runs coming from Survey A. `debugTools` must be `false` for the pilot |
| `a` | avatar species id | Test runs only (no `pid` or `debug=1`): shows this avatar regardless of `s`, e.g. `?a=tiefling_small&g=w`. Ignored in real runs |
| `room` | room variant name | Test runs only: starts with this furnishing variant (see section 5a), e.g. `?debug=1&room=Holz`. Ignored in real runs |
| `ui` | UI style name | Test runs only: starts with this UI style (see section 6a), e.g. `?debug=1&ui=Skizze`. Ignored in real runs |
| `lang` | `de`, `en` | Language. Starts with `en` (any case) -> English (`textsEn`, `textEn` of the tutorial steps), anything else or missing -> German |

Parse from `Application.absoluteURL`. If `pid` is missing, generate `test-<timestamp>` and treat as a test run (still playable, flagged in data).

### Outgoing (Game -> Survey B and Google Sheet)

| Field | Meaning |
|---|---|
| `pid` | from input |
| `g` | raw gender value received |
| `ag` | avatar gender actually used (`m`/`w`) |
| `s` | condition actually used (1-12) |
| `r1` | Round 1: amount player keeps (0-100 coins) |
| `r2` | Round 2: 1 = accepted, 0 = rejected |
| `r3` | Round 3: amount player keeps (0-100) |
| `r4` | Round 4: 1 = accepted, 0 = rejected |
| `t1`-`t4` | decision time per round in ms (from options shown to confirm) |
| `bal` | final balance in coins |
| `dev` | `mobile` / `pc` (`Application.isMobilePlatform`) |
| `dur` | total duration in seconds (game start to submit) |
| `test` | `1` if no pid was provided or debug mode, else `0` |
| `ver` | build version string |
| `lang` | language used, `DE` or `EN` (also passed to Survey B as `Q_Lang`, so Qualtrics shows the same language) |

---

## 3. Game Sequence

### Scene 1: Mirror Room (Room 1)
- First person. Plain, minimal room.
- Mirrors on three walls (left, top, bottom in the design sketch). Body-sized, not wall-wide: just large enough for the player to see themselves fully, including jumps. Door on the fourth wall (right), closed.
- Player sees their own avatar in all three mirrors.
- Intro: `texts.intro` pages ("Weiter" between them), then the tutorial.
- Tutorial: a sequence of instructions shown as text. Player completes each with UI buttons (click adventure style, identical on PC and mobile).
  - Buttons: **arrow left** at the left screen edge and **arrow right** at the right edge (turn, straight arrow icons), **Ducken** (bottom left) and **Springen** (bottom right), so the bottom centre stays free for the floor arrows. Turn, crouch and jump stay available after the tutorial in every room until the dialog starts. "Ducken" toggles: while crouched its label is "Aufstehen" (`texts.standUp`) and its arrow points up (`UiSkin.SetFlipY`), the camera drops to 65 % of the eye height, humanoids play `Humanoid_Crouch`, creatures squash their root scale.
  - Steps are defined in config (text, `textEn`, required action, count). Actions: `turnLeft`, `turnRight`, `jump`, `turnAround` (a full 360 deg turn in either direction, independent of `turnAngle`; count = number of full turns), `crouch` (crouch and stand up again, counted on standing up), `crouchJump` (jump while crouched). Other actions are performed but not counted. The player is stood up automatically at the end of the tutorial and before every walk.
  - The button(s) the current step asks for are highlighted; after each completed step a short "Geschafft!" (`texts.stepDone`) appears without blocking.
- After the last step the player can walk around Room 1 (see "Walking" below). At the door spot the whole door becomes tappable (world-space button covering the door, with a style-specific outline and an **"Öffnen"** tag).

### Walking (`RoomNav`, 2026-10-31)
After the tutorial, every room has walking spots: home (room centre or entrance) and one spot per mirror / door / key / levers / NPC. Each spot has a tappable arrow: a screen UI button styled like the turn buttons (skin keys `Nav`, `Nav.Icon`, under `UI/NavArrows`, built by `RoomBuilder`), kept every frame over a floor point 2.4 m along the way (at most 1 m beyond the spot), hidden while that point is behind the camera, and never lower than the bottom screen edge (tall avatars see the point lower). Furniture never covers it. It always points up, since every spot lies straight ahead after a 90 deg turn. At home all arrows are shown, at any other spot only the arrow back home. The player walks (walk animation), then turns to the spot's facing. Door, key, levers and the NPC are only tappable from their own spot. The locked-door hints (`lockedKey`, `lockedLevers`) disappear as soon as the player walks (`RoomNav.onWalk`). At the spot of a door, the key, the levers or the NPC the camera tilts towards it (pitch only, middle of the usable world buttons, `CameraAim.Look`), but never further down than at rest: humans keep the rest view, small avatars look up. Turning away fades back to the rest pitch between 30 and 60 deg, so the turn stays smooth (holding the yaw on the target made the camera jump, 2026-11-13). The tutorial itself has no arrows. The camera rests 12 deg down (`CameraAim.restPitch`) so the arrows are in view; avatars with eyes below 1.6 m look down proportionally less (slime ~6 deg, `CameraAim.SetEyeHeight`, called by `AvatarSpawner`). Door tags hang at mid door height so small avatars see them: `openDoor` ("Öffnen"), on a locked door `doorLocked` ("Verschlossen"), on the key room door while the player holds the key `unlock` ("Aufschließen"); developer's wording 2026-10-31.

### Rooms 2-4 (thesis author's sketch, 2026-10-31)
Every door works the same way (`GameFlow.GoThrough`): walk to the door spot (1.5 m in front), tap the door, the player walks up to it, the door opens, the player walks through, the door closes behind and the previous room is hidden. Until the dialog the player can go back through every door (`GameFlow.GoBack`, `RoomNav.backDoor`): rooms 2 and 3 have a `Back` spot in front of the entrance door, in Room 4 the door is tappable from home; the player comes out at the door spot of the previous room, facing into it. Key, unlocked door and levers keep their state. The turn arrows stay available in every room.
- **Room 2, key room**: mirror on the wall opposite the entrance. The door to Room 3 is locked: tapping it shows `texts.lockedKey`. The key hangs on the wall opposite that door; at the key spot tapping it takes it: the 3D key flies in front of the camera, spins once and drops into the inventory slot at the top left (`texts.keyTaken`; slot shown only in Room 2). Tapping the door with the key flies it from the slot in front of the camera, it turns a quarter as in a lock and vanishes (`texts.doorUnlocked`); a second tap opens the door. (`KeyRoom`, `KeyInventory`, skin keys `Inventory`, `Inventory.Key`, sprite `key` per style)
- **Room 3, lever room**: mirror, locked door, three levers side by side without labels (numbered left to right). The solution (lever 1 down, 2 and 3 up; all start down) is scribbled in charcoal on the other walls, number in a loose circle + arrow, scattered and crooked: "1 down" high next to the exit door, "2 up" low next to the entrance, "3 up" next to the mirror (`RoomBuilder.Hint`, textures `Art/Environment/Hints` from `Tools/wall_hints.py`, developer's choice 2026-10-31; positions clear of every variant's furniture). Tapping the door before shows `texts.lockedLevers`; the levers are tappable from the lever spot; when the levers match, `texts.leversSolved` and the door opens on tap. (`LeverRoom`, `Lever`)
- **Room 4, NPC room**: the NPC stands at the back wall. The player walks in, can still turn/jump/crouch, walks to the NPC via the floor arrow; there the button **"Ansprechen"** appears. Pressing it starts the dialog.

### NPC (Room 4)
- One NPC: neutral human, as unrecognizable as possible (e.g. hooded figure, no clear facial features, neutral colors). Same NPC for all players regardless of avatar.
- NPC behaviour and appearance must not influence the player: idle animation only, no emotional reactions. Exception (developer's request 2026-10-31, to confirm with the thesis author): thinking gestures, see Dialog.

### Dialog: Ultimatum Game (4 rounds)
- Dialog cannot be exited. No close button, no movement, no back navigation.
- Currency is coins ("Münzen" / "coins", `texts.coins`). Balance displayed permanently while `showBalance` is true (the thesis author may drop it, see open points). Starts at 0. Gains count up with a short "+N Münzen". Round label "Runde 1 von 4" (`texts.round`, empty hides it). All NPC lines carry the name tag `texts.speaker` ("Wächter" / "Guardian").
- Start: `texts.npcGreeting` pages, then `texts.rulesCheck` ("Alles klar?") with Ja/Nein. "Nein" shows the `texts.rulesExplain` pages, then the rounds start.
- Dialog texts are typed out (speed per UI style, tapping the panel shows the rest); the buttons appear when the text is complete.
- The NPC thinks after the player's split (rounds 1, 3) and before its own offer (rounds 2, 4), outside the decision time. `UltimatumRules.ThinkEffort(proposerKeeps)`: 0 at 50:50 (or more generous), 1 at the acceptance limit (85:15) and just above, falling to 0 at 100:0. Duration lerps 1-4 s (`UltimatumController.thinkMin/MaxSeconds`). Effort < 0.5: hand at the chin, otherwise both hands on the head (`NpcLookAt.Think`, hand IK, no clips).
- Each round, 100 coins of new, neutral money come into play. The player's share is added to the balance if the split is accepted.
- After each round, show the result (accepted/rejected, what each received), then continue.

| Round | Who splits | Rule |
|---|---|---|
| 1 | Player | Player chooses how much to keep, 0-100 in steps of 5. NPC accepts if player keeps <= 85 (`npcAcceptMaxPlayerKeeps`), otherwise rejects (both get 0); 90:10 is rejected (decided 2026-10-31) |
| 2 | NPC | NPC offers 50:50. Player accepts or rejects |
| 3 | Player | Same as round 1 |
| 4 | NPC | NPC keeps 75, offers player 25. Player accepts or rejects |

Split input for rounds 1 and 3: slider or +/- buttons, must be comfortable on touch screens. Show both shares live ("Du: 60 Münzen / Wächter: 40 Münzen"). Explicit confirm button.

### End
- Short end text ("Danke, du wirst jetzt zur Umfrage weitergeleitet").
- POST result to Google Sheet (max 5 s wait, continue on timeout or error).
- Redirect to Survey B with all result fields as query params.
- Guard against double submission.

Target total duration: about 5 minutes.

---

## 4. Avatars

- **Study design (thesis author and supervisor, 2026-12-18):** effect of the avatar's size and of being human or not. 6 avatar types x 2 sizes = 12 conditions, `config.json` (`species`) maps `s` = 1-12 to avatar ids `<type>_<size>`; Qualtrics assigns them evenly, so 25 % each small/big human/non-human and 1/3 per type within:

  | s | ids | |
  |---|---|---|
  | 1-3 | `humanWhite_big`, `humanTan_big`, `humanBrown_big` | human, big |
  | 4-6 | `humanWhite_small`, `humanTan_small`, `humanBrown_small` | human, small |
  | 7-9 | `goblin_big`, `darkelf_big`, `tiefling_big` | non-human, big |
  | 10-12 | `goblin_small`, `darkelf_small`, `tiefling_small` | non-human, small |

  Each in m and w (from `ag`). Big / small: eyes one head (0.25 m) above / below the NPC's eyes (1.67 m), so 1.92 m / 1.42 m, the same for m and w (`AvatarBuilder.Sizes`). The characters should not look threatening, only bigger or smaller. The rooms stay unchanged, the size shows through the camera height (door, furniture, NPC). Mirrors need no change: from 1.2 m away a 2.4 m mirror shows the big avatar's jump completely.
- Models (all from the packs, chosen by the developer in the mockups 2026-12-18; self-made ears/horns/tusks were rejected):

  | type | Model |
  |---|---|
  | `humanWhite` / `humanTan` / `humanBrown` | Synty Generic `SM_Gen_Chr_Street_Male_02` / `_Female_02`. Skin tones are other skin swatches of the pack's atlas (`Generic_01_A`): `AvatarBuilder.Reskin` copies the mesh with the skin UVs moved (lips, skin, stubble rows) into `Assets/Synty/_MirrorGame` (git-ignored, derived from licensed data). "Weniger weiß" was rejected. |
  | `goblin` | Synty Dungeon `SM_Chr_Goblin_Male_01` / `_Female_01`, stands for the orc (developer's decision, the packs have no orc) |
  | `darkelf` | Synty Modular Fantasy Hero, assembled by `AvatarBuilder.Modular`: outfit set 14 (tunic, trousers), head 01, hair 01 (m) / 26 (w), ears `Chr_Ear_Ear_02`, blue-grey skin |
  | `tiefling` | same body, horns `Chr_HelmetAttachment_07`, red skin |

  Fantasy Hero skin colour: material `Art/Avatars/FantasyHero_<type>.mat`, `_Color_Skin`, `_Color_Stubble` and `_Color_Scar` (all three, otherwise parts of the face stay pink). Earlier candidates (humanI, robot, skeleton, slime, mushroom, cow) are removed; the cow is only a figurine on the shelf in Room 2 (Holz variant, thesis author's wish).
- NPC of the player's race (thesis author, 2026-12-18): `AvatarBody.Skin` (set by the builder) goes to `NpcSkin` on the NPC (`AvatarSpawner`), which sets the same three skin colours on a copy of the NPC material. Hood and face cloth stay (developer), so mostly hands and eyes show it; the NPC's size and gender do not change.
- NPC: "V" from the Modular Fantasy Hero kit, grey hood + face cloth + long robe (`Assets/Prefabs/NPC.prefab`, material `Art/NPC/NPC_Grey.mat`).
- Eye contact: when the player arrives in front of the NPC, `CameraAim` (on the main camera) tilts the camera towards the NPC's face, and `NpcLookAt` (on the NPC, humanoid look-at IK, IK Pass on in `Avatar.controller`) turns the NPC's head towards the player's eyes, so it looks down at small avatars.
- No exaggerated gender features. Neutral colors. Differences only through e.g. long/short hair, angular/round face shape, broad/narrow shoulders.
- Player cannot choose an avatar. Selected from `ag` + `s`.
- Characters will come from the Unity Asset Store (free if possible). Build the avatar system so models can be swapped easily: an `AvatarDatabase` ScriptableObject mapping (species, gender) -> prefab.
- All avatar prefabs share `Animations/Avatar.controller` (Idle, Jump with trigger `Jump` and speed parameter `JumpSpeed`, Crouch with bool `Crouch`, Walk with bool `Walk`, set by `AvatarBody` when the avatar moves faster than 0.3 m/s). All avatars and the NPC are humanoids and use the generated clips `Humanoid_Idle` / `Humanoid_Jump` / `Humanoid_Crouch` / `Humanoid_Walk`. No turn animation.
- Avatar prefab layout: root (`AvatarBody`) on the ground directly below the eyes, child `Eyes` marker, the model as nested prefab offset so its eyes sit above the root. The spawned player avatar is entirely on layer `FirstPersonHidden`, only its mirror clones are visible.
- Editor tools (menu **Mirror Game**): `Build Humanoid Clips` (`Editor/HumanoidClipBuilder.cs`, poses as muscle values, jump timing matches `PlayerActions`), `Build Avatars` (`Editor/AvatarBuilder.cs`: controller, all 24 prefabs (prefabs of avatars no longer built are deleted), NPC, `Data/AvatarDatabase.asset`). Rerun after changing a model, skin, part or eye position.
- Licensing: Synty (including the derived meshes in `Synty/_MirrorGame`), Creatures_3D, Lil Pupinduy and Backrock folders are git-ignored (public repo). Prefabs/controllers in the repo only reference them, so a fresh clone cannot build without the packs.

---

## 5. Mirrors (Fake Mirror Technique)

No reflection cameras or render textures. Mirrors are faked with copied geometry:

- Behind each mirror wall, a reflected copy of Room 1 is placed. Reflection via a parent transform at the mirror plane with negative scale on the axis perpendicular to the mirror (Unity handles winding order for negatively scaled objects).
- Each mirror world contains a clone of the player avatar. Every `LateUpdate`, the clone copies the player avatar's local pose relative to the room (position, rotation, and either Animator parameters/state or bone transforms). Bone copying is preferred if Animator sync looks off.
- The mirror surface itself is an opening in the wall, optionally with a very subtle transparent tinted glass quad and a frame for readability.
- Only first-order reflections are needed. Opposite mirrors (top/bottom walls) do not need infinite reflections: inside each copied room, the other mirror walls are rendered as plain darkened mirror surfaces.
- Mirror worlds must not be visible from anywhere except through their mirror. Make sure the copy behind the left mirror does not overlap Room 2.
- First person: the whole real player avatar is on layer `FirstPersonHidden` (6), which the main camera does not render (`AvatarSpawner`). It still animates (Animator culling mode Always Animate) and drives the mirror clones, which render on Default.
- Turning and jumping must be clearly visible in the mirrors, that is the point of the tutorial.

**Implementation (milestone 3):**
- `MirrorWorld` (one per mirror, under `World/MirrorWorlds`) sits on the mirror plane (inner wall face) with local z into the wall and scale (1, 1, -1). At startup it instantiates a copy of `World/Room1` under itself, removes its own `MirrorWall` from the copy and switches the other mirrors in the copy to an opaque dark material (`MirrorWall.ShowAsDark`). Moving parts of Room 1 (door hinge) are synced every `LateUpdate`. `RebuildRoom()` replaces the copy (room variant switch); a hidden mirror world (room not shown) rebuilds in `OnEnable` instead, because a copy of a hidden room comes out empty. Inactive objects (unused variants) are left out of the copies.
- Everything that should appear in the mirrors must be a child of `Room1`. Room 1 objects must not be static-batched (instantiated copies of batched renderers keep drawing at the original position).
- `MirrorWorld.SetAvatar` clones the player avatar, moves layer `FirstPersonHidden` parts to Default, disables Animators and adds `MirrorAvatarSync`, which reflects the root pose and copies all bone local transforms. `AvatarSpawner` calls `SetAvatar` after spawning.
- Mirror walls are thin (0.02 m) so the opening has no depth that would hide part of the reflection.
- Lighting (2026-11-13): baked only, no realtime lights (`Editor/LightingBuilder.cs`, menu **Mirror Game/Bake Lighting**; rerun after Build Rooms or Build Room Variants, it bakes the active variant). Every lamp in the furnishing gets its light (ceiling panel `SM_Prop_Light_07` = soft area light, pendant `Light_04/05` and table lamps `DeskLamp_06/07` = warm point lights, the Room 3 desk lamp = spot), under `World/Lighting/Room<N>` with a light probe grid per room. Moods: Room 1 bright, Room 2 warm, Room 3 dim (cool panel, warm desk lamp), Room 4 calm (`LightingBuilder.Panel`). Only the shell (RoomSurface meshes, UV2 from `RoomVariantBuilder.MetreUvBox`) is lightmapped; the pack props' UV2s are not reliable (the globe came out cyan), so props, avatar, NPC, doors, key and levers use the probes. Lamps themselves are not static (they would block their own light). The old directional light is disabled. Mirror copies: `MirrorProbes.CopyBaked` gives the copied renderers their originals' lightmap slots (Instantiate drops them) and the original's probe lighting mirrored (SH coefficients odd in the mirror axis negated); the avatar clone updates that every frame (`MirrorAvatarSync`). Other room variants are lit with the Holz bake (debug only).
- Through the reflected door, Room 2 is not shown (dark). Only visible if the player looks into a mirror while the door is open, which the flow does not allow.

---

## 5a. Room Variants (furnishing mockups, 2026-10-30)

Several furnishing variants of all four rooms live in `Main.unity` at the same time, so the look can be compared in game. Built by `Editor/RoomVariantBuilder.cs` (menu **Mirror Game/Build Room Variants**, rebuild replaces all variants; requires Synty Office, Dungeon and Western Frontier). Thesis author's feedback 2026-10-31: Holz favourite, Büro, Stein, Hütte also nice; Beton removed.

| Name | Packs | Look |
|---|---|---|
| `Grau` | none | the greybox, reference |
| `Buero` | Office + Generic | carpet, light grey plaster, ceiling panel lights, office door |
| `Holz` | Office, Generic, Dungeon (bookcase), Western (chairs, chest), Backrock (cow) | wooden floor, warm white walls, furnished like a home (2026-11-13): shelves with books, armchairs, sofas, plants, side table, clocks, coat rack, rugs, framed paintings, lamps (table lamps in Rooms 1 and 2, pendants over the Room 2 armchair and the Room 4 table, never over a walking spot: tall avatars would jump into them); the cow figurine stands in the Room 2 shelf |
| `Stein` | Dungeon + Generic | stone floor tiles, light stone walls, plank door, hanging lanterns (no light) |
| `Huette` | Western + Generic | wooden planks on walls/floor/ceiling, simple wooden furniture |

- The shell (walls, mirror openings, door, waypoints, NPC position) is the same for all variants. Shell renderers carry `RoomSurface` (Floor/Wall/Ceiling/Door) and use generated meshes with UVs in metres (`Art/Environment/ShellMeshes`), so tiling textures have the same scale everywhere. Walls with an opening (door, mirror) are several boxes; `RoomVariantBuilder.MergeWalls` gives each such wall one extra mesh (`WallMerged`, coplanar faces share vertices) and switches the boxes' renderers off, so the lightmap has no seams around doors and mirrors. Materials: `Art/Environment/Rooms/<Variant>_<Kind>.mat` (URP Lit referencing Synty textures).
- Each variant (`World/RoomVariants/<Name>`, component `RoomVariant`) holds the four shell materials (empty = scene original) and its parts: `World/Room<N>/Variants/<Name>` for all four rooms (rooms 1-3 are mirrored), `World/Doors/Door<N>/Variants/<Name>` (door model fitted into each opening; variants without one use the plain `DoorLeaf`).
- `RoomVariants` (start variant `Holz`, index 2, set by `RoomVariantBuilder.StartVariant`) applies the start variant in `Awake`, before the mirror worlds copy Room 1; switching later rebuilds the mirror copies. Debug switcher `DebugRoomSwitcher` (button "Raum"; debug rows "Avatar", "Raum", "UI" in the top-right corner; in the Editor always, in builds in test runs: no `pid` or `?debug=1`), URL `room=` in test runs.
- Paintings (Holz) are flat low-poly landscapes drawn by `Tools/paintings.py` into `Art/Environment/Paintings` (the packs only have office posters with text and photos of people), framed by `RoomVariantBuilder.Painting`. Shelf contents use `OnBoard` (board heights of `SM_Prop_Shelf_05`, sets the lowest vertex onto the board). Holz keeps clear: walk spots and paths, mirrors, key board, lever plate, the Room 3 wall hints and the wall behind the NPC.
- No colliders, lights, particles or Animators in the props (stripped by the builder; rigged props such as the cow figurine are frozen in their `Idle` pose first), no static flags, nothing in the walk path or in front of the mirrors. Colours above 1 in some materials brighten darker textures, because the walls only get ambient light.
- Cost (build 2026-10-30, before rooms 3-4): all five variants together +1.2 MB compressed (Stein ~0.5 MB, the others 0.1-0.2 MB), +2 to +10 draw calls and at most +6k triangles over `Grau`. Their textures are limited to 1024 and compressed on WebGL (platform override).

## 6. Controls and UI

- Only UI buttons that are tapped/clicked, identical on PC and mobile. No keyboard input, no mouse look, no joysticks. Interactions with objects in the world (door) are tappable world-space UI buttons on the object.
- Turn left/right: smooth rotation by a fixed angle (configurable, default 90 deg).
- Jump: simple jump with animation.
- Buttons large enough for touch (min ~80 px at 1080p reference, Canvas Scaler "Scale With Screen Size").
- Orientation: design for landscape. In portrait on mobile, show an overlay "Bitte Gerät drehen" until rotated. Implemented by `OrientationOverlay` (last child of the `UI` canvas, built by the UI style builder): covers everything and blocks input whenever the screen is taller than wide, on every device; text `texts.rotateDevice`.
- Language: Standard German (Hochdeutsch). All texts come from config, final wording will be written by the thesis author.

---

## 6a. UI Styles (2026-10-30)

Three styles from the prototype round (Mockup Viewer, rated "Gut"), switchable at runtime: `Pixel` (Press Start 2P, navy boxes, stepped motion), `Skizze` (Patrick Hand, paper and felt pen, boiling outlines), `Holz` (Alegreya + Cinzel, wood, parchment, iron). Start style: `UiStyles.startIndex` on the `UI` canvas, set to 2 = Holz by the builder (thesis author's choice 2026-10-31). Debug switcher button "UI" (`DebugUiSwitcher`, Editor always, builds in test runs), URL `ui=` in test runs.

- `UiStyle` (ScriptableObject, `Data/UiStyles/<Name>.asset`): fonts, typewriter speed and a `UiLook` per skin key (sprites/frames, colours, text size and font, rect override, motions: enter, exit, swap, idle, wantIdle, press, pulse).
- `UiSkin` on every styled element names a key. It applies the look of `UiStyles.Current` (also to inactive objects) and plays the motions: enter on activation, exit on `UiSkin.Hide`, swap when shown again within 0.06 s (next dialog line), press on tap, idle loops, sprite frame cycling. `decoration` elements (tape, rollers, highlighter, icons) are invisible in styles without a look for their key. Logic scripts keep using `SetActive`; `UiSkin.Show/Hide` only adds transitions.
- `UiMotions`: the CSS keyframes of the prototypes as code (offsets in canvas px, `UiSkin.motionScale` for the world-space door canvas).
- Everything is built by `Editor/UiStyleBuilder.cs` (menu **Mirror Game/Build UI Styles**, safe to rerun): sprite import settings, TMP font assets (`Art/UI/Fonts`, dynamic, glyphs cleared on build and generated from the TTF at runtime), font materials (outline/shadow), the three style assets, and the skin keys, decorations and new elements in `Main.unity`. Change looks in the builder, not in the assets.
- Sprites are drawn from code by `Tools/ui_sprites.py` (Python, numpy + Pillow) into `Art/UI/Styles/<Style>/`, with `sprites.json` (9-slice borders, point filter). Rerun the script, then the builder.
- Sounds (`UiSfx.Play(name)`, `UiStyle.sounds`): the WebAudio recipes of the prototypes rendered offline by `Tools/ui_sounds.py` (numpy) into `Art/UI/Sounds/<Style>/<name>.wav`: click (skinned buttons), turn, jump, instr (new instruction, "Ansprechen"), count, done, panel, type (every second typed letter), tick (split slider), coin, end. Rerun the script, then the builder.
- World sounds, the same in every style: CC0 recordings from OpenGameArt (sources in `Art/UI/Sounds/World/CREDITS.txt`), mono WAV, leading silence trimmed, peak-normalised; the builder adds `Art/UI/Sounds/World/*.wav` to every style: step_1-7 (walk, `UiStyle.Sound` picks `name_N` variants at random), land, doorOpen (start of the swing), doorClose (when the door hits the frame; closing speeds up towards it), keyPick (key taken), unlock (key turns), lever, mechanism (levers solved). Picked by the developer from 2-5 candidates each (2026-10-31).
- Fonts are Google Fonts under the SIL Open Font License (licence texts next to the TTFs), allowed to ship in the build and the public repo.
- `CameraAim.pitchDown` (14 deg) keeps the NPC's face in the upper part of the screen, above the dialog panel.

## 7. Config

`Assets/StreamingAssets/config.json`, loaded at startup via UnityWebRequest (WebGL cannot read StreamingAssets with File IO). Allows text and parameter changes without code changes. The example below is shortened; the real file holds the thesis author's texts ("Text für Spiel.pdf", 2026-10-31) in German (`texts`) and English (`textsEn`, same keys). `intro`, `npcGreeting` and `rulesExplain` are arrays of pages. `Config.UseLanguage` swaps in the English texts.

```json
{
  "version": "0.1.0",
  "moneyPerRound": 100,
  "splitStep": 5,
  "npcAcceptMaxPlayerKeeps": 85,
  "round2NpcKeeps": 50,
  "round4NpcKeeps": 75,
  "turnAngle": 90,
  "species": ["humanWhite_big", "humanTan_big", "humanBrown_big", "humanWhite_small", "...", "tiefling_small"],
  "submitTimeoutSeconds": 5,
  "appsScriptUrl": "https://script.google.com/macros/s/XXXX/exec",
  "debugTools": true,
  "showBalance": true,
  "returnUrlTemplate": "https://XXXX.qualtrics.com/jfe/form/SV_XXXX?pid={pid}&g={g}&ag={ag}&s={s}&r1={r1}&r2={r2}&r3={r3}&r4={r4}&t1={t1}&t2={t2}&t3={t3}&t4={t4}&bal={bal}&dev={dev}&dur={dur}&test={test}&ver={ver}&lang={lang}&Q_Lang={lang}",
  "tutorialSteps": [
    { "text": "Nach links drehen", "textEn": "Turn to the left", "action": "turnLeft", "count": 2 },
    { "text": "Ducken und wieder aufstehen", "textEn": "Crouch and stand back up", "action": "crouch", "count": 1 },
    { "text": "Ducken und direkt hochspringen", "textEn": "Crouch and jump straight up", "action": "crouchJump", "count": 1 }
  ],
  "texts": {
    "intro": ["Willkommen! ...", "..."],
    "goToDoorHint": "Gut gemacht! Geh nun zur Tür.",
    "jump": "Springen", "crouch": "Ducken", "standUp": "Aufstehen",
    "stepDone": "Geschafft!",
    "openDoor": "Öffnen", "doorLocked": "Verschlossen", "unlock": "Aufschließen",
    "key": "Schlüssel", "lockedKey": "...", "keyTaken": "Schlüssel gefunden!",
    "lockedLevers": "...", "leversSolved": "Klick!",
    "talk": "Ansprechen",
    "npcGreeting": ["...", "..."],
    "rulesCheck": "... Alles klar?", "yes": "Ja", "no": "Nein",
    "rulesExplain": ["...", "..."],
    "speaker": "Wächter",
    "coins": "Münzen",
    "round": "Runde {round} von {total}",
    "round1Intro": "...", "round2Intro": "...", "round3Intro": "...", "round4Intro": "...",
    "accept": "Annehmen", "reject": "Ablehnen", "confirm": "Bestätigen",
    "npcAccepted": "...", "npcRejected": "...",
    "playerAccepted": "Alles klar!", "playerRejected": "Alles klar!",
    "splitShares": "Du: {player} Münzen / Wächter: {npc} Münzen",
    "npcOffer": "Ich behalte {npc} Münzen, du bekommst {player} Münzen.",
    "roundResult": "Du erhältst {player} Münzen, ich erhalte {npc} Münzen.",
    "next": "Weiter",
    "balance": "Kontostand",
    "end": "...",
    "rotateDevice": "Bitte Gerät drehen"
  },
  "textsEn": { "...": "same keys in English" }
}
```

Fallback: if config fails to load, use built-in defaults so the game never breaks.

---

## 8. Architecture

```
Assets/
  Scripts/
    Core/        GameFlow.cs, GameState.cs, Config.cs, ConfigLoader.cs, UrlParams.cs
    Tutorial/    TutorialController.cs, TutorialProgress.cs, PlayerActions.cs
    World/       Door.cs, WalkPath.cs, CameraAim.cs, NpcLookAt.cs, RoomNav.cs, RoomSurface.cs, RoomVariant.cs, RoomVariants.cs, KeyRoom.cs, KeyInventory.cs, LeverRoom.cs, Lever.cs
    Mirror/      MirrorWorld.cs, MirrorWall.cs, MirrorAvatarSync.cs, MirrorProbes.cs
    Avatar/      AvatarDatabase.cs (ScriptableObject), AvatarSpawner.cs, AvatarBody.cs
    Dialog/      UltimatumController.cs, SplitInputUI.cs, BalanceUI.cs, RoundUI.cs
    Data/        SessionData.cs, IResultSubmitter.cs, ResultSubmitter.cs, ResultJson.cs, Redirector.cs
    UI/          UIManager.cs, ActionButtonsUI.cs, WorldButton.cs, StepDoneUI.cs, OrientationOverlay.cs, DebugOverlay.cs, DebugAvatarSwitcher.cs, DebugRoomSwitcher.cs, DebugUiSwitcher.cs, DebugPanels.cs (shared row/section/button helpers, only one switcher panel open)
    UI/Skin/     UiStyle.cs (ScriptableObject + UiLook), UiStyles.cs, UiSkin.cs, UiSfx.cs, UiMotion.cs, UiTypewriter.cs, UiMaxWidth.cs
  Plugins/WebGL/ Redirect.jslib
  Editor/        BuildScript.cs, HumanoidClipBuilder.cs, AvatarBuilder.cs, RoomBuilder.cs, RoomVariantBuilder.cs, LightingBuilder.cs, UiStyleBuilder.cs, MockupViewer/ (MockupViewerWindow.cs)
  Art/UI/        Fonts/ (OFL TTFs + TMP assets), Styles/<Style>/*.png + sprites.json (generated by Tools/ui_sprites.py), Sounds/<Style>/*.wav (Tools/ui_sounds.py)
  Animations/    Avatar.controller, Humanoid_Idle/Jump/Crouch/Walk.anim
  Prefabs/       Avatars/Avatar_<id>[_m|_w].prefab, NPC.prefab
  Data/          AvatarDatabase.asset, UiStyles/Pixel|Skizze|Holz.asset
  StreamingAssets/config.json
  Scenes/        Main.unity
```

One scene. Rooms 1-4, mirror worlds and NPC all live in `Main.unity`.

**Mockups** (design variants: renders, images, sounds, prefabs) are reviewed in **Mirror Game/Mockup Viewer** (`Editor/MockupViewer/MockupViewerWindow.cs`, namespace `MirrorGame.Editor`, copied from 1BillionCows 2026-12-18 plus the size reference avatar; English UI). Claude writes `Assets/_Mockups/{Name}/mockup.json` (`title`, `description`, `question`, optional `loop`, `variants[]` with `name`, `description`, `files[]`; file paths relative to the folder or starting with `Assets/`) plus the files. The folder is git-ignored, local only, deleted after the decision. The developer rates variants Good / Tweak / No (`rating` in `feedback.json`), comments, and presses "Submit decision" (`decided`); Claude reads `feedback.json` next to `mockup.json`. List, grid and focus views; a video can be a `*.frames~` folder of jpg frames plus `fps.txt`. Prefabs render live next to an avatar for size (settings "Size reference", default the NPC prefab (eyes 1.67 m)); in Play mode "Spawn in game" places them in front of the camera. Self-check a prefab mockup with `MirrorGame.Editor.MockupViewerWindow.RenderPng(prefabPath, time, outPng)` via `script eval`. Scripts inside `_Mockups` compile into the game, so delete the mockup before a build. A component with `public void MockupSample(float t, Camera cam)` can pose itself for the preview. A `*_anim.png` strip of square frames plays at 8 fps.

**Scene layout** (greybox, milestone 2): both rooms 6 x 6 m interior, 3 m high, walls 0.2 m. Room 1 centred at the origin, mirrors on -x (left), +z (top), -z (bottom), door (1.2 x 2.2 m) in the +x wall. Room 2 directly behind it, centre x = 6.2. Player rig (`PlayerRig`, with `PlayerActions`, camera at 1.6 m and the avatar as children) starts at the origin facing the door (+x). `WalkToDoor` stops at (2.2, 0, 0) facing the door, then the door opens; `WalkToNpc`: doorway (3.1, 0, 0), then (6.0, 0, 0) facing +x; NPC at (7.4, 0, 0) facing -x. Mirrors are body-sized (1.5 x 2.4 m, bottom edge 0.15 m above the floor) centred on each mirror wall (`World/Room1/MirrorWall*`), with a dark frame and a subtle glass tint. The avatar is spawned into `PlayerRig` at startup (`Game/AvatarSpawner`), which also moves the camera to the avatar's eye height. The NPC prefab sits under `NPC`. Jump: 0.15 s windup, 0.6 s in the air (0.5 m high, times `AvatarBody.jumpHeightScale`, 1 for all current avatars), 0.2 s landing (`PlayerActions`); the avatar's jump clip is stretched to that duration.

**Rooms 2-4** (`Editor/RoomBuilder.cs`, menu **Mirror Game/Build Rooms**, then rerun Build Room Variants; safe to rerun): Room 2 at (6.2, 0, 0) (mirror +x, door to Room 3 in -z), Room 3 at (6.2, 0, -6.2) (mirror -z, levers on +x, door to Room 4 in -x), Room 4 at (0, 0, -6.2) (NPC at the back wall (-2.4, 0, -6.2) facing +x, player enters to (1.8, 0, -6.2), NPC spot (-1, 0, -6.2)). Walking spots and arrows: `World/Nav/Room1-4` (`RoomNav`, `Spot_<id>`, `Arrow_<id>`), door spots 1.5 m from the centre towards the door, `Back` spots the same towards the entrance door (back door buttons `Door<N>BackButton`). `GameFlow` loops over the rooms (`navs`, `doors`, `walksToDoor`, `walksInto`). Chairs in the variants are placed by `RoomVariantBuilder.ChairAt` in front of their table. The greybox values above for Room 2 and the NPC are outdated. Every room has its own walls (0.1 m each side of a shared wall), so each mirror copy is complete. Each doorway has a `FloorSill` per room (floor material, as deep as the room's wall), otherwise the floor would have a gap under the door. Doors are under `World/Doors` (Door1-3), key and levers under `World/Interactive`; neither is part of a room copy, the mirror worlds copy them as `sharedParts` and sync them every `LateUpdate`. Mirror worlds are grouped per room (`World/MirrorWorlds/Room1-3`). Room 4 overlaps the mirror world behind Room 1's bottom mirror, so `GameFlow` shows only the current room(s) and their mirror worlds (`roomGroups`, `roomMirrors`).

**GameFlow states:** `Init -> Tutorial -> GoToDoor -> KeyRoom -> LeverRoom -> WalkToNPC -> Dialog -> Submit -> Redirect`

`SessionData` holds all recorded values and the start timestamp. Only `ResultSubmitter` and `Redirector` read it at the end.

Reloading the page restarts the game. Data is only submitted at the end.

---

## 9. Backend: Google Sheet

Apps Script, deployed as Web App with access "Anyone":

```javascript
function doPost(e) {
  const sheet = SpreadsheetApp.getActiveSpreadsheet().getSheets()[0];
  const d = JSON.parse(e.postData.contents);
  const cols = ["pid","g","ag","s","r1","r2","r3","r4","t1","t2","t3","t4","bal","dev","dur","test","ver","lang"];
  if (sheet.getLastRow() === 0) sheet.appendRow(["timestamp", ...cols]);
  sheet.appendRow([new Date(), ...cols.map(c => d[c] ?? "")]);
  return ContentService.createTextOutput("ok");
}
```

Important: send the POST with `Content-Type: text/plain` (JSON in the body) to avoid a CORS preflight, which Apps Script does not answer. Use `UnityWebRequest` with an `UploadHandlerRaw` and set the header manually.

Analysis: `Tools/sheet_analysis.gs` (second script file in the same Apps Script project, run `updateAnalysis` once, then menu "Mirror Game > Auswertung aktualisieren", also refreshes on open). It writes the sheets "Auswertung" (at a glance: colour-coded summary per condition x avatar gender, plus per size and per race, then every participant with avatar, gender and the four decisions in words), "Statistik" (sample, descriptives per condition / size / race / avatar gender / survey gender / device, two-way ANOVA size x race (type III, checked against a numpy regression), ANOVA + Kruskal-Wallis, Welch t + Mann-Whitney, chi-square, paired t R1 vs R3, effect sizes, legend) and "Daten (bereinigt)" (one row per pid, readable columns, derived offers, for CSV export). Only test = 0, first run per pid. Values are computed in the script, not as sheet formulas (formulas written by Apps Script broke in the German-locale sheet). The statistics were checked against scipy. Keep `SPECIES` (ids `<type>_<size>`; size, type and race = Mensch / Nicht-Mensch are derived from them; the 2 x 2 ANOVA is size x race, the types are compared within humans and within non-humans) and the round parameters at the top in sync with config.json.

Note: the university may have data storage rules. Keep the submitter behind an interface so the backend can be swapped later.

---

## 10. Redirect

`Application.OpenURL` opens a new tab in WebGL and gets blocked as popup. Use a jslib:

```javascript
// Assets/Plugins/WebGL/Redirect.jslib
mergeInto(LibraryManager.library, {
  RedirectTo: function (urlPtr) {
    // replace(): game is not kept in history, "back" in Survey B cannot start a second run
    window.location.replace(UTF8ToString(urlPtr));
  }
});
```

```csharp
[DllImport("__Internal")] private static extern void RedirectTo(string url);
```

In the Editor, log the URL instead of redirecting. URL-encode all values.

---

## 11. Qualtrics Setup (reference for the thesis author)

**Survey A**
1. Questions: consent, gender, other pre-questions.
2. Survey Flow: after the gender question, Branch logic sets Embedded Data `gender` to `m` or `w`. Other answers set `gender = x` (game randomizes).
3. Survey Flow: Randomizer with 12 Embedded Data elements (`species = 1` ... `12`), "Randomly present 1 of the following elements", **Evenly Present Elements** enabled.
4. End of Survey: Redirect to URL
   `https://<host>/?pid=${e://Field/ResponseID}&g=${e://Field/gender}&s=${e://Field/species}&lang=${e://Field/Q_Language}`
   Free Qualtrics accounts cannot redirect ("Für Ihre Instanz nicht verfügbar"). Workaround used in the test setup: End of Survey -> Customize -> "Nachricht zum Umfragenende aus der Bibliothek" with a link (`<a href="<URL above>" target="_self">`). Piped fields work in that message. Switch back to a real redirect on a licensed account.

**Survey B**
1. First element in Survey Flow: Embedded Data block with fields `pid, g, ag, s, r1, r2, r3, r4, t1, t2, t3, t4, bal, dev, dur, test, ver, lang` (values left empty, Qualtrics fills them from the URL). `Q_Lang` in the URL selects the survey language (Survey B needs an English translation).
2. Follow-up questions.
3. Datasets are merged via `pid`.

Note: "Evenly Present" counts assignments, not completions. Dropouts can unbalance groups slightly.

---

## 12. Build and Hosting

- Unity 6, URP, WebGL.
- `BuildScript.BuildWebGL()` callable via:
  ```
  Unity -batchmode -quit -projectPath . -executeMethod BuildScript.BuildWebGL -logFile build.log
  ```
  Output to `Builds/WebGL`.
- Compression: Gzip with **Decompression Fallback** enabled (GitHub Pages does not set Content-Encoding headers).
- Hosting: GitHub Pages (or Netlify / Cloudflare Pages). Not itch.io, its iframe does not pass URL parameters.
- Deployed at https://kingminato.github.io/Nina-Bachelor/ from the `gh-pages` branch (root). That branch only holds the contents of `Builds/WebGL` plus an empty `.nojekyll`; `Builds/` stays ignored on `main`. To deploy: build, then replace the files on `gh-pages` (e.g. via `git worktree add`), commit, push.
- Performance targets for mobile browsers: 30 fps, baked lighting (done, two 512 lightmaps), no realtime lights or shadows, low poly, texture size max 1024, keep build small (< 30 MB). Room is minimal so this should be easy, but mirror worlds multiply geometry and avatars by 4.
- Mobile-friendly WebGL template: full window canvas, loading bar, no Unity footer.

---

## 13. Milestones

Status: milestone 1 done (2026-10-27). Full chain Survey A -> Game -> Sheet -> Survey B verified 2026-10-29. Milestone 2 done (2026-10-29). Milestone 3 done (2026-10-29). Milestone 4 built 2026-10-30 (all 8 candidates and the NPC checked in the mirrors in play mode), waiting for review in Unity and the thesis author's final 4 species. Thesis author's feedback (2026-10-31) built in: 4 rooms (key, levers), crouch steps, species humanC/goblin/slime/cow, Holz room and UI as start, her texts in German and English (`lang`), coins instead of CHF, 90:10 rejected. Thesis author's feedback 2026-11-13: size study, cow figurine. 2026-12-18: 12 conditions (3 human skin tones, goblin / dark elf / tiefling, x 2 sizes), NPC of the player's race (section 4). Next: milestone 5.

1. **Foundation** (done): BuildScript, config loading, URL params, GameFlow with placeholder UI, ultimatum logic, SessionData, submit + redirect. Primitives only. Goal: full run Qualtrics -> Game -> Sheet -> Qualtrics works end to end.
2. **Rooms and movement** (done): Room 1 and 2 greybox, door, turn/jump buttons, tutorial steps from config, walk to NPC.
3. **Mirrors** (done): mirror worlds, avatar clones, first-person head hiding.
4. **Avatars and NPC** (built): asset store characters, AvatarDatabase, 8 candidate species, neutral NPC.
5. **Polish**: final texts from thesis author, UI styling, orientation overlay, mobile testing, performance pass.
6. **Pilot**: test with a few people, check timing (~5 min) and data in Sheet and Qualtrics.

---

## 14. Test Checklist

All checked by the developer (2026-10-31, repeatedly), including data in Sheet and Qualtrics and performance on mobile.

- [x] Game starts without params (test mode, random avatar)
- [x] `g=m`, `g=w`, `g=x`, `g` missing all handled correctly, `ag` logged
- [x] `s=1`-`4` and invalid `s` handled
- [x] `debug=1` skips tutorial, no Sheet POST
- [x] `lang=en` shows English texts, `lang` arrives in Sheet and Survey B (Survey B in English)
- [x] Key and lever puzzles cannot be skipped, locked doors show their hint
- [x] Round 1/3: keeps 85 -> accepted, keeps 90 -> rejected, keeps 100 -> rejected
- [x] Round 2/4 accept and reject both recorded correctly
- [x] Balance correct in all combinations
- [x] Dialog cannot be left
- [x] Decision times plausible
- [x] Sheet row arrives, correct columns
- [x] Redirect works when Sheet is unreachable (timeout path)
- [x] All values arrive in Qualtrics Survey B
- [x] No double submission when buttons are tapped repeatedly
- [x] Chrome, Firefox, Safari desktop
- [x] Safari iOS, Chrome Android, landscape and portrait overlay
- [x] Total duration about 5 minutes

---

## 15. Open Points

- 12 conditions (2026-12-18): Survey A needs the randomizer with 12 elements, Survey B / the thesis must know the `s` mapping (section 4). Redeploy `Tools/sheet_analysis.gs` (new species, extra column "Avatar-Typ" in "Daten (bereinigt)"). The NPC taking the player's race adds an in-group factor; the thesis author decided it.
- Room variants: Holz is the start; Büro, Stein, Hütte kept for comparison. After the final choice remove the others (and unused packs) from the builder.
- UI style Holz chosen. Remove Pixel and Skizze from the builder once confirmed (fonts, sprites, looks).
- Balance display may be counterproductive (thesis author discusses with the lecturer): `showBalance` in config.json.
- After the 2026-10-31 changes: redeploy the Apps Script with `lang` in `cols`, add `lang` to Survey B's embedded data, pass `&lang=${e://Field/Q_Language}` from Survey A, translate Survey A and B to English. The free Qualtrics account cannot add languages, so the translation is done after the move to the thesis author's account (if the university licence has no translations either: English copies of both surveys plus a second return URL in config.json).
- `lockedLevers`: the thesis author's sentence plus a second sentence by Claude pointing to the wall hints ("Irgendwo an den Wänden stehen bestimmt Hinweise." / "There must be clues somewhere on the walls."). The lever hints on the walls differ from her sketch (sign above the levers); the developer shows her.
- Texts written by Claude, not by the thesis author: `goToDoorHint`, `keyTaken`, `doorUnlocked`, `leversSolved` (DE/EN). The English lever hint says "set the levers the right way" instead of "in the right order" (the levers have no order).
- Build size 2026-10-30: 38.4 MB, over the 30 MB target only because all UI styles, room variants and avatar candidates are still in; it drops below 30 MB once the unused ones are removed (developer, 2026-10-31).
- Data storage rules of the university unknown. Google Sheet is the working assumption.
- Test setup runs on the developer's Google account (Sheet + Apps Script) and free Qualtrics account (Survey A "Mirror Game – Teil A": https://qualtricsxmbxwbdbh7v.qualtrics.com/jfe/form/SV_5iPvenZKKZp0isC, Survey B "Mirror Game – Teil B"). Before the pilot, move everything (Sheet, Apps Script, Qualtrics surveys, e.g. via .qsf export/import) to the thesis author's account and update `appsScriptUrl` and `returnUrlTemplate` in config.json.
- Thesis author should check whether the university has a Qualtrics license with URL redirect (otherwise keep the link workaround from section 11).
- Before the pilot, set `debugTools` to `false` in config.json (debug switchers are shown to runs with a pid while it is on).
- Before the pilot, delete all test rows/responses in the Sheet, Survey A and Survey B.
- Decisions to confirm with the thesis author: decision time starts when the buttons appear after the typed-out text (so it no longer includes most of the reading time), still including the 0.4 s input lock; split slider starts at 50:50 (possible anchoring); Tutorial: actions other than the requested one are performed but not counted; the NPC greeting is shown as the first dialog line after "Ansprechen"; the NPC's thinking gestures and longer thinking near 85:15 (requested by the developer) contradict "no emotional reactions" and may signal the acceptance limit before round 3.
