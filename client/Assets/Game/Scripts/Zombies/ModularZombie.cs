using System;
using System.Collections.Generic;
using UnityEngine;
using Game.Core;

namespace Game.Zombies
{
    /// <summary>A visual child of a motor. All actions consume confirmed state only.</summary>
    [RequireComponent(typeof(Animator)), DisallowMultipleComponent]
    public sealed class ModularZombie : MonoBehaviour
    {
        [Serializable]
        public sealed class Slot
        {
            public SkinnedMeshRenderer skin;
            public Mesh[] variants;
        }

        [SerializeField, HideInInspector] private Slot[] slots;
        [SerializeField, HideInInspector] private SkinnedMeshRenderer combined;
        [SerializeField, HideInInspector] private Mesh[] presets;
        [SerializeField, HideInInspector] private ZombieHitRegion[] regions;
        [SerializeField, HideInInspector] private int appearance;
        [SerializeField, HideInInspector] private LimbLoss missing;
        [SerializeField] private bool enableQueryTriggers;
        [SerializeField, Min(0)] private float fragmentSeconds = 4;
        [SerializeField, Min(0)] private float blendSeconds = .12f;

        public uint Appearance => (uint)appearance;
        public LimbLoss Loss => missing;
        public bool IsDead => dead || ZombieAnatomy.Headless(missing);
        public bool NeedsCrawl => ZombieAnatomy.Crawling(missing);
        public bool CanTravel => !IsDead && ZombieAnatomy.CanMove(missing);
        public bool IsBusy => action != null;
        public string CurrentClip { get; private set; }
        public bool Ready => slots != null && slots.Length == ZombieAnatomy.Count && combined;
        public event Action<LimbLoss> AnatomyChanged;
        public event Action<ZombiePart> PartSevered;
        public event Action PresentationReset;
        internal event Action<string, float> MotionStarted;
        private Animator animator;
        private RuntimeAnimatorController cachedController;
        private Dictionary<string, float> clips;
        private static readonly Dictionary<RuntimeAnimatorController, Dictionary<string, float>> ClipSeconds =
            new Dictionary<RuntimeAnimatorController, Dictionary<string, float>>();
        private string action;
        private bool moving, running, dead;
        private bool sequenced;
        private uint lastSequence;
        private float until;
        private float committedUntil = float.PositiveInfinity;
        private uint attackOrdinal;
        private bool alternate;
        private float pivotDegrees, pivotDuration;
        private Quaternion pivotStart;
        private bool frozen;
        private bool byHand;       // the Animator is off and only moves in Step
        private float steppedAt;   // up to when it has moved
        private bool starting;     // a clip that began since then
        private bool startSnaps;
        private int clipId;
        private float clipSeconds, clipStart, clipFrom;
        private float blendedAt;   // from when it no longer mixes with the clip before
        private float settledAt;
        private readonly bool[] shown = new bool[ZombieAnatomy.Count + 1]; // the parts, then the whole body
        private readonly MeshRenderer[] copies = new MeshRenderer[ZombieAnatomy.Count + 1];
        private readonly Mesh[] baked = new Mesh[ZombieAnatomy.Count + 1];
        private Mesh[] originals; // of the prefab, by ZombieMeshBank.Index of level 1
        private ZombieMeshBank fitting; // the bank that was last compared with them, and the answer
        private bool fits;
        public bool Alternate => alternate;

        /// <summary>
        /// How far the current clip is, 1 = its end, growing past that. From the clock, not from the Animator, which does not
        /// run every frame; every state of the controller plays at speed 1 and leaves only when this class says so.
        /// </summary>
        public float ClipTime => clipFrom + (clipSeconds > 0f ? (Time.time - clipStart) / clipSeconds : 0f);

