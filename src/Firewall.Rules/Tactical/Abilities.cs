using Firewall.Rules.Data;
using Firewall.Rules.Rng;

namespace Firewall.Rules.Tactical;

/// <summary>Everything a handler needs to validate or run one ability use.</summary>
public sealed record AbilityContext(
    TacticalState State,
    TacticalUnit User,
    Target Target,
    GameData Data,
    AbilityDef Def,
    IRandom Rng,
    List<GameEvent> Events
);

/// <summary>
/// The behaviour of one ability. The engine has already checked AP, cooldown, phase and target
/// shape; <see cref="Validate"/> adds the ability's own rules (range, line of sight, ammo).
/// </summary>
public interface IAbilityHandler
{
    ValidationResult Validate(AbilityContext ctx);

    /// <summary>Applies the effect and appends its events. AP, cooldown and <see cref="AbilityUsed"/> are the engine's.</summary>
    void Execute(AbilityContext ctx);
}

/// <summary>
/// An ability the targeting UI can show odds for: a shot's hit chance, a hack's success chance.
/// Handlers without it (Suppression, Overclock) have nothing to preview.
/// </summary>
public interface IAbilityPreview
{
    ShotPreview? Preview(AbilityContext ctx, TacticalUnit target);
}

/// <summary>Ability handlers by ability id.</summary>
public sealed class AbilityRegistry
{
    public const string Shoot = "shoot";
    public const string Melee = "melee_attack";
    public const string Overwatch = "overwatch";
    public const string Reload = "reload";
    public const string HunkerDown = "hunker_down";
    public const string Evac = "evac";

    /// <summary>Pick up an adjacent downed squadmate or a capturable Proxy.</summary>
    public const string Carry = "carry";

    /// <summary>Put the carried unit down.</summary>
    public const string Drop = "drop";

    // Utility items (#31): the ability of an item has the item's id.
    public const string FragGrenade = "frag_grenade";
    public const string SmokeGrenade = "smoke_grenade";
    public const string LaceJammer = "lace_jammer";
    public const string BreachCharge = "breach_charge";
    public const string Medkit = "medkit";
    public const string ArcStunner = "arc_stunner";

    /// <summary>The Proxy's Overclock: +1 AP to an adjacent robot that has acted.</summary>
    public const string ProxyOverclock = "proxy_overclock";

    /// <summary>Passive (Cradle Guardian's Twin Volley): shooting doesn't end the turn.</summary>
    public const string DoubleShot = "double_shot";

    /// <summary>Passive: reaction shots can crit.</summary>
    public const string Sentinel = "sentinel";

    /// <summary>The standard actions every soldier has, in ability-bar order (hotkeys 1 to 5).</summary>
    public static IReadOnlyList<string> StandardActions { get; } =
    [Shoot, Overwatch, Reload, HunkerDown, Evac];

    private readonly Dictionary<string, IAbilityHandler> _handlers = new(StringComparer.Ordinal);

    /// <summary>The handlers implemented so far: the standard actions, Carry and Drop, the item abilities, the enemy abilities and every active class ability.</summary>
    public static AbilityRegistry CreateDefault()
    {
        var registry = new AbilityRegistry();
        registry.Register(Shoot, new ShootAbility());
        registry.Register(Melee, new ShootAbility(RangeType.Melee));
        registry.Register(Overwatch, new OverwatchAbility());
        registry.Register(Reload, new ReloadAbility());
        registry.Register(HunkerDown, new HunkerDownAbility());
        registry.Register(Evac, new EvacAbility());
        registry.Register(Carry, new CarryAbility());
        registry.Register(Drop, new DropAbility());
        registry.Register(FragGrenade, new ExplosiveAbility());
        registry.Register(BreachCharge, new ExplosiveAbility());
        registry.Register(SmokeGrenade, new SmokeAbility());
        registry.Register(LaceJammer, new LaceJammerAbility());
        registry.Register(Medkit, new MedkitAbility());
        registry.Register(ArcStunner, new ArcStunnerAbility());
        registry.Register(SuppressionAbility.AbilityId, new SuppressionAbility());
        registry.Register(ProxyOverclock, new OverclockAbility());
        registry.Register(UplinkAbility.AbilityId, new UplinkAbility());

        // The class abilities (#30). The shot abilities are plain shots with their own numbers.
        registry.Register(SoldierPerks.RunAndGun, new RunAndGunAbility());
        registry.Register(SoldierPerks.RapidFire, new ShootAbility());
        registry.Register(SoldierPerks.Headshot, new ShootAbility());
        registry.Register(SoldierPerks.Rupture, new ShootAbility());
        registry.Register(SoldierPerks.KillingZone, new OverwatchAbility());
        registry.Register(SoldierPerks.Hack, new HackAbility());
        registry.Register(SoldierPerks.Overclock, new AllyOverclockAbility());
        return registry;
    }

    public void Register(string abilityId, IAbilityHandler handler) =>
        _handlers[abilityId] = handler;

    public bool TryGet(string abilityId, out IAbilityHandler handler) =>
        _handlers.TryGetValue(abilityId, out handler!);
}
