using System.Globalization;

namespace Game.Api.GameServers;

/// <summary>What people read about a game server (ADR 036), section <c>Servers</c>: one entry per server id.</summary>
public sealed class ServerListOptions
{
    public const string SectionName = "Servers";

    public const int NameMaxLength = 40;

    public Dictionary<string, Entry> List { get; set; } = [];

    public sealed class Entry
    {
        /// <summary>For people. Empty = "Server" and its id.</summary>
        public string Name { get; set; } = "";

        /// <summary>Most players, as the game server was started with; 0 = not known.</summary>
        public int Places { get; set; }
    }

    /// <summary>By hand: a number that cannot be read is "not known", and must not stop the whole list.</summary>
    public void Read(IConfigurationSection servers)
    {
        foreach (var server in servers.GetChildren())
        {
            List[server.Key] = new Entry
            {
                Name = server[nameof(Entry.Name)] ?? "",
                Places = int.TryParse(server[nameof(Entry.Places)], NumberStyles.None, CultureInfo.InvariantCulture, out var places) ? places : 0,
            };
        }
    }

    public string NameOf(string serverId)
    {
        var name = List.GetValueOrDefault(serverId)?.Name?.Trim();
        return string.IsNullOrEmpty(name) ? "Server " + serverId : name.Length <= NameMaxLength ? name : name[..NameMaxLength];
    }

    public int PlacesOf(string serverId) => List.GetValueOrDefault(serverId)?.Places ?? 0;
}