        /// <summary>How long a detached limb stays, seconds (from the zombie's definition).</summary>
        public float FragmentSeconds { get => fragmentSeconds; set => fragmentSeconds = Mathf.Max(0f, value); }

#if UNITY_EDITOR
        public void Configure(Slot[] parts, SkinnedMeshRenderer whole, Mesh[] wholeMeshes, ZombieHitRegion[] queries)
        {
            slots = parts;
            combined = whole;
            presets = wholeMeshes;
            regions = queries;
            Refresh();
        }
#endif
        private void Awake()
        {
            animator = GetComponent<Animator>();
            animator.applyRootMotion = false;
            if (GameInfo.IsDedicatedServer) animator.enabled = false;
            Refresh();
        }

        private void OnEnable()
        {
            // The Animator can have reset its pose while this instance was in a pool.
            CurrentClip = null;
            starting = false;
        }

        private void Update()
        {
            if (pivotDegrees != 0f)
            {
                float fraction = ZombiePerformance.TurnFraction(1f - (until - Time.time) / pivotDuration);
                transform.localRotation = pivotStart * Quaternion.Euler(0, pivotDegrees * fraction, 0);
            }
            if (CurrentClip == null && (animator.isActiveAndEnabled || byHand)) Resume(true);
            else if (action != null && !IsDead && Time.time >= until) Resume(false);
        }

        public void SetAppearance(uint look)
        {
            appearance = (int)(look & 0x0fffffffu);
            Refresh();
        }

        public void SetPart(ZombiePart part, ZombieStyle style) =>
            SetAppearance(ZombieAnatomy.WithStyle(Appearance, part, style));

        public void SetPreset(ZombieStyle style) => SetAppearance(ZombieAnatomy.Preset(style));

        /// <summary>Whether the bank holds the lighter meshes of this body, not of the look its type had before.</summary>
        public bool Fits(ZombieMeshBank bank)
        {
            if (!Ready || !bank) return false;
            if (originals == null)
            {
                originals = new Mesh[ZombieAnatomy.Styles * ZombieMeshBank.Slots];
                for (int style = 0; style < ZombieAnatomy.Styles; ++style)
                {
                    for (int i = 0; i < ZombieAnatomy.Count; ++i)
                        originals[ZombieMeshBank.Index(1, style, i)] = style < slots[i].variants.Length ? slots[i].variants[style] : null;
                    originals[ZombieMeshBank.Index(1, style, ZombieAnatomy.Count)] = style < presets.Length ? presets[style] : null;
                }
            }

            if (fitting != bank)
            {
                fitting = bank;
                fits = bank.Fits(originals);
                for (int i = 0; i < slots.Length; ++i) fits &= slots[i].variants.Length >= ZombieAnatomy.Styles;
                fits &= presets.Length >= ZombieAnatomy.Styles;
            }

            return fits;
        }

        /// <summary>
        /// Draws all four styles with the meshes of another detail level, 0 = the prefab's own. Only meshes change: not the
        /// lost limbs, the motion, or anything an event did. Nothing is announced and nothing falls off. A frozen body keeps
        /// its baked pose, also the old mesh in it, until the next <see cref="Rebake"/>.
        /// </summary>
        public void SetDetail(ZombieMeshBank bank, int level)
        {
            if (!Fits(bank)) return;
            const int whole = ZombieAnatomy.Count;
            // Every style, not only the one it wears: the look changes when the body is used again.
            for (int style = 0; style < ZombieAnatomy.Styles; ++style)
            {
                for (int i = 0; i <= whole; ++i)
                {
                    var mesh = bank.Body(level, style, i);
                    if (!mesh) mesh = originals[ZombieMeshBank.Index(1, style, i)];
                    if (i < whole) slots[i].variants[style] = mesh;
                    else presets[style] = mesh;
                }
            }

            Dress();
        }

        public void Refresh()
        {
            if (!Ready) return;
            Dress();
            if (frozen) Rebake();
            if (regions == null) return;
            foreach (var region in regions)
                if (region && region.volume)
                    region.volume.enabled = enableQueryTriggers && !IsDead && !ZombieAnatomy.Missing(missing, region.part);
        }

