using System;
using Game.Inventory;
using Game.Net;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.UI
{
    /// <summary>
    /// Items without the inventory screen: F picks up what the player looks at or opens a body or crate, G throws the weapon
    /// in the hands away. Gives the HUD two texts.
    /// </summary>
    public sealed class LootPrompt
    {
        private const float NoticeSeconds = 2.5f;

        private readonly ClientInventory _inventory;
        private readonly ContainerLooter _looter;
        private uint _shownHandle;
        private int _shownQuantity;
        private float _noticeUntil;

        public LootPrompt(ClientInventory inventory)
        {
            _inventory = inventory;
            _looter = new ContainerLooter(inventory);
            inventory.Answered += OnAnswered;
        }

        /// <summary>Opens a body or crate on the inventory screen; without one F empties it.</summary>
        public Action<uint, float> OpenContainer { get; set; }

        /// <summary>Empties bodies and crates; the inventory screen's "take all" uses the same one.</summary>
        public ContainerLooter Looter => _looter;

        /// <summary>What F does now; empty = nothing in reach.</summary>
        public string Prompt { get; private set; } = string.Empty;

        /// <summary>F picks something up or opens it now. Not for an empty crate.</summary>
        public bool UsesKey { get; private set; }

        /// <summary>The server's last refusal, for a moment.</summary>
        public string Notice { get; private set; } = string.Empty;

        /// <summary>
        /// Whether the player means this thing and not something else in reach: it is under the crosshair, or in front of them
        /// however low it stands.
        /// </summary>
        public static bool IsLookedAt(Vector3 eye, Vector3 look, Vector3 at)
        {
            var to = at - eye;
            return Vector3.Dot(to.normalized, look.normalized) > 0.9f ||
                   Vector2.Dot(new Vector2(to.x, to.z).normalized, new Vector2(look.x, look.z).normalized) > 0.8f;
        }

        /// <param name="keys">False: the inventory screen has the keys.</param>
        /// <param name="atMission">
        /// F also does a mission's step here. Then it is for things only while the player looks at them: a crate behind the
        /// player that does not fit into the backpack would keep them from the mission.
        /// </param>
        public void Update(IPlayerMotorView motor, Camera camera, bool keys, bool atMission, float now)
        {
            if (Notice.Length > 0 && now > _noticeUntil)
            {
                Notice = string.Empty;
            }

            var content = ItemContent.Active;
            if (motor == null || camera == null || content == null)
            {
                _looter.Stop();
                Clear();
                return;
            }

            if (_looter.Handle != 0u)
            {
                _looter.Update(now);
            }

            var state = motor.State;
            var look = camera.transform.forward;
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var keyboard = Keyboard.current;
            var active = keys && keyboard != null && Cursor.lockState == CursorLockMode.Locked;
            if (_inventory.TryFindTarget(state.Position, eye, look, out var target) && (!atMission || IsLookedAt(eye, look, target.Position)))
            {
                UsesKey = target.Quantity > 0;
                if (target.Handle != _shownHandle || target.Quantity != _shownQuantity)
                {
                    _shownHandle = target.Handle;
                    _shownQuantity = target.Quantity;
                    Prompt = PromptFor(content, target);
                }

                if (active && keyboard.fKey.wasPressedThisFrame && target.Quantity > 0)
                {
                    if (target.Kind == GroundKind.Item)
                    {
                        _inventory.Request(InventoryRequestKind.Pickup, target.Handle);
                    }
                    else if (OpenContainer != null)
                    {
                        OpenContainer(target.Handle, now);
                    }
                    else
                    {
                        _looter.Start(target.Handle, now);
                    }
                }
            }
            else
            {
                Clear();
            }

            if (active && keyboard.gKey.wasPressedThisFrame && state.Armed)
            {
                _inventory.Request(InventoryRequestKind.Drop, _inventory.Equipment[state.Weapon.Slot].Handle);
            }
        }

        public static string PromptFor(ItemContent content, in GroundView thing) => thing.Kind switch
        {
            GroundKind.Body => "[F]  Search the body",
            GroundKind.Stash => "[F]  Open your stash",
            GroundKind.Crate => thing.Quantity > 0 ? "[F]  Open the crate" : "The crate is empty",
            _ => thing.Quantity > 1 ? $"[F]  {content.NameOf(thing.Item)} x{thing.Quantity}" : $"[F]  {content.NameOf(thing.Item)}",
        };

        /// <summary>A refusal in the player's words; empty when there is nothing to say.</summary>
        public static string NoticeFor(InventoryReply reply) => reply switch
        {
            InventoryReply.Done => string.Empty,
            InventoryReply.TooFar => "Too far away",
            InventoryReply.Dead => string.Empty,
            InventoryReply.TooFast => "Not so fast",
            InventoryReply.NotInSafeZone => "Your stash only opens in a safe zone",
            InventoryReply.StashClosed => "The stash is closed for a moment. Nothing is lost",
            InventoryReply.UseStarted => string.Empty,
            InventoryReply.NothingToGain => "Nothing to gain",
            InventoryReply.Busy => "Already using something",
            InventoryReply.WeaponBusy => "Not while the weapon is busy",
            InventoryReply.PartsOff => "Parts cannot be changed right now. Nothing is lost",
            (InventoryReply)InventoryError.TooHeavy => "Too heavy",
            (InventoryReply)InventoryError.NoSpace => "No room for it",
            (InventoryReply)InventoryError.ItemGone => "It is gone",
            (InventoryReply)InventoryError.WrongSlot => "It does not fit there",
            (InventoryReply)InventoryError.DoesNotFit => "It does not fit on this weapon",
            (InventoryReply)InventoryError.StackFull => "That stack is full",
            (InventoryReply)InventoryError.SlotOccupied => "Something is there already",
            (InventoryReply)InventoryError.NothingToDo => string.Empty,
            _ => "That does not work",
        };

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount) => Tell(reply);

        /// <summary>Shows why something did not work, for a moment.</summary>
        public void Tell(InventoryReply reply)
        {
            var notice = NoticeFor(reply);
            if (notice.Length > 0)
            {
                Notice = notice;
                _noticeUntil = Time.unscaledTime + NoticeSeconds;
            }
        }

        private void Clear()
        {
            _shownHandle = 0u;
            UsesKey = false;
            Prompt = string.Empty;
        }
    }
}
