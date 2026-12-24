# Findings for more zombies (2026-12-21)

Working notes of the search behind [next-wave.md](next-wave.md): 38 findings by six agents, checked by two that tried to refute them. Line numbers are from `main` at 5513145. Where the check corrects a gain, the check counts. "<main checkout>" holds local art notes that are not in git.

## lod-1 (confirmed, effort M): Ship only the 7 live looks as one mesh bank in the local registry, never the 43-look set or the 126 tier prefabs

**Files:** `client/Assets/Game/Scripts/Zombies/Editor/ZombieLocalLook.cs:15-21`, `client/Assets/Game/Scripts/Zombies/Editor/ZombieLocalLook.cs:39`, `client/Assets/Game/Scripts/Core/AssetRegistry.cs:49`, `client/Assets/Game/Content/Zombies/zombie.infected.asset:18-19`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:303-311`, `client/CLAUDE.md (Assets by ID: the local override reaches builds only through Resources)`

**Today** (measured): Nothing is integrated, so there is no cost today. The danger is the obvious integration. Referencing the HordeLOD tier prefabs, or a bank of all 43 looks, from the Resources-loaded local registry would pull the whole set into the startup .data and keep it resident in the heap. Unity reports 79,662 KB uncompressed for that set (PackedAssets.csv, measured). Of that, Districts (30 looks) and Weathered (5) are 64.3 MB. No live ZombieDefinition uses either: zombie.infected draws Infected_Cinder with the 4 Modular presets, and the soldiers draw Kestrel prefabs. The 7 live looks cost about 15.3 MB raw (measured per tier from both PackedAssets.csv files). ADR 006 shows how big zombie art is: the licensed zombie alone added +10.2 MB Brotli.

**Change:** Add a committed, art-free ScriptableObject type in Game.Zombies, for example ZombieLodBank. It holds Mesh[tier 1..3][style 0..3][15] (slots 0-13 in ZombiePart order, then the intact preset) and, per soldier, the kit meshes keyed by child path from Equipment.csv. Put it in the existing `Entry.Data` of the zombie.infected / zombie.military_* entries, so no new registry id or Resources path is needed.

ZombieLocalLook (an ILocalLook) builds and fills it from Roster.csv and Equipment.csv, using only these sources:
- CinderLOD/Cinder_LODn for style 1.
- HordeLOD/Modular/Infected_{Breakwater,Triage,Static}_LODn.asset for styles 0, 2 and 3.
- HordeLOD/Kestrel for the 3 soldiers.

Never reference the *_LODn.prefab variants: each drags its whole dependency graph into the build. Leave Districts and Weathered out until a definition uses them. At that point, install Addressables (absent today) and load per region rather than putting them in Resources. Keep the fallback: no bank means today's LOD0 behaviour, which also covers clean clones and CI. If the budget gets tight, drop LOD1 first; it is the largest tier at about 52% of the live bytes.

**Risk:** Low. Mistakes are visible in the BuildTools packed-size log. A bank must never be referenced from a committed asset; AssetRulesTests already catches paid GUIDs.

**Gain after the check:** As stated: it avoids about 64-65 MB raw. PackedAssets.csv sums to 54,368 KB for Districts and 11,081 KB for Weathered, out of 79,662 KB in total. The live set is about 15-17 MB raw (Modular 6.7 MB, Kestrel 7.5 MB, Cinder about 2.9 MB, prefabs included). The guess of +5-7 MB Brotli is plausible but unmeasured.

**Check:** Checked ZombieLocalLook.cs:15-21: only Cinder and the 3 Kestrel prefabs are mapped. AssetRegistry.Entry has a `Data` ScriptableObject field (around line 49). zombie.infected.asset:18-19 has empty Outfits and MixOutfits 0. ZombieViews.Build is at 303-311. I summed PackedAssets.csv by group and the numbers match the claim. Nothing is integrated yet, so this is a guard against a bad integration, not a saving today. The Brotli ratio for mesh data is a guess. The 'channel strip' and 'Kestrel sharing' sub-gains depend on other findings (lod-5 and one not in this list).

## lod-2 (partly, effort S): Strip the unused tangent and UV1 channels from the Horde Modular and Kestrel meshes when the bank is built

**Files:** `<main checkout>/client/Assets/ThirdParty/GrandZ/Modular/Infected.mat (main checkout, git-ignored): m_ValidKeywords [] at line 27, _BumpMap empty at lines 45-46, URP Lit shader`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:183`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:426`

**Today** (measured): Every Horde Modular and Kestrel body mesh I parsed is 88 B/vertex: position 12, normal 12, tangent 16, uv0 8, uv1 8, weights 16, UInt32 indices 16. Kit meshes are 48 B/vertex with a tangent. CinderLOD omitted both channels (64 B/vertex) and passed all 843 cut and tier assertions with the same Infected.mat. Infected.mat is URP Lit with no normal map and no keywords, and Infected.mat is also what the Kestrel body renderers use. So tangents are never sampled, and URP Lit reads uv1 only for lightmaps, which skinned meshes never get. WebGL skins on the CPU, so every BakeMesh/skin pass also transforms the tangent stream for nothing.

**Change:** In the bank builder, copy each library mesh into a new asset with SetVertexBufferParams for position, normal, uv0 and the blend weights/indices only. Drop the tangent and uv1 from bodies, and the tangent from kit meshes. Keep the vertex order, bind poses and submeshes so cut seams and the 50 shared bind poses stay identical. Check vertex count and index equality as ChatGPT's CheckSerialized did. Only keep uv1 for a look whose material samples it: HORDE_LOD.md warns 'Preserve UV2 for the bloody material', but that is not Infected.mat. Optional and to verify: UNorm8 or UInt8 blend weights and indices, or half-float uv0. Unity's CPU skinning may require float32 position and normal, so measure before relying on it.

**Risk:** Low for Infected.mat looks. A future material with a normal map or a UV1 blood mask would render wrong without the channel, so gate the strip on the material's keywords and texture slots and log it.

**Gain after the check:** Memory: about -4.7 MB raw mesh data, as claimed. Download: smaller after Brotli, about 1.5-3 MB (estimate; float streams compress). CPU: only the per-vertex part of skinning and BakeMesh shrinks, plus about 27% less dynamic-VBO upload per bake. That is roughly 2-6% of zombie frame cost, not 10-25%.

**Check:** Verified: Cinder_Intact.asset (main checkout) has pos, normal, tangent(4), uv0 and uv1 channels and 11,687 verts. InfectedParts.fbx.meta has tangentImportMode 3 (Calculate Mikk) and isReadable 1. Infected.mat has m_ValidKeywords [] (l.27) and an empty _BumpMap (l.45-46). ProjectSettings StripUnusedMeshComponents is 0, and turning it on would not help anyway, because URP Lit declares tangent and lightmap-UV inputs. Overstated: the measured benches show vertex count is not the dominant client cost. CINDER_LOD.md:28 has 10 bodies 1.21 -> 1.06 ms (-12%) for about 44% fewer verts. HORDE_LOD.md:49 has -14% at 10 bodies for 53% fewer triangles. So a 27% thinner vertex stream will not give 10-25% of skinning time. Kit meshes are plain MeshRenderers (ZombieArmorLook), so stripping their tangents saves memory and download only, no skinning time. The 'bank builder' does not exist in the worktree yet. A cheaper first step for LOD0 is a local import change (tangents None) and regenerating the *_Intact assets. Keep the material-keyword gate.

## lod-3 (confirmed, effort M): Choose the tier in ZombieViews from camera depth scaled by the real FOV, with 10% hysteresis, a demotion delay and a per-frame switch budget

**Files:** `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:236-271`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:244-245`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:265`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:18`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:137-180`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:170-177`, `client/Assets/Game/Scripts/Player/ThirdPersonCameraRig.cs:201`, `client/Assets/Game/Content/Characters/PlayerCamera.asset:18`, `client/Assets/Game/Content/Characters/PlayerCamera.asset:23`

**Today** (measured): Every body inside 12 m to 45 m+ is drawn at full detail (4.7-7.7k triangles, 11.7k skinned vertices for Cinder). The client already computes the camera eye, forward and per-body distance once per frame (ZombieViews.cs:244-265), but only uses it for the full-motion rank, shadows and the bake rate. ADR 006 measured 3.1-3.4 ms median added at 40 sent zombies on an RTX 3090, already near its 4 ms budget, and nobody has measured a laptop.

**Change:** In ZombieViews.Update compute the depth along the camera forward: d = Dot(feet + 1 m up - eye, ahead). Take the equivalent depth as e = d x tan(fov/2) / tan(25 deg), with fov = _camera.fieldOfView. The feel punch is small and the hysteresis absorbs it.

Tiers: LOD0 below 12, LOD1 12-25, LOD2 25-45, LOD3 beyond.
- The camera FOV is 60, so k = 1.238 and the real switch depths are 9.7, 20.2 and 36.3 m when not aiming.
- At the 45-degree aim, k = 0.888 and they are 13.5, 28.1 and 50.7 m.
- Promote at once, so aiming restores detail on the next frame.
- Demote only above threshold x 1.10 and after about 0.5 s. Leaving aim changes k by 1.39x, more than the 10% margin, so without the delay every right-click toggle would churn two swaps per body.
- If d <= 0 (behind the camera), keep the current tier.

Pass the tier to IZombieView.Place, either as a new parameter or with Place left as is plus a SetDetail call; GreyBoxZombieView ignores it. In ModularZombieView.Place apply the tier before `_body.SetFrozen(...)` at line 171, so the freeze bake already uses the new meshes. For settled corpses (KeepCorpse, line 183) allow demotion only, through the budget. Their bones still hold the pose, so one Rebake is valid.

Cap the switches that need an immediate rebake to about 4 per frame, nearest first. Frozen bodies can defer the rebake to their next scheduled pose (at most 1/10 s), because the baked copies are separate meshes and stay consistent. Put the thresholds, margin and delay in a committed client-only settings asset with an inspector, per the data-driven rule; they are not hashed and not shared.

**Risk:** Medium: visible popping if the thresholds are too short, and an aim-time rebake spike if the budget is skipped. Test with the real camera, ADS toggles and a 40-body horde, and record p95 and spikes as HORDE_LOD.md step 5 asks.

**Gain after the check:** At the live cap of 40 visible, use the Cinder rows, not Mixed. Mixed cycles 30 District looks that no live definition uses. Cinder at 25 bodies goes 2.80 to 1.85 ms and at 50 goes 4.10 to 2.84 ms: about 30% of the zombie share, roughly 1 ms on the RTX 3090 and more on a laptop. The 25-50% more bodies at equal cost is right only from 100 bodies up. The bench used PC_RPAsset (4 cascades, soft shadows) and a fixed camera, while live is 1 cascade, so absolute numbers differ.

**Check:** ZombieViews.Update (236-271) computes eye, ahead and the rank, and passes Vector3.Distance to Place. No tier selection exists. ModularZombieView.Place 137-180 matches: SetFrozen at 171 and KeepCorpse at 183. Camera FOV is 60 and aim FOV is 45 (PlayerCamera.asset:18,23). ThirdPersonCameraRig:201 sets fieldOfView each frame, so the k values are right. The HORDE_LOD.md step 2 thresholds match. Bodies beyond 25 m are already frozen at Bone1 and 10 Hz bakes, so LOD mainly cuts full-motion CPU skinning at 12-25 m plus bake and triangle cost. IZombieView.Place changes signature, which affects GreyBoxZombieView and tests. No wire change, so the rule is fine.

## lod-4 (confirmed, effort M): Add a SetDetail swap to ModularZombie that writes all 4 styles of a tier and never touches anatomy, helmet, animation or Restore

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:12-21`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:112-135`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:141-151`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:159-188`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:217-230`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:233-253`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:256-272`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:414-445`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:110-132`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:14`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:57`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:65`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:159`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:74-104`

**Today** (measured): ChatGPT's adapter (ASSET_PRODUCTION/11_UNITY_INTEGRATION/Horde/IsolatedAdapter.cs.txt) writes only the styles of the current look and returns early when the torso preset matches. HORDE_LOD.md itself says that is valid only for one fixed look per unit. In our code the look of a pooled body changes in Restore on every reuse (ModularZombieView.Show:128). ApplySnapshot also calls SetAppearance on a look change (ModularZombie.cs:249), and MixOutfits can mix all 4 styles per part. A literal port would leave stale-tier meshes on some slots after pool reuse or a mixed look. Refresh() rebakes when frozen (line 130), so an unbudgeted swap is a full CPU skin of every shown part.

**Change:** Add `ModularZombie.SetDetail(ZombieLodBank bank, int tier)`.
- It copies bank[tier][style][i] into `slots[i].variants[style]` for all 4 styles and all 14 slots, and `presets[style]` for the intact preset. That is 60 reference writes. Tier 0 restores the prefab's originals, cached once at Awake.
- It then runs one Refresh. Alternatively, when frozen, a mesh-only path that sets skin.sharedMesh and marks the next Rebake as required, per the deferred rebake in the previous finding. The per-instance arrays are deserialized copies after Instantiate, so the prefab asset is never touched.
- It must not touch `missing`, `dead`, `action`, `CurrentClip`, `lastSequence`/`sequenced`, `attackOrdinal` or the Animator, and must not invoke PresentationReset, AnatomyChanged or PartSevered. It must never call Restore and never create debris; Detach stays only in Sever. Restore keeps doing spawn, pool and late join, and keeps whatever tier the body has.
- For soldiers, ZombieArmorLook gains a SetDetail(tier) that swaps the MeshFilter.sharedMesh of the kit children by the Equipment.csv child path (helmet, visor, pouches, backpacks). It must never SetActive `Armor_Helmet`, so helmet state only comes from Show(helmet) and Drop. Throw already clones the helmet (DetachedZombiePart.cs:77), so flying debris is unaffected. Keep the Kestrel head meshes even when the soldier is bare, and do not add a LODGroup.
- EditMode tests with code-built meshes, so no paid art is needed: port ChatGPT's HordeCheck oracle. Shown/enabled match loss and frozen; baked copies match the current mesh's vertex count after a rebake. Cover a tier cycle 2, 3, 0, 1 while cut, frozen, dead or headless; pool reuse with another look; ApplySnapshot look change; and that no event fires during a swap.