        /// <summary>Puts the right mesh on each renderer and shows the ones that are there.</summary>
        private void Dress()
        {
            missing = ZombieAnatomy.Normalize(missing);
            ZombieStyle torso = ZombieAnatomy.Style(Appearance, ZombiePart.Torso);
            bool whole = missing == 0 && Appearance == ZombieAnatomy.Preset(torso);
            combined.sharedMesh = presets[(int)torso];
            shown[slots.Length] = whole && !GameInfo.IsDedicatedServer;
            combined.enabled = shown[slots.Length] && !frozen;
            for (int i = 0; i < slots.Length; ++i)
            {
                ZombiePart part = (ZombiePart)i;
                var slot = slots[i];
                var style = ZombieAnatomy.Style(Appearance, part);
                slot.skin.sharedMesh = slot.variants[(int)style];
                shown[i] = !whole && !GameInfo.IsDedicatedServer && !ZombieAnatomy.Missing(missing, part);
                slot.skin.enabled = shown[i] && !frozen;
            }
        }

        /// <summary>
        /// Draws the body as plain meshes of its current pose instead of skinning it every frame, which WebGL does on the
        /// CPU (half the frame time of a crowd, ADR 006). The pose then only changes with <see cref="Rebake"/>, and the
        /// Animator and the bones stand still in between (ADR 026): a body that nobody bakes costs nothing.
        /// </summary>
        public void SetFrozen(bool on)
        {
            if (frozen == on) return;
            frozen = on;
            if (animator && on)
            {
                // It has run up to now, but off screen it did not write the bones; from here on Step always does.
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                byHand = true;
                animator.enabled = false;
                steppedAt = Time.time;
                Advance(0f);
            }
            else if (animator)
            {
                Step();
                byHand = false;
                animator.enabled = true;
                animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            }

            Refresh();
            if (on) return;
            foreach (var copy in copies)
                if (copy) copy.enabled = false;
        }

        public bool Frozen => frozen;

        /// <summary>All bodies together, since <see cref="ZombieViews"/> last read and cleared them (CrowdDrawStats).</summary>
        internal static int BakesOfFrame, StepsOfFrame;

        /// <summary>Moves the Animator of a frozen body to now, with a clip that began in between at its own time.</summary>
        private void Step()
        {
            if (!byHand || !animator || !isActiveAndEnabled) return;
            float now = Time.time;
            bool began = starting;
            starting = false;
            if ((began && startSnaps) || (steppedAt < blendedAt && now >= blendedAt))
            {
                // Nothing left to mix: go straight to where the clip is.
                Begin(clipId, true, ClipTime);
                Advance(0f);
            }
            else if (began)
            {
                if (clipStart > steppedAt) Advance(clipStart - steppedAt);
                Begin(clipId, false, 0f);
                Advance(0f); // the first step after a CrossFade only starts it and loses its time
                Advance(now - clipStart);
            }
            else if (now > steppedAt)
            {
                Advance(now - steppedAt);
            }

            steppedAt = now;
        }

        private void Advance(float seconds)
        {
            if (!animator.runtimeAnimatorController) return;
            StepsOfFrame++;
            animator.Update(seconds);
        }

        private void Begin(int id, bool snap, float normalized)
        {
            if (snap) animator.Play(id, 0, normalized);
            else animator.CrossFadeInFixedTime(id, blendSeconds, 0, 0);
        }

        /// <summary>Takes the pose of this moment. Call after the Animators ran (LateUpdate).</summary>
        public void Rebake()
        {
            Step();
            BakesOfFrame++;
            for (int i = 0; i < shown.Length; ++i)
            {
                var copy = copies[i];
                if (!shown[i])
                {
                    if (copy) copy.enabled = false;
                    continue;
                }
                var skin = i < slots.Length ? slots[i].skin : combined;
                if (!copy)
                {
                    var holder = new GameObject("Baked pose", typeof(MeshFilter), typeof(MeshRenderer)) { layer = gameObject.layer };
                    holder.transform.SetParent(skin.transform, false);
                    var scale = skin.transform.lossyScale; // a bake leaves the scale out
                    holder.transform.localScale = new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z);
                    copy = copies[i] = holder.GetComponent<MeshRenderer>();
                    copy.sharedMaterials = skin.sharedMaterials;
                    baked[i] = new Mesh { name = "Baked pose" };
                    baked[i].MarkDynamic();
                    holder.GetComponent<MeshFilter>().sharedMesh = baked[i];
                }
                skin.BakeMesh(baked[i], false);
                baked[i].RecalculateBounds(); // a bake keeps the bounds of the standing body: a corpse would be culled wrongly
                copy.shadowCastingMode = skin.shadowCastingMode;
                copy.enabled = true;
            }
        }

