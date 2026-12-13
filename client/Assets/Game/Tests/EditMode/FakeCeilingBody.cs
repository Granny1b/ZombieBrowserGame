using System.Collections.Generic;
using Game.Player;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Test body (ADR 003 step S8): flat ground at y = 0 like <see cref="FlatGround"/>, plus a ceiling of
    /// <see cref="CeilingHeight"/> wherever <see cref="IsUnderCeiling"/> says so. The ceiling only limits
    /// <see cref="CanOccupy"/> (the stand-up check), not movement, so crouched players walk under it and out again. It
    /// records the shapes it was given, so tests can check that a step sets the state's capsule first.
    /// </summary>
    public sealed class FakeCeilingBody : IMotorBody
    {
        public float CeilingHeight = 1.3f;

        /// <summary>Default: under the ceiling for 0 &lt;= x &lt; 10 (a tunnel along z).</summary>
        public System.Func<Vector3, bool> IsUnderCeiling = feet => feet.x >= 0f && feet.x < 10f;

        /// <summary>Every <see cref="SetShape"/> call (height, radius), in order. Off unless <see cref="RecordShapes"/>.</summary>
        public readonly List<Vector2> Shapes = new List<Vector2>();

        public bool RecordShapes;
        public int StandUpChecks;
        public int BlockedStandUps;

        /// <summary>The height of the newest shape (the controller's capsule).</summary>
        public float Height { get; private set; }

        public Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded) =>
            FlatGround.Instance.Move(from, displacement, out grounded);

        public void SetShape(float height, float radius)
        {
            Height = height;
            if (RecordShapes)
            {
                Shapes.Add(new Vector2(height, radius));
            }
        }

        public bool CanOccupy(Vector3 feet, float height, float radius)
        {
            StandUpChecks++;
            var fits = !IsUnderCeiling(feet) || feet.y + height <= CeilingHeight;
            if (!fits)
            {
                BlockedStandUps++;
            }

            return fits;
        }
    }
}
