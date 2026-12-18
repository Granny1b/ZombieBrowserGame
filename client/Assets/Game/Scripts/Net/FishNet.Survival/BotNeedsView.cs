using System.Globalization;
using Game.Inventory;
using Game.Survival;

namespace Game.Net.FishNet.Survival
{
    /// <summary>A bot's needs as the server last told it (<see cref="ClientSurvival"/>), for <see cref="BotLooter"/>.</summary>
    internal sealed class BotNeedsView : IBotNeeds
    {
        public bool IsKnown => ClientSurvival.HasStatus;
        public bool IsBleeding => ClientSurvival.Status.IsBleeding;
        public bool IsUsing => ClientSurvival.Status.IsUsing;
        public int FoodPermille => ClientSurvival.Status.Food;
        public int WaterPermille => ClientSurvival.Status.Water;

        /// <summary>The bot's survival line: its needs now and the uses it asked for since the start.</summary>
        public string Describe()
        {
            var status = ClientSurvival.Status;
            return string.Format(CultureInfo.InvariantCulture,
                "[Bot] survival: {0} | uses asked: bleeding {1}, health {2}, food {3}, water {4}; refused {5}, unanswered {6}",
                ClientSurvival.HasStatus
                    ? string.Format(CultureInfo.InvariantCulture, "food {0:0.0} %, water {1:0.0} %{2}{3}", status.Food / 10f,
                        status.Water / 10f, status.IsBleeding ? ", BLEEDING" : string.Empty, status.IsUsing ? ", using" : string.Empty)
                    : "nothing heard",
                BotLooter.UsesForBleeding, BotLooter.UsesForHealth, BotLooter.UsesForFood, BotLooter.UsesForWater,
                BotLooter.UsesRefused, BotLooter.UsesUnanswered);
        }
    }
}