        /// <summary>The baked copies cast shadows like the skins do now.</summary>
        public void CopyShadows()
        {
            for (int i = 0; i < copies.Length; ++i)
                if (copies[i]) copies[i].shadowCastingMode = (i < slots.Length ? slots[i].skin : combined).shadowCastingMode;
        }

        /// <summary>A camera saw it in the last frame, baked or skinned.</summary>
        public bool InView
        {
            get
            {
                if (frozen) return BakedInView;
                for (int i = 0; i < shown.Length; ++i)
                    if (shown[i] && (i < slots.Length ? slots[i].skin : combined).isVisible) return true;
                return false;
            }
        }

        /// <summary>A camera saw one of the baked parts in the last frame.</summary>
        public bool BakedInView
        {
            get
            {
                foreach (var copy in copies)
                    if (copy && copy.enabled && copy.isVisible) return true;
                return false;
            }
        }

        /// <summary>The death take has played out; nothing about it changes any more.</summary>
        public bool Settled => IsDead && Time.time >= settledAt;

        /// <summary>Flat on the ground by now: lies dead, or crawls and is done with falling.</summary>
        public bool Low => IsDead ? Settled : NeedsCrawl && action != "Zombie_DropToCrawl" && action != "Zombie_DropToCrawl_B";

        private void OnDestroy()
        {
            foreach (var mesh in baked)
                if (mesh) Destroy(mesh);
        }

        public void SetQueries(bool enabled)
        {
            enableQueryTriggers = enabled;
            Refresh();
        }

        // Spawn, pool reuse or late join. Never create historical debris.
        public void Restore(uint look, LimbLoss loss, bool isDead = false, bool isMoving = false, bool isRunning = false)
        {
            PresentationReset?.Invoke();
            sequenced = false;
            alternate = false;
            attackOrdinal = 0;
            dead = isDead;
            moving = isMoving;
            running = isRunning;
            missing = ZombieAnatomy.Normalize(loss);
            SetAppearance(look);
            Resume(true);
            AnatomyChanged?.Invoke(missing);
        }

        // Pass a monotonic revision per spawn. Do not mix independent revision streams.
        public bool ApplySnapshot(uint revision, uint look, LimbLoss loss, bool isDead, bool isMoving, bool isRunning)
        {
            if (sequenced && unchecked((int)(revision - lastSequence)) <= 0) return false;
            sequenced = true;
            lastSequence = revision;
            bool changed = missing != ZombieAnatomy.Normalize(loss) || dead != isDead;
            if (changed)
            {
                PresentationReset?.Invoke();
                attackOrdinal = 0;
            }
            bool newMotion = moving != isMoving || running != isRunning;
            moving = isMoving;
            running = isRunning;
            dead = isDead;
            missing = ZombieAnatomy.Normalize(loss);
            if (changed || Appearance != look) SetAppearance(look);
            if (changed || (!IsDead && action == null && (newMotion || CurrentClip == null))) Resume(changed);
            if (changed) AnatomyChanged?.Invoke(missing);
            return true;
        }

        // Local presentation of a confirmed cut. Repetition and already-removed descendants are no-ops.
        public bool Sever(ZombiePart part, bool debris = true)
        {
            LimbLoss next = ZombieAnatomy.Sever(missing, part);
            if (missing == next || IsDead) return false;
            bool drop = !NeedsCrawl && ZombieAnatomy.Crawling(next);
            if (debris && fragmentSeconds > 0 && Application.isPlaying && Ready && !GameInfo.IsDedicatedServer)
                Detach(next & ~missing);
            missing = next;
            attackOrdinal = 0;
            Refresh();
            if (IsDead) PlayDeath(false);
            else if (drop) Once(alternate ? "Zombie_DropToCrawl_B" : "Zombie_DropToCrawl", 0);
            else if (action != "Zombie_DropToCrawl" && action != "Zombie_DropToCrawl_B") Resume(false);
            PartSevered?.Invoke(part);
            AnatomyChanged?.Invoke(missing);
            return true;
        }

