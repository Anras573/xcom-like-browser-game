using Firewall.Rules.Data;
using Firewall.Rules.Rng;

namespace Firewall.Rules.Tactical;

/// <summary>
/// The single entry point for tactical state changes: commands in, events out. Presentation and
/// the AI both go through <see cref="Validate"/> and <see cref="Execute"/>.
/// </summary>
public sealed partial class TacticalEngine
{
    public const int ApPerTurn = 2;

    private readonly GameData _data;
    private readonly IAiController _ai;
    private readonly AbilityRegistry _abilities;
    private readonly ScriptRunner? _script;
    private List<GameEvent>? _scriptSink;
    private int _scriptCursor;

    public TacticalEngine(
        TacticalState state,
        GameData data,
        IAiController? ai = null,
        AbilityRegistry? abilities = null,
        IMissionObjective? objective = null
    )
    {
        State = state;
        _data = data;
        Objective = objective ?? state.Rule ?? new PurgeObjective(data);
        _ai = ai ?? new NullAiController();
        _abilities = abilities ?? AbilityRegistry.CreateDefault();
        Log = new CommandLog(state.Rng is Pcg32Random pcg ? pcg.GetState().Seed : 0UL);
        // Reaction shots share Shoot's damage hooks, so a registry without Shoot gets plain shots.
        var shoot =
            _abilities.TryGet(AbilityRegistry.Shoot, out var handler)
            && handler is ShootAbility registered
                ? registered
                : new ShootAbility();
        StepHooks.Add(new ReactionFireHook(data, shoot));
        StepHooks.Add(new PodActivationHook(this));
        if (state.Story is { } story)
            _script = new ScriptRunner(this, story, data);
        State.RefreshVision();
    }

    public TacticalState State { get; }

    public GameData Data => _data;

    /// <summary>The mission's goal; Purge unless the mission says otherwise.</summary>
    public IMissionObjective Objective { get; }

    public CommandLog Log { get; }

    /// <summary>Hooks run after each step of a move, in order. Reaction fire is the first.</summary>
    public List<IStepHook> StepHooks { get; } = [];

    /// <summary>True when no soldier can act any more (the "all soldiers exhausted" signal).</summary>
    public bool AllSoldiersExhausted =>
        State is { Phase: TacticalPhase.Player, Result: null }
        && State.Units.Any(IsOperationalSoldier)
        && !State.Units.Any(u =>
            (IsOperationalSoldier(u) && (u.ActionPoints > 0 || SoldierPerks.CanRunAndGun(u)))
            || (IsControlledCivilian(u) && u.ActionPoints > 0)
        );

    /// <summary>
    /// Replays <paramref name="commands"/> on a fresh state from <paramref name="createState"/>;
    /// the result's state hash must equal the original run's.
    /// </summary>
    public static TacticalEngine Replay(
        ulong seed,
        IEnumerable<ICommand> commands,
        Func<ulong, TacticalState> createState,
        GameData data,
        IAiController? ai = null,
        AbilityRegistry? abilities = null,
        IEnumerable<IStepHook>? hooks = null,
        IMissionObjective? objective = null
    )
    {
        var engine = new TacticalEngine(createState(seed), data, ai, abilities, objective);
        if (hooks is not null)
            engine.StepHooks.AddRange(hooks);
        engine.StartMission();
        foreach (var cmd in commands)
            engine.Execute(cmd);
        return engine;
    }

    /// <summary>
    /// Whether <paramref name="obstacle"/> blocks <paramref name="mover"/>'s route planning: units the
    /// mover's side cannot see do not, so a route never gives them away. Execution bumps into them.
    /// </summary>
    private Func<TacticalUnit, bool> BlocksRoute(TacticalUnit mover)
    {
        var vision = State.VisionOf(mover.Faction);
        return obstacle => vision is null || vision.IsUnitVisible(obstacle);
    }

    /// <summary>The unit's blue and yellow tiles, planned the way <see cref="Execute"/> will move it.</summary>
    public MoveZones MoveRange(TacticalUnit unit) =>
        Pathfinder.MoveRange(State, unit, BlocksRoute(unit));

