using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// Every field of the weapon as it is in the file, for what the other pages do not show. Not the weapon's own inspector:
    /// that one would let the id be changed.
    /// </summary>
    internal sealed class AllValuesTab : WeaponTab
    {
        private SerializedObject _serialized;

        public AllValuesTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        public override void Leave()
        {
            Root.Unbind();
            _serialized?.Dispose();
            _serialized = null;
        }

        protected override void Build()
        {
            var page = Scroll();
            var box = ToolUi.Section("All values", "For experts. These are the numbers of the game itself: milliseconds, centimetres, " +
                "thousandths (1000 = 100 %) and hundredths of a health point. The other pages show most of them in simple units.");
            _serialized = new SerializedObject(Weapon);
            var property = _serialized.GetIterator();
            for (var first = true; property.NextVisible(first); first = false)
            {
                if (property.propertyPath == "m_Script")
                {
                    continue;
                }

                // The id is forever, and a type has to change together with the place where the weapon is carried.
                var field = new PropertyField(property.Copy());
                field.SetEnabled(property.propertyPath != nameof(WeaponDefinition.Id) && property.propertyPath != nameof(WeaponDefinition.Class) &&
                                 property.propertyPath != nameof(WeaponDefinition.Slot));
                box.Add(field);
            }

            page.Add(box);
            Root.Bind(_serialized);
            Root.TrackSerializedObjectValue(_serialized, _ =>
            {
                WeaponItemSync.Sync(Weapon);
                Window.Refresh();
            });
        }
    }
}