        public void SetMotion(bool isMoving, bool isRunning = false)
        {
            // The server moves it again: some attack takes are longer than it stands still, and it would slide in them.
            bool walksOff = isMoving && action != null && Time.time >= committedUntil;
            if (!walksOff && moving == isMoving && running == isRunning && CurrentClip != null) return;
            moving = isMoving;
            running = isRunning;
            if (!IsDead && (action == null || walksOff)) Resume(false);
        }

        public bool TryAttack(bool preferLeft, float elapsedSeconds = 0)
        {
            if (!TryAttackVariant(preferLeft, attackOrdinal + (alternate ? 1u : 0u), elapsedSeconds)) return false;
            attackOrdinal++;
            return true;
        }

        public bool TryAttackVariant(bool preferLeft, uint ordinal, float elapsedSeconds = 0)
        {
            if (IsDead || IsBusy) return false;
            return Once(ZombiePerformance.Attack(missing, preferLeft, ordinal), elapsedSeconds);
        }

        /// <summary>
        /// The server started an attack. It always shows, also over the end of the last one: some takes are longer than the
        /// cooldown, and the windup is the player's only warning. After <paramref name="commitSeconds"/> it may walk off.
        /// </summary>
        public bool ConfirmedAttack(bool preferLeft, uint ordinal, float commitSeconds)
        {
            if (IsDead || !Once(ZombiePerformance.Attack(missing, preferLeft, ordinal), 0f)) return false;
            committedUntil = Time.time + commitSeconds;
            return true;
        }

        public bool TryCombo(ZombieCombo combo, float elapsedSeconds = 0)
        {
            if (IsDead || IsBusy) return false;
            string clip = ZombiePerformance.Combo(missing, combo, alternate);
            return clip != null && Once(clip, elapsedSeconds);
        }

        public void SetAlternate(bool enabled)
        {
            alternate = enabled;
            if (!IsDead && !IsBusy) Resume(false);
        }

        // With rotateVisual=false the motor supplies yaw. Only rotate standalone visual instances here.
        public bool TryPivot(bool left, int degrees = 90, bool rotateVisual = false)
        {
            if (IsBusy || !CanTravel) return false;
            string clip = ZombiePerformance.Pivot(missing, left, degrees, alternate);
            if (clip == null || !Once(clip, 0)) return false;
            if (rotateVisual)
            {
                pivotStart = transform.localRotation;
                pivotDegrees = left ? -degrees : degrees;
                pivotDuration = until - Time.time;
            }
            return true;
        }

        public void Die()
        {
            if (IsDead) return;
            dead = true;
            Refresh();
            PlayDeath(false);
        }

        private bool Play(string clip, bool snap, float normalized = 0)
        {
            if (!animator) animator = GetComponent<Animator>();
            if (!animator || !animator.runtimeAnimatorController || !(byHand ? isActiveAndEnabled : animator.isActiveAndEnabled) ||
                GameInfo.IsDedicatedServer || (!Application.isPlaying && !animator.isInitialized)) return false;
            if (!snap && CurrentClip == clip && action == null) return true;
            int id = Animator.StringToHash("Base Layer." + clip);
            if (!animator.HasState(0, id))
            {
                // A controller without this state never gets it: remember the clip, or Update would retry every frame.
                if (animator.isInitialized) CurrentClip = clip;
                return false;
            }
            if (byHand)
            {
                // Shown with the next pose. A second one before that replaces it: nobody saw the first.
                startSnaps = snap || (starting && startSnaps); // it has not left the pose of before the snap yet
                starting = true;
            }
            else
            {
                Begin(id, snap, normalized);
            }

            CurrentClip = clip;
            SecondsOf(animator.runtimeAnimatorController).TryGetValue(clip, out clipSeconds);
            clipId = id;
            clipStart = Time.time;
            clipFrom = normalized;
            blendedAt = snap ? clipStart : clipStart + blendSeconds;
            MotionStarted?.Invoke(clip, normalized);
            return true;
        }

