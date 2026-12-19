namespace Firewall.Rules.Tactical;

/// <summary>The first event of a story mission; the <c>missionStart</c> triggers react to it.</summary>
public sealed record MissionStarted : GameEvent;

/// <summary>
/// A scripted line of dialogue. Presentation queues them in order and keeps the player's input
/// locked until each is dismissed. <paramref name="Speaker"/> is <c>kaur</c>, <c>okafor</c>,
/// <c>voss</c> or <c>meridian</c>.
/// </summary>
public sealed record DialogueRequested(string Speaker, string Text) : GameEvent;

/// <summary>A tile marker went up (<paramref name="On"/>) or down.</summary>
public sealed record TileHighlighted(GridPos Pos, bool On) : GameEvent;

public sealed record CameraFocusRequested(GridPos Pos) : GameEvent;

/// <summary>
/// What the script currently forbids: moves ending anywhere but <paramref name="MoveOnlyTo"/>
/// (null: free) and the abilities in <paramref name="LockedAbilities"/>.
/// </summary>
public sealed record RestrictionsChanged(
    IReadOnlyList<GridPos>? MoveOnlyTo,
    IReadOnlyList<string> LockedAbilities
) : GameEvent;

/// <summary>An objective line was set or changed; <paramref name="Done"/> when it was completed.</summary>
public sealed record ObjectiveUpdated(string Id, string Text, bool Done) : GameEvent;

/// <summary>A soldier started the killcode upload at the terminal.</summary>
public sealed record UplinkStarted(UnitId Unit, int Turns) : GameEvent;

/// <summary>The upload after an environment phase: <paramref name="Paused"/> when nobody stood beside the terminal.</summary>
public sealed record UplinkProgress(int TurnsLeft, bool Paused) : GameEvent;

/// <summary>A soldier took the Relay Core from the destroyed relay's tile.</summary>
public sealed record RelayCoreRecovered(UnitId Unit, GridPos At) : GameEvent;