**Risk:** Medium. The main traps are a missed style, which shows a stale tier after reuse, and an immediate rebake of every frozen body on aim. Both are covered by the tests and the switch budget.

**Gain after the check:** A correctness prerequisite for any LOD integration, with no frame-time gain of its own. As claimed.

**Check:** Verified the following.
- IsolatedAdapter.cs.txt returns early when presets[torsoStyle] already matches, and writes only the current look's styles. HORDE_LOD.md:38 itself says this is valid only for one fixed look.
- ModularZombieView.Show:128 calls Restore with a new outfit on every pool reuse, ApplySnapshot:249 calls SetAppearance, and ZombieDefinition.MixOutfits (l.207) mixes styles per part.
- Refresh:130 rebakes at once when frozen.
- 14 slots x 4 styles + 4 presets = 60 writes is right.
- After Instantiate the per-instance Slot[]/Mesh[] arrays are deserialized copies, so the prefab asset is never touched.
Nits:
- ZombieArmorLook already has SetDetail(bool near) (l.57, called from ModularZombieView.SetFar:211), which sets forceRenderingOff on small kit pieces. The tier swap must coexist with it (an overload or a new name), not replace it.
- Detach (l.414-445) bakes from the current skin, so debris follows the tier automatically. The vertex-count oracle must use the tier mesh.
- Pair it with SkinQuality, which SetFar already sets.

## lod-5 (partly, effort S): Reuse the Modular body tiers for the Kestrel soldiers and keep only their own head, intact and kit meshes

**Files:** `client/Assets/Game/Scripts/Zombies/Editor/ZombieLocalLook.cs:18-20`, `client/Assets/Game/Content/Zombies/zombie.military_breacher.asset:18`

**Today** (measured): The Kestrel prefabs use the same InfectedParts.fbx (68 references in Infected_Breacher.prefab vs 70 in Infected_Cinder.prefab) and Infected.mat as the Modular family. Only Breacher_Head.asset and the gear are their own. ChatGPT's Kestrel libraries nevertheless carry a separately reduced copy of all 13 non-head body slots: 1,135, 662 and 491 KB for LOD1-3, about 2.3 MB raw (parsed from the .asset files). The style-matched Modular libraries carry the same body slots again: Breacher matches Cinder, Corpsman Triage, Sentry Static.

**Change:** In the bank builder, fill the soldier's slots 2-13 (arms and legs) and possibly the torso from the shared Modular/Cinder tier of its style. Keep from the Kestrel library only the Head slot, the intact preset (which contains the Kestrel head) and Kit15-18. Undamaged soldiers draw the intact mesh, so their look is unchanged. Only cut soldiers mix a shared limb with the Kestrel head.

**Risk:** Low to medium. Seam vertices between a Kestrel-reduced head and a Modular-reduced torso may not match exactly after a cut. Rerun the cut matrix: 156 military cases in ChatGPT's set, including head loss with the helmet off.

**Gain after the check:** About 2.3 MB raw (my estimate is about 1 MB Brotli). Small, and only worth doing once lod-1 lands.

**Check:** Live soldier appearances are presets that match Modular styles: Breacher 89478485 = 0x05555555 (Cinder), Corpsman 0x0AAAAAAA (Triage), Sentry 0x0FFFFFFF (Static). The definitions pin Outfits 01/02/03 with MixOutfits 0. The Kestrel LOD assets are 1,331/720/514 KB (Breacher) etc. in PackedAssets.csv, so a 2.3 MB duplicated body share is plausible; I did not re-parse it. Caveats: the Kestrel and Modular reductions were decimated separately, so a cut soldier's shared limb next to a Kestrel-reduced torso or head can show seams. ChatGPT's 156 military cut cases were run on its own meshes, not on the mixed set, so they would have to be rerun. The gain is minor next to lod-1's 64 MB.

## lod-6 (refuted): Spend the LOD savings with a skinned-vertex budget instead of a fixed count of 10 full-motion bodies

Refuted on two counts.
- The premise that the cost scales with skinned vertices is contradicted by the measured benches. With all 10 bodies full-motion, LOD cut triangles by 53-63% but frame time by only 7-14%: HORDE_LOD.md:49 (1.383 -> 1.185 ms), HORDE_LOD.md:54 (1.559 -> 1.446 ms) and CINDER_LOD.md:28 (1.21 -> 1.06 ms). Per-body overhead dominates: Animator, about 15 SkinnedMeshRenderers per cut or mixed body, and draw calls.
- Full motion is impossible beyond 25 m anyway. ModularZombieView.cs:170-171 forces SetFrozen(_far || !fullMotion) with FullMotionDistance = 25. The LOD2/3 tiers start at 25 m (HORDE_LOD.md:36), so LOD2/3 bodies can never be among the full-motion set. The 10 nearest are mostly LOD0/LOD1.
- The '25-50% more visible bodies measured' claim is not in the benchmark, which measured frame time at fixed counts.
- Raising MaxPerClient (ZombieInterest.cs:15) is a server and bandwidth decision. HORDE_LOD.md:39 explicitly says keep it at 40 pending a multiplayer test.

## render-1 (confirmed, effort M): Frozen bodies still run the Animator every frame: step it by hand only when a new pose is baked

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:141-151`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:90-99`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:344-362`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:170-179`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:90-124`, `client/Assets/Game/Scripts/Zombies/ZombieAudio.cs:74-102`

**Today** (estimated): When SetFrozen(true) is called, the Animator is switched to AlwaysAnimate (ModularZombie.cs:146). Every frozen body (all but the 10 nearest) therefore evaluates its state machine and writes about 81 bone transforms every frame, also when it is behind the camera. Yet its picture changes only at 10-15 Hz, and never while it is out of view. Because the bones keep moving under the baked pose, ZombieArmorLook.Follow has to pin each gear piece back onto the baked pose every frame (ZombieArmorLook.cs:111-123), and ZombieAudio.LateUpdate reads the Animator state every frame. In ChatGPT's bench, which runs the same path, each frozen body costs about 0.055 ms per frame on top of its bakes. That figure is derived from Trials.csv (mix 10 to 100 bodies) and is the largest term per body. An estimated 60-70% of it is Animator evaluation plus transform writes.

**Change:** While a body is frozen, set animator.enabled = false and add up its deltaTime. Right before each Rebake, call animator.Update(accumulated). Off-screen frozen bodies then cost nothing until the first bake after they come back into view, which steps the whole time that passed. The Play() guard at ModularZombie.cs:347 currently needs animator.isActiveAndEnabled; it must accept a hand-stepped animator, and Update() at line 97 must not wait for an enabled animator. Once the bones stand still between bakes, ZombieArmorLook.Follow can return early, because the gear already sits on the baked pose. ZombieAudio should read cues right after the manual step instead of in its own LateUpdate. Corpses already disable the Animator (ModularZombieView.cs:194), so that pattern exists.

**Risk:** Medium. Crossfades and attack timings must stay in sync with Time.time; pass the accumulated dt and never drop it. Footstep and voice cues of frozen bodies shift to the bake moments. The first bake after a long time off screen has a big dt; looping clips handle that, attack clips have ended. It needs a play-mode check that a disabled Animator accepts Play and CrossFadeInFixedTime. If it does not, step a PlayableGraph in manual time mode instead. Update ZombieViewsTests and the frozen-pose tests.

**Gain after the check:** An estimate, not a measurement. About 0.02-0.04 ms per frozen body per frame on the 3090 bench, about 0.6-1.2 ms at 30 frozen bodies, 2-3x on a laptop. Off-screen frozen bodies save all of it. The 60-70% Animator share is a guess, not derived.

**Check:** ModularZombie.SetFrozen:146 sets AlwaysAnimate whenever frozen, and Rebake only runs when BakedInView (ModularZombieView:173). So off-screen frozen bodies evaluate the Animator every frame for nothing. ZombieArmorLook.Follow:111-123 re-pins the gear every frame, and ZombieAudio.LateUpdate:74 reads the Animator every frame. Risks to add: Play() at :347 and ZombieAudio:76 both require animator.isActiveAndEnabled, so a disabled Animator silences frozen bodies and refuses clips unless both are changed. Disabling an Animator may reset its state unless keepAnimatorStateOnDisable is set. Show() (ModularZombieView ~118-131) and KeepCorpse must stay consistent with the new enabled flag. ZombieAudio already caps the backlog at 0.24 s, so 10-15 Hz stepping keeps footsteps. The disabled Animator plus manual animator.Update(dt) pattern is common; verify CrossFade on it in play mode as the finding says.

## render-2 (partly, effort S): One bake budget for all bodies, rate set by on-screen size, no RecalculateBounds per bake

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:16-21`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:170-177`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:159-188`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:191-199`

**Today** (measured): Each view bakes on its own timer: 15 Hz under 25 m, 10 Hz beyond, whatever its size on screen. There is no cap per frame, so the bakes in one frame are the sum of the rates divided by fps. When fps falls, each frame holds more bakes, which pulls fps down further. Measured: mix 100 has 7.8 bakes per frame (2999 in 385 frames); fort 150 has 35 bakes per frame (4658 in 132 frames, 22.8 ms mean, 94% of frames over 16 ms; Trials.csv). Each bake is a full CPU skin of every shown part (about 0.2 ms per body, ADR 006). On top of that comes RecalculateBounds, which walks every vertex again (ModularZombie.cs:184), and a dynamic VBO upload. BakedInView uses Renderer.isVisible, which is also true for shadow-only visibility, so bodies off screen within 20 m are rebaked too.

**Change:** 1. Replace the per-view timers in ModularZombieView.Place with one queue in ZombieViews: at most N bakes per frame (start at 4-6, or a ms budget measured with Time.realtimeSinceStartup), ordered by how stale the pose is times its projected height. 2. Scale the target rate with projected height: about 15 Hz for large bodies, down to about 4-5 Hz under roughly 60 px. Far bodies move every frame anyway (Move() is still per frame), only their limbs are choppier. 3. Replace RecalculateBounds with one fixed bounds per body, set once: the standing skin bounds joined with a lying-corpse box. 4. Leave the queue's out-of-view check alone (it is cheap) but skip bodies whose baked copy is shadow-only when they are beyond the shadow distance.

**Risk:** Low. Under load, far bodies animate at a lower effective rate, which degrades gracefully. A corpse's bounds must cover the lying pose, or it is culled at the screen edge (the reason for line 184).

**Gain after the check:** In the game (at most 40 drawn, MaxPerClient) a cap of about 5 bakes per frame at 60 fps saves roughly 0-0.5 ms, and does it by lowering the animation rate. The 7 ms out of 22.8 ms figure applies only to the 150-body standalone bench. Removing RecalculateBounds saves only a few percent of a bake.

**Check:** Correct: the per-view timers have no per-frame cap (ModularZombieView.cs:172-177), and RecalculateBounds runs after every bake (ModularZombie.cs:184).

Wrong or overstated:
- There is no death spiral. The rates are time-based, so bakes per second stay constant as fps falls. Trials.csv: 4658 bakes in about 3 s for 150 bodies is about 10.3/s per body, the same as at 100 bodies. Only the bakes per frame rise because frames are longer, so the total work per second does not grow.
- The 35 bakes per frame come from ChatGPT's HordeBench, with 150 drawn bodies and no AI or network. The game can draw at most 40 (ZombieInterest.cs:15). With 30 frozen bodies at 10-15 Hz that is about 300-450 bakes/s, about 5-7 per frame at 60 fps, so a cap of 4-6 barely bites. Where it does bite, it just lowers the pose rate.
- Point 4 is moot. Beyond 20 m, ModularZombieView.Place:149-161 already sets shadowCastingMode Off, and the copies inherit it (ModularZombie.cs:185), so isVisible cannot be shadow-only there.

Missed, and probably the bigger lever: SetFrozen sets AnimatorCullingMode.AlwaysAnimate (ModularZombie.cs:146). Every frozen body therefore evaluates its Animator every frame, although its pose is only used 10-15 times a second. One option is animator.enabled=false plus a manual animator.Update(accumulated dt) just before each Rebake. Check that animation events and sounds still fire and that ZombieArmorLook.Follow still works.

The fixed-bounds idea is fine if it covers the lying corpse.

## render-3 (partly, effort M): Cut and soldier bodies: merge the remaining slots (and the gear when frozen) into one renderer

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:112-131`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:159-188`, `client/Assets/Game/Scripts/Zombies/ZombieArmorLook.cs:53-60`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:60-66`

**Today** (estimated): An intact preset body draws as 1 SkinnedMeshRenderer. After any cut (OneShotSeversLimbs is on in the assets), and for mixed outfits, Refresh shows up to 13 slot SkinnedMeshRenderers. Each of them is skinned on the CPU with its own bone palette and drawn as its own call. While frozen, each also gets its own baked Mesh, BakeMesh, RecalculateBounds and MeshRenderer: up to 13 of each per bake, plus 13 more draws per shadow cascade under 20 m. In a fight, the 10 nearest full-motion bodies are the ones most likely to be cut. Soldiers add 2-4 gear MeshRenderers plus small patches (Equipment.csv). Small pieces are hidden only beyond 25 m (ZombieArmorLook.cs:57-60). Fort is 44% slower than mix at 50 bodies (5.85 vs 4.05 ms) with the same bake count; triangles explain only part of that. ADR 006 named 'merging the remaining parts after a cut' as the second fallback, and never counted cut bodies in its frame-time run.

