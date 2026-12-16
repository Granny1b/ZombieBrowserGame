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
        private ItemContent _content;
        private ClientInventory _inventory;
        private Material _material;
        private MaterialPropertyBlock _block;
        private int _version = -1;

        public void Begin(ItemContent content, ClientInventory inventory)
        {
            _content = content;
            _inventory = inventory;
            _material = content.PlaceholderMaterial;
            _block = new MaterialPropertyBlock();
        }

        private void LateUpdate() => Draw();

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
                }
                else
                {
                    _views.Add(pair.Key, Build(pair.Value));
                }
            }
        }

        private void OnDestroy()
        {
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
                _ => BuildItem(thing.Item),
            };
            view.transform.SetPositionAndRotation(thing.Position, Quaternion.Euler(0f, thing.Handle * 137.5f % 360f, 0f));
            return view;
        }

        private GameObject BuildItem(int item)
        {
            var weaponIndex = _content.WeaponOf(item);
            if (weaponIndex >= 0)
            {
                return BuildWeapon(_content.Weapons.Weapons[weaponIndex]);
            }

            var category = _content.Catalog.IsItem(item) ? _content.Catalog[item].Category : ItemCategory.Misc;
            return category switch
            {
                ItemCategory.Ammo => Box(new Vector3(0.18f, 0.1f, 0.12f), new Color(0.85f, 0.7f, 0.2f)),
                ItemCategory.Medical => Box(new Vector3(0.2f, 0.1f, 0.14f), new Color(0.95f, 0.95f, 0.95f)),
                ItemCategory.Food => Box(new Vector3(0.1f, 0.14f, 0.1f), new Color(0.75f, 0.3f, 0.2f)),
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

        private GameObject Box(Vector3 size, Color colour)
        {
            var root = new GameObject("Item");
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
