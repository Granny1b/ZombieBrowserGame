using Game.Net;
using Game.Net.Combat;

namespace Game.Player
{
    /// <summary>What decides whether the player may look the weapon over now.</summary>
    public struct WeaponInspectInput
    {
        /// <summary>The key went down since the last frame.</summary>
        public bool Pressed;

        /// <summary>Catalog index of the weapon in the hands (-1 = none).</summary>
        public int WeaponIndex;

        /// <summary>The weapon rests and its player does nothing with it (<see cref="WeaponInspect.AtRest"/>).</summary>
        public bool AtRest;

        /// <summary>The mouse buttons, before the simulation has them.</summary>
        public bool Aims, Fires;

        public bool ScreenOpen;
        public bool Dead;
        public int HealthCentiHp;

        /// <summary>How long it takes with this weapon (its feel); 0 = never.</summary>
        public float Seconds;
    }

    /// <summary>
    /// Looking the weapon over (V; ADR 046, K6). It starts only with the weapon at rest, and whatever happens ends it at once.
    /// Only the player's own picture: nothing of it is sent. <c>default</c> = not looking.
    /// </summary>
    public struct WeaponInspect
    {
        private bool _on;
        private float _time;
        private int _weapon;
        private int _health;

        /// <summary>One frame; how far it is, 0..1, or -1 when the player does not look it over.</summary>
        public float Step(in WeaponInspectInput input, float dt)
        {
            var may = input.WeaponIndex >= 0 && input.AtRest && !input.Aims && !input.Fires && !input.ScreenOpen && !input.Dead && input.Seconds > 0f;
            var starts = !_on && input.Pressed && may;
            var ends = _on && (!may || input.Pressed || input.WeaponIndex != _weapon || input.HealthCentiHp < _health);
            _health = input.HealthCentiHp;
            if (starts)
            {
                (_on, _time, _weapon) = (true, 0f, input.WeaponIndex);
            }
            else if (_on)
            {
                _time += dt;
                _on = !ends && _time < input.Seconds;
            }

            return _on ? _time / input.Seconds : -1f;
        }

        public static bool AtRest(in MotorState state) =>
            state.Armed && state.Weapon.Phase == WeaponPhase.Ready && state.Weapon.TimersAtRest && !state.Aiming && !state.Sprinting && state.VaultTicksLeft == 0;
    }
}