**Change:** When the loss or appearance changes, build or fetch one combined skinned Mesh for (look, loss mask). Concatenate the remaining slot meshes on the shared skeleton, same bones array, keep UV2 for the bloody material. Put it on the existing `combined` SkinnedMeshRenderer instead of enabling the slots. Cache by key in a small LRU, about 16-32 entries, shared by all views. Keep the slot renderers disabled but present, because Detach() bakes from them. For frozen bodies, also put the gear MeshFilters into the bake through CombineInstance, so a frozen soldier is 1 draw and the ZombieArmorLook re-pin becomes unnecessary.

**Risk:** Medium. Building a new combo costs about 0.5-1 ms the first time (once per combo; could be pre-warmed for common single cuts). Cached meshes use WebGL heap, so cap them. The slots' bones arrays must be identical; check this at build time and fall back to the slots when they differ. Mesh LOD tiers (HORDE_LOD) multiply the combos. The helmet must stay separate while it can still drop.

**Gain after the check:** Smaller than stated. Live definitions never mix outfits (MixOutfits 0 and a fixed Outfits value in all 4 assets), so only cut bodies use slots. Merging does not reduce CPU skinning vertex work (same vertex total); it saves per-renderer overhead: bone palette per SMR, draw calls and BakeMesh calls. My estimate is about 0.03-0.1 ms per cut full-motion body, and it matters only when many cut bodies are in view. Frozen soldiers going from 3-8 draws to 1 is the more reliable part.

**Check:** Refresh (ModularZombie:112-131) does enable up to 13 slot SMRs after a cut, and Rebake makes one copy per shown slot. 'Per shadow cascade' is wrong for live: the Alder survey asset has 1 cascade. The Fort vs mix comparison (5.85 vs 4.05 ms) is confounded: Kestrel looks are 5.8-7.7k triangles plus gear, and Mixed is mostly Districts at about 2.6k average. It is not evidence for per-renderer overhead. LOD tiers multiply the combos, so the cache must be keyed on look, loss and tier. Mesh.CombineMeshes keeping bone weights needs identical bones and bindposes; build manually if not. Keep the slot SMRs for Detach, as the finding says.

## render-4 (partly, effort S): Freeze and unfreeze at the 10-body edge causes unbudgeted bakes and frame spikes: add rank hysteresis and a swap limit

**Files:** `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:246-266`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:141-151`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:130`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:171`

**Today** (estimated): fullMotion is recomputed every frame from a strict sort by distance, with no hysteresis (ZombieViews.cs:259-265). Bodies behind the camera weigh x3 (line 253). Each change goes through SetFrozen, which runs Refresh: it reassigns 15 sharedMesh and enabled states, changes the Animator culling mode and, when freezing, bakes at once (line 130). That bake is outside the 10-15 Hz limiter and the BakedInView check. In a horde several bodies sit at nearly the same distance, so ranks 10 and 11 swap often. Turning the camera by about 180 degrees moves the whole top 10 in one frame: up to 10 immediate bakes plus 10 bodies starting to skin. ADR 006 measured p99 at +4.4-4.7 ms against a median of +3.1-3.4 ms.

**Change:** 1. Hysteresis: a body keeps full motion until a challenger's rank is at least 15% (or 1.5 m) lower than its own. 2. At most 2 freeze/unfreeze swaps per frame. 3. A body that loses full motion keeps its SkinnedMeshRenderer on until the shared bake queue (finding 2) bakes it, instead of baking at once. 4. Skip the sharedMesh reassignment in Refresh when only `frozen` changed.

**Risk:** Low. A near body may stay baked a few frames longer after it overtakes. ZombieViewsTests.cs:103 asserts exactly FullMotionCount living bodies and needs adjusting.

**Gain after the check:** Mostly p95/p99. An occasional spike of about 1-2 ms on a fast 180-degree turn (estimate, at most 10 immediate bakes). Edge churn costs about 0.1-0.2 ms per swap. There is no median gain.

**Check:** Verified:
- the strict per-frame sort with no hysteresis (ZombieViews.cs:258-265);
- the x3 weight for bodies behind the camera (l.253);
- SetFrozen -> Refresh -> an immediate Rebake outside the rate limiter and the BakedInView check (ModularZombie.cs:130, 143-147);
- ZombieViewsTests.cs:103 asserting exactly FullMotionCount.

Overstated:
- The ADR 006 p99 figures (+4.4-4.7 ms) cover the whole crowd at 40 bodies and cannot be attributed to edge churn.
- Point 4 (skip the sharedMesh reassignment) is negligible: these are 15 reference sets.
- Point 3 depends on render-2's queue.

Hysteresis plus a swap limit is cheap and low risk. Measure it with the counters from baseline-3 before claiming spike numbers.

## render-5 (partly, effort S): Zombie shadows only for the full-motion bodies, or under about 12 m

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:12-14`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:149-162`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:185`, `client/Assets/Settings/PC_RPAsset.asset:46-69`

**Today** (guess): Every zombie under 20 m casts shadows, baked or live. WebGL uses PC_RPAsset: 4 cascades over 50 m with splits at about 6.2, 14.6 and 26.8 m, 2048 px, soft shadows at High. A body under 20 m is drawn again into each cascade its bounds touch: 1-2 extra draws for an intact body, up to 13-26 for a cut one. In a horde around the player, 20-30 bodies are under 20 m. Each shadow-only visible baked copy also counts as visible and gets rebaked (see finding 2). Each toggle also forces an immediate Rebake (line 160). Shadow draw counts were never measured. The bench turned shadows off beyond 22 m too, so it shows no gain either.

**Change:** Cast shadows only from bodies with fullMotion, or under 12 m with hysteresis, and turn them off on baked copies. Optionally give frozen bodies a cheap blob: one pooled quad with the stain material, like BloodFx stains, under the feet. Keep the immediate Rebake on toggle only when the body is in view. A WebGL-only URP asset with fewer cascades is in the roadmap (Phase 8) and multiplies this gain, but it is outside zombies.

**Risk:** Low. Baked bodies at 12-20 m lose their contact shadow (visual only). Measure draw calls before and after with the Frame Debugger or a Development build.

**Gain after the check:** Live is 1 cascade, so a shadow-casting renderer costs 1 extra draw, not 1-2 per cascade. Estimate about 10-30 fewer shadow draws in a 40-zombie fight with intact bodies (more with cut ones), plus fewer rebakes of off-screen bodies that are visible only through their shadow. Roughly 0.2-0.8 ms on WebGL (a guess).

**Check:** ModularZombieView ShadowDistance=20, hysteresis 2 (lines 12-14) and the toggle with immediate Rebake at 149-162 are as described. The finding says WebGL uses PC_RPAsset's 4 cascades. That is wrong for the live map: LocalMapGenerator.cs:38/128-134 attaches ScenePipelineOverride with 'Alder survey.asset', which has m_ShadowCascadeCount 1, distance 64, 2048, no soft shadows. PC_RPAsset applies only to GreyBox and the benchmark. The isVisible point is real: Renderer.isVisible counts shadow-caster visibility, so BakedInView can trigger rebakes of bodies that are off screen. Cheap (S), low risk.

## render-6 (partly, effort L): Strategic: GPU bone-texture (VAT) instanced crowd for far and baked bodies

**Files:** `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:34-38`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:137-188`, `client/Assets/Game/Scripts/Zombies/ModularZombieView.cs:16-21`

**Today** (guess): WebGL2 has no compute skinning, so every animated pose is CPU work: live skinning at about 0.2 ms per body (ADR 006), and Animator plus bake for the rest. The bench grows about linearly at about 0.07 ms per extra frozen body per frame on a 3090 (13.7 ms at 150 mixed). Mesh LOD saves only 14-23% because the cost is CPU per body, not triangles. Even with findings 1-4, each visible far body still costs an Animator step plus a bake every few frames.

**Change:** Offline, in the local art pipeline, bake the bone matrices of the locomotion, idle, crawl and death clips to a half-float texture per controller. Give each look a mesh with a part id per vertex (the bone indices and weights are already in the skinned mesh). Draw all bodies beyond the full-motion set with Graphics.RenderMeshInstanced, which works on WebGL2. A shader samples the bone texture per vertex using per-instance clip, time and blend values. A per-instance loss mask collapses the vertices of missing parts to zero area, so no mesh is rebuilt per cut. Near bodies and attacks stay on the Animator, and a body switches to it when it becomes full-motion. WebGPU (compute skinning) is the other route, but Unity 6000.3 support and browser coverage make it a later option.

**Risk:** High. It needs a new URP shader (CLAUDE.md lists one shader for effects; this would be a decision for an ADR). Crossfades need two samples and a blend in the shader. It must match the Animator's poses closely enough for hitbox feel (hits are server capsules anyway, ADR 006 G2). The bake tool runs on the owner's PC from paid clips, local only, mapped through the registry with the current fallback. HORDE_LOD tiers must be baked per tier.

**Gain after the check:** A guess. Potentially large for the far crowd, but only if MaxPerClient is raised too (a server and bandwidth decision). Real-world per-body cost is higher than 'a few µs': 43 looks x 14 parts x tiers fragment the instancing batches.

**Check:** Correct:
- WebGL2 supports RenderMeshInstanced and has no compute skinning.
- The bench slope of about 0.066 ms per extra body ((7.3-1.38)/90, HORDE_LOD.md:49-52) is right.
- The VAT size estimate is plausible.

Gaps:
- Visible count is capped at 40 by ZombieInterest.MaxPerClient, so '100-200 visible' needs a wire and bandwidth decision that this finding does not cover.
- Modular mixed looks (MixOutfits) and per-part loss mean many distinct mesh and material combinations per instanced batch. Collapsing missing parts via a mask needs a part id per vertex, which the meshes do not have today. That means new mesh data per look and tier.
- Death falls, drop-to-crawl and attack takes are one-off clips that must also be baked.
- A new URP shader needs an ADR.
- Hits are server capsules, so authority is unaffected.
- A cheaper first step (manual Animator stepping for frozen bodies, see the render-2 notes) should be measured before committing to L effort.

## render-7 (partly, effort S): Garbage per event: debris vertex round-trip and clip-name strings

**Files:** `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:414-445`, `client/Assets/Game/Scripts/Zombies/ModularZombie.cs:350`, `client/Assets/Game/Scripts/Zombies/ZombiePerformance.cs:14`, `client/Assets/Game/Scripts/Zombies/ZombiePerformance.cs:26-53`, `client/Assets/Game/Scripts/Zombies/ZombieAudio.cs:67`

**Today** (guess): There is no allocation per frame in ZombieViews, ZombieCrowd or the receive path (checked). There is per event:
- Detach() makes a new Mesh per removed slot, CombineMeshes, then piece.vertices: a managed array of every vertex of the piece, roughly 12-70 KB for a limb or leg, read and written back to re-centre the mesh. It also creates a new GameObject and components per cut.
- Every Play() builds the string "Base Layer." + clip and hashes it (line 350).
- ZombiePerformance builds clip names by concatenation ("Zombie_Attack_Hook" + side, clip + "_B").
- ZombieAudio.Begin hashes the clip name again.
With 40 zombies fighting, that is about 100 small strings per second plus the debris arrays. WebGL has no incremental GC, so collection pauses land on the main thread.

**Change:** 1. In Detach, compute the centre from the removed skins' world bounds before combining, and fold -centre into each CombineInstance matrix. That drops the vertices get/set and the array. 2. Pool debris GameObjects: MaxAlive is 12, so pre-build 12 holders and reuse them with a reused Mesh. 3. Cache clip names and their full-path and short hashes in static tables keyed by (loss, moving, running, alternate, side, ordinal), so Play and ZombieAudio take int hashes and never concatenate.

**Risk:** Low. The debris pivot may move by a few cm (render bounds instead of vertex bounds). Keep the clip-name tables in step with the controller's state names; an existing test covers the names.

**Gain after the check:** Very small. Clip-name strings are built only on clip changes: Play returns at :349 before the concat, and SetMotion returns early at :278. That is a few strings per zombie per several seconds. The Detach vertex array is about 6-30 KB per cut. Total probably well under 50 KB/s in heavy combat; GC-pause relief is a guess.

**Check:** Detach (ModularZombie:414-445) does allocate a Mesh per slot, plus vertices get/set and a new GameObject per cut. ZombiePerformance concatenates strings, and ZombieAudio.Begin:67 hashes the clip again. Computing the centre from skin bounds is less exact than claimed: SMR bounds are coarse (not vertex-tight), so the pivot can move more than a few cm. Pooling 12 debris holders is reasonable. Lowest priority of the client findings.

## server-1 (partly, effort M): Put zombies nobody is near to sleep (AI level of detail by distance to players)

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:250-281`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:284-291`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:75-76`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:111-121`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:139-142`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:306`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:161-186`, `docs/roadmap.md:261`, `docs/decisions/008-playable-maps.md:54`

**Today** (estimated): Every alive zombie runs Decide every 3rd tick wherever the players are (ZombieServer.cs:277). An idle zombie whose key does not change returns early at ZombieBrain.cs:139-142 without moving To.Tick, so it decides again 3 ticks later. Only moving zombies more than 40 m from every player drop to a 6-tick interval (ZombieBrain.cs:75-76, 144).

