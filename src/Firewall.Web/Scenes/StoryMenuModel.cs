using Firewall.Rules.Data;
using Firewall.Rules.Tactical;

namespace Firewall.Web.Scenes;

/// <summary>
/// The debug launcher for the story missions (#34): which mission, which difficulty, and the rank
/// the four soldiers hold. The squad cycles through the classes at that rank (a Rookie has none).
/// </summary>
public sealed class StoryMenuModel
{
    public static readonly IReadOnlyList<(string Id, string Name)> Missions =
    [
        ("quiet_night", "Quiet Night (tutorial)"),
        ("relay_hunt", "Relay Hunt"),
        ("hard_shutdown", "Hard Shutdown"),
    ];

    public int Mission { get; private set; }
    public Difficulty Difficulty { get; private set; } = Difficulty.Normal;
    public Rank Rank { get; private set; } = Rank.Captain;

    public string MissionId => Missions[Mission].Id;
    public string MissionName => Missions[Mission].Name;

    public void CycleMission(int step) => Mission = Wrap(Mission + step, Missions.Count);

    public void CycleDifficulty(int step) =>
        Difficulty = (Difficulty)Wrap((int)Difficulty + step, Enum.GetValues<Difficulty>().Length);

    public void CycleRank(int step) =>
        Rank = (Rank)Wrap((int)Rank + step, Enum.GetValues<Rank>().Length);

    public MissionSpec ToSpec(ulong seed) =>
        new()
        {
            Type = MissionType.Story,
            StoryId = MissionId,
            Difficulty = Difficulty,
            Seed = seed,
        };

    /// <summary>Four soldiers of <see cref="Rank"/>, one per class in turn; null (the script's own squad) for Rookies.</summary>
    public IReadOnlyList<SoldierSpec>? BuildSquad(GameData data)
    {
        if (Rank == Rank.Rookie || data.Classes.Count == 0)
            return null;
        return Enumerable
            .Range(0, SquadBuilderModel.Size)
            .Select(i => SoldierSpec.Default(data, data.Classes[i % data.Classes.Count].Id, Rank))
            .ToList();
    }

    private static int Wrap(int value, int count) => (value % count + count) % count;
}
