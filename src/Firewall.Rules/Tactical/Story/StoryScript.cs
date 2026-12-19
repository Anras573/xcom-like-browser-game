using System.Text.Json.Serialization;

namespace Firewall.Rules.Tactical;

/// <summary>An empty JSON object (<c>{}</c>), for conditions that carry no data.</summary>
public sealed record EmptyObject;

/// <summary>A soldier of a story squad: the name and look a scripted mission gives them.</summary>
public sealed record StorySoldier
{
    [JsonRequired]
    public string Name { get; init; } = "";

    /// <summary>Sprite set; null keeps the random look.</summary>
    public string? Appearance { get; init; }

    /// <summary>Utility item the soldier carries, if any.</summary>
    public string? Item { get; init; }
}

/// <summary>A pod the script places: where it stands, who is in it and whether it is awake.</summary>
public sealed record StoryPod
{
    [JsonRequired]
    public string Id { get; init; } = "";

    /// <summary><c>[x, y]</c> of the first member; the rest stand on the nearest free tiles.</summary>
    [JsonRequired]
    public IReadOnlyList<int> At { get; init; } = [];

    /// <summary>Base enemy ids, leader first.</summary>
    [JsonRequired]
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>Starts awake (it acts in the enemy phase like any activated pod).</summary>
    public bool Active { get; init; }

    /// <summary>A dormant pod wanders around its spawn between turns; story pods stand still unless this is set.</summary>
    public bool Patrol { get; init; }

    /// <summary>Banner shown when the pod wakes; the first member's banner by default.</summary>
    public string? Name { get; init; }
}

/// <summary>An objective line of the HUD. The goal marks the ones it knows by id; <c>completeObjective</c> does the rest.</summary>
public sealed record StoryObjectiveDef
{
    [JsonRequired]
    public string Id { get; init; } = "";

    [JsonRequired]
    public string Text { get; init; } = "";
}

/// <summary>Overrides for the Relay Node of a story mission.</summary>
public sealed record StoryRelay
{
    [JsonRequired]
    public int Hp { get; init; }

    /// <summary>Spawns Husks every this many turns (the Relay Node's own default is 2).</summary>
    public int SummonEveryTurns { get; init; }

    /// <summary>The relay's tile becomes floor when it dies, so a soldier can walk onto it and recover the Relay Core.</summary>
    public bool WalkableWhenDestroyed { get; init; }
}

/// <summary>Where and how many tiles <c>unitEntersArea</c> and the like look at.</summary>
public sealed record AreaCondition
{
    /// <summary><c>firewall</c>, <c>meridian</c> or <c>neutral</c>; null: anyone.</summary>
    public string? Faction { get; init; }

    /// <summary><c>[x, y, width, height]</c>, +Y up.</summary>
    [JsonRequired]
    public IReadOnlyList<int> Rect { get; init; } = [];
}

public sealed record UnitKilledCondition
{
    public string? DefId { get; init; }
    public string? Tag { get; init; }
}

public sealed record HpBelowCondition
{
    [JsonRequired]
    public string Tag { get; init; } = "";

    [JsonRequired]
    public int Pct { get; init; }
}

/// <summary>
/// What fires a trigger (<c>on</c>): exactly one of these is set. <c>turnStart</c> is the player
/// phase of that turn; <c>hpBelow</c> fires once, the moment a matching unit drops under the percentage.
/// </summary>
public sealed record StoryCondition
{
    public EmptyObject? MissionStart { get; init; }
    public int? TurnStart { get; init; }

    /// <summary><c>enemy</c> or <c>player</c>.</summary>
    public string? PhaseStart { get; init; }
    public AreaCondition? UnitEntersArea { get; init; }
    public UnitKilledCondition? UnitKilled { get; init; }
    public string? PodActivated { get; init; }

    /// <summary>The id of a pod whose members are all dead.</summary>
    public string? PodCleared { get; init; }
    public string? ObjectiveCompleted { get; init; }
    public HpBelowCondition? HpBelow { get; init; }
}

public sealed record SpawnPodAction
{
    [JsonRequired]
    public string Id { get; init; } = "";

    [JsonRequired]
    public IReadOnlyList<int> At { get; init; } = [];

    [JsonRequired]
    public IReadOnlyList<string> Members { get; init; } = [];

    public bool Active { get; init; }
}

