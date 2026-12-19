using Firewall.Rules.Data;
using Firewall.Rules.Rng;
using Firewall.Rules.Tactical;

namespace Firewall.Rules.Tests;

/// <summary>The story script runner and the three story missions (#34).</summary>
public class StoryTests
{
    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "data");

    private static string Read(string file) => File.ReadAllText(Path.Combine(DataDir, file));

    private static readonly GameData Data = GameData.Load(Read);

    private static StoryScript Story(string id) => GameData.LoadStory(Read($"story/{id}.json"));

    private static readonly MissionMaps Maps = new(
        BlockLibrary.Load(Read, GameDataFiles.Blocks),
        id => Data.LoadMap(Read($"maps/{id}.json")),
        Story
    );

    private static MissionSpec Spec(
        string story,
        Difficulty difficulty = Difficulty.Normal,
        ulong seed = 5
    ) =>
        new()
        {
            Type = MissionType.Story,
            StoryId = story,
            Difficulty = difficulty,
            Seed = seed,
        };

    private static TacticalState Create(
        string story,
        Difficulty difficulty = Difficulty.Normal,
        ulong seed = 5,
        IReadOnlyList<SoldierSpec>? squad = null
    ) =>
        MissionSetup.Create(
            Spec(story, difficulty, seed),
            squad,
            Data,
            new Pcg32Random(seed),
            Maps
        );

    private static TacticalEngine Start(TacticalState state, IAiController? ai = null)
    {
        var engine = new TacticalEngine(state, Data, ai);
        engine.StartMission();
        return engine;
    }

    // ------------------------------------------------------------------ the runner

    private sealed class Endless : IMissionObjective
    {
        public string Description => "";

        public ObjectiveStatus Evaluate(TacticalState state) => ObjectiveStatus.InProgress;
    }

    /// <summary>A 20x5 yard with one soldier, one Husk far away, and the given script.</summary>
    private sealed class Yard
    {
        public TacticalState State { get; }
        public TacticalEngine Engine { get; }
        public TacticalUnit Soldier { get; }
        public TacticalUnit Husk { get; }
        private readonly ScriptRunner _feeder;
        private int _cursor;
        private readonly List<GameEvent> _sink = [];

        public Yard(StoryScript script)
        {
            var map = MapParser.Parse(
                new MapFile
                {
                    Id = "yard",
                    Name = "Yard",
                    Biome = Biome.Industrial,
                    Rows = Enumerable.Repeat(new string('.', 20), 5).ToList(),
                },
                Data.Tiles
            );
            State = new TacticalState(map, new Pcg32Random(3)) { Story = new StoryState(script) };
            foreach (var o in script.Objectives)
                State.Story!.Objectives.Add(new StoryObjectiveState(o.Id, o.Text));
            var weapon = Data.Weapons["rifle_t1"];
            Soldier = new TacticalUnit(State.NextUnitId(), Faction.Firewall, "soldier", "Ana")
            {
                Position = new GridPos(1, 2),
                Hp = 4,
                MaxHp = 4,
                Aim = 65,
                Mobility = 8,
                Sight = 12,
                ActionPoints = 2,
                Weapon = new WeaponState(weapon, weapon.Clip),
            };
            Soldier.Abilities.UnionWith(AbilityRegistry.StandardActions);
            State.AddUnit(Soldier);
            var def = Data.Enemies["husk"];
            Husk = PodSpawner.CreateUnit(State, def, "Husk A");
            Husk.Position = new GridPos(18, 2);
            State.AddUnit(Husk);
            Engine = new TacticalEngine(State, Data, objective: new Endless());
            _feeder = new ScriptRunner(Engine, State.Story!, Data);
        }

        /// <summary>Feeds synthetic events to the runner and returns what it added.</summary>
        public List<GameEvent> Feed(params GameEvent[] events)
        {
            _sink.Clear();
            _cursor = 0;
            _sink.AddRange(events);
            _feeder.Process(_sink, ref _cursor);
            return _sink.Skip(events.Length).ToList();
        }
    }

    private static StoryScript Script(params StoryTrigger[] triggers) =>
        new()
        {
            Id = "t",
            Map = "yard",
            Goal = StoryScript.HardShutdown,
            Triggers = triggers,
        };

    private static StoryTrigger When(StoryCondition on, bool once, params StoryAction[] actions) =>
        new()
        {
            On = on,
            Once = once,
            Do = actions,
        };

    private static StoryAction Say(string text) => new() { Dialogue = ["kaur", text] };

    private static List<string> Lines(IEnumerable<GameEvent> events) =>
        events.OfType<DialogueRequested>().Select(d => d.Text).ToList();

    [Fact]
    public void MissionStartFiresOnceAtStart()
    {
        var yard = new Yard(Script(When(new() { MissionStart = new() }, false, Say("hello"))));
        Assert.Equal(["hello"], Lines(yard.Engine.StartMission()));
        Assert.Empty(yard.Engine.StartMission());
    }

    [Fact]
    public void TurnStartFiresOnItsTurnOnly()
    {
        var yard = new Yard(Script(When(new() { TurnStart = 2 }, false, Say("turn two"))));
        Assert.Equal(["turn two"], Lines(yard.Engine.EndPlayerPhase()));
        Assert.Empty(Lines(yard.Engine.EndPlayerPhase()));
    }

    [Fact]
    public void PhaseStartFiresEachPhaseUnlessOnce()
    {
        var always = new Yard(Script(When(new() { PhaseStart = "enemy" }, false, Say("enemy"))));
        Assert.Single(Lines(always.Engine.EndPlayerPhase()));
        Assert.Single(Lines(always.Engine.EndPlayerPhase()));

        var once = new Yard(Script(When(new() { PhaseStart = "enemy" }, true, Say("enemy"))));
        Assert.Single(Lines(once.Engine.EndPlayerPhase()));
        Assert.Empty(Lines(once.Engine.EndPlayerPhase()));

        var player = new Yard(Script(When(new() { PhaseStart = "player" }, false, Say("player"))));
        Assert.Single(Lines(player.Engine.EndPlayerPhase()));
    }

    [Fact]
    public void UnitEntersAreaFiresOnEntryByTheRightFaction()
    {
        var area = new AreaCondition { Faction = "firewall", Rect = [5, 0, 3, 5] };
        var yard = new Yard(Script(When(new() { UnitEntersArea = area }, false, Say("in"))));
        var step = (int x) => new MoveCommand(yard.Soldier.Id, new GridPos(x, 2));

        Assert.Empty(Lines(yard.Engine.Execute(step(3))));
        Assert.Equal(["in"], Lines(yard.Engine.Execute(step(6))));
        // Moving about inside is not entering; leaving and coming back is, since it is not "once".
        yard.Soldier.ActionPoints = 2;
        Assert.Empty(Lines(yard.Engine.Execute(step(7))));
        yard.Soldier.ActionPoints = 2;
        Assert.Empty(Lines(yard.Engine.Execute(step(9))));
        yard.Soldier.ActionPoints = 2;
        Assert.Empty(Lines(yard.Engine.Execute(step(8))));
        yard.Soldier.ActionPoints = 2;
        Assert.Equal(["in"], Lines(yard.Engine.Execute(step(5))));

        // Another faction does not count.
        var enemy = new Yard(Script(When(new() { UnitEntersArea = area }, false, Say("in"))));
        Assert.Empty(
            enemy.Feed(new UnitMoved(enemy.Husk.Id, [new GridPos(18, 2), new GridPos(6, 2)], false))
        );
    }

    [Fact]
    public void OnceIsRespectedAndTriggersWithoutItRepeat()
    {
        var area = new AreaCondition { Rect = [5, 0, 3, 5] };
        var once = new Yard(Script(When(new() { UnitEntersArea = area }, true, Say("once"))));
        var enter = new UnitMoved(once.Soldier.Id, [new GridPos(1, 2), new GridPos(6, 2)], false);
        Assert.Single(Lines(once.Feed(enter)));
        Assert.Empty(Lines(once.Feed(enter)));

        var repeat = new Yard(Script(When(new() { UnitEntersArea = area }, false, Say("again"))));
        var in2 = new UnitMoved(repeat.Soldier.Id, [new GridPos(1, 2), new GridPos(6, 2)], false);
        Assert.Single(Lines(repeat.Feed(in2)));
        Assert.Single(Lines(repeat.Feed(in2)));
    }

    [Fact]
    public void UnitKilledMatchesByDefIdAndByTag()
    {
        var yard = new Yard(
            Script(
                When(new() { UnitKilled = new() { DefId = "husk" } }, true, Say("a husk")),
                When(new() { UnitKilled = new() { DefId = "warden" } }, true, Say("a warden")),
                When(new() { UnitKilled = new() { Tag = "robot" } }, true, Say("a robot")),
                When(new() { UnitKilled = new() { Tag = "meridian" } }, true, Say("an enemy"))
            )
        );
        yard.Husk.IsAlive = false;
        Assert.Equal(["a husk", "an enemy"], Lines(yard.Feed(new UnitKilled(yard.Husk.Id))));
    }

    [Fact]
    public void PodTriggersUseTheScriptIds()
    {
        var yard = new Yard(
            Script(
                When(new() { PodActivated = "p" }, true, Say("woke")),
                When(new() { PodCleared = "p" }, true, Say("cleared"))
            )
        );
        var pod = PodSpawner.SpawnAt(
            yard.State,
            Data,
            new PodSpec("P", ["husk", "husk"]),
            new GridPos(15, 3),
            "p"
        );
        yard.State.Story!.Pods["p"] = pod.Id;
        var members = pod.Members.Select(yard.State.Unit).ToList();

        Assert.Equal(
            ["woke"],
            Lines(yard.Feed(new PodActivated(pod.Id, "P", members[0].Position, pod.Members)))
        );
        members[0].IsAlive = false;
        Assert.Empty(Lines(yard.Feed(new UnitKilled(members[0].Id))));
        members[1].IsAlive = false;
        Assert.Equal(["cleared"], Lines(yard.Feed(new UnitKilled(members[1].Id))));
    }

    [Fact]
    public void HpBelowFiresOnceWhenAUnitCrossesTheLine()
    {
        var yard = new Yard(
            Script(
                When(
                    new()
                    {
                        HpBelow = new() { Tag = "husk", Pct = 50 },
                    },
                    false,
                    Say("hurt")
                )
            )
        );
        Assert.Empty(yard.Feed());
        yard.Husk.Hp = yard.Husk.MaxHp / 2;
        Assert.Empty(yard.Feed());
        yard.Husk.Hp = 1;
        Assert.Equal(["hurt"], Lines(yard.Feed()));
        Assert.Empty(yard.Feed());
    }

    [Fact]
    public void ObjectiveCompletionChainsAndDialogueKeepsItsOrder()
    {
        var script = Script(
            When(
                new() { MissionStart = new() },
                true,
                Say("one"),
                new StoryAction { CompleteObjective = "step" },
                Say("two")
            ),
            When(new() { ObjectiveCompleted = "step" }, true, Say("three"))
        ) with
        {
            Objectives = [new() { Id = "step", Text = "Do it" }],
        };
        var yard = new Yard(script);
        var events = yard.Engine.StartMission();
        // Everything a trigger does comes out before the triggers its own events woke.
        Assert.Equal(["one", "two", "three"], Lines(events));
        Assert.True(yard.State.Story!.IsDone("step"));
    }

    [Fact]
    public void RestrictionsBlockOtherMovesAndLiftOnArrival()
    {
        var script = Script(
            When(
                new() { MissionStart = new() },
                true,
                new StoryAction { HighlightTile = [4, 2] },
                new StoryAction
                {
                    RestrictMoveTo =
                    [
                        [4, 2],
                    ],
                },
                new StoryAction { LockAbilities = [AbilityRegistry.Overwatch] }
            )
        );
        var yard = new Yard(script);
        var events = yard.Engine.StartMission();
        Assert.Contains(events, e => e is TileHighlighted { On: true });
        Assert.Contains(events, e => e is RestrictionsChanged { MoveOnlyTo: not null });

        var elsewhere = new MoveCommand(yard.Soldier.Id, new GridPos(3, 2));
        Assert.False(yard.Engine.Validate(elsewhere).IsValid);
        Assert.False(
            yard.Engine.Validate(
                new UseAbilityCommand(yard.Soldier.Id, AbilityRegistry.Overwatch, Target.None)
            ).IsValid
        );

        var arrive = yard.Engine.Execute(new MoveCommand(yard.Soldier.Id, new GridPos(4, 2)));
        Assert.Contains(arrive, e => e is TileHighlighted { On: false });
        Assert.Contains(arrive, e => e is RestrictionsChanged { MoveOnlyTo: null });
        yard.Soldier.ActionPoints = 2;
        Assert.True(
            yard.Engine.Validate(new MoveCommand(yard.Soldier.Id, new GridPos(7, 2))).IsValid
        );
        // The ability lock stays until the script lifts it.
        Assert.False(
            yard.Engine.Validate(
                new UseAbilityCommand(yard.Soldier.Id, AbilityRegistry.Overwatch, Target.None)
            ).IsValid
        );
    }

    [Fact]
    public void UnlockAbilitiesWithNoListAllowsEverything()
    {
        var yard = new Yard(
            Script(
                When(
                    new() { MissionStart = new() },
                    true,
                    new StoryAction { LockAbilities = ["overwatch", "reload"] }
                ),
                When(new() { TurnStart = 2 }, true, new StoryAction { UnlockAbilities = [] })
            )
        );
        yard.Engine.StartMission();
        Assert.Equal(2, yard.State.Story!.LockedAbilities.Count);
        yard.Engine.EndPlayerPhase();
        Assert.Empty(yard.State.Story.LockedAbilities);
    }

    [Fact]
    public void SpawnPodActivatePodAndEndMissionActions()
    {
        var yard = new Yard(
            Script(
                When(
                    new() { MissionStart = new() },
                    true,
                    new StoryAction
                    {
                        SpawnPod = new()
                        {
                            Id = "late",
                            At = [12, 2],
                            Members = ["husk", "husk"],
                        },
                    }
                ),
                When(new() { TurnStart = 2 }, true, new StoryAction { ActivatePod = "late" }),
                When(new() { TurnStart = 3 }, true, new StoryAction { EndMission = "success" })
            )
        );
        var start = yard.Engine.StartMission();
        Assert.Equal(2, start.OfType<UnitSpawned>().Count());
        var pod = yard.State.Pods.Single();
        Assert.False(pod.Active);
        Assert.Equal("late", pod.ScriptId);
        Assert.False(pod.Patrols);

        var turn2 = yard.Engine.EndPlayerPhase();
        Assert.Contains(turn2, e => e is PodActivated);
        Assert.True(pod.Active);

        var turn3 = yard.Engine.EndPlayerPhase();
        Assert.IsType<MissionEnded>(turn3[^1]);
        Assert.Equal(MissionOutcome.Success, yard.State.Result!.Outcome);
    }

    [Fact]
    public void ScriptSetsAndCompletesObjectivesAndFocusesTheCamera()
    {
        var yard = new Yard(
            Script(
                When(
                    new() { MissionStart = new() },
                    true,
                    new StoryAction
                    {
                        SetObjective = new() { Id = "go", Text = "Go east" },
                    },
                    new StoryAction { FocusCamera = [10, 2] },
                    new StoryAction { CompleteObjective = "go" }
                )
            )
        );
        var events = yard.Engine.StartMission();
        Assert.Contains(events, e => e is ObjectiveUpdated { Id: "go", Done: false });
        Assert.Contains(events, e => e is ObjectiveUpdated { Id: "go", Done: true });
        Assert.Contains(events, e => e is CameraFocusRequested { Pos: { X: 10, Y: 2 } });
    }

    [Fact]
    public void TheStateHashCoversTheScript()
    {
        var a = new Yard(Script(When(new() { MissionStart = new() }, true, Say("x"))));
        var b = new Yard(Script(When(new() { MissionStart = new() }, true, Say("x"))));
        Assert.Equal(a.State.StateHash(), b.State.StateHash());
        a.Engine.StartMission();
        Assert.NotEqual(a.State.StateHash(), b.State.StateHash());
    }

    // ------------------------------------------------------------------ the shipped scripts

    public static TheoryData<string> StoryIds() =>
        new() { "quiet_night", "relay_hunt", "hard_shutdown" };

    [Theory]
    [MemberData(nameof(StoryIds))]
    public void ShippedStoriesAreValid(string id)
    {
        var script = Story(id);
        Assert.Equal(id, script.Id);
        var map = Data.LoadMap(Read($"maps/{script.Map}.json"));
        Assert.Empty(StoryValidator.Validate(Data, script, map));
        Assert.Contains($"story/{id}.json", GameDataFiles.Stories);
        Assert.True(Data.Missions.Contains(id));
    }

    [Fact]
    public void ShippedStoriesAreListed()
    {
        var onDisk = Directory
            .GetFiles(Path.Combine(DataDir, "story"), "*.json")
            .Select(f => "story/" + Path.GetFileName(f));
        Assert.Equal(onDisk.Order(), GameDataFiles.Stories.Order());
    }

    [Fact]
    public void TheValidatorReportsBrokenScripts()
    {
        var map = Data.LoadMap(Read("maps/story/quiet-night.json"));
        var broken = Story("quiet_night") with
        {
            Goal = "win",
            Triggers =
            [
                When(new() { TurnStart = 1, PhaseStart = "player" }, false, new StoryAction()),
                When(
                    new() { UnitKilled = new() { DefId = "dragon" } },
                    false,
                    new StoryAction { Dialogue = ["nobody", "hi"] }
                ),
            ],
        };
        var errors = StoryValidator.Validate(Data, broken, map);
        Assert.Contains(errors, e => e.Contains("unknown goal"));
        Assert.Contains(errors, e => e.Contains("exactly one condition"));
        Assert.Contains(errors, e => e.Contains("exactly one verb"));
        Assert.Contains(errors, e => e.Contains("dragon"));
        Assert.Contains(errors, e => e.Contains("speaker"));
    }

    // ------------------------------------------------------------------ Quiet Night

    [Fact]
    public void QuietNightSetsUpTheTutorialSquadAndMap()
    {
        var state = Create("quiet_night");
        var soldiers = state.Units.Where(u => u.Faction == Faction.Firewall).ToList();
        Assert.Equal(
            ["Sofia Marek", "Jun Park", "Amara Obi", "Dev Rao"],
            soldiers.Select(s => s.DisplayName)
        );
        Assert.All(soldiers, s => Assert.Equal(Rank.Rookie, s.Rank));
        Assert.Equal(3, state.Units.Count(Civilians.IsCivilian));
        Assert.Equal(3, state.Pods.Count);
        Assert.All(state.Pods, p => Assert.False(p.Active));
        Assert.Equal((24, 24), (state.Map.Width, state.Map.Height));
        Assert.IsType<StoryObjective>(state.Rule);
        Assert.Equal("quiet_night", state.Objective.MissionId);
    }

    [Fact]
    public void QuietNightOpensWithDialogueAndAMarkedFirstMove()
    {
        var state = Create("quiet_night");
        var engine = Start(state);
        var events = new TacticalEngine(Create("quiet_night"), Data).StartMission();
        Assert.Contains(events, e => e is MissionStarted);
        Assert.Equal(3, events.OfType<DialogueRequested>().Count());
        Assert.Contains(events, e => e is TileHighlighted { Pos: { X: 4, Y: 3 }, On: true });

        var soldier = state.Units.First(u => u.Faction == Faction.Firewall);
        Assert.False(
            engine.Validate(new MoveCommand(soldier.Id, new GridPos(soldier.Position.X, 5))).IsValid
        );
        var arrive = engine.Execute(new MoveCommand(soldier.Id, new GridPos(4, 3)));
        Assert.Contains(arrive, e => e is ObjectiveUpdated { Id: "cover1", Done: true });
        Assert.Contains(arrive, e => e is TileHighlighted { Pos: { X: 9, Y: 7 }, On: true });
        Assert.Equal("Move to the highlighted tile: full cover.", engine.Objective.Describe(state));
    }

    [Fact]
    public void QuietNightHusksComeAroundTheCornerAfterTheOverwatchLesson()
    {
        var state = Create("quiet_night");
        var engine = Start(state);
        var story = state.Story!;
        var pod2 = state.Pods.First(p => p.ScriptId == "pod2");
        Assert.False(pod2.Active);

        // Without the gate the corridor pod stays asleep through enemy phases.
        engine.EndPlayerPhase();
        Assert.False(pod2.Active);

        story.Objective("ow_gate")!.Done = true;
        story.Objective("husks")!.Done = true;
        var events = engine.EndPlayerPhase();
        Assert.True(pod2.Active);
        Assert.Contains(events, e => e is PodActivated);
        Assert.Contains(events, e => e is DialogueRequested { Speaker: "voss" });
    }

    // A bad player: rushes the nearest enemy in the open, shoots whatever is in range and never
    // takes cover, overwatches or reloads.
    private static List<ICommand> PlayBadly(TacticalEngine engine, int maxTurns, out int downed)
    {
        downed = 0;
        for (var turn = 0; turn < maxTurns && engine.State.Result is null; turn++)
        {
            foreach (
                var soldier in engine.State.Units.Where(u => u.Faction == Faction.Firewall).ToList()
            )
            {
                for (var action = 0; action < 2 && engine.State.Result is null; action++)
                {
                    var command = BadMove(engine, soldier);
                    if (command is null)
                        break;
                    var events = engine.Execute(command);
                    downed += events
                        .OfType<UnitBleedingOut>()
                        .Count(b => engine.State.Unit(b.Unit).Faction == Faction.Firewall);
                }
            }
            if (engine.State.Result is null)
            {
                var events = engine.EndPlayerPhase();
                downed += events
                    .OfType<UnitBleedingOut>()
                    .Count(b => engine.State.Unit(b.Unit).Faction == Faction.Firewall);
            }
        }
        return engine.Log.Commands.ToList();
    }

    private static ICommand? BadMove(TacticalEngine engine, TacticalUnit soldier)
    {
        if (!soldier.IsStanding || soldier.ActionPoints == 0)
            return null;
        var state = engine.State;
        foreach (
            var enemy in state
                .Units.Where(u => u is { Faction: Faction.Meridian, IsOnMap: true, IsActive: true })
                .OrderBy(u => u.Position.DistanceTo(soldier.Position))
        )
        {
            var shoot = new UseAbilityCommand(
                soldier.Id,
                AbilityRegistry.Shoot,
                Target.Unit(enemy.Id)
            );
            if (engine.Validate(shoot).IsValid)
                return shoot;
        }
        var goals =
            state.Story?.MoveRestriction?.ToList()
            ?? state
                .Units.Where(u => u.IsOnMap && u.Faction != Faction.Firewall)
                .Select(u => u.Position)
                .Concat(state.Map.EvacTiles)
                .ToList();
        if (goals.Count == 0)
            return null;
        var goal = goals.MinBy(g => g.DistanceTo(soldier.Position));
        var best = engine
            .MoveRange(soldier)
            .Reachable.Tiles()
            .Where(t => engine.Validate(new MoveCommand(soldier.Id, t)).IsValid)
            .OrderBy(t => t.DistanceTo(goal))
            .FirstOrDefault();
        return best != default && best.DistanceTo(goal) < soldier.Position.DistanceTo(goal)
            ? new MoveCommand(soldier.Id, best)
            : null;
    }

    [Theory]
    [InlineData(Difficulty.Recruit)]
    [InlineData(Difficulty.Normal)]
    public void QuietNightCostsNoLifeOnRecruitAndNormalEvenPlayedBadly(Difficulty difficulty)
    {
        var downedTotal = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            ulong s = seed;
            var original = Start(
                Create("quiet_night", difficulty, s),
                new UtilityAi(Data, difficulty: MissionSetup.AiDifficultyOf(difficulty))
            );
            var log = PlayBadly(original, 40, out var downed);
            downedTotal += downed;

            // The recorded commands replay to the same end state, with the same lives.
            var replay = TacticalEngine.Replay(
                s,
                log,
                _ => Create("quiet_night", difficulty, s),
                Data,
                new UtilityAi(Data, difficulty: MissionSetup.AiDifficultyOf(difficulty))
            );
            Assert.Equal(original.State.StateHash(), replay.State.StateHash());

            var soldiers = original.State.Units.Where(u => u.Faction == Faction.Firewall).ToList();
            Assert.All(soldiers, u => Assert.True(u.IsAlive, $"{u.DisplayName} died, seed {seed}"));
            if (original.State.Result is { } result)
                Assert.All(result.Soldiers, r => Assert.True(r.Survived, $"{r.Name}, seed {seed}"));
        }
        // The protection was actually used: somebody went down, and nobody died.
        Assert.True(downedTotal > 0, "the bad player never got anyone hurt");
    }

    [Fact]
    public void QuietNightCanCostLivesOnVeteran()
    {
        var state = Create("quiet_night", Difficulty.Veteran);
        Assert.All(
            state.Units.Where(u => u.Faction == Faction.Firewall),
            u => Assert.False(u.CannotDie)
        );
    }

    [Fact]
    public void ABleedOutEndsInStabilizingForAProtectedSoldier()
    {
        var state = Create("quiet_night");
        var engine = Start(state);
        var soldier = state.Units.First(u => u.Faction == Faction.Firewall);
        soldier.Hp = 0;
        soldier.Statuses.BleedingOutTurnsLeft = 1;
        engine.EndPlayerPhase();
        Assert.True(soldier.IsAlive);
        Assert.True(soldier.Statuses.Stabilized);
        Assert.False(soldier.Statuses.IsBleedingOut);
    }

    [Fact]
    public void QuietNightIsWonByRescuingThreeCiviliansAndEndsWithADialogue()
    {
        var state = Create("quiet_night");
        var engine = Start(state);
        var soldier = state.Units.First(u => u.Faction == Faction.Firewall);
        foreach (var civilian in state.Units.Where(Civilians.IsCivilian))
            civilian.Evacuated = true;
        var events = engine.EndPlayerPhase();
        Assert.Equal(MissionOutcome.Success, state.Result!.Outcome);
        var farewell = events.OfType<DialogueRequested>().Select(d => d.Speaker).ToList();
        Assert.Equal(["kaur", "okafor", "voss"], farewell);
        Assert.IsType<MissionEnded>(events[^1]);
        Assert.Equal(3, state.Result.CiviliansSaved);
        Assert.Contains(state.Result.Soldiers, s => s.Name == "Sofia Marek");
        _ = soldier;
    }

    // ------------------------------------------------------------------ Relay Hunt

    [Fact]
    public void RelayHuntSetsUpATwentyHpRelayAndAProxyHeavyDefence()
    {
        var state = Create("relay_hunt");
        var relay = state.Units.Single(u => u.DefId == SabotageObjective.RelayId);
        Assert.Equal((20, 20), (relay.Hp, relay.MaxHp));
        Assert.Equal(new GridPos(29, 24), relay.Position);
        var pods = state
            .Pods.Select(p => p.Members.Select(m => state.Unit(m).DefId).ToList())
            .ToList();
        Assert.Equal(2, pods.Count(p => p.Contains("proxy")));
        Assert.Single(pods, p => p.Contains("warden"));
        Assert.Single(pods, p => p.Contains("enforcer"));
        Assert.Equal((36, 30), (state.Map.Width, state.Map.Height));
    }

    [Fact]
    public void TheRelayHuntRelaySpawnsAHuskEveryTurn()
    {
        var state = Create("relay_hunt");
        var engine = Start(state);
        var husks = 0;
        for (var turn = 1; turn <= 3; turn++)
        {
            var events = engine.EndPlayerPhase();
            var spawned = events.OfType<UnitSpawned>().Count(s => s.DefId == "husk");
            Assert.Equal(1, spawned);
            husks += spawned;
        }
        Assert.Equal(3, husks);
    }

    [Fact]
    public void DestroyingTheRelayOpensItsTileAndAWalkOntoItRecoversTheCore()
    {
        var state = Create("relay_hunt");
        var engine = Start(state);
        var relay = state.Units.Single(u => u.DefId == SabotageObjective.RelayId);
        var tile = relay.Position;
        Assert.False(state.Map.IsWalkable(tile));

        // Shot to pieces by a soldier next to it.
        var gunner = state.Units.First(u => u.Faction == Faction.Firewall);
        gunner.Position = new GridPos(tile.X, tile.Y - 2);
        relay.Hp = 1;
        var killed = new List<GameEvent>();
        for (var i = 0; i < 40 && relay.IsAlive; i++)
        {
            gunner.ActionPoints = 2;
            gunner.Weapon!.Ammo = gunner.Weapon.Def.Clip;
            killed.AddRange(
                engine.Execute(
                    new UseAbilityCommand(gunner.Id, AbilityRegistry.Shoot, Target.Unit(relay.Id))
                )
            );
            if (state.Phase != TacticalPhase.Player)
                break;
        }
        Assert.False(relay.IsAlive);
        Assert.True(state.Map.IsWalkable(tile));
        Assert.Contains(killed, e => e is TileChanged t && t.Pos == tile && t.To == TileType.Floor);
        Assert.False(state.Story!.CoreRecovered);

        // A soldier walks onto the wreck.
        var soldier = state.Units.First(u => u.Faction == Faction.Firewall);
        soldier.Position = new GridPos(tile.X, tile.Y - 2);
        soldier.ActionPoints = 2;
        var step = engine.Execute(new MoveCommand(soldier.Id, tile));
        Assert.Contains(step, e => e is RelayCoreRecovered);
        Assert.True(state.Story.CoreRecovered);
        Assert.True(state.Story.IsDone("recover_core"));
        Assert.Null(state.Result);
    }

    [Fact]
    public void RelayHuntNeedsTheCoreAndAnEvacToSucceed()
    {
        var state = Create("relay_hunt");
        var engine = Start(state);
        var relay = state.Units.Single(u => u.DefId == SabotageObjective.RelayId);
        relay.IsAlive = false;
        relay.Hp = 0;
        foreach (var soldier in state.Units.Where(u => u.Faction == Faction.Firewall))
            soldier.Evacuated = true;
        // Out of the fight without the core: no victory.
        engine.Execute(new AbortMissionCommand());
        Assert.Equal(MissionOutcome.Aborted, state.Result!.Outcome);
        Assert.Empty(state.Result.Flags);

        var good = Create("relay_hunt");
        var goodEngine = Start(good);
        good.Story!.CoreRecovered = true;
        good.Story.Flags.Add("relay_core");
        good.Units.Single(u => u.DefId == SabotageObjective.RelayId).IsAlive = false;
        foreach (var soldier in good.Units.Where(u => u.Faction == Faction.Firewall))
            soldier.Evacuated = true;
        goodEngine.EndPlayerPhase();
        Assert.Equal(MissionOutcome.Success, good.Result!.Outcome);
        Assert.Contains("relay_core", good.Result.Flags);
        // The relay's Cores come with the success, and the mission asks -3 Convergence.
        Assert.True(good.Result.LootCollected.Cores >= 3);
        Assert.Equal(-3, Data.Missions["relay_hunt"].Parameters["convergenceReward"]);
    }

    // ------------------------------------------------------------------ Hard Shutdown

    private static (TacticalState State, TacticalEngine Engine, TacticalUnit Soldier) AtTerminal()
    {
        var state = Create("hard_shutdown");
        var engine = Start(state);
        var terminal = state.Map.Objectives.Single();
        var soldier = state.Units.First(u => u.Faction == Faction.Firewall);
        soldier.Position = new GridPos(terminal.X, terminal.Y - 1);
        return (state, engine, soldier);
    }

    private static UseAbilityCommand Uplink(TacticalUnit soldier) =>
        new(soldier.Id, UplinkAbility.AbilityId, Target.None);

    [Fact]
    public void HardShutdownSetupHasTheGuardianAndEscortsAsleep()
    {
        var state = Create("hard_shutdown");
        Assert.Equal((40, 30), (state.Map.Width, state.Map.Height));
        Assert.Single(state.Map.Objectives);
        Assert.Contains(state.Units, u => u.DefId == "cradle_guardian");
        Assert.All(state.Pods, p => Assert.False(p.Active));
        Assert.All(
            state.Units.Where(u => u.Faction == Faction.Firewall),
            u => Assert.Contains(UplinkAbility.AbilityId, u.Abilities)
        );
        Assert.Equal(Biome.None, state.Map.Biome);
    }

    [Fact]
    public void TheUplinkNeedsASoldierNextToTheTerminal()
    {
        var state = Create("hard_shutdown");
        var engine = Start(state);
        var far = state.Units.First(u => u.Faction == Faction.Firewall);
        Assert.False(engine.Validate(Uplink(far)).IsValid);

        var (_, nearEngine, near) = AtTerminal();
        Assert.True(nearEngine.Validate(Uplink(near)).IsValid);
    }

    [Fact]
    public void StartingTheUplinkWakesTheGuardianAndTheEscorts()
    {
        var (state, engine, soldier) = AtTerminal();
        var events = engine.Execute(Uplink(soldier));
        Assert.Contains(events, e => e is UplinkStarted { Turns: 4 });
        Assert.Equal(1, soldier.ActionPoints);
        Assert.Contains(events, e => e is ObjectiveUpdated { Id: "reach_terminal", Done: true });
        Assert.Equal(3, events.OfType<PodActivated>().Count());
        Assert.True(state.Pods.First(p => p.ScriptId == "guardian").Active);
        Assert.Contains(events, e => e is DialogueRequested { Speaker: "meridian" });
        Assert.False(engine.Validate(Uplink(soldier)).IsValid);
    }

    [Fact]
    public void TheUploadCountsDownOnlyWhileASoldierStaysBesideTheTerminal()
    {
        var (state, engine, soldier) = AtTerminal();
        engine.Execute(Uplink(soldier));
        var uplink = state.Story!.Uplink;
        Assert.Equal(4, uplink.TurnsLeft);

        var turn = engine.EndPlayerPhase();
        Assert.Contains(turn, e => e is UplinkProgress { TurnsLeft: 3, Paused: false });
        Assert.Equal(3, uplink.TurnsLeft);

        // Walk away: the countdown waits.
        soldier.Position = new GridPos(soldier.Position.X, soldier.Position.Y - 6);
        foreach (var other in state.Units.Where(u => u.Faction == Faction.Firewall))
            other.Position = soldier.Position;
        var paused = engine.EndPlayerPhase();
        Assert.Contains(paused, e => e is UplinkProgress { TurnsLeft: 3, Paused: true });
        Assert.Equal(3, uplink.TurnsLeft);

        // Come back: it resumes.
        var terminal = state.Map.Objectives.Single();
        soldier.Position = new GridPos(terminal.X + 1, terminal.Y - 1);
        engine.EndPlayerPhase();
        Assert.Equal(2, uplink.TurnsLeft);
    }

    [Fact]
    public void VictoryNeedsTheUploadAndAKilledGuardian()
    {
        var (state, engine, soldier) = AtTerminal();
        engine.Execute(Uplink(soldier));
        var guardian = state.Units.Single(u => u.DefId == "cradle_guardian");

        // The upload alone is not enough.
        state.Story!.Uplink.TurnsLeft = 1;
        engine.EndPlayerPhase();
        Assert.True(state.Story.Uplink.Complete);
        Assert.True(state.Story.IsDone("upload"));
        Assert.Null(state.Result);

        // The Guardian alone is not either.
        var (state2, engine2, soldier2) = AtTerminal();
        engine2.Execute(Uplink(soldier2));
        state2.Units.Single(u => u.DefId == "cradle_guardian").IsAlive = false;
        engine2.EndPlayerPhase();
        Assert.Null(state2.Result);
        Assert.False(state2.Story!.Uplink.Complete);

        // Both, and the farewell comes before the result.
        guardian.IsAlive = false;
        guardian.Hp = 0;
        var events = engine.EndPlayerPhase();
        Assert.Equal(MissionOutcome.Success, state.Result!.Outcome);
        var farewell = events
            .OfType<DialogueRequested>()
            .Where(d => d.Speaker == "meridian")
            .ToList();
        Assert.Equal(4, farewell.Count);
        Assert.IsType<MissionEnded>(events[^1]);
        var all = events.ToList();
        Assert.True(all.IndexOf(farewell[^1]) < all.FindIndex(e => e is MissionEnded));
    }

    [Fact]
    public void MeridianTauntsAtTheGuardiansHpThresholds()
    {
        var (state, engine, soldier) = AtTerminal();
        engine.Execute(Uplink(soldier));
        var guardian = state.Units.Single(u => u.DefId == "cradle_guardian");
        var said = new List<string>();
        foreach (var hp in new[] { 24, 14, 6 })
        {
            guardian.Hp = hp;
            said.AddRange(Lines(engine.EndPlayerPhase()).Where(l => l.Length > 0));
        }
        Assert.Equal(
            3,
            said.Count(l =>
                state.Story!.Script.Triggers.Any(t =>
                    t.Do.Any(a => a.Dialogue is { } d && d[1] == l && t.On.HpBelow is not null)
                )
            )
        );
    }

    [Fact]
    public void AStoryMissionReplaysToTheSameState()
    {
        const ulong seed = 9;
        var original = Start(Create("hard_shutdown", seed: seed));
        var soldier = original.State.Units.First(u => u.Faction == Faction.Firewall);
        var terminal = original.State.Map.Objectives.Single();
        soldier.Position = new GridPos(terminal.X, terminal.Y - 1);
        // Teleporting is not a command, so the replay starts from the same placed state.
        original.Execute(Uplink(soldier));
        original.EndPlayerPhase();
        original.EndPlayerPhase();

        var replay = TacticalEngine.Replay(
            seed,
            original.Log.Commands,
            _ =>
            {
                var state = Create("hard_shutdown", seed: seed);
                state.Units.First(u => u.Faction == Faction.Firewall).Position = new GridPos(
                    terminal.X,
                    terminal.Y - 1
                );
                return state;
            },
            Data
        );
        Assert.Equal(original.State.StateHash(), replay.State.StateHash());
        Assert.Equal(original.State.Story!.Uplink.TurnsLeft, replay.State.Story!.Uplink.TurnsLeft);
    }
}
