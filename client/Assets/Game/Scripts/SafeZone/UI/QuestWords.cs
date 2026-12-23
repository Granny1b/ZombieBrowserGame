using Game.Missions;
using Game.UI;

namespace Game.SafeZone.UI
{
    /// <summary>What the quest giver says about the missions.</summary>
    public static class QuestWords
    {
        public const string Nothing = "I have nothing for you right now.";
        public const string Follow = "Follow";
        public const string StopFollowing = "Following";
        public const string BackToTheGame = "F or Esc: back to the game";
        public const string Hello = "There is work for those who dare to go out. Pick one and I will show you the way.";

        public static string Prompt(string name) => $"[F]  Talk to {(string.IsNullOrWhiteSpace(name) ? "the stranger" : name)}";

        public static string Title(MissionDefinition mission) => $"{mission.Title}   ({mission.Place})";

        /// <param name="page">From 0.</param>
        public static string More(int page, int pages) => $"More   ({page + 1} / {pages})";

        /// <summary>How far this player is with it.</summary>
        /// <param name="wait">Seconds until it can be done again.</param>
        public static string State(MissionDefinition mission, int step, int wait) =>
            wait > 0 ? MissionWords.Wait(wait)
            : step > 0 ? $"Started.  {MissionWords.Step(mission, step)}"
            : $"{(mission.Steps.Length == 1 ? "1 step" : mission.Steps.Length + " steps")}.  First: {mission.Steps[0].Text}";
    }
}