    public ValidationResult Validate(ICommand cmd)
    {
        if (State.Result is not null)
            return ValidationResult.Fail("The mission is over.");
        return cmd switch
        {
            EndTurnCommand or AbortMissionCommand => State.Phase == TacticalPhase.Player
                ? ValidationResult.Ok
                : ValidationResult.Fail("It is not the player phase."),
            MoveCommand m => ValidateMove(m),
            UseAbilityCommand a => ValidateAbility(a),
            _ => ValidationResult.Fail($"Unknown command {cmd.GetType().Name}."),
        };
    }

    public IReadOnlyList<GameEvent> Execute(ICommand cmd)
    {
        var events = new List<GameEvent>();
        ExecuteInternal(cmd, events, log: true);
        return events;
    }

    public IReadOnlyList<GameEvent> EndPlayerPhase() => Execute(new EndTurnCommand());

    /// <summary>
    /// Starts a story mission: the events of its <c>missionStart</c> triggers (the opening dialogue).
    /// Presentation plays them before the first command; it does nothing in any other mission and
    /// on a second call.
    /// </summary>
    public IReadOnlyList<GameEvent> StartMission()
    {
        var events = new List<GameEvent>();
        if (_script is null || State.Story is not { Started: false } story)
            return events;
        story.Started = true;
        events.Add(new MissionStarted());
        CheckMissionEnd(events);
        return events;
    }

    // Lets the story script react to everything in the sink that it has not seen yet.
    private void RunScript(List<GameEvent> sink)
    {
        if (_script is null)
            return;
        if (!ReferenceEquals(_scriptSink, sink))
        {
            _scriptSink = sink;
            _scriptCursor = 0;
        }
        _script.Process(sink, ref _scriptCursor);
    }

    internal void ActivatePodFromScript(PodId id, List<GameEvent> events)
    {
        var pod = PodById(id);
        if (!pod.Active)
            ActivatePod(pod, events);
    }

    internal void EndMissionFromScript(MissionOutcome outcome, List<GameEvent> events)
    {
        if (State.Result is null)
            EndMission(outcome, events);
    }

    /// <summary>
    /// The odds of <paramref name="attacker"/> using <paramref name="abilityId"/> on
    /// <paramref name="target"/> (a shot or a hack), or null when that ability has none. <see cref="ShotPreview.CanFire"/>
    /// covers the shot itself; <see cref="Validate"/> still has the final say (AP, phase, cooldown).
    /// </summary>
    public ShotPreview? PreviewShot(
        TacticalUnit attacker,
        TacticalUnit target,
        string abilityId = AbilityRegistry.Shoot
    ) =>
        _abilities.TryGet(abilityId, out var handler)
        && handler is IAbilityPreview previewer
        && _data.Abilities.TryGet(abilityId, out var def)
            ? previewer.Preview(
                MakeContext(attacker, Target.Unit(target.Id), def, State.Rng.Fork("validate"), []),
                target
            )
            : null;

    /// <summary>
    /// What <paramref name="abilityId"/> (a thrown item) would do if <paramref name="user"/> aimed it
    /// at <paramref name="tile"/>, or null when it is not a tile-targeted item.
    /// </summary>
    public BlastPreview? PreviewBlast(TacticalUnit user, string abilityId, GridPos tile) =>
        _abilities.TryGet(abilityId, out var handler)
        && handler is ITilePreview previewer
        && _data.Abilities.TryGet(abilityId, out var def)
            ? previewer.Preview(
                MakeContext(user, Target.Tile(tile), def, State.Rng.Fork("validate"), [])
            )
            : null;

