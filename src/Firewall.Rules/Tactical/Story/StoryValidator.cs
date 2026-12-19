using Firewall.Rules.Data;

namespace Firewall.Rules.Tactical;

/// <summary>Checks a story script against the game data and its map; an empty list means it is sound.</summary>
public static class StoryValidator
{
    public static readonly IReadOnlyList<string> Speakers = ["kaur", "okafor", "voss", "meridian"];

    private static readonly string[] Goals =
    [
        StoryScript.Rescue,
        StoryScript.RelayHunt,
        StoryScript.HardShutdown,
    ];

    public static IReadOnlyList<string> Validate(GameData data, StoryScript script, TacticalMap map)
    {
        var errors = new List<string>();
        var at = $"story '{script.Id}'";
        void Err(string message) => errors.Add($"{at}: {message}");

        if (!Goals.Contains(script.Goal))
            Err($"unknown goal '{script.Goal}'");
        if (script.Map != map.Id)
            Err($"map is '{script.Map}' but the file is '{map.Id}'");
        if (map.PlayerSpawns.Count == 0)
            Err("the map has no player spawn");
        if (map.EvacTiles.Count == 0)
            Err("the map has no evac tiles");
        if (script.Goal == StoryScript.HardShutdown && map.Objectives.Count != 1)
            Err("Hard Shutdown needs exactly one terminal (O) on the map");
        if (
            script.Goal == StoryScript.RelayHunt
            && (script.Relay is null || map.Objectives.Count != 1)
        )
            Err("Relay Hunt needs a relay entry and exactly one O on the map");
        if (
            script.Goal == StoryScript.Rescue
            && (script.Civilians?.Count ?? 0) < StoryObjective.Required(script)
        )
            Err("fewer civilians than the rescue needs");

        var objectives = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in script.Objectives)
            if (!objectives.Add(o.Id))
                Err($"duplicate objective '{o.Id}'");

        foreach (var trigger in script.Triggers)
        foreach (var action in trigger.Do)
            if (action.SetObjective is { } set)
                objectives.Add(set.Id);

        bool Point(IReadOnlyList<int> p) => p.Count == 2 && map.InBounds(new GridPos(p[0], p[1]));
        bool Walkable(IReadOnlyList<int> p) => Point(p) && map.IsWalkable(new GridPos(p[0], p[1]));

        var pods = new HashSet<string>(StringComparer.Ordinal);
        void CheckPod(string id, IReadOnlyList<int> where, IReadOnlyList<string> members)
        {
            if (!pods.Add(id))
                Err($"duplicate pod '{id}'");
            if (!Walkable(where))
                Err($"pod '{id}' is not on a walkable tile");
            if (members.Count == 0)
                Err($"pod '{id}' has no members");
            foreach (var m in members)
                if (!data.Enemies.Contains(m))
                    Err($"pod '{id}' has unknown enemy '{m}'");
        }
        foreach (var pod in script.Pods)
            CheckPod(pod.Id, pod.At, pod.Members);
        foreach (var trigger in script.Triggers)
        foreach (var action in trigger.Do)
            if (action.SpawnPod is { } spawn)
                CheckPod(spawn.Id, spawn.At, spawn.Members);

        foreach (var c in script.Civilians ?? [])
            if (!Walkable(c))
                Err("a civilian is not on a walkable tile");
        foreach (var s in script.SquadOverride ?? [])
            if (s.Item is { } item && !data.Items.Contains(item))
                Err($"soldier '{s.Name}' has unknown item '{item}'");

        for (var i = 0; i < script.Triggers.Count; i++)
        {
            var trigger = script.Triggers[i];
            var t = $"trigger {i + 1}";
            var on = trigger.On;
            var conditions = new object?[]
            {
                on.MissionStart,
                on.TurnStart,
                on.PhaseStart,
                on.UnitEntersArea,
                on.UnitKilled,
                on.PodActivated,
                on.PodCleared,
                on.ObjectiveCompleted,
                on.HpBelow,
            }.Count(c => c is not null);
            if (conditions != 1)
                Err($"{t} needs exactly one condition, has {conditions}");
            if (on.PhaseStart is { } phase && phase is not ("enemy" or "player"))
                Err($"{t}: phaseStart must be 'enemy' or 'player'");
            if (on.UnitEntersArea is { } area && area.Rect.Count != 4)
                Err($"{t}: unitEntersArea needs a rect of [x, y, width, height]");
            if (on.UnitKilled is { } kill && kill.DefId is null && kill.Tag is null)
                Err($"{t}: unitKilled needs a defId or a tag");
            if (on.UnitKilled?.DefId is { } defId && !data.Enemies.Contains(defId))
                Err($"{t}: unknown enemy '{defId}'");
            if (on.HpBelow is { } below && below.Pct is < 1 or > 99)
                Err($"{t}: hpBelow percentage {below.Pct} must be 1-99");
            if (trigger.Do.Count == 0)
                Err($"{t} does nothing");

            foreach (var a in trigger.Do)
            {
                var actions = new object?[]
                {
                    a.Dialogue,
                    a.SpawnPod,
                    a.ActivatePod,
                    a.SetObjective,
                    a.CompleteObjective,
                    a.HighlightTile,
                    a.RestrictMoveTo,
                    a.ClearRestrictions,
                    a.LockAbilities,
                    a.UnlockAbilities,
                    a.FocusCamera,
                    a.EndMission,
                }.Count(x => x is not null);
                if (actions != 1)
                    Err($"{t}: an action needs exactly one verb, has {actions}");
                if (a.Dialogue is { } line && (line.Count != 2 || !Speakers.Contains(line[0])))
                    Err(
                        $"{t}: dialogue is [speaker, text] with a speaker of {string.Join('/', Speakers)}"
                    );
                if (a.HighlightTile is { } h && !Point(h))
                    Err($"{t}: highlightTile is off the map");
                if (a.FocusCamera is { } f && !Point(f))
                    Err($"{t}: focusCamera is off the map");
                if (a.RestrictMoveTo is { } only && (only.Count == 0 || !only.All(Walkable)))
                    Err($"{t}: restrictMoveTo needs walkable tiles");
                foreach (var id in a.LockAbilities ?? [])
                    if (!data.Abilities.Contains(id))
                        Err($"{t}: unknown ability '{id}'");
                foreach (var id in a.UnlockAbilities ?? [])
                    if (!data.Abilities.Contains(id))
                        Err($"{t}: unknown ability '{id}'");
                if (a.EndMission is { } end && end is not ("success" or "failure"))
                    Err($"{t}: endMission must be 'success' or 'failure'");
                if (a.CompleteObjective is { } complete && !objectives.Contains(complete))
                    Err($"{t}: completeObjective names unknown objective '{complete}'");
                if (a.ActivatePod is { } activate && !pods.Contains(activate))
                    Err($"{t}: unknown pod '{activate}'");
            }
            if (on.PodActivated is { } podId && !pods.Contains(podId))
                Err($"{t}: unknown pod '{podId}'");
            if (on.PodCleared is { } clearedId && !pods.Contains(clearedId))
                Err($"{t}: unknown pod '{clearedId}'");
            if (on.ObjectiveCompleted is { } waits && !objectives.Contains(waits))
                Err($"{t}: waits for unknown objective '{waits}'");
            if (trigger.Requires is { } gate && !objectives.Contains(gate))
                Err($"{t}: requires unknown objective '{gate}'");
        }
        return errors;
    }
}
