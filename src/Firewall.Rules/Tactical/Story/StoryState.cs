namespace Firewall.Rules.Tactical;

/// <summary>An objective line of a story mission and whether it is done.</summary>
public sealed class StoryObjectiveState(string id, string text)
{
    public string Id { get; } = id;
    public string Text { get; set; } = text;
    public bool Done { get; set; }
}

/// <summary>The killcode upload of Hard Shutdown: started at the terminal, counts down while a soldier stays beside it.</summary>
public sealed class UplinkState
{
    public bool Started { get; set; }
    public bool Complete { get; set; }
    public int TurnsLeft { get; set; }

    /// <summary>No soldier stood beside the terminal at the last tick, so the countdown did not move.</summary>
    public bool Paused { get; set; }
}

/// <summary>
/// Everything a story mission changes while it runs: which triggers have fired, the objective
/// lines, the restrictions the script put on the player, the upload. It is part of the state hash,
/// so a replay that goes a different way is caught.
/// </summary>
public sealed class StoryState(StoryScript script)
{
    public StoryScript Script { get; } = script;

    /// <summary>The mission-start triggers have run.</summary>
    public bool Started { get; set; }

    /// <summary>Indexes (into <see cref="StoryScript.Triggers"/>) of the triggers that fired and must not fire again.</summary>
    public HashSet<int> Fired { get; } = [];

    public List<StoryObjectiveState> Objectives { get; } = [];

    /// <summary>The objective <c>setObjective</c> named last; shown on the HUD until it is done.</summary>
    public string? CurrentId { get; set; }

    /// <summary>The only tiles a move may end on; null when moves are free.</summary>
    public IReadOnlyList<GridPos>? MoveRestriction { get; set; }

    public HashSet<string> LockedAbilities { get; } = new(StringComparer.Ordinal);
    public List<GridPos> Highlights { get; } = [];

    /// <summary>Script pod ids to the pods they made.</summary>
    public Dictionary<string, PodId> Pods { get; } = new(StringComparer.Ordinal);

    public UplinkState Uplink { get; } = new();

    /// <summary>Where the destroyed Relay Node stood, once it is destroyed (Relay Hunt).</summary>
    public GridPos? RelayTile { get; set; }

    /// <summary>A soldier stood on the destroyed relay's tile and took the Relay Core.</summary>
    public bool CoreRecovered { get; set; }

    /// <summary>What the mission reports to the campaign, such as <c>relay_core</c>.</summary>
    public List<string> Flags { get; } = [];

    public StoryObjectiveState? Objective(string id) => Objectives.Find(o => o.Id == id);

    public bool IsDone(string id) => Objective(id)?.Done == true;

    /// <summary>The line the HUD shows: the one <c>setObjective</c> named, else the first that is not done.</summary>
    public StoryObjectiveState? Current =>
        Objective(CurrentId ?? "") is { Done: false, Text.Length: > 0 } current
            ? current
            : Objectives.Find(o => !o.Done && o.Text.Length > 0);
}
