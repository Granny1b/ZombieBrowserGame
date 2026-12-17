using System;
using System.Linq;
using Game.DevTools.Editor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Inventory.Editor
{
    /// <summary>Asks for the name of a new loot list inside the window. Answers with an id that is free.</summary>
    internal static class LootNameQuestion
    {
        public static void Ask(VisualElement host, string title, string button, string start, Action<string> done)
        {
            var field = new TextField { value = start };
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            problem.style.whiteSpace = WhiteSpace.Normal;

            void Answer()
            {
                var id = LootTableEdits.IdOf(field.value);
                problem.text = LootTableEdits.ProblemWithId(id, ItemContentGenerator.FindTables().Select(t => t.Id));
                if (string.IsNullOrEmpty(problem.text))
                {
                    host.Clear();
                    done(id);
                }
            }

            field.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    e.StopPropagation();
                    Answer();
                }
                else if (e.keyCode == KeyCode.Escape)
                {
                    host.Clear();
                }
            }, TrickleDown.TrickleDown);

            var box = ToolUi.Section(title, "Type a name, for example: Police station");
            box.Add(field);
            box.Add(problem);
            box.Add(ToolUi.Row(ToolUi.Button(button, Answer, primary: true), ToolUi.Button("Cancel", host.Clear)));
            host.Clear();
            host.Add(box);
            field.schedule.Execute(() => field.Focus());
        }
    }
}
