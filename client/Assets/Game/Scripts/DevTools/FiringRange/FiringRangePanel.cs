using System.Collections.Generic;
using System.Globalization;
using Game.Net;
using Game.Net.Combat;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.DevTools
{
    /// <summary>
    /// What the firing range counted, on the left of the screen: the shots, the last kill beside what the weapon should do on
    /// paper, and the way the shots climbed beside the weapon's pattern. Texts change only when a number did.
    /// </summary>
    public sealed class FiringRangePanel : IHudPart
    {
        private const float Width = 400f;
        private const float Line = 25f;
        private const float Trace = 190f;
        private const int Dots = 40;
        private static readonly Color Pattern = new Color(0.62f, 0.66f, 0.68f, 0.9f);

        private Font _font;
        private RectTransform _panel;
        private Text _killHead, _title, _shots, _parts, _pellets, _damage, _killTitle, _killShots, _killTime, _target, _armor, _scale;
        private RectTransform _plot;
        private readonly List<Image> _pattern = new List<Image>();
        private readonly List<Image> _trace = new List<Image>();
        private int _shownVersion = -1;
        private int _shownHealth = -1;
        private string _shownArmor;

        public void Build(HudContext context)
        {
            _font = context.Font;
            _panel = Rect("Panel", context.Under, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 40f), new Vector2(Width, 640f));
            var back = Img("Back", _panel, new Color(UiKit.Panel.r, UiKit.Panel.g, UiKit.Panel.b, 0.82f));
            Stretch(back.rectTransform, 0f);

            var y = -14f;
            _title = Text(ref y, 22, UiKit.Amber);
            _shots = Text(ref y, 18, Color.white);
            _parts = Text(ref y, 18, Color.white);
            _pellets = Text(ref y, 18, Color.white);
            _damage = Text(ref y, 18, Color.white);
            y -= 10f;
            _killTitle = Text(ref y, 18, UiKit.Amber);
            var head = Text(ref y, 15, UiKit.Quiet);
            _killHead = head;
            _killShots = Text(ref y, 18, Color.white);
            _killTime = Text(ref y, 18, Color.white);
            y -= 4f;
            _target = Text(ref y, 18, Color.white);
            y -= 10f;
            var traceTitle = Text(ref y, 15, UiKit.Quiet);
            traceTitle.text = "How the shots climbed";

            _plot = Rect("Plot", _panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, y - 2f), new Vector2(Trace, Trace));
            Stretch(Img("Paper", _plot, new Color(0f, 0f, 0f, 0.35f)).rectTransform, 0f);
            Fill(_pattern, Pattern, 9f);
            Fill(_trace, UiKit.Amber, 5f);
            var beside = y - 4f;
            Key(Pattern, 9f, "the weapon's pattern", ref beside);
            Key(UiKit.Amber, 5f, "your shots", ref beside);
            beside -= 6f;
            Note(new Vector2(16f + Trace + 14f, beside), "Apart = your mouse:\npull down and the\namber dots stay low.");
            _scale = Note(new Vector2(16f + Trace + 14f, y - Trace + 22f), string.Empty);
            y -= Trace + 12f;

            _armor = Text(ref y, 18, Color.white);
            Text(ref y, 18, Color.white).text = "K   start over";
            y -= 4f;
            Note(new Vector2(16f, y), "* every shot in the body, same weapon, distance, armour.\nNo network delay here: online others see you later.");
            y -= 44f;
            _panel.sizeDelta = new Vector2(Width, -y + 8f);
            _panel.gameObject.SetActive(false);
        }

        private Text Text(ref float y, int size, Color colour)
        {
            var text = Label("Line", _panel, size, TextAnchor.MiddleLeft, colour, _font);
            Put(text, new Vector2(16f, y), new Vector2(Width - 32f, Line));
            y -= Line;
            return text;
        }

        private Text Note(Vector2 at, string words)
        {
            var text = Label("Note", _panel, 14, TextAnchor.UpperLeft, UiKit.Quiet, _font);
            Put(text, at, new Vector2(Width - at.x - 10f, Line));
            text.text = words;
            return text;
        }

        private static void Put(Text text, Vector2 at, Vector2 size)
        {
            var rect = text.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = at;
            rect.sizeDelta = size;
        }

        private void Key(Color colour, float size, string words, ref float y)
        {
            var dot = Img("Dot", _panel, colour).rectTransform;
            dot.anchorMin = dot.anchorMax = new Vector2(0f, 1f);
            dot.anchoredPosition = new Vector2(16f + Trace + 20f, y - 9f);
            dot.sizeDelta = new Vector2(size, size);
            Note(new Vector2(16f + Trace + 32f, y), words);
            y -= 22f;
        }

        private void Fill(List<Image> dots, Color colour, float size)
        {
            for (var i = 0; i < Dots; i++)
            {
                var dot = Img("Dot", _plot, colour);
                dot.rectTransform.sizeDelta = new Vector2(size, size);
                dot.enabled = false;
                dots.Add(dot);
            }
        }

        /// <summary>Three columns in one line of text would not line up, so the numbers have labels of their own.</summary>
        private void Column(Text line, string name, string measured, string paper)
        {
            line.text = name;
            Cell(line, 0, measured);
            Cell(line, 1, paper);
        }

        private void Cell(Text line, int column, string words)
        {
            Text cell;
            if (line.transform.childCount > column)
            {
                cell = line.transform.GetChild(column).GetComponent<Text>();
            }
            else
            {
                cell = Label("Cell", line.transform, line.fontSize, TextAnchor.MiddleLeft, line.color, _font);
                Put(cell, new Vector2(140f + 115f * column, 0f), new Vector2(110f, Line));
            }

            cell.text = words;
        }

        public void Update(in HudFrame frame)
        {
            var range = FiringRange.Current;
            var targets = range != null ? range.Targets : null;
            var shown = targets != null && frame.IsAlive;
            if (_panel.gameObject.activeSelf != shown)
            {
                _panel.gameObject.SetActive(shown);
            }

            if (!shown)
            {
                return;
            }

            var keys = Keyboard.current;
            if (frame.KeysAreFree && keys != null)
            {
                if (keys.jKey.wasPressedThisFrame)
                {
                    range.NextArmor();
                }

                if (keys.kKey.wasPressedThisFrame)
                {
                    targets.StartOver();
                }
            }

            var log = range.Log;
            if (_shownArmor != targets.Armor.Name)
            {
                _shownArmor = targets.Armor.Name;
                _armor.text = "J   armour on the targets: " + _shownArmor;
            }

            if (_shownVersion != log.Version)
            {
                _shownVersion = log.Version;
                _shownHealth = -1;
                Write(log, range.Rules, targets.Armor);
                Draw(log.Trace);
            }

            if (log.LastTarget >= 0)
            {
                var index = CrowdIds.ToIndex(log.LastTarget);
                var health = Mathf.CeilToInt(targets.HealthCentiHp(index) / 100f);
                if (health != _shownHealth)
                {
                    _shownHealth = health;
                    _target.text = health > 0
                        ? $"Target at {FiringRangeLane.MetresOf(index):0} m: {health} health left"
                        : $"Target at {FiringRangeLane.MetresOf(index):0} m: down";
                }
            }
            else if (_shownHealth != 0)
            {
                _shownHealth = 0;
                _target.text = string.Empty;
            }
        }

        private void Write(FiringRangeLog log, in CombatRulesSettings rules, in RangeArmor armor)
        {
            var words = RangeWords.Of(log, rules, armor.Body, FiringRange.WeaponName(log.WeaponIndex));
            _title.text = words.Title;
            _shots.text = words.Shots;
            _parts.text = words.Parts;
            _pellets.text = words.Pellets;
            _damage.text = words.Damage;
            _killTitle.text = words.KillTitle;
            Column(_killHead, string.Empty, words.HasKill ? "measured" : string.Empty, words.HasKill ? "on paper*" : string.Empty);
            Column(_killShots, words.HasKill ? "Shots that hit" : string.Empty, words.KillShots, words.PaperShots);
            Column(_killTime, words.HasKill ? "Time to kill" : string.Empty, words.KillTime, words.PaperTime);
        }

        private void Draw(IReadOnlyList<RangeTracePoint> points)
        {
            var from = Mathf.Max(0, points.Count - Dots);
            Vector2 min = Vector2.zero, max = Vector2.zero;
            for (var i = from; i < points.Count; i++)
            {
                min = Vector2.Min(min, Vector2.Min(points[i].Shot, points[i].Pattern));
                max = Vector2.Max(max, Vector2.Max(points[i].Shot, points[i].Pattern));
            }

            var wide = Mathf.Max(1f, Mathf.Ceil(Mathf.Max(max.x - min.x, max.y - min.y) * 1.15f)); // whole degrees across the picture
            var middle = (min + max) * 0.5f;
            for (var i = 0; i < Dots; i++)
            {
                var used = from + i < points.Count;
                _pattern[i].enabled = _trace[i].enabled = used;
                if (used)
                {
                    _pattern[i].rectTransform.anchoredPosition = (points[from + i].Pattern - middle) * (Trace / wide);
                    _trace[i].rectTransform.anchoredPosition = (points[from + i].Shot - middle) * (Trace / wide);
                }
            }

            _scale.text = points.Count > 1 ? string.Format(CultureInfo.InvariantCulture, "{0} shots,\n{1:0}° from edge to edge", points.Count, wide) : string.Empty;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The panel's texts, in the words of the Weapon Creator.</summary>
    public struct RangeWords
    {
        public string Title, Shots, Parts, Pellets, Damage, KillTitle, KillShots, KillTime, PaperShots, PaperTime;
        public bool HasKill;

        public static RangeWords Of(FiringRangeLog log, in CombatRulesSettings rules, int armorPermille, string weapon)
        {
            var words = new RangeWords
            {
                Title = "Firing range", Shots = "Stand on the orange line and shoot at a target.", Parts = string.Empty, Pellets = string.Empty, Damage = string.Empty,
                KillTitle = string.Empty, KillShots = string.Empty, KillTime = string.Empty, PaperShots = string.Empty, PaperTime = string.Empty,
            };
            if (log.Shots == 0 && log.ShotsThatHit == 0)
            {
                return words;
            }

            var pellets = log.Settings.PelletCount > 1;
            words.Title = string.IsNullOrEmpty(weapon) ? words.Title : weapon;
            words.Shots = $"Shots {log.Shots}, hit {log.ShotsThatHit} ({Percent(log.ShotsThatHit, log.Shots)})";
            words.Parts = $"Head {log.HitsOn(HitboxRegion.Head)}   body {log.HitsOn(HitboxRegion.Torso)}   legs {log.HitsOn(HitboxRegion.Legs)}";
            var assumed = PelletModel.HitPermille(log.Settings, log.LastDistanceCm);
            words.Pellets = pellets
                ? $"Pellets that hit {Percent(log.PelletHits, log.Pellets)}" + (log.LastTarget >= 0 ? $" (on paper {assumed / 10} %)" : string.Empty)
                : string.Empty;
            var paper = FiringRangeLog.ModelPerSecondCentiHp(log.Settings, log.Mode, log.LastDistanceCm, assumed, armorPermille, rules.MaxHealthCentiHp);
            words.Damage = $"Damage {log.DamageCentiHp / 100}, {log.DamagePerSecondCentiHp / 100} a second" +
                           (log.LastTarget >= 0 ? $" (on paper {paper / 100})" : string.Empty);
            if (log.Kills == 0)
            {
                return words;
            }

            var kill = log.LastKill;
            kill.Model(PelletModel.HitPermille(kill.Settings, kill.DistanceCm), out var shots, out var ms);
            words.HasKill = true;
            words.KillTitle = string.Format(CultureInfo.InvariantCulture, "Last kill, at {0:0.#} m", kill.DistanceCm / 100f);
            words.KillShots = kill.Shots.ToString(CultureInfo.InvariantCulture);
            words.KillTime = Seconds(kill.Ms);
            words.PaperShots = ms == TtkModel.Unreachable ? "over a magazine" : shots.ToString(CultureInfo.InvariantCulture);
            words.PaperTime = ms == TtkModel.Unreachable ? "-" : Seconds(ms);
            return words;
        }

        private static string Percent(int part, int all) => all > 0 ? $"{Mathf.RoundToInt(100f * part / all)} %" : "0 %";

        private static string Seconds(int ms) => ms <= 0 ? "at once" : string.Format(CultureInfo.InvariantCulture, "{0:0.00} s", ms / 1000f);
    }
}