        private void PlayDeath(bool settled)
        {
            pivotDegrees = 0;
            action = ZombieAnatomy.Death(missing) + (alternate ? "_B" : "");
            Play(action, settled, settled ? 1f : 0f);
            float seconds = 0f;
            if (!settled && animator && animator.runtimeAnimatorController)
                SecondsOf(animator.runtimeAnimatorController).TryGetValue(action, out seconds);
            settledAt = Time.time + seconds + .2f;
        }

        private void Resume(bool snap)
        {
            pivotDegrees = 0;
            if (IsDead) { PlayDeath(snap); return; }
            action = null;
            Play(ZombiePerformance.Locomotion(missing, moving, running, alternate), snap);
        }

        private bool Once(string clip, float elapsed)
        {
            if (!animator) animator = GetComponent<Animator>();
            if (!animator || !animator.runtimeAnimatorController || !(elapsed >= 0)) return false;
            if (cachedController != animator.runtimeAnimatorController)
            {
                cachedController = animator.runtimeAnimatorController;
                clips = SecondsOf(cachedController);
            }
            if (clip == null || !clips.TryGetValue(clip, out float length) || elapsed >= length) return false;
            action = clip;
            committedUntil = float.PositiveInfinity;
            pivotDegrees = 0;
            if (!Play(clip, elapsed > 0f, elapsed / length)) { action = null; return false; }
            until = Time.time + length - elapsed;
            return true;
        }

        // Reading the clips and their names allocates, so each controller is read once for all zombies.
        private static Dictionary<string, float> SecondsOf(RuntimeAnimatorController controller)
        {
            if (ClipSeconds.TryGetValue(controller, out var seconds)) return seconds;
            seconds = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var take in controller.animationClips)
                if (take && !seconds.ContainsKey(take.name)) seconds.Add(take.name, take.length);
            return ClipSeconds[controller] = seconds;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ClipSeconds.Clear();
            BakesOfFrame = StepsOfFrame = 0;
        }

        private void Detach(LimbLoss removed)
        {
            int count = 0;
            for (int i = 0; i < slots.Length; ++i) if (((int)removed & (1 << i)) != 0) count++;
            var parts = new CombineInstance[count];
            int j = 0;
            Vector3 origin = transform.position;
            for (int i = 0; i < slots.Length; ++i)
            {
                if (((int)removed & (1 << i)) == 0) continue;
                var skin = slots[i].skin;
                var mesh = new Mesh();
                skin.BakeMesh(mesh, false);
                parts[j++] = new CombineInstance { mesh = mesh,
                    transform = Matrix4x4.TRS(skin.transform.position - origin, skin.transform.rotation, Vector3.one) };
            }
            var piece = new Mesh { name = "Detached segment" };
            piece.CombineMeshes(parts, true, true);
            foreach (var part in parts) Destroy(part.mesh);
            Vector3 center = piece.bounds.center;
            var vertices = piece.vertices;
            for (int i = 0; i < vertices.Length; i++) vertices[i] -= center;
            piece.vertices = vertices;
            piece.RecalculateBounds();
            var fragment = new GameObject("Detached segment");
            fragment.transform.position = origin + center;
            fragment.AddComponent<MeshFilter>().sharedMesh = piece;
            fragment.AddComponent<MeshRenderer>().sharedMaterial = combined.sharedMaterial;
            var outward = Vector3.ProjectOnPlane(center, Vector3.up).normalized;
            fragment.AddComponent<DetachedZombiePart>().Begin(piece, origin.y, outward * .7f + Vector3.up * .45f,
                transform.right * 155f + transform.forward * 70f, fragmentSeconds);
        }
    }
}