What one decision costs:
- NearestDistance and FindTarget, each O(players).
- Push, O(all zombies), even for zombies standing still (ZombieBrain.cs:111-114).
- For walkers: Paths.Straight (2 NavMesh.SamplePosition calls plus NavMesh.Raycast) and MoveOnGrid (1-3 CapsuleCast, 1 ground Raycast, 1-9 CheckCapsule) against the island's 16,410 colliders.

All alive zombies are also recorded into the hitbox history every tick (ZombieServer.cs:284-291), and that list is what every shot later loops over.

On the 1.6 x 1.6 km island, a client's interest is 120 x 120 m, so 20 spread-out players see at most about 11% of the map. The ADR 015 run with 300 zombies and every bot in one town paid about 6 us per zombie per tick (estimated from ADR 009 against ADR 015), almost all of it for zombies no client could see or shoot (ZombieServer.CanHit requires ZombieInterest.Had). The roadmap (line 261) and ADR 008:54 list this as open work.

**Change:** Add a dormant state.
- Per tick, or every N ticks, mark a zombie awake when any non-ignored player is within a wake radius: for example the 3x3-cell interest footprint plus a margin, about 100 m, or simply 'a member of, or candidate for, some client's interest set'. Use hysteresis, for example sleep only after 5 s with nobody within 120 m.
- Dormant zombies skip Decide, Push, sight and paths. Put them to sleep only when idle: State Idle, no Heard, no Target, no Moving flag in To. A frozen zombie then never shows a walk-in-place key.
- Keep HearNoises and HearSprinting cheap for dormant zombies and let a sound wake them.
- Optionally tick dormant wanderers at a slow rate (every 30 ticks), teleport-free.
- Stop recording a dormant zombie in HitboxHistory once no client has had it for more than ReuseAfterTicks (50). Had() then stays false for every view, so no shot can need its pose, and the per-shot loops shrink to the awake set.

**Risk:** The wake radius must exceed every client's interest reach plus the time a woken zombie needs to start moving, so nobody sees a statue. Sounds from far away (gunshots with a big NoiseRadius times Hearing) must still wake zombies. Spawning near players and admin spawns must start awake. Skipping history recording must respect the 50-tick rewind window (ZombieInterest Left ticks). Tests that assume every zombie moves each 3 ticks may need updating. Gameplay feel: the map is less 'alive', but nobody can observe the difference.

**Gain after the check:** The mechanism is real. AI plus Push cost becomes roughly proportional to awake zombies. The '2,000 zombies at 1.5-2.5 ms' figure exceeds the current launch cap ZombieLaunchOptions.MaxZombies = 500, and alive counts are also held down by the respawn rate (baseline-1). Expect a several-fold cut of the zombie tick share at 300-500 spread-out zombies (estimate).

**Check:** Verified:
- Decide runs when tick%3 matches and tick >= z.To.Tick (ZombieServer.cs:277).
- An idle zombie returns at ZombieBrain.cs:139-142 without advancing To.Tick, so it re-decides every 3 ticks.
- Push loops over all used zombies for every non-busy zombie, even standing ones (ZombieBrain.cs:111-114, 480-510), which is O(N^2/3) per tick.
- Every alive zombie is recorded each tick (ZombieServer.cs:284-291).
- Roadmap:261 and ADR 008:54 list the work as open.

Extra risk not mentioned: HitboxHistory.Blend/TryFindPose relies on the same record order every tick (index hint). When zombies drop in and out of recording, the hints for later poses miss and fall back to a linear search, making that blend O(N^2). Keep the order stable, for example by recording dormant zombies only while some client might still rewind to them, or by fixing the hint.

Also: ZombieInterest.UpdateSet is O(used) per client every UpdateTicks, which a dormant flag can also skip.

A spatial grid for Push is an alternative or complement with the same effort.

## server-2 (partly, effort M): Zombie separation push is O(n^2): use a spatial hash shared with hearing

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:111-114`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:480-520`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:173-195`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:204-232`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:247`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:167-187`

**Today** (estimated): Push loops over all `used` slots for every deciding zombie that can move, standing or walking. About N/3 zombies decide per tick, so the loop runs about N^2/3 times per tick:
- 300 zombies: 30k
- 1,000: 333k
- 2,000: 1.33M
- 3,000: 3M
Each iteration dereferences a class, reads Alive, converts To.Position from the grid and does a distance test. At a guessed 5-10 ns per iteration on Mono that is about 0.15-0.3 ms at 300, 1.7-3.3 ms at 1,000, 7-13 ms at 2,000 and 15-30 ms at 3,000.

HearSprinting is O(sprinting players x N) every tick, not every 3rd (20 sprinting players x 2,000 = 40k per tick). HearNoises is O(shots this tick x N): about 7.8 carbine shots per tick with 20 players, so about 15k per tick at 2,000.

ZombieInterest.UpdateSet is also O(N) per client every 3 ticks (20 clients x N/3).

**Change:** Build a uniform grid once per tick, after damage and before HearNoises. Keep it allocation-free: a counting sort into int arrays sized to capacity, with a cell of about 1-2 m (at least SeparationCm). Key it on To.Position of alive zombies.
- Push scans only the 3x3 neighbouring cells. To keep the result order-independent, sum in index order inside each cell or accept the small float differences, which are server-only.
- HearSprinting and HearNoises scan only the cells within each radius (12 m for sprinting; the noise radius times the largest HearingPermille for shots).
- Optionally reuse a coarse 40 m version of the same grid for ZombieInterest.UpdateSet, so each client scans only its 3x3 cells.

**Risk:** Low. Server-only arithmetic, no physics. The exact push sum may change in the last float bits when the summation order changes, so tests that pin positions bit-exact on the server may need new expected values. Client and server poses stay identical, because the client draws the server's keys. The grid must be rebuilt after spawns and deaths in the same tick, or must skip dead slots.

**Gain after the check:** At today's cap of 500 (ZombieLaunchOptions.MaxZombies) Push is about N²/6 to N²/3 iterations, about 42-83k per tick, estimated 0.3-0.6 ms per tick. The 1,000-3,000 savings apply only after raising MaxZombies, which also needs interest, compose and pathing work.

**Check:** Push (ZombieBrain:480-520) scans all used slots for each deciding zombie, as described. Decide runs only when tick % 3 matches and tick >= To.Tick, so far zombies decide every 6 ticks: closer to N²/6 than N²/3 when most are far. HearNoises (ZombieServer:173-195) and HearSprinting (204-232) are O(noises×N) and O(sprinters×N) every tick, as stated. A grid built before the decide loop reads To from before the tick, while today's loop sees To already updated this tick: a small semantic change, server-only. It does not touch client poses or rewind, so no rule is broken. Worth doing before any raise above 500, not needed for 'more visible per player'.

## server-3 (partly, effort S): Shot validation loops over every recorded zombie with an interface call and List.Contains before the cheap geometry test

**Files:** `client/Assets/Game/Scripts/Net/Server/HitboxHistory.cs:352-368`, `client/Assets/Game/Scripts/Net/Server/HitboxHistory.cs:390-406`, `client/Assets/Game/Scripts/Net/Server/HitboxHistory.cs:431-451`, `client/Assets/Game/Scripts/Net/Server/HitValidationService.cs:225-233`, `client/Assets/Game/Scripts/Net/Server/HitValidationService.cs:445-449`, `client/Assets/Game/Scripts/Net/Server/HitValidationService.cs:739-775`, `client/Assets/Game/Scripts/Net/Crowd/HitBodies.cs:94-97`, `client/Assets/Game/Scripts/Net/Crowd/HitBodies.cs:122-128`, `client/Assets/Game/Scripts/Net/Server/ServerProjectiles.cs:219-226`, `client/Assets/Game/Scripts/Net/FishNet/WeaponFireSender.cs:472-477`

**Today** (estimated): For every pose in the frame, players plus every alive zombie, HitboxHistory.Raycast first calls targets.CanHit (line 357) and only then runs the geometric test, whose bounding check is HitBodies.NearBound (HitBodies.cs:94). Most shots are buffered, so CanHit is ArrivalTargets.CanHit, which is `Allowed.Contains(entityId)` on a List of about 40 zombies plus the visible players (HitValidationService.cs:232). That makes each raycast cost O(N x |Allowed|).

Per shot:
- CollectTargets calls the live filter for every pose: WeaponFireSender, then ICrowdServer, then ZombieServer.CanHit, then a Dictionary lookup in ZombieInterest.Had.
- The central raycast and a near-miss raycast run, plus one per pellet (the pump shotgun has 9).
- Each projectile chord does all of this again every tick of its flight (ServerProjectiles.cs:219-226).

Measured: one rewind mean is 11 us without zombies and 57 us with 150 (ADR 006:272), about 0.3 us per zombie per shot. Extrapolated, 1,000 zombies cost about 0.3-0.4 ms per shot. With 20 players on 700-RPM carbines (about 7.8 shots per tick) that is about 2.5-3 ms per tick, more with shotguns, and it grows with N even though at most 40 zombies per shooter can ever be hit.

**Change:** 1. In HitboxHistory.Raycast and Sweep, run a conservative geometric reject first: ray or segment against a bounding cylinder around pose.Feet, with HitBodies' _boundRadius plus inflate. Only then call targets.CanHit and the exact capsule test. Expose NearBound or a static bound for crowd bodies.
2. Stop putting crowd ids into ArrivalTargets.Allowed. ZombieInterest.Had is already time-indexed by Entered and Left ticks, so ArrivalTargets can delegate crowd ids to CrowdServices.Server.CanHit(clientId, id, view), storing the shooter's clientId. Alternatively make Allowed a HashSet. This also turns CollectTargets from O(N) into O(players).
3. With finding 1, dormant zombies are no longer recorded at all.

**Risk:** Low. It only reorders filters, and the bound must be conservative (include inflate and the running and crawling stances). The 'always the whole ray' rule (HitboxHistory.cs:362) is unaffected, because the rejected bodies cannot be hit anyway. The ADR 006 hit-agreement runs (636/636) should be repeated with -zeroSpread.

**Gain after the check:** Reordering the filters removes only the CanHit and List.Contains share. Each alpha>0 Rewind still blends all N poses (HitboxHistory.Blend), and CollectTargets does a second full rewind. Realistically about 30-50% of the per-shot crowd cost (estimate), not 0.35 -> 0.03 ms. The figure is irrelevant at 40-150 zombies: 57 µs mean at 150 (ADR 006:272).

**Check:** Verified:
- CanHit runs before the geometric test (HitboxHistory.cs:357, 395, 445).
- ArrivalTargets.Allowed is a List<int> with Contains (HitValidationService.cs:227-233).
- HitBodies.NearBound is the cheap check, but it sits inside the layout call (HitBodies.cs:94, 122-128).

Missed: Rewind -> Blend (HitboxHistory.cs:194, 205-228) interpolates feet, yaw and pitch for every recorded pose before any filter runs, so the per-shot cost stays O(N) even after the reorder. For the big gain the blend would also have to be lazy, applied only to poses that pass the bound test. It must use the same PoseInterpolation calls so the rewind stays bit-identical with the client.

The List.Contains over about 50 ints costs tens of ns per pose: real, but small.

The extrapolation to 1,000 zombies exceeds the 500 cap.

The HashSet or delegate-to-ZombieInterest.Had idea is sound and low risk. Re-run the -zeroSpread agreement test as suggested.

## server-4 (confirmed, effort S): Rewind blend turns quadratic in any tick pair where a zombie died or spawned

**Files:** `client/Assets/Game/Scripts/Net/Server/HitboxHistory.cs:205-229`, `client/Assets/Game/Scripts/Net/Server/HitboxHistory.cs:231-251`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:283-291`, `client/Assets/Game/Scripts/Net/Server/ServerProjectiles.cs:219`

**Today** (estimated): Only alive zombies are recorded (ZombieServer.cs:287). A death, a spawn into a lower index or a corpse slot freed shifts every later pose by one slot between two consecutive frames. Blend looks up each pose with TryFindPose(to, id, hint = i), and the hint is right only when the slots line up. After the shift it misses for every later pose and falls back to a linear scan from 0, so about N^2/2 comparisons for that blend. That is about 500k at 1,000 zombies (about 1-2 ms, a guess) and about 2M at 2,000.

A fractional view (alpha > 0) blends on nearly every shot. Each projectile chord blends once per tick in flight. In a fight with kills and the 2 s respawn, a noticeable share of the rewound tick pairs contain a death or spawn. This mainly shows up as p99 spikes, not in the mean (ADR 006 only logs the rewind mean and max).

**Change:** Make the lookup O(1) amortised.
- Carry an offset: after a hint miss, find the pose once, remember delta = found - i, and try i + delta first for the following poses. One death then costs one scan instead of N.
- Alternatively do a two-pointer merge walk: crowd poses are recorded in ascending index, so ascending entity id.
- A further option is to record corpses during the 50-tick reuse window as a 'not hittable' pose, so slots never shift. That costs memory and loop length, so the offset fix is preferred.

**Risk:** Very low. Pure lookup; results are identical. HitboxHistory tests already cover blends with a pose present in only one frame.

**Gain after the check:** At the current cap (≤500 alive) one affected blend costs up to about 125k comparisons (average about N²/4), roughly 0.1-0.3 ms. That is a tail spike only and well inside the tick budget today. It grows quadratically if the cap is raised.

**Check:** HitboxHistory.Blend (205-229) calls TryFindPose(to, id, i). TryFindPose (232-251) checks the hint and then scans from 0. ZombieServer:283-291 records only alive zombies in index order, so a death or reused slot shifts every later pose and each later lookup costs a linear scan. The fix is pure lookup with identical results, very low risk, S effort. The offset or two-pointer walk is the right choice.

## server-5 (partly, effort S): Each moving decision runs about 6 physics and NavMesh queries; cache the straight-line check

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:299-310`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:286`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:118-128`, `client/Assets/Game/Scripts/Zombies/Server/ZombiePaths.cs:388-390`, `client/Assets/Game/Scripts/Zombies/Server/ZombieLevel.cs:64-101`, `client/Assets/Game/Scripts/Zombies/Server/ZombieLevel.cs:109-143`

