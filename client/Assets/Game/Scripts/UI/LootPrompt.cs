using Game.Inventory;
using Game.Net;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.UI
{
    /// <summary>
    /// The smallest way to use items until the inventory screen of round 3: F picks up what the player looks at or empties
    /// a body or crate, G throws the weapon in the hands away. Gives the HUD two texts.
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

        /// <summary>What F does now; empty = nothing in reach.</summary>
        public string Prompt { get; private set; } = string.Empty;

        /// <summary>The server's last refusal, for a moment.</summary>
        public string Notice { get; private set; } = string.Empty;

        public void Update(IPlayerMotorView motor, Camera camera, float now)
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
            var active = keyboard != null && Cursor.lockState == CursorLockMode.Locked;
            if (_inventory.TryFindTarget(state.Position, eye, look, out var target))
            {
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
            GroundKind.Body => "[F]  Take everything that fits",
            GroundKind.Crate => thing.Quantity > 0 ? "[F]  Empty the crate" : "The crate is empty",
            _ => thing.Quantity > 1 ? $"[F]  {content.NameOf(thing.Item)} x{thing.Quantity}" : $"[F]  {content.NameOf(thing.Item)}",
        };

        /// <summary>A refusal in the player's words; empty when there is nothing to say.</summary>
        public static string NoticeFor(InventoryReply reply) => reply switch
        {
            InventoryReply.Done => string.Empty,
            InventoryReply.TooFar => "Too far away",
            InventoryReply.Dead => string.Empty,
            InventoryReply.TooFast => "Not so fast",
            (InventoryReply)InventoryError.TooHeavy => "Too heavy",
            (InventoryReply)InventoryError.NoSpace => "No room in the backpack",
            (InventoryReply)InventoryError.ItemGone => "It is gone",
            _ => "That does not work",
        };

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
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
            Prompt = string.Empty;
        }
    }
}
