using System.Collections.Generic;

namespace Game.Inventory
{
    /// <summary>
    /// Empties a body or crate, for the bots and for "take all" on the inventory screen: opens it, asks for one item after
    /// the other, and closes it when nothing more fits.
    /// </summary>
    public sealed class ContainerLooter
    {
        /// <summary>Below the server's limit of 10 requests per second.</summary>
        private const float RequestSeconds = 0.12f;

        private const float GiveUpSeconds = 8f;

        private readonly ClientInventory _inventory;
        private readonly HashSet<uint> _refused = new HashSet<uint>();
        private float _next;
        private float _giveUp;
        private bool _opened;
        private bool _keepOpen;

        public ContainerLooter(ClientInventory inventory)
        {
            _inventory = inventory;
            inventory.Answered += OnAnswered;
        }

        /// <summary>The body or crate it works on, 0 = none.</summary>
        public uint Handle { get; private set; }

        /// <summary>Something did not fit: worth telling the player once.</summary>
        public InventoryReply LastRefusal { get; private set; }

        /// <summary><paramref name="keepOpen"/>: somebody else opened it and closes it.</summary>
        public void Start(uint handle, float now, bool keepOpen = false)
        {
            var open = _inventory.OpenHandle == handle && !_inventory.IsPending(handle);
            if (Handle != 0u || !open && !_inventory.Request(InventoryRequestKind.Open, handle))
            {
                return;
            }

            Handle = handle;
            LastRefusal = InventoryReply.Done;
            _refused.Clear();
            _opened = open;
            _keepOpen = keepOpen;
            _next = now;
            _giveUp = now + GiveUpSeconds;
        }

        public void Stop()
        {
            if (Handle != 0u && !_keepOpen && _inventory.OpenHandle == Handle)
            {
                _inventory.Request(InventoryRequestKind.Close, Handle);
            }

            Handle = 0u;
        }

        /// <summary>True in the moment it is done with a container.</summary>
        public bool Update(float now)
        {
            if (Handle == 0u)
            {
                return false;
            }

            if (_inventory.OpenHandle != Handle)
            {
                if (_opened || now > _giveUp)
                {
                    Handle = 0u; // empty and gone, out of reach, or never opened
                    return true;
                }

                return false;
            }

            _opened = true;
            if (now < _next)
            {
                return false;
            }

            var busy = false;
            foreach (var item in _inventory.OpenItems)
            {
                if (item.IsEmpty || _refused.Contains(item.Handle))
                {
                    continue;
                }

                busy = true;
                if (_inventory.Request(InventoryRequestKind.Pickup, item.Handle))
                {
                    _next = now + RequestSeconds;
                    return false;
                }
            }

            if (busy && now < _giveUp)
            {
                return false; // waiting for answers
            }

            Stop();
            return true;
        }

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
        {
            if (Handle == 0u)
            {
                return;
            }

            if (request.Kind == InventoryRequestKind.Open && request.Handle == Handle && reply != InventoryReply.Done)
            {
                LastRefusal = reply;
                Handle = 0u;
            }
            else if (request.Kind == InventoryRequestKind.Pickup && reply != InventoryReply.TooFast)
            {
                // Done can also mean a part of a stack: the rest did not fit.
                _refused.Add(request.Handle);
                if (reply != InventoryReply.Done)
                {
                    LastRefusal = reply;
                }
            }
        }
    }
}