**Today** (estimated): Every decision of a wandering or chasing zombie calls Paths.Straight(feet, goal) (ZombieBrain.cs:306). That is 2 NavMesh.SamplePosition calls plus NavMesh.Raycast (ZombiePaths.cs:388-390), even when the goal has not changed since the last decision. A wanderer's goal is fixed for its whole walk.

Then MoveOnGrid runs at least 1 CapsuleCast, 1 ground Raycast and 1 CheckCapsule, and up to 3 casts plus 9 CheckCapsules near walls, against the island's 16,410 colliders (ADR 008:44).

The island figure of about 18 us per decision (estimated from ADR 009 against ADR 015) is dominated by these 6 or more native queries. The C# logic around them is small.

**Change:** Cache the result of Straight per zombie: PathGoal, a StraightOk flag and the tick it was checked.
- Wanderers: check once when the goal is picked, and again only when Stuck > 0 or the motor's cast hit something in the last step.
- Chasers: re-check only when the target moved more than about 1 m, or every 2nd decision.
Also skip MapInfo.IsSafe(to) when the zone list has no safe zone within reach (minor).
Keep MoveOnGrid's Fits check: it is a correctness rule in client/CLAUDE.md.

**Risk:** Low to medium. A cached 'straight' can be stale when the zombie's line becomes blocked mid-walk, but the motor still slides along walls and the Stuck counter (StuckDecisions = 5) already forces a path. Chase behaviour around corners must be re-checked with ZombieMapWalkTests on the local map.

**Gain after the check:** Unmeasured. Straight is 2 NavMesh.SamplePosition calls and 1 NavMesh.Raycast (ZombiePaths.cs:154-156). These are usually cheaper than the capsule casts and CheckCapsules against 16k colliders, so expect perhaps 15-30% of a walking decision (estimate), not 30-45%. The '1,000 awake zombies' figure exceeds MaxZombies = 500.

**Check:** Verified:
- Steer calls Paths.Straight on every wander and chase decision while Stuck <= StuckDecisions (ZombieBrain.cs:286, 306).
- MoveOnGrid runs Move (up to 3 casts and 1 ground ray) and then Fits, with up to 9 more checks near walls (ZombieLevel.cs:64-143).

The '18 µs per decision' is derived across two different ADR runs (different maps, bot counts and machines), so it is weak evidence.

Caching Straight for wanderers with a fixed goal is reasonable. For chasers a stale 'straight' around corners is the main gameplay risk, so re-check on target movement as proposed.

Profile with a per-query counter in the server stats before doing it. Idle zombies (no step) skip all of this already (ZombieBrain.cs:118), so the gain applies only to walkers.

## server-6 (partly, effort S): Measure before raising the count: per-phase timers and a scaling run of the existing harness

**Files:** `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:292-356`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:379-393`, `client/Assets/Game/Tests/Zombies/ZombieCrowdTests.cs:584-651`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:241-292`

**Today** (measured): tickMsMean and tickMsMax time the crowd tick as a whole: Step plus Compose for all clients. No document records a value for them; the ADRs report only the whole-server tick p50/p99, at 150 or 300 zombies. Shot validation spent on zombie poses is inside HitValidation's rewind stats, not in the zombie stats. The editor harness in ZombieCrowdTests runs only 150 bodies on a fake level, so the N^2 terms and the cost of awake against far zombies are invisible.

**Change:** - Add Stopwatch accumulators per phase to ZombieServerStats (damage, hearing, decide, the push part of decide, record, compose) and an `awake` count, emitted next to tickMsMean.
- Parameterize the ZombieCrowdTests scaling test to 150, 500, 1,000, 2,000 and 3,000, and log p50/p99 for the step and for the rewind-and-ray.
- Run the Linux server with -zombies 1000 and 2000 on the island with 8-20 bots in one town and spread out, before and after findings 1-5.

**Risk:** None for players. The Stopwatch calls cost under 1 us per tick.

**Gain after the check:** No direct saving. The value is real and cheap, but the proposed 1,000-3,000 runs are impossible as written.

**Check:** FishNetZombies Tick (292-356) times Step plus Compose plus Broadcast as one tickMsMean/tickMsMax (AppendJson 379-393), as stated. ZombieCrowdTests:584 uses 150 bodies. However, ZombieLaunchOptions.MaxZombies = 500, and an out-of-range -zombies value falls back to 0 with only a warning. A 1000/2000 server run would silently have no zombies unless the clamp is raised first. This overlaps heavily with baseline-4; merge the two into one instrumentation and sweep task.

## net-1 (partly, effort S): Send the crowd message in the same bundle as the reconcile and player states on WebSocket connections (one frame per tick instead of two)

**Files:** `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:348`, `client/Assets/Game/Scripts/Net/FishNet/FishNetPlayerStates.cs:208-209`, `client/Assets/Game/Scripts/Net/FishNet/FishNetPredictedMotor.cs:1685`, `client/Packages/com.firstgeargames.fishnet/Runtime/Managing/Transporting/TransportManager.cs:156,706-728`, `client/Packages/com.firstgeargames.fishnet.bayou/SimpleWebTransport/Common/SendLoop.cs:12-13,73-115`, `client/Assets/Game/Scripts/Net/FishNet/FishNetCountingMultipass.cs:58-65`, `infra/proxy/Caddyfile:48-52`

**Today** (estimated): Every client that has zombies gets 2 transport sends per tick: an Unreliable bundle (owner reconcile, player states) and a Reliable bundle holding only the ZombieBroadcast. Each bundle carries its own 4 B FishNet tick header. Payload cost: 120 B/s, about 1 kbit/s, which outBps can measure. Bayou has batchSend off, so each bundle becomes its own WebSocket frame and TCP write. (Corrected 2026-12-24: this said "and NoDelay on", but NoDelay was off, so the second bundle of a tick could wait in the kernel until the first was acknowledged. It is on since Bayou `4.1.5-zgz.4`, patch (f); the segment count below holds from then on.) After Caddy's TLS each is likely its own TLS record and segment: WebSocket 2-4 B + TLS 1.3 record about 22 B + TCP/IP with timestamps about 52 B = about 76-80 B per extra frame. At 30/s that is about 2.3 kB/s, about 18 kbit/s on the wire per client. This is an estimate: Caddy may sometimes merge the two writes. It also adds about 30 extra client ACKs and 30 extra WebSocket onmessage-to-wasm calls per second on the single-threaded WebGL client.

**Change:** On connections that came in through Bayou, send the ZombieBroadcast on the same channel as the reconcile and player states (Channel.Unreliable), or send player states and the crowd both on Reliable. WebSocket ignores the channel and is reliable and ordered anyway. Keep Channel.Reliable for Tugboat (UDP desktop) connections. Find the transport per client by tracking RemoteConnectionStateArgs.TransportIndex in FishNetCountingMultipass. Cheaper alternative: on the dedicated server set JamesFrowen.SimpleWeb.SendLoopConfig.batchSend = true, plus sleepBeforeSend for reliable merging at the cost of about 1 ms latency. This merges all of a connection's queued bundles into one TCP write but keeps the per-bundle WebSocket and FishNet headers. Check before and after with outMsgPerS per client in the stats line (expected about 60 to about 30 per second) and with tcpdump or ss on the VM for wire bytes.

**Risk:** Low. Inside a tick, the crowd message now comes after the reliable RPCs of that tick instead of before. Nothing in the crowd depends on that order: hit confirms travel inside the crowd message. Desktop UDP must keep Reliable, because the ADR 006 known limit about lost crowd messages applies there. A larger merged bundle can pass Bayou's 1023 B MTU at about 20 seen players plus a big horde. FishNet then simply writes a second buffer, so it is no worse than today.

**Gain after the check:** Payload about 120 B/s per client is right. The wire overhead of about 18 kbit/s is unverified and could be much lower, because Caddy's WebSocket proxy copy loop often reads both back-to-back frames in one read and emits one TLS record. The surer win is about 30 fewer WebSocket onmessage calls per second on the client. The gain is independent of zombie count, so it does not directly enable more zombies.

**Check:** Verified:
- Player states and reconcile are sent on Channel.Unreliable (FishNetPlayerStates.cs:208-209, FishNetPredictedMotor.cs:1685).
- The crowd is sent on Channel.Reliable (FishNetZombies.cs:348).
- Bayou SendLoopConfig.batchSend and sleepBeforeSend are false, and each queued message is written as its own stream.Write (SendLoop.cs:12-13, 73-115).

Caveat: FishNet moves an Unreliable broadcast that exceeds the MTU to Reliable (TransportManager.GetReliableChannelIfOverMTU, l.474). Large crowd messages, such as a 40-zombie enter burst, would land in the reliable bundle again. That is harmless, but it means the merge is not guaranteed.

Measure outMsgPerS and use tcpdump on the client side of Caddy before claiming the kbit/s.

The batchSend alternative is a server-only global switch and needs no client deploy, so it is easier to try first.

## net-2 (confirmed, effort S): Start the shared 5 Hz (Far) keyframe rate at about 20 m instead of 40 m

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:75-76,138`, `client/Assets/Game/Scripts/Zombies/ZombiePath.cs:29-30,46`, `client/Assets/Game/Scripts/Net/NetInterest.cs:22`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:277`, `docs/decisions/006-zombies-limb-loss.md:131`

**Today** (estimated): A zombie goes to the 6-tick rate only when no player is within NetInterest.CrowdGridCellSize = 40 m (ZombieBrain.cs:75). Everything a player sees within 40 m costs 70 B/s per moving zombie and runs Decide 10 times a second. A client's set reaches 40-80 m, so for a lone player roughly the inner half of the set is at the full rate.

**Change:** Add a separate near-rate radius, for example 20 m, as a tunable server constant. Use it for `far` in ZombieBrain.Decide in place of CrowdGridCellSize. The Far flag already exists and ZombieKey.Interval reads it from the flags. The client already handles 6-tick segments, so the rate stays the same for every client and the rewind stays bit-exact. No codec change and no WireVersion bump; a server-only deploy. Tune the radius by eye in WebGL. Turns are cut to 0.2 s chords: walk 22 cm, run 48 cm per segment.

**Risk:** Low to medium. Zombies at 20-40 m react to a new target up to 0.2 s later (0.1 s today) and corner a little more coarsely. Hit agreement is unaffected because the path is still shared. The visual quality of a 5 Hz chord at 20 m should be checked in WebGL. ADR 006 Z6 names 40 m, so update that ADR.

**Gain after the check:** -35 B/s per moving zombie in the 20-40 m band, as stated. The examples overstate it in close fights: interest keeps the nearest 40 first (ZombieInterest UpdateSet sorts by distance), so in a horde most of the set is under 20 m and the band holds fewer than half. Larger gains appear for spread-out sets.

**Check:** `far` comes only from ZombieBrain:75 (NearestDistance > CrowdGridCellSize). The client derives the interval from the Far flag (ZombiePath.cs:46). No other client code uses the 40 m threshold for keys, so it is a server-only change and the rewind stays bit-exact (one path per zombie, ADR 006:131). MaxSpeedCmPerS=400 already fits a 6-tick step. Small visual cost: bodies at 20-25 m can still be full-motion on the client (FullMotionDistance 25), so the 5 Hz chords show slightly there. Update ADR 006 Z6.

## net-3 (partly, effort S, changes the wire): Add a third shared rate tier: 12 ticks (2.5 Hz) for zombies with no player within 40 m

**Files:** `client/Assets/Game/Scripts/Zombies/ZombiePath.cs:8-20,29-33,46`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:75-76,138`, `client/Assets/Game/Scripts/Zombies/ZombieCodec.cs:16,22,64-79`, `client/Assets/Game/Scripts/Zombies/Server/ZombieServer.cs:277`

**Today** (estimated): Zombies far from every player, which is most of a large map population, still keyframe at 5 Hz whenever they move or turn: 35 B/s to each client 40-80 m away, plus a full Decide every 6 ticks. ADR 015:64 measured 300 zombies on the island at tick p50/p99 2.59/4.52 ms and 47.8 kbit/s per client, the highest crowd tick cost in the ADRs.

**Change:** Add a new ZombieKeyFlags bit (0x10 is free; the codec uses 0x0F as Known and 0x80 as WideStep). Map it to a 12-tick interval in ZombieKey.Interval and set it in Decide when no player is within 40 m. Steps of up to 0.4 s fit the existing varint 'wide' path. Runners at 400 cm/s reach about 205 grid steps and cost about 2 B per axis, which is rare. Raise ZombieCodec.WireVersion 2 to 3 (the zombies.wire content check refuses old pages). Server and web page must deploy together.

**Risk:** Medium-low. A player closing from beyond 40 m waits up to 0.4 s for that zombie to switch to a faster rate. Wandering paths cut corners more, though only clients 40+ m away see it. Shots stay exact. New tests: the existing client-versus-server pose test must also cover a 12-tick segment and the change between tiers.

**Gain after the check:** As written, the new tier duplicates the existing one. The only real change is FarTicks 6 -> 12 for zombies beyond 40 m: about -17.5 B/s per moving far zombie a client sees, and half the Decide calls for moving far zombies only. Idle far zombies still decide every 3 ticks. The '40/40/40 across three tiers, a 120-zombie set' example is impossible, because MaxPerClient = 40 total.

**Check:** The existing Far tier is already exactly 'no player within 40 m'. ZombieBrain.cs:75 uses NetInterest.CrowdGridCellSize = 40 (NetInterest.cs:22), and ZombieKeyFlags.Far = 8 maps to FarTicks = 6 (ZombiePath.cs:18, 30, 46). A 'third tier at 12 ticks for no player within 40 m' is therefore just a change to FarTicks, or needs another threshold. A threshold of 80 m or more mostly hits zombies outside every interest footprint, which costs no bandwidth at all.

Interest picks the nearest 40, so in towns most members are within 40 m and the bandwidth gain is small.

Wire change and WireVersion bump: correct, because the reader masks Known = 0x0F (ZombieCodec.cs:66).

The server CPU half overlaps with server-1 (dormancy). Pose test coverage for 12-tick segments is required.

## net-4 (partly, effort M, changes the wire): Compact move encoding: sorted index gaps, no y when flat, varint tick delta, Enter.From as a step

**Files:** `client/Assets/Game/Scripts/Zombies/ZombieCodec.cs:16,18,27,41-54,58-80,154-176,218-225`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:97-112,211-215`, `client/Assets/Game/Scripts/Zombies/ZombieMessages.cs:62-77`