    /// <summary>The tiles <paramref name="user"/> can throw <paramref name="abilityId"/> at right now (range and line of sight), Y then X.</summary>
    public IReadOnlyList<GridPos> ThrowableTiles(TacticalUnit user, string abilityId)
    {
        var tiles = new List<GridPos>();
        if (!_data.Items.TryGet(abilityId, out var item))
            return tiles;
        var reach = (int)Math.Ceiling(item.Parameters.GetValueOrDefault("range", 10));
        var map = State.Map;
        for (
            var y = Math.Max(0, user.Position.Y - reach);
            y <= Math.Min(map.Height - 1, user.Position.Y + reach);
            y++
        )
        for (
            var x = Math.Max(0, user.Position.X - reach);
            x <= Math.Min(map.Width - 1, user.Position.X + reach);
            x++
        )
        {
            var pos = new GridPos(x, y);
            if (Validate(new UseAbilityCommand(user.Id, abilityId, Target.Tile(pos))).IsValid)
                tiles.Add(pos);
        }
        return tiles;
    }

    internal IReadOnlyList<GameEvent> ExecuteInternal(
        ICommand cmd,
        List<GameEvent> sink,
        bool log = false
    )
    {
        var check = Validate(cmd);
        if (!check.IsValid)
            throw new InvalidOperationException($"Invalid command {cmd}: {check.Reason}");
        if (log)
            Log.Add(cmd);

        var start = sink.Count;
        var wasExhausted = AllSoldiersExhausted;
        switch (cmd)
        {
            case EndTurnCommand:
                RunPhases(sink);
                break;
            case MoveCommand m:
                ExecuteMove(m, sink);
                RecruitCivilians(sink);
                break;
            case UseAbilityCommand a:
                ExecuteAbility(a, sink);
                break;
            case AbortMissionCommand:
                ExecuteAbort(sink);
                break;
        }
        // Tile changes and ability effects can alter what is seen; steps already refreshed.
        if (State.Result is null)
        {
            Settle(sink);
            ActivatePodsThatSee(sink);
        }
        if (State.Result is null && State.RefreshVision() is { } vision)
            sink.Add(vision);
        CheckMissionEnd(sink);
        if (!wasExhausted && AllSoldiersExhausted)
            sink.Add(new AllSoldiersExhausted());
        return sink.GetRange(start, sink.Count - start);
    }

    // ------------------------------------------------------------------ validation

    // A civilian a soldier has reached acts in the player phase (move and evac only).
    private bool IsRescuedCivilian(TacticalUnit u) =>
        u is { Faction: Faction.Neutral, Controllable: true }
        && State.Phase == TacticalPhase.Player;

    private static bool IsOperationalSoldier(TacticalUnit u) =>
        u.Faction == Faction.Firewall && u.IsStanding;

    private ValidationResult ValidateActor(UnitId id, out TacticalUnit unit)
    {
        unit = null!;
        var found = State.Units.FirstOrDefault(u => u.Id == id);
        if (found is null)
            return ValidationResult.Fail("No such unit.");
        unit = found;
        if (!unit.IsAlive)
            return ValidationResult.Fail($"{unit.DisplayName} is dead.");
        if (unit.Evacuated)
            return ValidationResult.Fail($"{unit.DisplayName} has left the map.");
        var phaseFaction = State.Phase switch
        {
            TacticalPhase.Player => Faction.Firewall,
            TacticalPhase.Enemy => Faction.Meridian,
            _ => (Faction?)null,
        };
        if (phaseFaction is null || !(unit.Faction == phaseFaction || IsRescuedCivilian(unit)))
            return ValidationResult.Fail("It is not this unit's phase.");
        if (!unit.IsActive)
            return ValidationResult.Fail($"{unit.DisplayName} is inactive.");
        if (unit.Statuses.IsBleedingOut)
            return ValidationResult.Fail($"{unit.DisplayName} is bleeding out.");
        if (unit.Statuses.Stabilized)
            return ValidationResult.Fail($"{unit.DisplayName} is down.");
        if (unit.Statuses.Stunned)
            return ValidationResult.Fail($"{unit.DisplayName} is stunned.");
        return ValidationResult.Ok;
    }

    /// <summary>
    /// AP the unit can spend: Run &amp; Gun's bonus AP is for shots only, so everything else sees less.
    /// </summary>
    private static int Available(TacticalUnit unit, bool shooting) =>
        shooting ? unit.ActionPoints : unit.ActionPoints - unit.Perks.ShootOnlyAp;

