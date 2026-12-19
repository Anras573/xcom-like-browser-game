using Firewall.Rules.Data;

namespace Firewall.Rules.Tactical;

/// <summary>
/// Runs a story mission's triggers (#34). It reads the engine's events, fires the triggers whose
/// condition they meet and appends what the actions produce (dialogue, markers, spawned pods) to
/// the same list, so presentation plays it all in order. It only reacts, and everything it does
/// goes through <see cref="StoryState"/> and the engine, so a replay of the same commands plays the
/// same story.
/// </summary>
public sealed class ScriptRunner
{
    private const int MaxPasses = 10_000;

    private readonly TacticalEngine _engine;
    private readonly TacticalState _state;
    private readonly StoryState _story;
    private readonly GameData _data;

    internal ScriptRunner(TacticalEngine engine, StoryState story, GameData data)
    {
        _engine = engine;
        _state = engine.State;
        _story = story;
        _data = data;
    }

    private StoryScript Script => _story.Script;

    /// <summary>
    /// Reads <paramref name="sink"/> from <paramref name="cursor"/> on and reacts, including to what
    /// the reactions add. The cursor ends at the end of the list.
    /// </summary>
    internal void Process(List<GameEvent> sink, ref int cursor)
    {
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            while (cursor < sink.Count)
                React(sink[cursor++], sink);
            Poll(sink);
            if (cursor >= sink.Count)
                return;
        }
        throw new InvalidOperationException($"Story '{Script.Id}': triggers keep triggering.");
    }

    // ------------------------------------------------------------------ reacting

    private void React(GameEvent e, List<GameEvent> sink)
    {
        switch (e)
        {
            case UnitMoved moved:
                Arrived(moved.Unit, moved.Path, sink);
                break;
            case UnitScampered scampered:
                Arrived(scampered.Unit, scampered.Path, sink);
                break;
            case UnitKilled killed:
                Killed(killed.Unit, sink);
                break;
        }
        if (_state.Result is not null)
            return;
        for (var i = 0; i < Script.Triggers.Count; i++)
        {
            var trigger = Script.Triggers[i];
            if (
                trigger.On.HpBelow is not null
                || _story.Fired.Contains(i)
                || (trigger.Requires is { } gate && !_story.IsDone(gate))
                || !Matches(trigger.On, e)
            )
                continue;
            if (trigger.Once)
                _story.Fired.Add(i);
            foreach (var action in trigger.Do)
                Run(action, sink);
        }
    }

    private bool Matches(StoryCondition on, GameEvent e)
    {
        if (on.MissionStart is not null)
            return e is MissionStarted;
        if (on.TurnStart is { } turn)
            return e is PhaseStarted { Phase: TacticalPhase.Player } p && p.Turn == turn;
        if (on.PhaseStart is { } phase)
            return e is PhaseStarted p
                && string.Equals(p.Phase.ToString(), phase, StringComparison.OrdinalIgnoreCase);
        if (on.UnitEntersArea is { } area)
            return e switch
            {
                UnitMoved m => Entered(area, m.Unit, m.Path),
                UnitScampered s => Entered(area, s.Unit, s.Path),
                _ => false,
            };
        if (on.UnitKilled is { } kill)
            return e is UnitKilled k
                && _state.Unit(k.Unit) is var unit
                && (kill.DefId is null || unit.DefId == kill.DefId)
                && (kill.Tag is null || HasTag(unit, kill.Tag));
        if (on.PodActivated is { } pod)
            return e is PodActivated activated
                && _story.Pods.TryGetValue(pod, out var id)
                && activated.Pod == id;
        if (on.PodCleared is { } cleared)
            return e is UnitKilled
                && _story.Pods.TryGetValue(cleared, out var clearedId)
                && _state
                    .Pods.First(p => p.Id == clearedId)
                    .Members.All(m => !_state.Unit(m).IsAlive);
        if (on.ObjectiveCompleted is { } objective)
            return e is ObjectiveUpdated { Done: true } updated && updated.Id == objective;
        return false;
    }

    private bool Entered(AreaCondition area, UnitId id, IReadOnlyList<GridPos> path)
    {
        var unit = _state.Unit(id);
        if (
            area.Faction is { } faction
            && !string.Equals(unit.Faction.ToString(), faction, StringComparison.OrdinalIgnoreCase)
        )
            return false;
        return path.Count > 1
            && !InRect(area.Rect, path[0])
            && path.Skip(1).Any(p => InRect(area.Rect, p));
    }

    private static bool InRect(IReadOnlyList<int> rect, GridPos p) =>
        p.X >= rect[0] && p.Y >= rect[1] && p.X < rect[0] + rect[2] && p.Y < rect[1] + rect[3];

    /// <summary>A unit matches a tag by its def id, its faction, <c>robot</c>, <c>boss</c> or <c>civilian</c>.</summary>
    public bool HasTag(TacticalUnit unit, string tag)
    {
        if (string.Equals(unit.DefId, tag, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(unit.Faction.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            return true;
        if (tag == "civilian")
            return Civilians.IsCivilian(unit);
        if (!_data.Enemies.TryGet(unit.DefId, out var def))
            return false;
        return tag switch
        {
            "robot" => def.Robot,
            "boss" => def.Behavior.Kind == AiKind.Boss,
            _ => false,
        };
    }

    // ------------------------------------------------------------------ what the rules do on their own

    // A soldier who gets to a marked or the only allowed tile has done what the script asked.
    private void Arrived(UnitId id, IReadOnlyList<GridPos> path, List<GameEvent> sink)
    {
        var unit = _state.Unit(id);
        if (unit.Faction != Faction.Firewall || !unit.IsStanding || path.Count == 0)
            return;
        var at = path[^1];
        if (_story.Highlights.Remove(at))
            sink.Add(new TileHighlighted(at, false));
        if (_story.MoveRestriction?.Contains(at) == true)
        {
            _story.MoveRestriction = null;
            sink.Add(Restrictions());
        }
        if (_story.RelayTile == at && !_story.CoreRecovered)
        {
            _story.CoreRecovered = true;
            _story.Flags.Add("relay_core");
            sink.Add(new RelayCoreRecovered(id, at));
        }
    }

    // The Relay Node's tile turns into floor when it falls, so the Relay Core can be fetched.
    private void Killed(UnitId id, List<GameEvent> sink)
    {
        var unit = _state.Unit(id);
        if (
            unit.DefId != SabotageObjective.RelayId
            || Script.Relay is not { WalkableWhenDestroyed: true }
            || _story.RelayTile is not null
        )
            return;
        _story.RelayTile = unit.Position;
        var from = _state.Map[unit.Position];
        if (!_state.Map.IsWalkable(unit.Position))
        {
            _state.Map.SetTile(unit.Position, TileType.Floor);
            sink.Add(new TileChanged(unit.Position, from, TileType.Floor));
        }
    }

    // State the events do not announce: objectives the goal knows, and hpBelow.
    private void Poll(List<GameEvent> sink)
    {
        if (_state.Result is not null)
            return;
        foreach (var id in Achieved())
            Complete(id, sink);
        for (var i = 0; i < Script.Triggers.Count; i++)
        {
            var trigger = Script.Triggers[i];
            if (
                trigger.On.HpBelow is not { } below
                || _story.Fired.Contains(i)
                || (trigger.Requires is { } gate && !_story.IsDone(gate))
            )
                continue;
            if (
                !_state.Units.Any(u =>
                    u is { IsAlive: true, Evacuated: false }
                    && u.MaxHp > 0
                    && u.Hp * 100 < below.Pct * u.MaxHp
                    && HasTag(u, below.Tag)
                )
            )
                continue;
            _story.Fired.Add(i);
            foreach (var action in trigger.Do)
                Run(action, sink);
        }
    }

    /// <summary>The ids of the goal's own objectives that hold right now.</summary>
    private IEnumerable<string> Achieved()
    {
        switch (Script.Goal)
        {
            case StoryScript.Rescue:
                if (Civilians.Saved(_state) >= StoryObjective.Required(Script))
                    yield return "rescue";
                break;
            case StoryScript.RelayHunt:
                if (SabotageObjective.RelayDestroyed(_state))
                    yield return "destroy_relay";
                if (_story.CoreRecovered)
                    yield return "recover_core";
                if (StoryObjective.SquadEvacuated(_state) && _story.CoreRecovered)
                    yield return "evac";
                break;
            case StoryScript.HardShutdown:
                if (_story.Uplink.Started)
                    yield return "reach_terminal";
                if (_story.Uplink.Complete)
                    yield return "upload";
                if (StoryObjective.GuardianDead(_state))
                    yield return "guardian";
                if (_story.Uplink.Complete && StoryObjective.GuardianDead(_state))
                    yield return "shutdown";
                break;
        }
    }

    private void Complete(string id, List<GameEvent> sink)
    {
        var objective = _story.Objective(id);
        if (objective is { Done: true })
            return;
        objective ??= Add(id, id);
        objective.Done = true;
        sink.Add(new ObjectiveUpdated(id, objective.Text, true));
    }

    private StoryObjectiveState Add(string id, string text)
    {
        var objective = new StoryObjectiveState(id, text);
        _story.Objectives.Add(objective);
        return objective;
    }

    // ------------------------------------------------------------------ actions

    private void Run(StoryAction action, List<GameEvent> sink)
    {
        if (action.Dialogue is { Count: 2 } line)
            sink.Add(new DialogueRequested(line[0], line[1]));
        if (action.SpawnPod is { } spawn)
            SpawnPod(spawn, sink);
        if (action.ActivatePod is { } pod && _story.Pods.TryGetValue(pod, out var podId))
            _engine.ActivatePodFromScript(podId, sink);
        if (action.SetObjective is { } set)
        {
            var objective = _story.Objective(set.Id) ?? Add(set.Id, set.Text);
            objective.Text = set.Text;
            objective.Done = false;
            _story.CurrentId = set.Id;
            sink.Add(new ObjectiveUpdated(set.Id, set.Text, false));
        }
        if (action.CompleteObjective is { } done)
            Complete(done, sink);
        if (action.HighlightTile is { } tile)
        {
            var at = new GridPos(tile[0], tile[1]);
            if (!_story.Highlights.Contains(at))
                _story.Highlights.Add(at);
            sink.Add(new TileHighlighted(at, true));
        }
        if (action.RestrictMoveTo is { } only)
        {
            _story.MoveRestriction = only.Select(t => new GridPos(t[0], t[1])).ToList();
            sink.Add(Restrictions());
        }
        if (action.ClearRestrictions is not null)
        {
            _story.MoveRestriction = null;
            sink.Add(Restrictions());
        }
        if (action.LockAbilities is { } locked)
        {
            foreach (var ability in locked)
                _story.LockedAbilities.Add(ability);
            sink.Add(Restrictions());
        }
        if (action.UnlockAbilities is { } unlocked)
        {
            if (unlocked.Count == 0)
                _story.LockedAbilities.Clear();
            foreach (var ability in unlocked)
                _story.LockedAbilities.Remove(ability);
            sink.Add(Restrictions());
        }
        if (action.FocusCamera is { } focus)
            sink.Add(new CameraFocusRequested(new GridPos(focus[0], focus[1])));
        if (action.EndMission is { } outcome)
            _engine.EndMissionFromScript(
                string.Equals(outcome, "success", StringComparison.OrdinalIgnoreCase)
                    ? MissionOutcome.Success
                    : MissionOutcome.Failure,
                sink
            );
    }

    private RestrictionsChanged Restrictions() =>
        new(_story.MoveRestriction, _story.LockedAbilities.Order(StringComparer.Ordinal).ToList());

    private void SpawnPod(SpawnPodAction spawn, List<GameEvent> sink)
    {
        var pod = PodSpawner.SpawnAt(
            _state,
            _data,
            new PodSpec(spawn.Id, spawn.Members),
            new GridPos(spawn.At[0], spawn.At[1]),
            spawn.Id
        );
        _story.Pods[spawn.Id] = pod.Id;
        foreach (var member in pod.Members.Select(_state.Unit))
        {
            sink.Add(
                new UnitSpawned(
                    member.Id,
                    member.DefId,
                    member.AppearanceId,
                    _data.Enemies[member.DefId].Robot,
                    member.Position,
                    member.Hp,
                    member.Armor,
                    null
                )
            );
        }
        if (spawn.Active)
            _engine.ActivatePodFromScript(pod.Id, sink);
    }

    // ------------------------------------------------------------------ the upload

    /// <summary>
    /// End of an environment phase: the killcode upload moves one turn on while a soldier stands
    /// next to the terminal, and waits otherwise.
    /// </summary>
    internal void TickUplink(List<GameEvent> sink)
    {
        var uplink = _story.Uplink;
        if (!uplink.Started || uplink.Complete)
            return;
        var attended = _state.Units.Any(u =>
            u is { Faction: Faction.Firewall, IsStanding: true }
            && StoryObjective.AtTerminal(_state, u)
        );
        uplink.Paused = !attended;
        if (attended)
            uplink.TurnsLeft--;
        if (uplink.TurnsLeft <= 0)
            uplink.Complete = true;
        sink.Add(new UplinkProgress(uplink.TurnsLeft, uplink.Paused));
    }
}