**Today** (estimated): A move is 7 B: index 2 B, flags 1 B, yaw 1 B, step x/y/z 1 B each. Every message starts with a 4 B absolute tick. A moving Enter writes the From keyframe in absolute varints, about 10 B, next to To, so about 31 B. At 120 visible near-moving zombies, moves alone are 8.4 kB/s (67 kbit/s).

**Change:** (a) Keep client.Members sorted by index (insert in order, at most 120 entries) so moves, leaves and events come in ascending order. Write each index as the varint gap from the previous one: usually 1 B, since about 13 moves per tick spread over a capacity of 2N+32 give mean gaps of 20-50. (b) Use free flag bit 0x20 for 'step.y == 0' and leave the y byte out. (c) Write the tick as a varint delta from the last message: the channel is reliable and ordered; the first message carries the full tick. (d) Write Enter.From as a step from To (5 B instead of about 10 B). Raise WireVersion and extend the codec fuzz and round-trip tests.

**Risk:** Medium. A wire change, so it needs a joint deploy. The reader must still refuse a gap that runs past capacity and a count that does not add up (the current guard checks remaining/MoveBytes, so the minimum entry size becomes 4 B). Sorting Members changes the order of moves but not the result, because moves are independent per index.

**Gain after the check:** At the live cap of 40 (about 27 moving at 10 Hz), the reliable savings are the index gap (about 1 B per move, about 270 B/s) and the tick delta (90 B/s; ADR 006 confirms one message per tick). That is about 0.35-0.5 kB/s, 3-4 kbit/s, about 12-18% of crowd bytes. Part (b) will rarely apply on Alder Vale terrain: the grid is 1/128 m (PoseQuantization), so any slope over about 3% gives a non-zero y over a 22 cm step. The 120-zombie figures assume a cap raise.

**Check:** ZombieCodec matches the description: WireVersion 2, MoveBytes 7, U32 tick, U16 index, From written as a full key in Enter. Members is an unsorted List (Leave uses RemoveAt and appends), so sorting is new work but cheap at ≤120. It is a wire change, so the server and web page must deploy together, and the codec reader guards need rework. Do it in the same WireVersion bump as any other wire change, after net-2.

## net-5 (partly, effort S): Stop sending an empty crowd message every tick once the view clock is fed by something else

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:136`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:333-349,421-423`, `client/Assets/Game/Scripts/Net/FishNet/FishNetRemoteView.cs:19`, `docs/decisions/006-zombies-limb-loss.md:132`

**Today** (estimated): Compose returns true whenever the client has any member. A set of standing or dead zombies therefore costs 30 messages x about 18 B = 540 B/s (4.3 kbit/s) of payload per client, plus a whole extra frame per tick (about 18 kbit/s on the wire) until finding 1 lands. The message exists only to tick RemoteViewClock for a lone player who gets no player states (ADR 006:132).

**Change:** Server: skip a message with IsEmpty when the connection already got a PlayerStatesBroadcast this tick. Or, more generally, also feed FishNetRemoteView.OnStateReceived from the owner's reconcile tick on the client, then skip every empty crowd message. Over WebSocket, absent already means unchanged. Keep sending every tick on Tugboat if the UDP hold-the-view fix (ADR 006 known limits) is not done.

**Risk:** Low to medium. The view clock behaviour for a lone player needs a test. The client-side clock change must deploy with the server but needs no WireVersion bump. Interacts with ADR 006's 'one message every tick' rationale, so update the ADR.

**Gain after the check:** About -540 B/s payload per client only when the whole set stands still or lies dead. The finding itself says the gain is near zero for moving crowds. It does not help carry more zombies.

**Check:** Verified: Compose returns true whenever the client has any member (ZombieInterest.cs:136), and the client feeds RemoteViewClock from every crowd message (FishNetZombies.cs:421-422), as ADR 006:132 requires.

Risk understated: player-state broadcasts are not guaranteed every tick for every connection (FishNetPlayerStates chunks only what is queued for that connection). Skipping an empty crowd message 'when a PlayerStatesBroadcast went out this tick' therefore needs a per-connection, per-tick flag, and a lone or idle player must still get a clock source.

The Tugboat (UDP) path must keep sending every tick until the hold-the-view fix (ADR 006 known limits).

The 18 B per empty message and the 18 kbit/s frame figure are estimates (see net-1).

## net-6 (confirmed, effort S): Make MaxPerClient and MaxEntersPerUpdate launch options and raise them only behind findings 1-4

**Files:** `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:15-21,188,201-213`, `client/Assets/Game/Scripts/Zombies/ZombieLaunchOptions.cs`, `client/Packages/com.firstgeargames.fishnet.bayou/Bayou.cs:42`

**Today** (estimated): The cap of 40 and the 8 enters per 3 ticks are compile-time constants, so a 40/60/80 comparison on the VM needs a rebuild for each value. HORDE_LOD.md:39 and CINDER_LOD.md:55 ask for that multiplayer comparison before any raise. At today's encoding, all moving at the near rate: 80 = 49 kbit/s and 120 = 71.5 kbit/s, both above the 32 kbit/s crowd budget. With 8 enters per update, filling a 120 set from empty takes 45 ticks (1.5 s).

**Change:** Add server launch options (for example -zombiesPerClient, -zombieEntersPerUpdate) next to -zombies in ZombieLaunchOptions. Size the client's arrays to the cap. Scale enters with the cap: about cap/5 per update keeps fill time near 0.5 s while staying under the 1023 B Bayou MTU (a burst of 24 enters x about 26 B is about 620 B). Then run the 40/60/80 comparison on the VM with outBps and outMsgPerS per client. Suggested order: land 1 and 2 (server-only), then 3 and 4 with a single WireVersion bump, then raise the cap.

**Risk:** Low for the option itself. A bigger cap also raises client skinning and draw cost: ADR 006 round 3 measured about 0.2 ms per fully animated body on WebGL. It also raises server Compose cost and the number of targets that can be hit, which is outside this area.

**Gain after the check:** No bytes saved by itself. It enables measured A/B tests of the cap without rebuilds.

**Check:** MaxPerClient=40 and MaxEntersPerUpdate=8 are consts (ZombieInterest:15-21), used at 188 and 201-213. No client array is sized to the cap; only ZombieCrowdTests:214,271 reference it. One correction: Bayou's _mtu=1023 (Bayou.cs:42) is for the unreliable channel, and zombie broadcasts go on Channel.Reliable (FishNetZombies ~347), so 1023 B is not a hard limit for enter bursts. Keeping bursts small is still sensible. A raised cap also widens CanHit/Had targets and client skinning cost, as noted.

## webgl-1 (partly, effort S): Release WebGL builds are compiled with Code Optimization = 'Shorter Build Time'

**Files:** `client/Assets/Game/Scripts/DevTools/Editor/BuildTools.cs:177`, `client/Assets/Game/Scripts/DevTools/Editor/BuildTools.cs:119`, `client/ProjectSettings/ProjectSettings.asset:843`, `client/ProjectSettings/ProjectSettings.asset:844`, `<main checkout>/MAP_PERFORMANCE.md:74`

**Today** (measured): Both `Library/EditorUserBuildSettings.asset` files (main checkout and worktree) store `WebGL CodeOptimization BuildTimes`. `ConfigureWebGL` sets only compression, fallback and wasm2023, so every shipped wasm uses the build-time profile. MAP_PERFORMANCE.md:74 confirms the release kept 'the existing Build Times setting'. All wasm code runs at that optimisation level: IL2CPP C#, Mecanim, culling and CPU skinning, the main-thread work that grows with each extra zombie. The setting lives in Library, so it is also not reproducible between machines.

**Change:** In `BuildTools.ConfigureWebGL`, release builds only, set `UnityEditor.WebGL.UserBuildSettings.codeOptimization = WasmCodeOptimization.RuntimeSpeed`, restore it after the build as wasm2023 already is, and log it. Development builds keep `BuildTimes`. Try `RuntimeSpeedLTO` later: an LTO trial was stopped after more than 34 minutes of linking with the PC almost out of memory (MAP_PERFORMANCE.md:74). Keep IL2CPP code generation at the default `OptimizeSpeed`. Do not bring back the OptimizeSize release switch from ChatGPT's old BuildTools (ChatGPT.md:103): it saves 1.4 MB of wasm and costs runtime speed. Measure the heaviest view before and after with the same 150-zombie headless Chrome run as ADR 008.

**Risk:** Longer release builds, with a few extra minutes of linking. Behaviour should not change. Re-check the generated `getWasmTableEntry` Bayou callbacks still connect, as in spike M7.

**Gain after the check:** The setting is confirmed. The gain is likely smaller than 10-30% of all wasm main-thread time. Unity's engine code (CPU skinning, Mecanim, culling) is linked from prebuilt, already optimized libraries. The Build Times vs Runtime Speed choice mainly affects IL2CPP-generated game and FishNet code and the final wasm-opt pass. Estimate: about 0.2-0.8 ms per frame on the reference PC, to be measured.

**Check:** Verified:
- 'BuildTimes' sits next to the WebGL CodeOptimization key in both Library/EditorUserBuildSettings.asset files (worktree and main checkout).
- ConfigureWebGL (BuildTools.cs:177-187) sets only compression, the fallback and wasm2023.
- MAP_PERFORMANCE.md:74 says the release keeps the Build Times setting.
- ProjectSettings il2cppCodeGeneration is {} (the default).

The change itself (set RuntimeSpeed for release, restore it afterwards, log it) is S effort and low risk, and makes builds reproducible. Measure with the same 150-zombie run before and after.

The claim that the engine libraries are precompiled is my understanding of Unity's WebGL toolchain and is not verified here.

## webgl-2 (partly, effort S): Turn on 'Target WebAssembly 2023' for releases (SIMD and native wasm exceptions)

**Files:** `client/ProjectSettings/ProjectSettings.asset:833`, `client/ProjectSettings/ProjectSettings.asset:808`, `client/ProjectSettings/ProjectSettings.asset:830`, `client/ProjectSettings/ProjectSettings.asset:831`, `client/Assets/Game/Scripts/DevTools/Editor/BuildTools.cs:121`, `client/Assets/Game/Scripts/DevTools/Editor/BuildTools.cs:181`, `docs/decisions/001-netcode-library.md:249`, `docs/decisions/001-netcode-library.md:487`

**Today** (estimated): `webWasm2023: 0`, with `webGLExceptionSupport: 1` (explicitly thrown exceptions only). Without wasm2023, Emscripten implements exceptions by routing calls that may throw through JavaScript `invoke_*` trampolines. Engine code is also built without wasm SIMD, which matters for skinning, culling, animation and matrix math. Spike M7 already showed a `-wasm2023` build connects and plays through Bayou (the `makeDynCall` patch works) and is 0.2 MB smaller (ADR 001:487). Turning it on was left as 'a separate decision (browser support)' (ADR 001:249).

**Change:** Make wasm2023 the release default: `webWasm2023: 1`, or set it in `ConfigureWebGL`. Keep the `-wasm2023` switch as an opt-out, or a second deployable folder, for older browsers. A/B the same 150-zombie headless Chrome run with both builds; `BuildTools` already produces both (`Builds/WebGL` and `Builds/WebGL-wasm2023`). The loader page should show a clear 'browser too old' message.

**Risk:** Browsers older than about Chrome/Edge 91-95, Firefox 89-100 or Safari 16.4 will not load the game. Unity's switch also forces WebAssembly.Table and BigInt on (ADR 001:487).

**Gain after the check:** Unmeasured. The 5-20% main-thread figure is a guess; the measured part is only -0.2 MB download (ADR 001:487 M7). The A/B can be done cheaply with the existing -wasm2023 BuildTools path.

**Check:** ProjectSettings: webWasm2023: 0 (line 833), webGLExceptionSupport: 1 (808), Table and BigInt 0. BuildTools:121-137 already builds Builds/WebGL-wasm2023. ADR 001:249 leaves the switch as a browser-support decision. The mechanics are right (native exceptions, SIMD, BigInt and Table forced on). It drops older Safari (<16.4) and other older browsers. Make it a measured decision, not an assumed gain.

## webgl-3 (refuted): The heap starts at 32 MB and grows about 18 times to the measured 735 MB

Settings are as stated: ProjectSettings.asset:823-828 (initial 32, geometric 0.2, cap 96, max 2048), and ADR 008:36 records 735 MB.