    private static ValidationResult CheckAp(TacticalUnit unit, int cost, bool shooting = false)
    {
        var available = Available(unit, shooting);
        return available >= cost
            ? ValidationResult.Ok
            : ValidationResult.Fail(
                available == 0
                    ? $"{unit.DisplayName} has no action points left."
                    : $"Not enough action points (needs {cost}, has {available})."
            );
    }

    private ValidationResult ValidateMove(MoveCommand cmd)
    {
        var actor = ValidateActor(cmd.UnitId, out var unit);
        if (!actor.IsValid)
            return actor;
        var ap = CheckAp(unit, 1);
        if (!ap.IsValid)
            return ap;
        if (cmd.Dest == unit.Position)
            return ValidationResult.Fail("The unit is already there.");
        if (!State.Map.InBounds(cmd.Dest) || !State.Map.IsWalkable(cmd.Dest))
            return ValidationResult.Fail("That tile cannot be walked on.");
        if (State.Story?.MoveRestriction is { } only && !only.Contains(cmd.Dest))
            return ValidationResult.Fail("Move to the highlighted tile first.");
        var blocks = BlocksRoute(unit);
        if (State.UnitAt(cmd.Dest) is { } there && blocks(there))
            return ValidationResult.Fail("That tile is occupied.");
        var reachable = Pathfinder.Reachable(State, unit, unit.Mobility * 4, blocks);
        if (
            reachable.CostTo(cmd.Dest) is not { } pathCost
            || Pathfinder.ApCost(unit.Mobility, pathCost) is not { } cost
        )
            return ValidationResult.Fail("That tile is out of range.");
        return CheckAp(unit, cost);
    }

    private ValidationResult ValidateAbility(UseAbilityCommand cmd)
    {
        var actor = ValidateActor(cmd.UnitId, out var unit);
        if (!actor.IsValid)
            return actor;
        if (!unit.Abilities.Contains(cmd.AbilityId))
            return ValidationResult.Fail($"{unit.DisplayName} does not have that ability.");
        if (State.Story?.LockedAbilities.Contains(cmd.AbilityId) == true)
            return ValidationResult.Fail("Not available yet.");
        if (!_data.Abilities.TryGet(cmd.AbilityId, out var def))
            return ValidationResult.Fail($"Unknown ability '{cmd.AbilityId}'.");
        if (def.Targeting == TargetingType.Passive)
            return ValidationResult.Fail($"{def.Name} is passive.");
        if (unit.Cooldowns.TryGetValue(def.Id, out var cooldown) && cooldown > 0)
            return ValidationResult.Fail($"{def.Name} is on cooldown ({cooldown} turns).");
        if (def.Charges > 0 && unit.Perks.ChargesUsed.GetValueOrDefault(def.Id) >= def.Charges)
            return ValidationResult.Fail($"{def.Name} has no charges left.");
        if (!_abilities.TryGet(def.Id, out var handler))
            return ValidationResult.Fail($"{def.Name} is not implemented yet.");
        var ap = CheckAp(unit, def.ApCost, handler is ShootAbility);
        if (!ap.IsValid)
            return ap;
        var shape = ValidateTargetShape(def, cmd.Target, unit);
        if (!shape.IsValid)
            return shape;
        // A throwaway stream: validation runs every frame for UI reasons and must not advance the RNG.
        return handler.Validate(MakeContext(unit, cmd.Target, def, State.Rng.Fork("validate"), []));
    }

