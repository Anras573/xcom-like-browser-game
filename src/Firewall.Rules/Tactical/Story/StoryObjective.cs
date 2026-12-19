using Firewall.Rules.Data;

namespace Firewall.Rules.Tactical;

/// <summary>
/// The goal of a story mission (#34): <c>rescue</c> (Quiet Night), <c>relay_hunt</c> or
/// <c>hard_shutdown</c>. The HUD line is the script's current objective; the counters of the
/// goal (civilians saved, the upload) come with it.
/// </summary>
public sealed class StoryObjective(GameData data, StoryScript script) : IMissionObjective
{
    public const string CradleGuardianId = "cradle_guardian";

    /// <summary>Turns the killcode upload takes, with a soldier beside the terminal.</summary>
    public const string UplinkTurnsParameter = "uplinkTurns";

    private readonly RescueObjective? _rescue =
        script.Goal == StoryScript.Rescue ? new RescueObjective(data, Required(script)) : null;
    private readonly PurgeObjective _purge = new(data);

    public string Description =>
        script.Objectives.Count > 0 ? script.Objectives[0].Text : script.Id;

    public static int Required(StoryScript script) =>
        (int)script.Parameters.GetValueOrDefault(MissionSetup.RequiredParameter, 3);

    public static int UplinkTurns(StoryScript script) =>
        (int)script.Parameters.GetValueOrDefault(UplinkTurnsParameter, 4);

    public ObjectiveStatus Evaluate(TacticalState state)
    {
        var story = state.Story!;
        switch (script.Goal)
        {
            case StoryScript.Rescue:
                return _rescue!.Evaluate(state);
            case StoryScript.RelayHunt:
                return
                    story.CoreRecovered
                    && (_purge.Evaluate(state) == ObjectiveStatus.Success || SquadEvacuated(state))
                    ? ObjectiveStatus.Success
                    : ObjectiveStatus.InProgress;
            case StoryScript.HardShutdown:
                return story.Uplink.Complete && GuardianDead(state)
                    ? ObjectiveStatus.Success
                    : ObjectiveStatus.InProgress;
            default:
                return _purge.Evaluate(state);
        }
    }

    public string Describe(TacticalState state)
    {
        var story = state.Story!;
        if (story.Current is not { } current)
            return _rescue?.Describe(state) ?? Description;
        var text = current.Text;
        if (current.Id == "upload" && story.Uplink.Started)
            text +=
                story.Uplink.Complete ? " Done."
                : story.Uplink.Paused
                    ? $" {story.Uplink.TurnsLeft} turns left - PAUSED, stay next to the terminal!"
                : $" {story.Uplink.TurnsLeft} {(story.Uplink.TurnsLeft == 1 ? "turn" : "turns")} left.";
        return current.Id == "rescue" ? $"{text} {CivilianLine(state)}" : text;
    }

    public bool IsUrgent(TacticalState state) =>
        state.Story is { Uplink: { Started: true, Complete: false, Paused: true } };

    public IReadOnlyList<ObjectiveOutcome> Outcomes(TacticalState state, MissionOutcome outcome) =>
        [new ObjectiveOutcome("primary", true, outcome == MissionOutcome.Success)];

    private static string CivilianLine(TacticalState state) =>
        $"({Civilians.Saved(state)} saved, {Civilians.Remaining(state)} on the map)";

    /// <summary>Someone got out through evac and nobody is left standing on the map.</summary>
    public static bool SquadEvacuated(TacticalState state)
    {
        var soldiers = state.Units.Where(u => u.Faction == Faction.Firewall).ToList();
        return soldiers.Any(u => u is { IsAlive: true, Evacuated: true })
            && !soldiers.Any(u => u.IsStanding);
    }

    public static bool GuardianDead(TacticalState state) =>
        state.Units.Any(u => u.DefId == CradleGuardianId)
        && !state.Units.Any(u => u.DefId == CradleGuardianId && u.IsAlive);

    /// <summary>The unit stands on or next to the uplink terminal (an objective tile).</summary>
    public static bool AtTerminal(TacticalState state, TacticalUnit unit) =>
        state.Map.Objectives.Any(t =>
            Math.Max(Math.Abs(t.X - unit.Position.X), Math.Abs(t.Y - unit.Position.Y)) <= 1
        );
}

/// <summary>
/// Hard Shutdown's terminal (#34): 1 AP next to the uplink terminal starts the killcode upload.
/// The countdown runs in the environment phase and waits while no soldier is beside the terminal.
/// </summary>
public sealed class UplinkAbility : IAbilityHandler
{
    public const string AbilityId = "uplink";

    public ValidationResult Validate(AbilityContext ctx)
    {
        if (ctx.State.Story is not { Script.Goal: StoryScript.HardShutdown } story)
            return ValidationResult.Fail("There is no terminal here.");
        if (story.Uplink.Started)
            return ValidationResult.Fail("The upload is already running.");
        return StoryObjective.AtTerminal(ctx.State, ctx.User)
            ? ValidationResult.Ok
            : ValidationResult.Fail("Move next to the uplink terminal.");
    }

    public void Execute(AbilityContext ctx)
    {
        var uplink = ctx.State.Story!.Uplink;
        uplink.Started = true;
        uplink.TurnsLeft = StoryObjective.UplinkTurns(ctx.State.Story.Script);
        ctx.Events.Add(new UplinkStarted(ctx.User.Id, uplink.TurnsLeft));
    }
}