The gain does not hold:
- Nearly all growth happens while the map, its 16k colliders and its meshes load at startup, where a hitch does not matter.
- Once the heap is near 735 MB, further growth comes in 96 MB steps and is rare.
- In 64-bit Chromium and Firefox a wasm32 memory reserves its full virtual range, so memory.grow is in place, with no copy. Unity only refreshes its JS views.
- Growth does not fragment Unity's allocator.
- No mid-match growth hitch has been measured anywhere.

The 735 MB figure is a heap size, not a measured steady-state need.

The bakeCollisionMeshes idea is a separate load-time and download trade-off, unrelated to zombies.

## webgl-4 (partly, effort S): The live WebGL render settings sit in paid art, and the 64 m shadow distance makes off-screen zombies skin and draw

**Files:** `client/Assets/Game/Scripts/DevTools/Editor/LocalMapGenerator.cs:37`, `client/Assets/Game/Scripts/DevTools/Editor/LocalMapGenerator.cs:128`, `client/Assets/Game/Scripts/Player/ScenePipelineOverride.cs:15`, `client/Assets/Settings/Mobile_RPAsset.asset:46`, `client/Assets/Settings/Mobile_RPAsset.asset:57`, `client/Assets/Settings/PC_RPAsset.asset:22`, `client/Assets/Settings/PC_RPAsset.asset:58`, `client/Assets/Settings/PC_Renderer.asset:56`, `client/Assets/Settings/PC_Renderer.asset:71`, `client/ProjectSettings/QualitySettings.asset:130`, `client/CLAUDE.md:224`

**Today** (measured): Live WebGL renders with the git-ignored 'Alder survey.asset' (ThirdParty). It equals the committed `Mobile_RPAsset` except for a 2048 shadowmap and `m_ShadowDistance: 64`. With one cascade at 64 m, every zombie within about 64 m whose shadow can fall into view is CPU-skinned and drawn into the shadow map, even when it is behind the camera or a building. That is 2 draws per zombie submesh. GreyBox, and the Horde and Cinder benchmarks ('PC quality'), use `PC_RPAsset` and `PC_Renderer`: Forward+, full-resolution SSAO with a depth+normals prepass, 4 cascades with soft shadows High, depth and opaque copies. That can reach about 6 draws per zombie, so the benchmark tables (150 bodies 13.3 ms) do not match the live settings. CLAUDE.md:224 still says WebGL uses `PC_RPAsset` and that the Mobile asset breaks lit geometry, but the live map runs a Mobile clone with main-light shadows. The quality-level `shadowDistance: 40` is ignored by URP.

**Change:** Commit `client/Assets/Settings/WebGL_RPAsset.asset`, a copy of Mobile_RPAsset that uses only committed references (`Mobile_Renderer`, `SampleSceneProfile`), with 1 cascade, no soft shadows and HDR kept for the bloom. Set shadow distance to about 35-40 m and keep the 2048 map, which then gives sharper shadows. Point `LocalMapGenerator.LightPipeline` at it. Also add a `ScenePipelineOverride` to GreyBox (WebGL-only, as today) so local and benchmark runs match live. Update CLAUDE.md:224 and roadmap:187. Optionally let a slow-PC switch next to `?post=off` drop shadows from zombies entirely.

**Risk:** Shadows visibly start nearer, 40 m against fog that closes at 392 m. Check the browser console for the `GL_INVALID_OPERATION` sampler error the first time GreyBox uses it. Shader variants: the asset must also be referenced from WebGL builds, as today through the scene, so its variants are kept.

**Gain after the check:** Zero for zombies. ModularZombieView turns zombie shadow casting off beyond 20 m (ShadowDistance=20, lines 12-14, 149-162), so no zombie in the 40-64 m ring is in the shadow pass or skinned for it. The real gain is fewer static props and buildings in the single-cascade shadow pass (map-only, unmeasured), plus representative benchmarks.

**Check:** Verified: 'Alder survey.asset' equals Mobile_RPAsset except shadowmap 2048 vs 1024 and m_ShadowDistance 64 vs 50 (1 cascade, no soft shadows). LocalMapGenerator:38/128-134 attaches it through ScenePipelineOverride, which is WebGL-only. CLAUDE.md:224 ('WebGL uses PC_RPAsset') is stale for the live map. The Horde and Cinder benches ran at 'PC quality' (4 cascades, soft, SSAO), so their absolute ms are pessimistic versus live. Committing a WebGL_RPAsset made only of committed references is a good doc and consistency fix, but it is not a zombie-count lever.

## webgl-5 (partly, effort S): Quality level PC gives WebGL 4-bone CPU skinning and doubled LOD distances

**Files:** `client/ProjectSettings/QualitySettings.asset:75`, `client/ProjectSettings/QualitySettings.asset:90`, `client/ProjectSettings/QualitySettings.asset:130`, `client/ProjectSettings/ProjectSettings.asset:102`, `client/ProjectSettings/ProjectSettings.asset:103`, `client/Assets/Game/Scripts/Player/ScenePipelineOverride.cs:17`

**Today** (estimated): WebGL uses quality level PC (`WebGL: 1`), which has `skinWeights: 4` and `lodBias: 2`. WebGL2 has no compute shaders, so `gpuSkinning: 1` and `meshDeformation: 2` (GPU batched) fall back to CPU skinning on the single wasm thread. Its cost grows with vertices × bone influences, and it is also paid by `BakeMesh` for the horde LOD baked poses. lodBias 2 keeps the 3,268 map LODGroups at higher detail twice as far. MAP_PERFORMANCE views reach 872k triangles and 295 calls without any zombies. The horde bench shows skinned bodies are the main cost: 1.38 ms at 10 bodies, 13.34 ms at 150 (HORDE_LOD.md:49-53).

**Change:** WebGL only, at runtime in the component that already swaps the pipeline (`ScenePipelineOverride`, `#if UNITY_WEBGL`): set `QualitySettings.skinWeights = SkinWeights.TwoBones` and `QualitySettings.lodBias` to about 1.25-1.5, and restore both in OnDisable. Windows keeps 4 bones and lodBias 2. Before deciding, check the zombie and player meshes in the browser for joint creasing at 2 bones.

**Risk:** Visible creasing at elbows and shoulders on 4-weight rigs. LOD pop-in nearer the camera. Neither affects the server or the network.

**Gain after the check:** About 0 for zombie skinning, because zombies already skin with 2 bones near and 1 bone far. What remains is the lodBias 2 -> 1.25-1.5 map saving (a guess, about 10-25% of map triangles and draw calls in towns) and slightly cheaper player skinning.

**Check:** The core zombie claim is refuted. ModularZombieView.SetFar (ModularZombieView.cs:202-215) already sets every zombie SkinnedMeshRenderer to quality Bone2 when near and Bone1 when far, overriding the global skinWeights 4. Lowering QualitySettings.skinWeights to TwoBones therefore changes nothing for zombies.

Verified: QualitySettings PC has skinWeights 4 and lodBias 2, WebGL uses quality level 1, ProjectSettings gpuSkinning is 1 and meshDeformation 2, and ScenePipelineOverride is WebGL-only.

The lodBias part stands on its own as a map-render saving that frees frame budget. It needs a visual check for pop-in and has nothing to do with skinning.

## webgl-6 (confirmed, effort S): FrameStatsOverlay cannot show how much frame budget is left

**Files:** `client/Assets/Game/Scripts/DevTools/FrameStatsOverlay.cs:46`, `client/Assets/Game/Scripts/DevTools/FrameStatsOverlay.cs:60`, `client/Assets/Game/Scripts/DevTools/FrameStatsOverlay.cs:136`, `docs/roadmap.md:313`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:15`

**Today** (measured): The overlay shows only a smoothed `1/Time.unscaledDeltaTime`. In the browser, requestAnimationFrame caps frames at the display rate, so a frame with 3 ms of work and one with 15 ms both read '60 fps'. There are no counters for draw calls, set-pass calls, triangles, visible skinned meshes, zombies in view, GC allocations or heap size. Every number used today (ADR 008 '95% < 6 ms main-thread') came from external headless-Chrome tracing on the owner's RTX 3090. Raising `ZombieInterest.MaxPerClient` from 40 is blocked on 'measure first' (HORDE_LOD.md:39, CINDER_LOD.md:55). The frame-time recorder is still a ticket (roadmap:313).

**Change:** In the existing Development-build overlay:
- Main-thread busy ms: the time from the first Update (`DefaultExecutionOrder(-32000)`) to `WaitForEndOfFrame`.
- `ProfilerRecorder` counters: 'Draw Calls Count', 'SetPass Calls Count', 'Triangles Count', 'Visible Skinned Meshes Count', 'GC Allocated In Frame', 'Total Reserved Memory'.
- The number of client zombies shown.
- The wasm heap size through a tiny jslib (`HEAPU8.length`).
- The ticketed 60-second capture: median, p95 and max for busy ms, logged to the console.

**Risk:** None for release: the overlay is Development builds only. ProfilerRecorder adds a small cost in dev builds.

**Gain after the check:** No ms saved. It is the prerequisite for tuning the cap and LOD on real hardware.

**Check:** FrameStatsOverlay:58 uses only Time.unscaledDeltaTime, and :136 prints fps/ms. There are no ProfilerRecorder counters. Roadmap:313 still lists the frame-time recorder as an open ticket. Under requestAnimationFrame, fps hides spare budget, as stated. Development-only, no release risk.

## webgl-7 (partly, effort S): The client runs PhysX it does not use: 30 simulations per second plus one per replayed tick

**Files:** `client/Assets/Game/Scripts/Net/FishNet/Editor/NetSceneSetup.cs:446`, `client/Assets/Game/Scenes/GreyBox.unity:4326`, `client/Assets/AssetRegistry/Local/Maps/aldervale.unity:1249459`, `client/Packages/com.firstgeargames.fishnet/Runtime/Managing/Prediction/PredictionManager.cs:674`, `client/Packages/com.firstgeargames.fishnet/Runtime/Managing/Prediction/PredictionManager.cs:709`, `client/Packages/com.firstgeargames.fishnet/Runtime/Managing/Timing/TimeManager.cs:810`, `client/Assets/Game/Scripts/Player/CharacterVisual.cs:78`, `client/ProjectSettings/DynamicsManager.asset:22`, `client/ProjectSettings/DynamicsManager.asset:40`

**Today** (guess): FishNet `PhysicsMode.TimeManager` is baked into both scenes. Clients therefore call `Physics.Simulate` once per tick (30 per second). Each reconcile also runs `Physics.SyncTransforms()` and then one `Physics.Simulate` per replayed tick, about RTT/33 ms each (3-4 at 100 ms, so roughly 120-150 per second at 30 Hz). All of this runs over 16k+ static colliders with a sweep-and-prune broadphase. The client has no Rigidbody (`CharacterVisual` strips them) and no OnTrigger or OnCollision handlers. The motor and FX only use queries (Raycast and Check*), which need synced transforms, not a simulation step. FishNet already has the profiler marker 'TimeManager.Physics.Simulate(float)' for this.

**Change:** First profile one Development WebGL build and check the 'TimeManager.Physics.Simulate(float)' and 'PhysicsSyncTransforms' markers under a reconcile-heavy run (20 bots). If they matter, have clients only call `TimeManager.SetPhysicsMode(PhysicsMode.Disabled)` after the client starts (the server keeps TimeManager mode). Call `Physics.SyncTransforms()` once in the motor's replicate step before its queries, since autoSyncTransforms is off. Optionally try the Automatic Box Pruning broadphase on both builds.

**Risk:** Prediction replays could query colliders at stale positions and cause small mismatches. Rerun the MapWalk and prediction-correction checks. Do not change the server's mode in the same step.

**Gain after the check:** Likely at the low end of the guess, under about 0.1-0.2 ms. With no client Rigidbodies and only static colliders, PhysX simulate does little more than empty broadphase bookkeeping, and SyncTransforms only touches changed transforms. Unrelated to zombie count.

**Check:** Verified:
- PhysicsMode.TimeManager is set in NetSceneSetup.cs:446.
- DynamicsManager has m_AutoSimulation 1 and m_AutoSyncTransforms 0.
- CharacterVisual.cs:78 destroys Rigidbodies, and no OnTrigger or OnCollision handlers exist in game scripts.

The finding correctly says to profile first. The real risk is the replay/query ordering in prediction: queries against moved remote-player or own colliders need SyncTransforms. Keep the server unchanged. A low priority for the zombie goal.

## webgl-8 (partly, effort M): Occlusion culling is ticked on the roadmap but the map has none baked

**Files:** `docs/roadmap.md:283`, `client/Assets/AssetRegistry/Local/Maps/aldervale.unity:12`, `client/Assets/AssetRegistry/Local/Maps/aldervale.unity:474396`, `client/Assets/Game/Scripts/DevTools/Editor/LocalMapGenerator.cs:126`

**Today** (measured): Roadmap:283 marks 'occlusion culling' as done. However, `aldervale.unity` has `m_OcclusionCullingData: {fileID: 0}`, and so does the source `AlderValeIsland.unity`. The camera has `m_OcclusionCulling: 1`, which does nothing without data. In towns, every renderer in the frustum and draw range is drawn, including the zombies streamed inside or behind buildings (up to 40) and the 11,870 map renderers. Measured without zombies: High Street 295 calls, Pacific 274, Concourse 238 calls and 872k triangles (MAP_PERFORMANCE.md).

**Change:** Bake occlusion with `StaticOcclusionCulling.Compute` on the owner's PC as a last step of `LocalMapGenerator.Generate`, with smallestOccluder about 3-5 m tuned to the buildings. Check the bake does not grow the download too much. Make sure zombie and player SkinnedMeshRenderers keep 'Dynamic Occlusion' on. Measure draw calls and busy ms in High Street and Pacific with the new overlay counters. Fix the roadmap tick if it is not worth it.

**Risk:** Umbra culling costs main-thread time on single-threaded WebGL (guessed 0.2-0.5 ms). The occlusion data adds to the 87 MB download, against the 100 MB target. Bake time grows. The bake must be redone every time the map is regenerated. A bad smallestOccluder or smallestHole value makes objects pop.

**Gain after the check:** Smaller than guessed for the map: MAP_PERFORMANCE.md:26 measured town peaks at 295 calls median (High Street), under the 350-call budget, and 60 fps at 16.7 ms p95. One benefit the finding missed: frozen zombies behind walls would report isVisible=false and skip rebakes (BakedInView). The runtime Umbra cost and data size on WebGL are unmeasured and could cancel the gain.

**Check:** Confirmed: m_OcclusionCullingData {fileID: 0} in aldervale.unity, both in the worktree copy and in the main checkout, and ADR 008 never mentions occlusion. So the roadmap:283 tick is not backed by a bake. The map is local and paid, so the bake data cannot be committed and must be regenerated with the map. Worth a measured trial, not a certain win.

## baseline-1 (confirmed, effort S): Respawn is one zombie every 2 s for the whole server, so the population collapses as soon as players fight

**Files:** `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:323-330`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:248-286`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:37`, `client/Assets/Game/Scripts/Zombies/ZombieLaunchOptions.cs:28-30`, `docs/roadmap.md:263`

**Today** (measured): Measured in scratchpad run1/server.log (2026-12-18, 30 zombies, 6 bots shooting). The server spawned exactly 0.5 zombies/s (30 -> 178 in 300 s) while bots killed 157. Alive fell from 30 to 6-16 and stayed there. Each SpawnOne also needs a point at least 45 m from every player (12 tries), which fails more often in crowded towns. With 20 players the kill rate would be about 1.5-2/s, so raising -zombies to 150 or 500 mainly raises the idle crowd far from players, not the zombies people meet. There is no target-vs-alive stat and no per-zone population.

**Change:** Make the refill follow the deficit, e.g. spawn up to min(deficit, K) per second with K about 5-10, spread one per tick. Better: a per-zone target (MapInfo zones/tier: density and max alive) refilled where players are not looking, which is the first slice of the Spawn Editor in roadmap:263. Add 'target' and 'spawnFailed' to the zombies stats block so a run shows whether N holds.

**Risk:** Spawn bursts near players (keep the 45 m rule and the safe-zone check). Spawns per tick must stay bounded so the tick p99 does not jump. Zone targets must be data (rule 5), not constants.

**Gain after the check:** As claimed for combat-heavy sessions: the configured count actually stays alive. The run1 numbers (30 -> 6-16 alive) are from a scratchpad log that I did not verify.

**Check:** Code verified:
- At most one SpawnOne per RespawnS interval, and only if Alive < Count (FishNetZombies.cs:323-330).
- The default -zombieRespawn is 2 s (ZombieLaunchOptions.cs:29), so the refill rate is 0.5 zombies/s.
- SpawnOne tries 12 points, each at least 45 m from every alive player on a map (FishNetZombies.cs:37, 248-290).
- Roadmap:260 and 263 list spawn zones and the Spawn Editor as open.
- infra passes GAMESERVER_ZOMBIES only and no respawn flag, so live servers use the 2 s default.

This is the cheapest way to have more zombies actually present. Keep the per-tick spawn bound and make zone targets data (rule 5).

## baseline-2 (confirmed, effort S): Server stats cannot show crowd traffic, crowd size or the 40-cap per client: the numbers needed to raise MaxPerClient

**Files:** `client/Assets/Game/Scripts/Net/FishNet/FishNetServerStats.cs:345-372`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:378-393`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:15`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:133-135`, `client/Assets/Game/Scripts/Zombies/Server/ZombieInterest.cs:188`, `client/Assets/Game/Scripts/Zombies/ZombieMessages.cs:131-150`