    private ValidationResult ValidateTargetShape(AbilityDef def, Target target, TacticalUnit user)
    {
        switch (def.Targeting)
        {
            case TargetingType.Self:
                return target is NoTarget || target is UnitTarget(var self) && self == user.Id
                    ? ValidationResult.Ok
                    : ValidationResult.Fail($"{def.Name} needs no target.");
            case TargetingType.Enemy:
            case TargetingType.Ally:
                if (target is not UnitTarget t)
                    return ValidationResult.Fail($"{def.Name} needs a unit target.");
                var other = State.Units.FirstOrDefault(u => u.Id == t.Id);
                if (other is null || !other.IsOnMap)
                    return ValidationResult.Fail("That target is not valid.");
                var friendly = other.Faction == user.Faction;
                if (def.Targeting == TargetingType.Enemy && friendly)
                    return ValidationResult.Fail($"{def.Name} needs an enemy target.");
                if (def.Targeting == TargetingType.Ally && !friendly)
                    return ValidationResult.Fail($"{def.Name} needs an allied target.");
                return ValidationResult.Ok;
            case TargetingType.Unit:
                return
                    target is UnitTarget(var anyId)
                    && State.Units.Any(u => u.Id == anyId && u.IsOnMap)
                    ? ValidationResult.Ok
                    : ValidationResult.Fail("That target is not valid.");
            case TargetingType.Tile:
                return target is TileTarget tile && State.Map.InBounds(tile.Pos)
                    ? ValidationResult.Ok
                    : ValidationResult.Fail($"{def.Name} needs a tile target.");
            default:
                return ValidationResult.Fail($"{def.Name} cannot be used.");
        }
    }

    private AbilityContext MakeContext(
        TacticalUnit unit,
        Target target,
        AbilityDef def,
        IRandom rng,
        List<GameEvent> events
    ) => new(State, unit, target, _data, def, rng, events);

    // ------------------------------------------------------------------ execution

    private void ExecuteAbility(UseAbilityCommand cmd, List<GameEvent> events)
    {
        var unit = State.Unit(cmd.UnitId);
        var def = _data.Abilities[cmd.AbilityId];
        _abilities.TryGet(def.Id, out var handler);
        var isShot = handler is ShootAbility && def.Id != AbilityRegistry.Melee;
        var target = cmd.Target is UnitTarget(var targetId) ? State.Unit(targetId) : null;
        // Looked at before the shot: whether the target is flanked is the state it is fired at.
        var flanked =
            isShot
            && target is not null
            && ((ShootAbility)handler!)
                .Preview(MakeContext(unit, cmd.Target, def, State.Rng.Fork("validate"), []), target)
                .Flanked;

        var apBefore = (unit.ActionPoints, unit.Perks.ShootOnlyAp);
        var shooting = handler is ShootAbility;
        SpendAp(
            unit,
            EndsTurn(unit, def, isShot) ? unit.ActionPoints : def.ApCost,
            events,
            shooting
        );
        if (def.Cooldown > 0)
            unit.Cooldowns[def.Id] = def.Cooldown;
        if (def.Charges > 0)
            unit.Perks.ChargesUsed[def.Id] = unit.Perks.ChargesUsed.GetValueOrDefault(def.Id) + 1;
        events.Add(new AbilityUsed(unit.Id, def.Id, cmd.Target));
        if (def.Callout)
            events.Add(new AbilityTriggered(unit.Id, def.Id, def.Name.ToUpperInvariant()));
        // The state's own stream, so every use rolls differently and the state hash covers it.
        var first = events.Count;
        handler!.Execute(MakeContext(unit, cmd.Target, def, State.Rng, events));
        if (isShot && target is not null)
        {
            var killed = events.Skip(first).OfType<UnitKilled>().Any(k => k.Unit == target.Id);
            AfterShot(unit, apBefore, flanked, killed, events);
        }
        ActivatePodsFromEvents(events, first);
    }

    /// <summary>
    /// Whether using <paramref name="def"/> spends the soldier's whole turn. Twin Volley and
    /// Bulletstorm (a soldier who has not moved) let shots leave the turn open.
    /// </summary>
    private static bool EndsTurn(TacticalUnit unit, AbilityDef def, bool isShot)
    {
        if (!def.EndsTurn)
            return false;
        if (def.Id == AbilityRegistry.Shoot && unit.Abilities.Contains(AbilityRegistry.DoubleShot))
            return false;
        return !(
            isShot && unit.Abilities.Contains(SoldierPerks.Bulletstorm) && !unit.MovedThisTurn
        );
    }

