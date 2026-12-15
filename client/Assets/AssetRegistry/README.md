# Assets/AssetRegistry

Home of the **local asset registry override** (roadmap section 6, ADR 003 D1). Only this README is committed.

- `Local/` is git-ignored (`client/Assets/AssetRegistry/Local*`) and exists only on a PC with the paid packs.
  Create it with `Tools > Setup > Create Local Asset Registry` (select a character prefab under `Assets/Synty/`
  first to use another character). It holds:
  - `Local/Resources/AssetRegistryLocal.asset`: the override `AssetRegistry` (`character.player` -> the Synty
    character). Client builds load it with `Resources.Load`; nothing committed references it.
  - `Local/Characters/character.player.prefab`: a trimmed, unpacked copy of the chosen Synty character.
  - `Local/Animation/PlayerLocomotion.controller`: our Animator Controller, generated from the clip set
    (`Tools > Setup > Regenerate Character Animator` after editing the clips).
  - `Local/Hud/`: the owner's Field Kit HUD art without the parts the game does not bind (`ui.hud.field_kit`) and one
    small UI prefab per weapon icon (`icon.weapon.*`). Only when `HUD_FieldKit.prefab` is in a paid folder; rebuild just
    these with `Tools > Setup > Add Field Kit HUD To Local Registry`. Without them the HUD is the plain one.
  - `Local/Editor/PlayerAnimationClips.asset`: the clips the controller is built from (editor-only).
- The committed registry is `Assets/Game/Content/AssetRegistry.asset` (`character.player` -> nothing: the capsule).
- `Tools > Build > Linux Server` moves `Local/Resources` aside while it builds, so the dedicated server never contains
  paid art (a build killed half-way leaves it renamed; the next editor load restores it). A server build whose report
  still lists a paid or local asset fails and its output folder is deleted. Never commit anything from `Local/`, never reference it from committed prefabs, scenes or code paths.