public sealed record SetObjectiveAction
{
    [JsonRequired]
    public string Id { get; init; } = "";

    [JsonRequired]
    public string Text { get; init; } = "";
}

/// <summary>One thing a trigger does: exactly one of these is set.</summary>
public sealed record StoryAction
{
    /// <summary><c>[speaker, text]</c>; speakers are <c>kaur</c>, <c>okafor</c>, <c>voss</c> and <c>meridian</c>.</summary>
    public IReadOnlyList<string>? Dialogue { get; init; }
    public SpawnPodAction? SpawnPod { get; init; }
    public string? ActivatePod { get; init; }
    public SetObjectiveAction? SetObjective { get; init; }
    public string? CompleteObjective { get; init; }

    /// <summary><c>[x, y]</c>: a marker on the tile until a soldier stands on it.</summary>
    public IReadOnlyList<int>? HighlightTile { get; init; }

    /// <summary>The only tiles a move may end on, until a soldier gets to one or <c>clearRestrictions</c>.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? RestrictMoveTo { get; init; }
    public EmptyObject? ClearRestrictions { get; init; }

    /// <summary>Ability ids that cannot be used.</summary>
    public IReadOnlyList<string>? LockAbilities { get; init; }

    /// <summary>Ability ids to allow again; an empty list allows all.</summary>
    public IReadOnlyList<string>? UnlockAbilities { get; init; }
    public IReadOnlyList<int>? FocusCamera { get; init; }

    /// <summary><c>success</c> or <c>failure</c>.</summary>
    public string? EndMission { get; init; }
}

public sealed record StoryTrigger
{
    [JsonRequired]
    public StoryCondition On { get; init; } = new();

    public bool Once { get; init; }

    /// <summary>An objective that must be done before the trigger can fire; it gates a step on an earlier one.</summary>
    public string? Requires { get; init; }

    private IReadOnlyList<StoryAction>? _do;

    [JsonRequired]
    public IReadOnlyList<StoryAction> Do
    {
        get => _do ?? [];
        init => _do = value;
    }
}

/// <summary>
/// A hand-authored story mission (<c>data/story/&lt;missionId&gt;.json</c>): the map, the pods, the
/// objectives and the triggers that script the mission (#34).
/// </summary>
public sealed record StoryScript
{
    public const string Rescue = "rescue";
    public const string RelayHunt = "relay_hunt";
    public const string HardShutdown = "hard_shutdown";

    [JsonRequired]
    public string Id { get; init; } = "";

    /// <summary>Map id, such as <c>story/quiet-night</c> (the file <c>maps/story/quiet-night.json</c>).</summary>
    [JsonRequired]
    public string Map { get; init; } = "";

    /// <summary>What wins the mission: <c>rescue</c>, <c>relay_hunt</c> or <c>hard_shutdown</c>.</summary>
    [JsonRequired]
    public string Goal { get; init; } = "";

    /// <summary>Names (and looks) for the squad; the soldiers' stats still come from the squad passed to the setup.</summary>
    public IReadOnlyList<StorySoldier>? SquadOverride { get; init; }

    /// <summary>On Recruit and Normal soldiers bleed out instead of dying (the tutorial cannot cost a life).</summary>
    public bool ProtectSquad { get; init; }

    /// <summary>Civilians to place, as <c>[x, y]</c>.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? Civilians { get; init; }
    public StoryRelay? Relay { get; init; }

    private IReadOnlyDictionary<string, double>? _parameters;

    /// <summary>Numbers the goal reads: <c>required</c> (Rescue), <c>uplinkTurns</c> (Hard Shutdown).</summary>
    public IReadOnlyDictionary<string, double> Parameters
    {
        get => _parameters ?? new Dictionary<string, double>();
        init => _parameters = value;
    }

    private IReadOnlyList<StoryPod>? _pods;
    private IReadOnlyList<StoryObjectiveDef>? _objectives;
    private IReadOnlyList<StoryTrigger>? _triggers;

    public IReadOnlyList<StoryPod> Pods
    {
        get => _pods ?? [];
        init => _pods = value;
    }

    public IReadOnlyList<StoryObjectiveDef> Objectives
    {
        get => _objectives ?? [];
        init => _objectives = value;
    }

    public IReadOnlyList<StoryTrigger> Triggers
    {
        get => _triggers ?? [];
        init => _triggers = value;
    }
}