    /// <summary>
    /// The AP rules of the shooting abilities: Hit &amp; Run refunds 1 AP after a shot at a flanked
    /// target (once a turn); In The Zone gives the whole shot back after killing a flanked target
    /// (a few times a turn). A soldier who went down does not get either.
    /// </summary>
    private void AfterShot(
        TacticalUnit unit,
        (int Ap, int ShootOnly) before,
        bool flanked,
        bool killed,
        List<GameEvent> events
    )
    {
        if (!unit.IsStanding || !flanked)
            return;
        if (
            unit.Abilities.Contains(SoldierPerks.HitAndRun)
            && !unit.Perks.HitAndRunUsed
            && unit.ActionPoints < before.Ap
        )
        {
            unit.Perks.HitAndRunUsed = true;
            unit.ActionPoints += SoldierPerks.IntParam(
                _data,
                SoldierPerks.HitAndRun,
                "apRefund",
                1
            );
            events.Add(new ApChanged(unit.Id, unit.ActionPoints));
            events.Add(Callout(unit, SoldierPerks.HitAndRun));
        }
        var max = SoldierPerks.IntParam(_data, SoldierPerks.InTheZone, "maxPerTurn", 3);
        if (
            killed
            && unit.Abilities.Contains(SoldierPerks.InTheZone)
            && unit.Perks.InTheZoneUses < max
            && unit.ActionPoints < before.Ap
        )
        {
            unit.Perks.InTheZoneUses++;
            unit.ActionPoints = before.Ap;
            unit.Perks.ShootOnlyAp = before.ShootOnly;
            events.Add(new ApChanged(unit.Id, unit.ActionPoints));
            events.Add(Callout(unit, SoldierPerks.InTheZone));
        }
    }

    private AbilityTriggered Callout(TacticalUnit unit, string abilityId) =>
        new(unit.Id, abilityId, _data.Abilities[abilityId].Name.ToUpperInvariant());

    /// <summary>
    /// Takes AP. A shot spends Run &amp; Gun's shot-only AP first; anything else can only spend
    /// what is not reserved for shots.
    /// </summary>
    private static void SpendAp(
        TacticalUnit unit,
        int amount,
        List<GameEvent> events,
        bool shooting = false
    )
    {
        if (amount == 0)
            return;
        unit.ActionPoints -= amount;
        if (shooting)
            unit.Perks.ShootOnlyAp = Math.Max(0, unit.Perks.ShootOnlyAp - amount);
        unit.Perks.ShootOnlyAp = Math.Min(unit.Perks.ShootOnlyAp, unit.ActionPoints);
        events.Add(new ApChanged(unit.Id, unit.ActionPoints));
    }

    private void ExecuteMove(MoveCommand cmd, List<GameEvent> events)
    {
        var unit = State.Unit(cmd.UnitId);
        var reachable = Pathfinder.Reachable(State, unit, unit.Mobility * 4, BlocksRoute(unit));
        var path = reachable.PathTo(cmd.Dest)!;
        var cost = Pathfinder.ApCost(unit.Mobility, reachable.CostTo(cmd.Dest)!.Value)!.Value;
        var dashed = cost == 2;
        SpendAp(unit, cost, events);
        unit.MovedThisTurn = true;
        unit.Perks.DashedThisTurn |= dashed;

        Walk(unit, path, segment => new UnitMoved(unit.Id, segment, dashed), events);
    }