**Today** (measured): Each per-client entry has only 'sees' (NetworkObjects, so players and dummies, not zombies) and the total outBps. The zombies block holds global counters (moves, enters, events), not per client. The ZombieInterest clamp at line 188 drops candidates beyond 40 without counting them. As a result ADR 006 could only infer crowd traffic by subtracting runs (+19.1 / +24.4 kbit/s). In the scratchpad logs, crowd bytes cannot be separated from player bytes (e.g. 4.2-4.9 kB/s per client in run1). HORDE_LOD.md step 5 makes 'bytes per client' a precondition for raising population. From the codec alone, a moving zombie costs about 0.56 kbit/s: 40 moving is about 22 kbit/s plus 3-5 overhead, and 80 would be about 45-50 kbit/s, over the 32 kbit/s crowd budget.

**Change:** In ZombieInterest.Compose, count per client: members, candidates beyond the cap ('capped'), enters/moves/events, and the composed message bytes (the ZombieCodec write length). Report them per client in the stats line (a 'zombies' object inside perClient), plus a p50/p99 of crowd bytes per client per second. Stats only, no wire change.

**Risk:** Very low. It is a server-only diagnostic; keep it allocation-free per tick, since 'none per tick' is ADR 006's allocation budget.

**Gain after the check:** No direct saving. It replaces the subtraction-based kbit/s per zombie (ADR 006: +24.4 kbit/s at 150 zombies) with a direct per-client number, and shows how often the 40 cap actually binds.

**Check:** FishNetServerStats:345-372 per client has only pos, sees (NetworkObjects), inputQueue and net totals. FishNetZombies.AppendJson has only global enters, moves and events. UpdateSet clamps at :188 without counting. Keep the counters allocation-free. This pairs naturally with net-6.

## baseline-3 (confirmed, effort M): No repeatable in-game browser frame benchmark and no zombie counters on the client; all frame data is one RTX 3090 PC

**Files:** `client/Assets/Game/Scripts/DevTools/FrameStatsOverlay.cs:11-75`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:38`, `client/Assets/Game/Scripts/Zombies/ZombieViews.cs:259`, `docs/roadmap.md:220`, `docs/decisions/015-limbs-helmets-armor.md:67-77`, `docs/decisions/006-zombies-limb-loss.md:293-305`, `client/CLAUDE.md:218-224`

**Today** (measured): FrameStatsOverlay shows only a smoothed fps/ms in Development builds. It has no recorder (the W24 recorder ticket is still open, roadmap:220) and no zombie counts: drawn, skinned, baked, culled, corpses, cut. All browser numbers came from ad-hoc headless-Chrome scripts that are not committed (the scratchpad fps/ folder is empty). ChatGPT's HordeBench is a separate standalone ZIP without AI, network or map. ADR 015 runs differed by up to 2x, its 150-zombie p95 reached 8.8-20.7 ms, and the 4 ms ADR 006 budget is 'not shown to be met'. CPU skinning is about 0.2 ms per body per frame and baked bodies about 0.06-0.09 ms each (HORDE Results.csv: 100 mixed = 7.3 ms, with LOD 5.9). Both were measured only on a Ryzen 9 7950X with an RTX 3090. Nobody has measured an integrated-GPU laptop, which is where the zombie count will actually be decided.

**Change:** (1) A Development-build '[Frame]' log line every 10 s with p50/p95/p99 frame ms plus ZombieViews counts (drawn, full-motion, baked, corpses, cut) and draw calls or triangles where available. (2) A URL switch (e.g. ?bench=town) that pins the camera at a fixed spot and seed for 60 s. (3) Commit the headless-Chrome runner under tools/, with a CDP CPU-throttle option (4x and 6x) as a stand-in low-end profile, plus one real laptop run as the reference.

**Risk:** Low (dev builds only, never in release). Throttled Chrome only approximates a weak GPU, so keep one real low-end device as the ground truth.

**Gain after the check:** As claimed: no direct ms gain. It is the measurement gate for every client finding.

**Check:** Verified:
- FrameStatsOverlay (Development and editor only) has no recorder and no zombie counters. Small correction: it also shows network stats (rx/tx, rtt, msg/s; l.110-111), not only fps and ms.
- The roadmap (Phase 3 status) lists the W24 FrameStatsOverlay recorder as still open.
- ADR 015:67-77 shows run-to-run spreads of up to 2x and says the ADR 006 4 ms target 'is not shown to be met'.
- ADR 006:303 says nobody has measured a slower laptop.
- All bench data is one RTX 3090 PC (HORDE_LOD.md:45, CINDER_LOD.md:38).

## baseline-4 (partly, effort S): No load test above 300 zombies, none on the VM with many bots, and the crowd step logs only mean/max with no breakdown

**Files:** `client/Assets/Game/Scripts/Zombies/ZombieLaunchOptions.cs:15`, `client/Assets/Game/Scripts/Net/FishNet.Zombies/FishNetZombies.cs:292-356`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:30-34`, `client/Assets/Game/Scripts/Zombies/Server/ZombieBrain.cs:321-327`, `infra/docker-compose.yml:168-172`, `infra/.env.example:79-90`, `docs/roadmap.md:261`

**Today** (estimated): The largest run so far is 300 zombies with 8 bots in WSL: p99 4.52 ms (ADR 015). With zombies at 20 players there is only 150 in WSL: p99 2.9 ms (ADR 008). The only VM data with zombies is 60 zombies plus 150 dummies with 1 player (scratchpad vmstat.txt: crowd step 0.13-0.18 ms). From the scratchpad logs the crowd step costs about 2.5-3.3 us per zombie per tick (150 idle on the island: 0.44-0.52 ms with 0 clients). The 500 cap is therefore an untested extrapolation (about 1.5 ms mean). The stats give only a mean/max of the whole step: no p99, no split into brain, paths, interest/compose and broadcast. There is no counter for path searches refused by the 6-per-tick budget: about 72 chasers can repath every 12 ticks before searches queue. Rewind is logged as mean/max (57 us at 150) against a p99 budget of 150 us. Rewind work grows with the crowd, so at 500 it would likely pass 150 us (estimated). VM runs still use 150 NetworkTransform dummies (about 244 B/s each), which hide crowd costs.

**Change:** Add a p99 (reuse the tick histogram), per-phase timings, 'pathsDenied' and a rewind p99 to the zombies stats. Then run a sweep on the VM with the bots profile: 20 bots, no dummies, 150 / 300 / 500 zombies over the island, 0 and 120 ms, 5 minutes each. Record crowd step p99, whole tick p99, rewind p99, kbit/s per client (finding 2) and the VM CPU %. Write the results into ADR 006 and set the Phase 6 target from them.

**Risk:** The VM holds live player data (back up before restarting with a new build). Use a separate game server or a quiet window so live players are not disturbed. Bots cost about 100+ MB RAM each.

**Gain after the check:** No direct saving. It is mostly the same work as server-6; merge them. Note that it cannot go above 500 without raising ZombieLaunchOptions.MaxZombies.

**Check:** Verified: MaxZombies=500 (ZombieLaunchOptions:15), PathsPerTick=6 (ZombieBrain:30) with RepathTicks 12, so 72 repaths per 12 ticks. ADR 015:64 has 300 zombies with 8 bots at p99 4.52 ms and 47.8 kbit/s. The stats are mean/max only. I could not verify the scratchpad vmstat numbers (2.5-3.3 µs per zombie per tick). The 'pathsDenied' counter and rewind p99 are good additions. Running on the VM touches live player data (accounts live since 2026-12-17): use a separate server instance and back up first, as the finding says.

## baseline-5 (confirmed, effort S): The download headroom for more zombie art is unmeasured: about 13 MB left, LOD tiers about 80 MB raw, no Addressables

**Files:** `client/Packages/manifest.json:1-20`, `docs/roadmap.md:284`, `client/CLAUDE.md:218-221`, `docs/decisions/006-zombies-limb-loss.md:291`, `docs/decisions/008-playable-maps.md:34-44`

**Today** (measured): The WebGL build is about 87 MB against the 100 MB target (task; 71 -> 75.6 MB in ADR 008). The licensed zombie alone cost +10.2 MB Brotli (ADR 006:291). ChatGPT's HordeLOD tiers for 43 looks add about 79.7 MB before compression in the all-tier test (HORDE_LOD.md 'Size trade-off'). No compressed figure per tier or per look exists. Addressables is not in client/Packages/manifest.json, so every referenced look ships in the startup download. Roadmap:284 (the WebGL performance pass) is still open.

**Change:** Before integrating any LOD tier, run one release WebGL build per option (current look; plus LOD1-3 for the looks on the map; plus all 43) and record the .data.br delta per tier from the build report. Make a 'zombie art MB' line part of the deploy checklist. If the delta exceeds the headroom, plan only LOD2/LOD3 for far bodies (the main frame-time win at 100-150 bodies) or move looks to Addressables per region.

**Risk:** None to measure. The builds take about 14 minutes each and need the paid art present in the main checkout.

**Gain after the check:** As claimed: a gate, not a gain.

**Check:** Verified:
- No Addressables in client/Packages/manifest.json.
- ADR 006:291 records +10.2 MB Brotli for the licensed zombie.
- PackedAssets.csv sums to 79,662 KB raw for the 246 HordeLOD entries (HORDE_LOD.md:41).
- Roadmap:284 (WebGL performance pass) is open.
- ADR 008 records 71 -> 75.6 MB.
PackedAssets.csv does give raw KB per tier and look, so only the compressed delta is missing.

Only the looks referenced by the map's registry would ship, so measure per used look, not all 43. If budget is tight, the lod-2 channel strip reduces the delta.
