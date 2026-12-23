using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// A server's way to its weapon numbers before it opens its port (ADR 040): asks until there is an answer, and gives up
    /// after a while, because a game with the build's numbers is better than none; not soon, because after a restart of the
    /// machine the API may need longer than the game, and nobody can join without it anyway. What it ends with is told to
    /// every client (<see cref="RunningWeapons.Version"/>), so the two never differ.
    /// </summary>
    public sealed class ServerWeaponStart
    {
        public const float PauseSeconds = 2f, GiveUpSeconds = 180f;

        private readonly WeaponVersionLoader _loader;
        private readonly long _version;
        private float _since = -1f, _next;
        private bool _isAsking, _isDone;

        public ServerWeaponStart(WeaponVersionLoader loader, long version) => (_loader, _version) = (loader, version);

        /// <returns>True once: the numbers are settled, start the server.</returns>
        public bool Tick(float now)
        {
            if (_since < 0f)
            {
                _since = _next = now;
            }

            if (!_isDone && !_isAsking && now >= _next)
            {
                _isAsking = true;
                _loader.Load(_version, result =>
                {
                    _isAsking = false;
                    _next = now + PauseSeconds; // from the question: the clock is read in Tick only
                    _isDone |= result != WeaponVersionResult.NoAnswer;
                    if (result == WeaponVersionResult.Refused)
                    {
                        GiveUp("that version cannot be used");
                    }
                });
            }

            if (!_isDone && now - _since >= GiveUpSeconds)
            {
                _isDone = true;
                _loader.Cancel(); // the port opens now: no other numbers after this
                GiveUp($"the API gave no version for {GiveUpSeconds:0} s");
            }

            return _isDone;
        }

        private static void GiveUp(string why)
        {
            RunningWeapons.UseBuild();
            Debug.LogError($"[Content] THIS SERVER PLAYS WITH THE WEAPON NUMBERS OF ITS BUILD: {why}");
        }
    }
}