    /// <summary>
    /// Walks <paramref name="unit"/> along <paramref name="path"/> one step at a time, running the
    /// step hooks after each. The walk is cut into segments (<paramref name="segmentEvent"/>)
    /// wherever a hook added events, so playback can show the walker at the right tile when (say)
    /// a reaction shot goes off. Moves, patrols and scampers all walk this way.
    /// </summary>
    private void Walk(
        TacticalUnit unit,
        IReadOnlyList<GridPos> path,
        Func<IReadOnlyList<GridPos>, GameEvent> segmentEvent,
        List<GameEvent> events
    )
    {
        var segment = new List<GridPos> { unit.Position };
        for (var i = 1; i < path.Count; i++)
        {
            var from = unit.Position;
            var step = path[i];
            // A unit the mover could not see when planning: stop on this tile, AP already spent.
            if (State.UnitAt(step) is { } blocker)
            {
                if (segment.Count > 1)
                    events.Add(segmentEvent(segment));
                events.Add(new MoveBlocked(unit.Id, from, blocker.Id));
                break;
            }
            unit.Position = step;
            segment.Add(step);

            var stepEvents = new List<GameEvent>();
            // Before the hooks, so they (reaction fire, pod activation) see the new view.
            if (State.RefreshVision() is { } vision)
                stepEvents.Add(vision);
            var ctx = new StepContext(State, unit, from, step, stepEvents);
            var interrupted = false;
            foreach (var hook in StepHooks)
                if (hook.OnUnitStepped(ctx) == StepResult.Interrupt)
                    interrupted = true;
            if (!unit.IsStanding || unit.Statuses.Stunned)
                interrupted = true;

            if (stepEvents.Count > 0 || interrupted || i == path.Count - 1)
            {
                events.Add(segmentEvent(segment));
                events.AddRange(stepEvents);
                segment = [step];
            }
            if (interrupted)
                break;
        }
    }

    // ------------------------------------------------------------------ phases

    private void RunPhases(List<GameEvent> events)
    {
        // Enemy phase
        State.Phase = TacticalPhase.Enemy;
        events.Add(new PhaseStarted(TacticalPhase.Enemy, State.TurnNumber));
        // Everyone's AP is refilled first, so a bonus granted mid-phase (Overclock) is not wiped
        // when the robot's own turn begins, and "has acted" means what it says.
        // Overclockers go last: they can only boost a robot that has already acted.
        var actors = State
            .Units.Where(IsEnemyActor)
            .OrderBy(u => u.Abilities.Contains(AbilityRegistry.ProxyOverclock) ? 1 : 0)
            .ToList();
        foreach (var unit in actors)
            BeginUnitTurn(unit, events);
        var first = events.Count;
        foreach (var unit in actors)
        {
            if (State.Result is not null)
                break;
            if (unit.IsAlive && !unit.Statuses.Stunned)
                _ai.TakeTurn(unit, new AiContext(this, events));
            CheckMissionEnd(events);
        }

        // A robot overclocked after its turn was over gets to spend the extra AP.
        var boosted = events
            .Skip(first)
            .OfType<AbilityUsed>()
            .Where(a => a.AbilityId == AbilityRegistry.ProxyOverclock && a.Target is UnitTarget)
            .Select(a => State.Unit(((UnitTarget)a.Target).Id))
            .Distinct()
            .ToList();
        foreach (var unit in boosted)
        {
            if (State.Result is not null)
                break;
            if (unit is { IsAlive: true, ActionPoints: > 0 } && !unit.Statuses.Stunned)
                _ai.TakeTurn(unit, new AiContext(this, events));
            CheckMissionEnd(events);
        }

        // Pods that are still dormant wander, and may bump into the squad.
        if (State.Result is null)
            PatrolPods(events);
        CheckMissionEnd(events);

        // MissionEnded is always the last event.
        if (State.Result is not null)
            return;

        // Environment phase: bleed-outs tick down and relays spawn (timers join with #33).
        State.Phase = TacticalPhase.Environment;
        events.Add(new PhaseStarted(TacticalPhase.Environment, State.TurnNumber));
        // A carried soldier keeps bleeding out: the race to the evac zone is the point.
        foreach (
            var unit in State.Units.Where(u =>
                u is { IsAlive: true, Evacuated: false } && u.Statuses.IsBleedingOut
            )
        )
        {
            unit.Statuses.BleedingOutTurnsLeft--;
            if (unit.Statuses.BleedingOutTurnsLeft > 0)
            {
                events.Add(new UnitBleedingOut(unit.Id, unit.Statuses.BleedingOutTurnsLeft));
                continue;
            }
            if (unit.CannotDie)
            {
                unit.Statuses.Set(StatusFlags.Stabilized);
                events.Add(new UnitStabilized(unit.Id));
                continue;
            }
            unit.IsAlive = false;
            events.Add(new UnitKilled(unit.Id));
        }
        foreach (var cloud in State.TickSmoke())
            events.Add(new SmokeExpired(cloud.Tiles));
        RunRelays(events);
        _script?.TickUplink(events);
        CheckMissionEnd(events);
        if (State.Result is not null)
            return;

        // Next player phase
        State.TurnNumber++;
        State.Phase = TacticalPhase.Player;
        events.Add(new PhaseStarted(TacticalPhase.Player, State.TurnNumber));
        foreach (
            var unit in State
                .Units.Where(u => IsOperationalSoldier(u) || IsControlledCivilian(u))
                .ToList()
        )
            BeginUnitTurn(unit, events);
    }

