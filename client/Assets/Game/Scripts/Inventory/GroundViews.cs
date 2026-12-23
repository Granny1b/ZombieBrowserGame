using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// Client only: draws what lies nearby (ADR 007 I9). A weapon shows the registry's model when there is one, everything
    /// else is a box in the colour of its kind until round 4 gives items models.
    /// </summary>
    public sealed class GroundViews : MonoBehaviour
    {
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        private readonly Dictionary<uint, GameObject> _views = new Dictionary<uint, GameObject>();
        private readonly List<uint> _gone = new List<uint>();
        private Func<ItemContent> _source;
        private ClientInventory _inventory;
        private Material _material;
        private MaterialPropertyBlock _block;
        private int _version = -1;

        // The own thrown weapon flies from the hands to where the server says it lies.
        private const float FlySeconds = 0.42f;
        private const float FlyHeight = 0.55f;
        private uint _thrown;
        private Transform _flying, _flyingGlow;
        private Vector3 _flyFrom, _flyTo;
        private Quaternion _flyTurn;
        private float _flySince;

        public void Begin(ItemContent content, ClientInventory inventory) => Begin(() => content, inventory);

        /// <param name="source">Asked every time: the content changes when a server has other weapon numbers (ADR 040).</param>
        public void Begin(Func<ItemContent> source, ClientInventory inventory)
        {
            _source = source;
            _inventory = inventory;
            _material = _content.PlaceholderMaterial;
            _block = new MaterialPropertyBlock();
            inventory.Answered += OnAnswered;
        }

        private ItemContent _content => _source();

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
        {
            if (reply != InventoryReply.Done)
            {
                return;
            }

            switch (request.Kind)
            {
                case InventoryRequestKind.Drop:
                    _thrown = request.Handle;
                    GameAudio.PlayOwn("sfx.loot.drop");
                    break;
                case InventoryRequestKind.Open:
                    GameAudio.PlayOwn("sfx.loot.open");
                    break;
                case InventoryRequestKind.Pickup:
                case InventoryRequestKind.Move:
                    GameAudio.PlayOwn(IsAmmo(request.Handle) ? "sfx.loot.ammo" : "sfx.loot.pickup");
                    break;
            }
        }

        // What it was: it is already gone from the ground, but its model is still here.
        private bool IsAmmo(uint handle) => _views.TryGetValue(handle, out var view) && view != null && view.name == AmmoName;

        private const string AmmoName = "Ammo";

        private void LateUpdate()
        {
            Draw();
            Fly();
        }

        private void Fly()
        {
            if (_flying == null)
            {
                return;
            }

            var t = (Time.time - _flySince) / FlySeconds;
            if (t >= 1f)
            {
                Land();
                return;
            }

            _flying.position = Vector3.Lerp(_flyFrom, _flyTo, t) + Vector3.up * (FlyHeight * 4f * t * (1f - t));
            _flying.rotation = _flyTurn * Quaternion.Euler(0f, (1f - t) * -420f, (1f - t) * 160f);
        }

        private void Land()
        {
            _flying.SetPositionAndRotation(_flyTo, _flyTurn);
            _flying = null;
            if (_flyingGlow != null) _flyingGlow.gameObject.SetActive(true);
            GameAudio.Play("sfx.loot.thud", _flyTo);
        }

        private void Throw(GameObject view, Vector3 to)
        {
            var player = NetServices.LocalPlayer;
            if (player == null || (player.transform.position - to).sqrMagnitude > 36f)
            {
                return;
            }

            if (_flying != null) Land(); // two thrown quickly one after the other
            _flying = view.transform;
            _flyingGlow = _flying.Find("Glow");
            if (_flyingGlow != null) _flyingGlow.gameObject.SetActive(false);
            _flyTo = to;
            _flyTurn = _flying.rotation;
            var way = to - player.transform.position;
            way.y = 0f;
            _flyFrom = player.transform.position + Vector3.up * 1.25f + Vector3.ClampMagnitude(way, 0.5f);
            _flySince = Time.time;
            Fly();
        }

        /// <summary>The model of a thing, null when none is drawn (tests).</summary>
        internal GameObject ViewOf(uint handle) => _views.TryGetValue(handle, out var view) ? view : null;

        internal void Draw()
        {
            if (_inventory == null || _inventory.Version == _version)
            {
                return;
            }

            _version = _inventory.Version;
            _gone.Clear();
            foreach (var handle in _views.Keys)
            {
                if (!_inventory.Ground.ContainsKey(handle))
                {
                    _gone.Add(handle);
                }
            }

            foreach (var handle in _gone)
            {
                Destroy(_views[handle]);
                _views.Remove(handle);
            }

            foreach (var pair in _inventory.Ground)
            {
                if (_views.TryGetValue(pair.Key, out var view))
                {
                    view.transform.position = pair.Value.Position; // taken and dropped again between two frames
                    var glow = pair.Value.Kind == GroundKind.Crate ? view.transform.Find("Glow") : null;
                    if (glow != null) glow.gameObject.SetActive(pair.Value.Quantity > 0); // an empty crate does not call anybody
                }
                else
                {
                    _views.Add(pair.Key, view = Build(pair.Value));
                    if (pair.Key == _thrown)
                    {
                        _thrown = 0u;
                        if (_content.WeaponOf(pair.Value.Item) >= 0) Throw(view, pair.Value.Position);
                    }
                }
            }
        }

        private void OnDestroy()
        {
            if (_inventory != null) _inventory.Answered -= OnAnswered;
            foreach (var view in _views.Values)
            {
                Destroy(view);
            }

            _views.Clear();
        }

        private GameObject Build(in GroundView thing)
        {
            var view = thing.Kind switch
            {
                GroundKind.Body => Box(new Vector3(0.65f, 0.28f, 0.4f), new Color(0.35f, 0.25f, 0.2f)),
                GroundKind.Crate => Box(new Vector3(1f, 0.6f, 0.6f), new Color(0.55f, 0.42f, 0.2f)),
                GroundKind.Stash => new GameObject("Stash"), // the chest is part of the map
                _ => BuildItem(thing.Item),
            };
            view.transform.SetPositionAndRotation(thing.Position, Quaternion.Euler(0f, thing.Handle * 137.5f % 360f, 0f));
            var big = thing.Kind != GroundKind.Item;
            var glow = LootGlow.Create(view.transform, GlowOf(thing), big ? 2.3f : 1.5f, big ? 0.85f : 0.42f);
            if (glow != null) glow.SetActive(thing.Quantity > 0);
            return view;
        }

        /// <summary>One colour per kind, so one knows from afar whether it is worth the way.</summary>
        private Color GlowOf(in GroundView thing)
        {
            if (thing.Kind != GroundKind.Item)
            {
                return thing.Kind switch
                {
                    GroundKind.Crate => new Color(1f, 0.78f, 0.3f),
                    GroundKind.Stash => new Color(0.35f, 0.8f, 1f),
                    _ => new Color(0.75f, 0.45f, 1f),
                };
            }

            return LootGlow.ColourOf(_content.Catalog.IsItem(thing.Item) ? _content.Catalog[thing.Item].Category : ItemCategory.Misc);
        }

        private GameObject BuildItem(int item)
        {
            var weaponIndex = _content.WeaponOf(item);
            if (weaponIndex >= 0)
            {
                return BuildWeapon(_content.Weapons.Weapons[weaponIndex]);
            }

            var category = _content.Catalog.IsItem(item) ? _content.Catalog[item].Category : ItemCategory.Misc;
            if (category == ItemCategory.Attachment)
            {
                return BuildPart(_content.PartOf(_content.Catalog[item].PartNumber));
            }

            return category switch
            {
                ItemCategory.Ammo => Box(new Vector3(0.18f, 0.1f, 0.12f), new Color(0.85f, 0.7f, 0.2f), AmmoName),
                ItemCategory.Medical => Box(new Vector3(0.2f, 0.1f, 0.14f), new Color(0.95f, 0.95f, 0.95f)),
                ItemCategory.Food => Box(new Vector3(0.1f, 0.14f, 0.1f), new Color(0.75f, 0.3f, 0.2f)),
                ItemCategory.Drink => Box(new Vector3(0.08f, 0.22f, 0.08f), new Color(0.35f, 0.6f, 0.95f)),
                ItemCategory.Backpack => Box(new Vector3(0.35f, 0.25f, 0.45f), new Color(0.25f, 0.4f, 0.25f)),
                ItemCategory.Armor => Box(new Vector3(0.45f, 0.14f, 0.5f), new Color(0.25f, 0.3f, 0.4f)),
                ItemCategory.Helmet => Box(new Vector3(0.28f, 0.2f, 0.28f), new Color(0.25f, 0.3f, 0.4f)),
                _ => Box(new Vector3(0.15f, 0.15f, 0.15f), Color.gray),
            };
        }

        // On its side on the floor. Local models have the child "Whole": the gun in one mesh, meant for exactly this.
        private GameObject BuildWeapon(WeaponDefinition weapon)
        {
            var root = new GameObject(weapon.Id);
            var prefab = AssetRegistry.Resolve(weapon.ModelId, null)?.Prefab;
            var model = prefab != null
                ? Instantiate(prefab)
                : PlaceholderWeapon.Create(weapon.IsMelee ? WeaponHold.TwoHandedMelee
                    : weapon.Class == WeaponClass.Pistol ? WeaponHold.Pistol : WeaponHold.Rifle, _material);
            model.transform.SetParent(root.transform, false);
            model.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            model.transform.localPosition = Vector3.up * 0.04f;
            var whole = model.transform.Find(PlayerWeaponView.WholeChild);
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                if (whole != null)
                {
                    r.enabled = r.transform == whole;
                    r.gameObject.SetActive(true);
                }

                r.gameObject.layer = 0;
            }

            foreach (var c in model.GetComponentsInChildren<Collider>(true))
            {
                Destroy(c);
            }

            return root;
        }

        // On its side, like the weapons; a small dark box without the owner's art.
        private GameObject BuildPart(AttachmentDefinition part)
        {
            var prefab = part != null ? AssetRegistry.Resolve(part.ModelId, null)?.Prefab : null;
            if (prefab == null)
            {
                return Box(new Vector3(0.06f, 0.06f, 0.18f), new Color(0.15f, 0.16f, 0.17f));
            }

            var root = new GameObject(part.Id);
            var model = Instantiate(prefab, root.transform, false);
            model.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            model.layer = 0;

            // Its origin is where it is mounted, so what is lowest now is what lies on the floor.
            var mesh = model.GetComponent<MeshFilter>();
            var width = mesh != null && mesh.sharedMesh != null ? mesh.sharedMesh.bounds.min.x : 0f;
            model.transform.localPosition = Vector3.up * -width;
            return root;
        }

        private GameObject Box(Vector3 size, Color colour, string name = "Item")
        {
            var root = new GameObject(name);
            var box = new GameObject("Box");
            box.transform.SetParent(root.transform, false);
            box.transform.localScale = size;
            box.transform.localPosition = Vector3.up * (size.y * 0.5f);
            box.AddComponent<MeshFilter>().sharedMesh = ShotFx.CubeMesh();
            var r = box.AddComponent<MeshRenderer>();
            r.sharedMaterial = _material;
            _block.SetColor(BaseColor, colour);
            r.SetPropertyBlock(_block);
            return root;
        }
    }
}
