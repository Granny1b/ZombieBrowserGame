using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Game.UI
{
    /// <summary>The weapon in the player's hands: its rounds are in the weapon step, the item learns them later.</summary>
    public readonly struct HeldWeapon
    {
        public readonly int Slot;
        public readonly int Weapon;
        public readonly int Rounds;

        public HeldWeapon(int slot, int weapon, int rounds)
        {
            Slot = slot;
            Weapon = weapon;
            Rounds = rounds;
        }

        public static HeldWeapon None => new HeldWeapon(-1, -1, 0);
    }

    /// <summary>
    /// The inventory screen (ADR 007 round 3) on the HUD's canvas: what is in reach or in the open body or crate, what is
    /// worn, and the backpack. Tab opens and closes it, F on a body or crate opens it with the contents, F on a chest opens the
    /// own stash: there every thing has its own slot, shown in pages. The player can still walk, but not look or shoot. It reads <see cref="ClientInventory"/> only and asks through
    /// <see cref="InventoryActions"/>; nothing moves before the server has answered.
    /// Own pointer handling instead of an EventSystem: the HUD has no raycaster, and there are few slots to test.
    /// How it is built is in <c>InventoryScreen.Build.cs</c>.
    /// </summary>
    public sealed partial class InventoryScreen : IGameScreen
    {
        private const float FadeSeconds = 0.12f;
        private const float PopSeconds = 0.16f;
        private const float WheelSeconds = 0.15f;
        private const float DragPixels = 6f;
        private const float DoubleClickSeconds = 0.3f;
        private const float OpenSeconds = 2f;
        private const float AnswerSeconds = 0.5f;
        private const float TakeSeconds = 0.12f; // below the server's 10 requests per second

        private readonly ClientInventory _inventory;
        private readonly ContainerLooter _looter;
        private readonly Func<string, Sprite> _icon;
        private readonly List<Slot> _slots = new List<Slot>();
        private readonly Dictionary<int, Sprite> _icons = new Dictionary<int, Sprite>();
        private readonly StableCells _cells = new StableCells(LeftCells);
        private readonly List<uint> _near = new List<uint>();
        private readonly List<uint> _nearBefore = new List<uint>();
        private readonly Queue<uint> _takeAll = new Queue<uint>();

        private float _openedAt;
        private uint _container;
        private float _containerAsked;
        private bool _containerSeen;
        private bool _askAgain; // the request to open it could not be sent yet
        private uint _closing; // a body or crate this screen is done with, until the server has closed it
        private HeldWeapon _held = HeldWeapon.None;
        private int _loose; // things on the left that can be taken at once
        private int _shownVersion = -1;
        private int _shownPending = -1;
        private int _shownRounds = -1;
        private Slot _hover;
        private Slot _pressed;
        private uint _pressedHandle;
        private Vector2 _pressedAt;
        private bool _dragging;
        private ItemSpot _dragFrom; // not the cell: the page of the stash may have been turned since
        private int _page;
        private bool _turned; // another page: what is on it did not just arrive
        private uint _clicked;
        private Slot _clickedSlot;
        private uint _chosen; // the weapon the player clicked on
        private uint _shownWeapon; // the weapon whose places are shown
        private int _shownHeld = -1;
        private string _partNotice;
        private float _partNoticeUntil = -1f; // -1 = from the next frame on
        private const float PartNoticeSeconds = 2.5f;
        private float _clickedAt;
        private float _nextTake;
        private float _nextWheel;
        private float _fit = 1f;

        public InventoryScreen(ClientInventory inventory, ContainerLooter looter, RectTransform canvas, Font font, Func<string, Sprite> icon)
        {
            _inventory = inventory;
            _looter = looter;
            _canvas = canvas;
            _font = font;
            _icon = icon;
            Build();
        }

        public bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        /// <summary>Something cannot be done, found without asking the server.</summary>
        public event Action<InventoryReply> Refused;

        internal IReadOnlyList<Slot> Slots => _slots;

        /// <summary>The height at the bottom of a cell that the count (rounds, condition, amount) has to itself.</summary>
        internal const float CountLine = 28f;

        // ------------------------------------------------------------------ open and close

        public void Open(float now)
        {
            if (IsOpen)
            {
                return;
            }

            GameScreens.Open(this);
            _inventory.Answered += OnAnswered;
            _partNotice = null;
            _chosen = 0u;
            _openedAt = now;
            _cells.Clear();
            _takeAll.Clear();
            _shownVersion = -1;
            _group.alpha = 0f; // what was shown last is still there until the next frame
            _root.gameObject.SetActive(true);
        }

        /// <summary>Opens the screen with a body or crate.</summary>
        public void OpenContainer(uint handle, float now)
        {
            // Closed a moment ago and opened again: the answer to that decides whether to ask.
            var pending = _inventory.IsPending(handle);
            if (!pending && _inventory.OpenHandle != handle && !_inventory.Request(InventoryRequestKind.Open, handle))
            {
                return;
            }

            Open(now);
            ShowContainer(handle);
            _containerAsked = now;
            _askAgain = pending;
            _closing = 0u;
        }

        private void ShowContainer(uint handle)
        {
            // The left side becomes another place: what was on its way into the stash must not land on the ground.
            EndDrag();
            _pressed = null;
            _container = handle;
            _page = 0;
            _containerSeen = false;
            _cells.Clear();
            _takeAll.Clear();
            _shownVersion = -1;
        }

        public void Close(bool capture) => GameScreens.Close(this, capture);

        /// <summary>Why a part did not go on or come off.</summary>
        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
        {
            if (request.Kind == InventoryRequestKind.Fit || request.Kind == InventoryRequestKind.Unfit)
            {
                TellOfParts(reply);
            }
        }

        private void TellOfParts(InventoryReply reply)
        {
            _partNotice = InventoryActions.PartNotice(reply);
            _partNoticeUntil = -1f;
        }

        void IGameScreen.OnClosed()
        {
            _inventory.Answered -= OnAnswered;
            EndDrag();
            _pressed = _hover = null;
            _clicked = 0u;
            _tip.gameObject.SetActive(false);
            _takeAll.Clear();
            _root.gameObject.SetActive(false);
            if (_container != 0u)
            {
                if (_looter.Handle == _container)
                {
                    _looter.Stop();
                }

                _closing = _container;
                _container = 0u;
                _containerSeen = false; // or a right click next time still means "put in"
                LetGo();
            }
        }

        /// <summary>
        /// Closes what the screen is done with. Tried again every frame: the server may not have opened it yet, or was asked
        /// too often. An open body or crate that nobody sees would hold up nobody, but the player would not know of it.
        /// </summary>
        private void LetGo()
        {
            if (_closing == 0u || _inventory.IsPending(_closing))
            {
                return;
            }

            if (_inventory.OpenHandle == _closing)
            {
                _inventory.Request(InventoryRequestKind.Close, _closing);
            }
            else
            {
                _closing = 0u;
            }
        }

        // ------------------------------------------------------------------ every frame

        /// <summary>What was pressed this frame.</summary>
        internal struct Input
        {
            public bool Toggle;
            public bool Escape;
            public bool TakeAll;
            public bool Drop;

            /// <summary>1 to 4, 0 = none.</summary>
            public int WeaponSlot;

            public bool Shift;
            public bool HasMouse;
            public Vector2 At;
            public bool Down;
            public bool Held;
            public bool Up;
            public bool Right;

            /// <summary>Mouse wheel: 1 = down, -1 = up.</summary>
            public int Wheel;

            /// <param name="keys">False while somebody types: then they are letters.</param>
            public static Input Read(bool keys)
            {
                var input = default(Input);
                var keyboard = keys ? Keyboard.current : null;
                if (keyboard != null)
                {
                    input.Toggle = keyboard.tabKey.wasPressedThisFrame || keyboard.iKey.wasPressedThisFrame;
                    input.Escape = keyboard.escapeKey.wasPressedThisFrame;
                    input.TakeAll = keyboard.fKey.wasPressedThisFrame;
                    input.Drop = keyboard.gKey.wasPressedThisFrame;
                    input.Shift = keyboard.shiftKey.isPressed;
                    for (var i = 0; i < 4; i++)
                    {
                        if (keyboard[Key.Digit1 + i].wasPressedThisFrame)
                        {
                            input.WeaponSlot = i + 1;
                        }
                    }
                }

                var mouse = Mouse.current;
                if (mouse != null)
                {
                    input.HasMouse = true;
                    input.At = mouse.position.ReadValue();
                    input.Down = mouse.leftButton.wasPressedThisFrame;
                    input.Held = mouse.leftButton.isPressed;
                    input.Up = mouse.leftButton.wasReleasedThisFrame;
                    input.Right = mouse.rightButton.wasPressedThisFrame;
                    var wheel = mouse.scroll.ReadValue().y;
                    input.Wheel = wheel < 0f ? 1 : wheel > 0f ? -1 : 0;
                }

                return input;
            }
        }

        /// <summary><paramref name="alive"/> false closes it: dead, or not connected.</summary>
        public void Update(bool alive, Vector3 feet, Vector3 eye, in HeldWeapon held, string notice, float now)
        {
            // With a free pointer Tab belongs to whatever else is on the screen.
            var input = Input.Read(!PlayerInputSampler.TypedThisFrame);
            input.Toggle &= IsOpen || Cursor.lockState == CursorLockMode.Locked;
            Step(ItemContent.Active, input, alive, feet, eye, held, notice, now);
        }

        internal void Step(ItemContent content, in Input input, bool alive, Vector3 feet, Vector3 eye, in HeldWeapon held, string notice, float now)
        {
            LetGo();
            if (!alive || content == null)
            {
                Close(false);
                return;
            }

            if (!IsOpen)
            {
                if (input.Toggle)
                {
                    Open(now);
                }

                return;
            }

            // F opens a body, F takes everything, F closes: there is nothing left to take. The stash is never taken as a whole.
            var pressed = now > _openedAt;
            if (pressed && (input.Toggle || input.Escape || input.TakeAll && (_near.Count == 0 || IsStash) && !IsWaiting))
            {
                Close(true);
                return;
            }

            FollowContainer(now);
            _held = held;
            Refresh(content, feet, eye, now);
            if (input.HasMouse)
            {
                Pointer(content, input, now);
            }

            if (pressed)
            {
                Keys(content, input, now);
            }

            TakeNext(now);
            Animate(now);
            if (_partNotice != null)
            {
                _partNoticeUntil = _partNoticeUntil < 0f ? now + PartNoticeSeconds : _partNoticeUntil;
                notice = now < _partNoticeUntil ? _partNotice : notice;
                _partNotice = now < _partNoticeUntil ? _partNotice : null;
            }

            if (!ReferenceEquals(_notice.text, notice))
            {
                _notice.text = notice;
            }
        }

        /// <summary>Asked to open a body or crate, and not answered yet.</summary>
        private bool IsWaiting => _container != 0u && !_containerSeen;

        /// <summary>The left side shows the own stash.</summary>
        private bool IsStash => _container != 0u && _containerSeen && _inventory.IsStashOpen;

        internal int Page => _page;

        internal int Pages => IsStash ? Mathf.Max(1, (_inventory.OpenItems.Count + LeftCells - 1) / LeftCells) : 1;

        private bool TurnPage(int by)
        {
            var page = Mathf.Clamp(_page + by, 0, Pages - 1);
            if (page == _page)
            {
                return false;
            }

            _page = page;
            _turned = true;
            _shownVersion = -1;
            return true;
        }

        /// <summary>
        /// Notices when the body or crate is open, and when it is gone: emptied, or too far away. Then the screen shows what
        /// is in reach again. It does not close by itself, because a click meant for it would fire the weapon.
        /// </summary>
        internal void FollowContainer(float now)
        {
            if (_container == 0u || !_containerSeen && _inventory.IsPending(_container) && now - _containerAsked < OpenSeconds)
            {
                return;
            }

            if (_inventory.OpenHandle == _container)
            {
                if (!_containerSeen)
                {
                    _containerSeen = true;
                    _shownVersion = -1;
                }
            }
            else if (_containerSeen)
            {
                ShowContainer(0u);
            }
            else if (_askAgain)
            {
                _askAgain = !_inventory.Request(InventoryRequestKind.Open, _container);
            }
            else if (now - _containerAsked > AnswerSeconds)
            {
                ShowContainer(0u); // refused: the notice says why
            }
        }

        internal void Refresh(ItemContent content, Vector3 feet, Vector3 eye, float now)
        {
            var moved = FindNear(feet, eye);
            if (!moved && _shownVersion == _inventory.Version && _shownPending == _inventory.Pending && _shownRounds == _held.Rounds &&
                _shownHeld == _held.Slot)
            {
                return;
            }

            _shownVersion = _inventory.Version;
            _shownPending = _inventory.Pending;
            _shownRounds = _held.Rounds;
            _shownHeld = _held.Slot;
            var weapon = ShownWeapon(content);
            _shownWeapon = weapon.Handle;
            if (!IsStash)
            {
                _cells.Show(_near);
            }

            var usable = InventoryActions.UsableSlots(_inventory, content);
            var packed = 0;
            for (var i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                var container = 0u;
                ItemView item;
                if (i < LeftCells)
                {
                    FillLeft(i, slot, out item, out container);
                    slot.Lock = IsStash ? _inventory.LockOf(slot.Spot.Slot) : StashLock.None;
                    SetActive(slot.Root.gameObject, !IsStash || !item.IsEmpty || slot.Lock != StashLock.None || slot.Spot.Slot < _inventory.OpenUsable);
                }
                else if (slot.Spot.Area == ItemArea.Parts)
                {
                    var place = slot.Spot.Slot;
                    item = InventoryActions.PartOn(content, weapon, place);
                    SetText(slot.Label, !weapon.IsEmpty && InventoryActions.OwnPart(content, weapon.Item, place) >= 0
                        ? "Own " + InventoryActions.PlaceNames[place].ToLowerInvariant()
                        : InventoryActions.PlaceNames[place]);
                    slot.InPack = item.IsEmpty ? InventoryActions.PartsInPack(_inventory, content, weapon, place, out _) : 0;
                    SetActive(slot.Root.gameObject, !weapon.IsEmpty && InventoryActions.PartsFor(content, weapon.Item, place).Any());
                }
                else
                {
                    item = InventoryActions.At(_inventory, slot.Spot);
                    if (slot.Spot.Area == ItemArea.Equipment && slot.Spot.Slot == _held.Slot && !item.IsEmpty &&
                        content.WeaponOf(item.Item) == _held.Weapon)
                    {
                        item.LoadedRounds = _held.Rounds;
                    }
                }

                if (slot.Spot.Area == ItemArea.Backpack)
                {
                    packed += item.IsEmpty ? 0 : 1;
                    SetActive(slot.Root.gameObject, slot.Spot.Slot < usable || !item.IsEmpty);
                }

                Show(content, slot, item, container, now);
            }

            _turned = false;
            ShowTitles(content, packed, usable);
            SetText(_partsTitle, weapon.IsEmpty ? string.Empty : "Parts: " + content.NameOf(weapon.Item));
            if (_hover != null)
            {
                ShowTip(content, _hover);
            }
        }

        /// <summary>The weapon whose places are shown: the one clicked on, else the one in the hands, else the first that takes parts.</summary>
        private ItemView ShownWeapon(ItemContent content)
        {
            var chosen = InventoryActions.OwnWeapon(_inventory, content, _chosen);
            if (!chosen.IsEmpty)
            {
                return chosen;
            }

            for (var i = -1; i < 4; i++)
            {
                var slot = i < 0 ? _held.Slot : i;
                if (slot >= 0 && slot < 4 && TakesParts(content, _inventory.Equipment[slot]))
                {
                    return _inventory.Equipment[slot];
                }
            }

            return default;
        }

        private static bool TakesParts(ItemContent content, in ItemView item) =>
            !item.IsEmpty && content.WeaponOf(item.Item) >= 0 && InventoryActions.PartsFor(content, item.Item, -1).Any();

        private void ShowTitles(ItemContent content, int packed, int usable)
        {
            var waiting = IsWaiting;
            var body = _container != 0u && _inventory.Ground.TryGetValue(_container, out var thing) && thing.Kind == GroundKind.Body;
            var stash = IsStash;
            SetText(_leftTitle, _container == 0u ? "IN REACH" : waiting ? "OPENING..." : body ? "BODY"
                : stash ? $"YOUR STASH  {_near.Count} / {_inventory.OpenUsable}" : "CRATE");
            SetActive(_pageButtons.gameObject, stash && Pages > 1);
            SetText(_leftMore, stash ? Pages > 1 ? $"Page {_page + 1} of {Pages}" : string.Empty
                : _cells.Left > 0 ? $"and {_cells.Left} more"
                : _near.Count > 0 || waiting ? string.Empty
                : _container == 0u ? "Nothing here" : "Empty");
            SetActive(_takeAllButton.gameObject, _loose > 0);

            SetText(_packTitle, $"BACKPACK  {packed} / {usable}");
            var carried = _inventory.CarriedGrams(content);
            var limit = _inventory.LimitGrams(content);
            var share = limit > 0 ? Mathf.Clamp01(carried / (float)limit) : 1f;
            SetText(_weight, $"{InventoryActions.Kilos(carried)} / {InventoryActions.Kilos(limit)}");
            _weight.color = _weightFill.color = share > 0.97f ? Red : share > 0.8f ? Amber : Quiet;
            _weightFill.rectTransform.anchorMax = new Vector2(share, 1f);
        }

        /// <summary>The things of the left side. True when they are not the same as before.</summary>
        private bool FindNear(Vector3 feet, Vector3 eye)
        {
            _nearBefore.Clear();
            _nearBefore.AddRange(_near);
            _near.Clear();
            _loose = 0;
            if (_container != 0u)
            {
                for (var i = 0; _containerSeen && i < _inventory.OpenItems.Count; i++)
                {
                    if (!_inventory.OpenItems[i].IsEmpty)
                    {
                        _near.Add(_inventory.OpenItems[i].Handle);
                    }
                }
            }
            else
            {
                _inventory.FindInReach(feet, eye, _near);
            }

            foreach (var handle in _near)
            {
                _loose += IsStash ? 0 : _container != 0u || _inventory.Ground[handle].Kind == GroundKind.Item ? 1 : 0;
            }

            var same = _near.Count == _nearBefore.Count;
            for (var i = 0; same && i < _near.Count; i++)
            {
                same = _near[i] == _nearBefore[i];
            }

            return !same;
        }

        private void FillLeft(int cell, Slot slot, out ItemView item, out uint container)
        {
            item = default;
            container = 0u;
            if (IsStash)
            {
                slot.Spot = new ItemSpot(ItemArea.Open, _page * LeftCells + cell);
                item = InventoryActions.At(_inventory, slot.Spot);
                return;
            }

            var handle = _cells[cell];
            slot.Spot = new ItemSpot(_container != 0u ? ItemArea.Open : ItemArea.Ground);
            if (handle == 0u)
            {
                return;
            }

            if (_container != 0u)
            {
                for (var i = 0; i < _inventory.OpenItems.Count; i++)
                {
                    if (_inventory.OpenItems[i].Handle == handle)
                    {
                        item = _inventory.OpenItems[i];
                        slot.Spot = new ItemSpot(ItemArea.Open, i);
                        return;
                    }
                }
            }
            else if (_inventory.Ground.TryGetValue(handle, out var thing))
            {
                if (thing.Kind == GroundKind.Item)
                {
                    item = new ItemView { Handle = handle, Item = thing.Item, Quantity = thing.Quantity };
                }
                else
                {
                    container = handle;
                }
            }
        }

        private void Show(ItemContent content, Slot slot, in ItemView item, uint container, float now)
        {
            var before = slot.Item;
            var changed = slot.Handle != (item.IsEmpty ? container : item.Handle) || before.Quantity != item.Quantity || before.Item != item.Item;
            var again = changed || before.LoadedRounds != item.LoadedRounds || before.Durability != item.Durability ||
                        before.Parts.Packed != item.Parts.Packed || slot.DrawnLock != slot.Lock || slot.DrawnInPack != slot.InPack || slot.Version < 0;
            slot.Version = _shownVersion;
            slot.Item = item;
            slot.Container = container;
            if (again)
            {
                Draw(content, slot);
                if (changed && !slot.IsEmpty && now - _openedAt > FadeSeconds && !_turned)
                {
                    slot.PopAt = now;
                }
            }

            var alpha = slot.Handle != 0u && _inventory.IsPending(slot.Handle) ? 0.4f : 1f;
            slot.Icon.color = slot.Count.color = new Color(1f, 1f, 1f, alpha);
            slot.Name.color = new Color(Quiet.r, Quiet.g, Quiet.b, alpha);
        }

        private void Draw(ItemContent content, Slot slot)
        {
            var item = slot.Item;
            var isItem = !item.IsEmpty && content.Catalog.IsItem(item.Item);
            slot.DrawnLock = slot.Lock;
            slot.DrawnInPack = slot.InPack;
            var settings = isItem ? content.Catalog[item.Item] : null;
            var icon = isItem ? IconOf(content, item.Item) : null;
            slot.Icon.sprite = icon;
            slot.Icon.enabled = icon != null;
            SetText(slot.Name, icon != null ? string.Empty
                : isItem ? content.NameOf(item.Item)
                : slot.Container != 0u ? _inventory.Ground[slot.Container].Kind switch
                {
                    GroundKind.Body => "Search\nbody",
                    GroundKind.Stash => "Open\nstash",
                    _ => "Open\ncrate",
                }
                : slot.Lock != StashLock.None ? "Locked"
                : string.Empty);

            // What lies on the ground does not tell how many rounds are in it.
            SetText(slot.Count, !isItem ? slot.InPack > 0 ? "+" + slot.InPack : string.Empty
                : settings.MagazineSize > 0 ? slot.Spot.Area == ItemArea.Ground ? string.Empty : $"{item.LoadedRounds}/{content.Catalog.MagazineSize(item.Item, item.Parts)}"
                : settings.MaxDurability > 0 ? slot.Spot.Area == ItemArea.Ground ? string.Empty
                    : $"{Mathf.CeilToInt(item.Durability * 100f / settings.MaxDurability)}%"
                : item.Quantity > 1 ? item.Quantity.ToString() : string.Empty);

            // With a count in the corner the name keeps to the part above it, smaller where it has to.
            var above = string.IsNullOrEmpty(slot.Count.text) ? 4f : CountLine;
            if (slot.Name.rectTransform.offsetMin.y != above)
            {
                slot.Name.rectTransform.offsetMin = new Vector2(4f, above);
            }

            slot.Stripe.enabled = isItem;
            if (isItem)
            {
                slot.Stripe.color = LootGlow.ColourOf(settings.Category);
            }

            if (slot.Label != null)
            {
                slot.Label.enabled = !isItem || slot.Spot.Area == ItemArea.Equipment && slot.Spot.Slot < 4; // the number of a weapon slot stays
            }
        }

        private Sprite IconOf(ItemContent content, int item)
        {
            if (!_icons.TryGetValue(item, out var sprite))
            {
                var definition = content.Definition(item);
                sprite = definition != null && !string.IsNullOrEmpty(definition.IconId) ? _icon?.Invoke(definition.IconId) : null;
                _icons.Add(item, sprite);
            }

            return sprite;
        }

        // ------------------------------------------------------------------ the pointer

        internal void Pointer(ItemContent content, in Input input, float now)
        {
            var (at, shift) = (input.At, input.Shift);
            var slot = SlotAt(at);
            if (slot != _hover)
            {
                _hover = slot;
                ShowTip(content, slot);
            }

            if (_tip.gameObject.activeSelf)
            {
                Place(_tip, at + new Vector2(18f, -18f) * _canvas.localScale.x * _fit, true);
            }

            var overTakeAll = _takeAllButton.gameObject.activeSelf && Contains(_takeAllButton, at);
            _takeAllBack.color = overTakeAll ? ButtonHover : Button;
            var turn = OverPageButton(at);
            _backBack.color = turn < 0 ? ButtonHover : Button;
            _nextBack.color = turn > 0 ? ButtonHover : Button;
            var wheel = now >= _nextWheel ? input.Wheel : 0;
            if (IsStash && (input.Down && turn != 0 || wheel != 0) && TurnPage(input.Down && turn != 0 ? turn : wheel))
            {
                _nextWheel = now + WheelSeconds; // a trackpad goes on scrolling for a while
                if (!_dragging)
                {
                    return; // the cells show something else from the next frame on
                }
            }

            if (_pressed != null && !input.Held && !input.Up)
            {
                EndDrag(); // it came up while the window was not in front
                _pressed = null;
            }

            if (input.Down)
            {
                EndDrag();
                _pressed = slot != null && !slot.IsEmpty ? slot : null;
                _pressedHandle = _pressed != null ? _pressed.Handle : 0u;
                _pressedAt = at;
                if (overTakeAll)
                {
                    TakeAll(now);
                }
                else if (slot != null && slot.Spot.Area == ItemArea.Parts && slot.IsEmpty)
                {
                    FitFromPack(content, slot);
                }
            }

            if (_pressed != null && (_dragging ? DraggedIn(content).IsEmpty : _pressed.Handle != _pressedHandle))
            {
                EndDrag(); // it is not there any more; something else may be
                _pressed = null;
            }

            if (_pressed != null && !_dragging && _pressed.Container == 0u && (at - _pressedAt).sqrMagnitude > DragPixels * DragPixels)
            {
                BeginDrag(content);
            }

            if (_dragging)
            {
                Place(_ghost, at, false);
            }

            Tint(content, slot, shift);
            if (input.Up)
            {
                Release(content, at, slot, shift, now);
            }

            if (input.Right && !_dragging && slot != null && slot.IsEmpty && slot.Spot.Area == ItemArea.Parts)
            {
                FitFromPack(content, slot);
            }

            if (input.Right && !_dragging && slot != null && !slot.IsEmpty)
            {
                if (shift && slot.Spot.Area == ItemArea.Backpack && slot.Item.Quantity > 1)
                {
                    Send(ItemPlan.Ask(InventoryRequestKind.Split, slot.Item.Handle, slot.Item.Quantity / 2));
                }
                else
                {
                    Quick(content, slot, now);
                }
            }
        }

        private void Release(ItemContent content, Vector2 at, Slot slot, bool shift, float now)
        {
            if (_dragging)
            {
                Send(InventoryActions.Drag(_inventory, content, _dragFrom, DraggedIn(content), TargetAt(at, slot), shift, _shownWeapon));
            }
            else if (_pressed != null && slot == _pressed)
            {
                if (slot.Container != 0u || slot.Handle == _clicked && slot == _clickedSlot && now - _clickedAt < DoubleClickSeconds)
                {
                    Quick(content, slot, now);
                    _clicked = 0u;
                }
                else
                {
                    _clicked = slot.Handle;
                    _clickedSlot = slot;
                    _clickedAt = now;
                    if (slot.Spot.IsOwn && TakesParts(content, slot.Item))
                    {
                        _chosen = slot.Handle;
                        _shownVersion = -1;
                    }
                }
            }

            EndDrag();
            _pressed = null;
        }

        private void Quick(ItemContent content, Slot slot, float now)
        {
            if (slot.Container != 0u)
            {
                OpenContainer(slot.Container, now);
            }
            else
            {
                Send(InventoryActions.Transfer(_inventory, content, slot.Spot, slot.Item, _containerSeen, _held.Slot, _shownWeapon));
            }
        }

        /// <summary>A click on an empty place: the first part in the backpack that goes there.</summary>
        private void FitFromPack(ItemContent content, Slot slot)
        {
            var weapon = InventoryActions.OwnWeapon(_inventory, content, _shownWeapon);
            if (InventoryActions.PartsInPack(_inventory, content, weapon, slot.Spot.Slot, out var part) > 0)
            {
                Send(InventoryActions.Fit(_inventory, content, new ItemSpot(ItemArea.Backpack), part, _shownWeapon));
            }
        }

        private void Keys(ItemContent content, in Input input, float now)
        {
            if (input.TakeAll)
            {
                TakeAll(now);
            }

            if (_hover == null || _hover.Item.IsEmpty || _dragging)
            {
                return;
            }

            if (input.Drop)
            {
                Send(InventoryActions.Drag(_inventory, content, _hover.Spot, _hover.Item, new ItemSpot(ItemArea.Ground), input.Shift));
            }

            if (input.WeaponSlot > 0)
            {
                Send(InventoryActions.Drag(_inventory, content, _hover.Spot, _hover.Item,
                    new ItemSpot(ItemArea.Equipment, input.WeaponSlot - 1), false, _shownWeapon));
            }
        }

        /// <summary>Everything on the left that fits. With only bodies and crates there it opens the first.</summary>
        internal void TakeAll(float now)
        {
            if (_container != 0u)
            {
                if (_containerSeen && !IsStash)
                {
                    _looter.Start(_container, now, keepOpen: true);
                }

                return;
            }

            if (_loose == 0 && _near.Count > 0)
            {
                OpenContainer(_near[0], now);
                return;
            }

            _takeAll.Clear();
            foreach (var handle in _near)
            {
                if (_inventory.Ground.TryGetValue(handle, out var thing) && thing.Kind == GroundKind.Item)
                {
                    _takeAll.Enqueue(handle);
                }
            }
        }

        internal void TakeNext(float now)
        {
            if (_takeAll.Count == 0 || now < _nextTake)
            {
                return;
            }

            var handle = _takeAll.Peek();
            if (!_near.Contains(handle) || _inventory.IsPending(handle))
            {
                _takeAll.Dequeue(); // gone, out of reach, or asked for already
            }
            else if (_inventory.Request(InventoryRequestKind.Pickup, handle))
            {
                _takeAll.Dequeue();
                _nextTake = now + TakeSeconds;
            }
        }

        private void Send(in ItemPlan plan)
        {
            if (!plan.Send(_inventory) && plan.Reason != InventoryError.None)
            {
                if (plan.Reason == InventoryError.DoesNotFit || plan.Reason == InventoryError.NothingToDo && plan.Weapon != 0u)
                {
                    TellOfParts((InventoryReply)plan.Reason);
                    return;
                }

                Refused?.Invoke((InventoryReply)plan.Reason);
            }
        }

        /// <summary>Beside the board means away with it; on the left the first place that fits; a gap in the middle nothing.</summary>
        private ItemSpot TargetAt(Vector2 at, Slot slot)
        {
            if (slot != null && slot.Spot.Slot >= 0)
            {
                return slot.Spot;
            }

            if (Contains(_leftPanel, at))
            {
                return new ItemSpot(_container != 0u ? ItemArea.Open : ItemArea.Ground);
            }

            return new ItemSpot(Contains(_packPanel, at) ? ItemArea.Backpack : Contains(_board, at) ? ItemArea.None : ItemArea.Ground);
        }

        internal Slot SlotAt(Vector2 at)
        {
            foreach (var slot in _slots)
            {
                if (slot.Root.gameObject.activeSelf && Contains(slot.Root, at))
                {
                    return slot;
                }
            }

            return null;
        }

        private static bool Contains(RectTransform rect, Vector2 at) => RectTransformUtility.RectangleContainsScreenPoint(rect, at, null);

        /// <summary>What is being dragged as it is now; empty when it is not where it was any more.</summary>
        private ItemView DraggedIn(ItemContent content)
        {
            var item = _dragFrom.Area == ItemArea.Parts
                ? InventoryActions.PartOn(content, InventoryActions.OwnWeapon(_inventory, content, _pressedHandle), _dragFrom.Slot)
                : _dragFrom.Area != ItemArea.Ground ? InventoryActions.At(_inventory, _dragFrom)
                : _inventory.Ground.TryGetValue(_pressedHandle, out var thing)
                    ? new ItemView { Handle = thing.Handle, Item = thing.Item, Quantity = thing.Quantity }
                    : default;
            return item.Handle == _pressedHandle ? item : default;
        }

        /// <summary>-1 = back, 1 = next, 0 = neither.</summary>
        private int OverPageButton(Vector2 at) =>
            !_pageButtons.gameObject.activeSelf ? 0 : Contains(_backBack.rectTransform, at) ? -1 : Contains(_nextBack.rectTransform, at) ? 1 : 0;

        private void BeginDrag(ItemContent content)
        {
            _dragging = true;
            _dragFrom = _pressed.Spot;
            var icon = IconOf(content, _pressed.Item.Item);
            _ghostIcon.sprite = icon;
            _ghostIcon.enabled = icon != null;
            _ghostText.text = icon != null ? string.Empty : content.NameOf(_pressed.Item.Item);
            _ghost.gameObject.SetActive(true);
            _tip.gameObject.SetActive(false);
        }

        private void EndDrag()
        {
            _dragging = false;
            _ghost.gameObject.SetActive(false);
        }

        // While dragging, the worn slots that would take the item are green; the one under the pointer is red when it would not.
        private void Tint(ItemContent content, Slot over, bool shift)
        {
            foreach (var slot in _slots)
            {
                var colour = slot == over ? Hover : slot.Spot.IsOwn && _shownWeapon != 0u && slot.Item.Handle == _shownWeapon ? ChosenBack : Plain;
                if (_dragging && (slot.Spot.Area != _dragFrom.Area || slot.Spot.Slot != _dragFrom.Slot) && (slot == over || slot.Spot.Area == ItemArea.Equipment || slot.Spot.Area == ItemArea.Parts))
                {
                    var plan = InventoryActions.Drag(_inventory, content, _dragFrom, DraggedIn(content), slot.Spot, shift, _shownWeapon);
                    colour = plan.Valid ? Good : slot == over && plan.Reason != InventoryError.None ? Bad : colour;
                }

                if (slot.Back.color != colour)
                {
                    slot.Back.color = colour;
                }
            }
        }

        private void ShowTip(ItemContent content, Slot slot)
        {
            var show = slot != null && !slot.Item.IsEmpty && !_dragging && content.Catalog.IsItem(slot.Item.Item);
            var locked = slot != null && slot.Lock != StashLock.None && !_dragging;
            SetActive(_tip.gameObject, show || locked);
            if (locked)
            {
                SetText(_tipName, "Something is in here");
                SetText(_tipText, InventoryActions.Describe(slot.Lock));
                return;
            }

            if (slot != null && slot.Spot.Area == ItemArea.Parts && slot.Item.IsEmpty && !_dragging)
            {
                SetActive(_tip.gameObject, true);
                _tip.sizeDelta = new Vector2(330f, 142f);
                ShowEmptyPlace(content, slot.Spot.Slot);
                return;
            }

            if (!show)
            {
                return;
            }

            var item = slot.Item;
            var settings = content.Catalog[item.Item];
            _tip.sizeDelta = new Vector2(330f, settings.PartNumber > 0 || !item.Parts.IsEmpty ? 206f : 142f);
            SetText(_tipName, item.Quantity > 1 ? $"{content.NameOf(item.Item)}  x{item.Quantity}" : content.NameOf(item.Item));
            // What lies on the ground tells neither its rounds nor its condition.
            var about = slot.Spot.Area == ItemArea.Ground && (settings.Category == ItemCategory.Weapon || settings.MaxDurability > 0)
                ? string.Empty
                : InventoryActions.Describe(content, item);
            var weight = InventoryActions.Weight((long)settings.WeightGrams * item.Quantity + InventoryActions.PartGrams(content, item.Parts));
            var hint = slot.Spot.Area == ItemArea.Parts ? "Right-click: take off"
                : !slot.Spot.IsOwn ? "Right-click: take"
                : _containerSeen ? "Right-click: put in"
                : slot.Spot.Area == ItemArea.Equipment ? "Right-click: take off"
                : settings.PartNumber > 0 ? "Right-click: put on the weapon"
                : InventoryActions.CanUse(settings) ? "Right-click: use"
                : settings.EquipSlots != EquipSlotFlags.None ? "Right-click: wear"
                : "G: drop";
            SetText(_tipText, about.Length > 0 ? $"{weight}\n{about}\n{hint}" : $"{weight}\n{hint}");
        }

        private void ShowEmptyPlace(ItemContent content, int place)
        {
            var weapon = InventoryActions.OwnWeapon(_inventory, content, _shownWeapon);
            var own = weapon.IsEmpty ? -1 : InventoryActions.OwnPart(content, weapon.Item, place);
            var now = own >= 0 ? $"Its own: {content.NameOf(own)}" : "Nothing is on it";
            SetText(_tipName, InventoryActions.PlaceNames[place]);
            if (InventoryActions.PartsInPack(_inventory, content, weapon, place, out var part) > 0)
            {
                SetText(_tipText, $"{now}\nIn your backpack: {content.NameOf(part.Item)}\nClick: put it on");
                return;
            }

            var fits = weapon.IsEmpty ? string.Empty
                : string.Join(", ", InventoryActions.PartsFor(content, weapon.Item, place).Select(content.NameOf));
            SetText(_tipText, $"{now}\nWhat goes here: {fits}");
        }

        private void Place(RectTransform rect, Vector2 at, bool inside)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvas, at, null, out var local))
            {
                return;
            }

            if (inside)
            {
                var area = _canvas.rect;
                local.x = Mathf.Min(local.x, area.xMax - rect.sizeDelta.x * _fit);
                local.y = Mathf.Max(local.y, area.yMin + rect.sizeDelta.y * _fit);
            }

            rect.anchoredPosition = local;
        }

        private void Animate(float now)
        {
            var t = Mathf.Clamp01((now - _openedAt) / FadeSeconds);
            t = 1f - (1f - t) * (1f - t);
            _group.alpha = t;

            // Smaller where the window is narrow, larger (if there is room) where it is so low that the text gets too small.
            var area = _canvas.rect.size;
            _fit = Mathf.Min(area.x / (_board.sizeDelta.x + 40f), area.y / (_board.sizeDelta.y + 120f), Mathf.Max(1f, 0.8f / _canvas.localScale.y));
            _board.localScale = Vector3.one * (_fit * Mathf.Lerp(0.96f, 1f, t));
            _tip.localScale = _ghost.localScale = Vector3.one * _fit;
            foreach (var slot in _slots)
            {
                if (slot.PopAt < 0f)
                {
                    continue;
                }

                var pop = Mathf.Clamp01((now - slot.PopAt) / PopSeconds);
                slot.Icon.rectTransform.localScale = slot.Name.rectTransform.localScale = Vector3.one * (1f + 0.22f * (1f - pop) * (1f - pop));
                if (pop >= 1f)
                {
                    slot.PopAt = -1f;
                }
            }
        }

        private static void SetText(Text text, string value)
        {
            if (text.text != value)
            {
                text.text = value;
            }
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }
    }
}