    private static bool IsControlledCivilian(TacticalUnit u) =>
        u is { Faction: Faction.Neutral, Controllable: true, IsStanding: true };

    private bool IsEnemyActor(TacticalUnit u) =>
        u is { Faction: Faction.Meridian, IsAlive: true, IsActive: true }
        && _data.Enemies[u.DefId].Kind == EnemyKind.Unit;

    /// <summary>Refills AP and expires overwatch (and other reaction triggers), hunker and cooldowns; a stunned unit loses the turn and the stun.</summary>
    private void BeginUnitTurn(TacticalUnit unit, List<GameEvent> events)
    {
        var stunned = unit.Statuses.Stunned;
        unit.MovedThisTurn = false;
        unit.Perks.DashedThisTurn = false;
        unit.Perks.ShootOnlyAp = 0;
        unit.Perks.HitAndRunUsed = false;
        unit.Perks.LostTurnToStun = stunned;
        unit.Perks.InTheZoneUses = 0;
        unit.Perks.LightningReflexesSpent = false;
        unit.ActionPoints = stunned ? 0 : ApPerTurn;
        events.Add(new ApChanged(unit.Id, unit.ActionPoints));

        unit.Reactions.Clear();
        Suppression.Release(State, unit.Id, events);
        ClearStatus(unit, StatusFlags.Overwatch, events);
        ClearStatus(unit, StatusFlags.Hunkered, events);
        // A captured Proxy stays stunned until the mission ends.
        if (stunned && !unit.Statuses.Capturable)
            ClearStatus(unit, StatusFlags.Stunned, events);

        foreach (var id in unit.Cooldowns.Keys.Order(StringComparer.Ordinal).ToList())
            if (--unit.Cooldowns[id] <= 0)
                unit.Cooldowns.Remove(id);
    }

    private static void ClearStatus(TacticalUnit unit, StatusFlags flag, List<GameEvent> events)
    {
        if (!unit.Statuses.Has(flag))
            return;
        unit.Statuses.Set(flag, false);
        events.Add(new StatusRemoved(unit.Id, flag));
    }

    // Abort Mission: soldiers who can act and stand in the evac zone leave, the rest stay behind.
    private void ExecuteAbort(List<GameEvent> events)
    {
        foreach (var unit in State.Units.Where(IsOperationalSoldier).ToList())
            if (State.Map.EvacTiles.Contains(unit.Position))
                EvacAbility.Evacuate(unit, events);
        EndMission(MissionOutcome.Aborted, events);
    }

    /// <summary>
    /// The objective decides success or failure; otherwise the mission fails once no soldier who
    /// can act is left on the map (wiped out, down, or retreated through evac).
    /// </summary>
    private void CheckMissionEnd(List<GameEvent> events)
    {
        if (State.Result is not null)
            return;
        // The script reacts first: its farewell comes before the result.
        RunScript(events);
        if (State.Result is not null)
            return;
        MissionOutcome? outcome = Objective.Evaluate(State) switch
        {
            ObjectiveStatus.Success => MissionOutcome.Success,
            ObjectiveStatus.Failure => MissionOutcome.Failure,
            _ when !State.Units.Any(IsOperationalSoldier) => MissionOutcome.Failure,
            _ => null,
        };
        if (outcome is { } o)
            EndMission(o, events);
    }

    private void EndMission(MissionOutcome outcome, List<GameEvent> events)
    {
        State.Result = MissionResult.Build(State, _data, outcome, Objective);
        events.Add(new MissionEnded(State.Result));
    }
}
