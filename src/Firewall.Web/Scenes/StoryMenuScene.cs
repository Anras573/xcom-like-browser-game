using Firewall.Web.Input;
using Firewall.Web.Rendering;
using Firewall.Web.Ui;

namespace Firewall.Web.Scenes;

/// <summary>
/// "Story missions": launches Quiet Night, Relay Hunt or Hard Shutdown straight from the debug menu
/// with a squad of the chosen rank (#34). Esc goes back.
/// </summary>
public sealed class StoryMenuScene : SceneBase
{
    private const float RowHeight = 40f;
    private const float ArrowWidth = 36f;

    private static readonly StoryMenuModel Remembered = new();

    public override string Name => "Story missions";

    protected override void OnUpdate(float dt)
    {
        if (Ctx.Bindings.WasPressed(GameAction.Cancel))
            Ctx.Scenes.Pop();
    }

    protected override void DrawScreen(ScreenCanvas canvas, UiContext ui)
    {
        const float w = 640f;
        const float h = 360f;
        var body = ui.Panel(
            new UiRect((UiSpace.LogicalWidth - w) / 2f, (UiSpace.LogicalHeight - h) / 2f, w, h),
            "Story missions (debug)"
        );
        var y = body.Y;
        y = Row(ui, body, y, "Mission", Remembered.MissionName, Remembered.CycleMission);
        y = Row(
            ui,
            body,
            y,
            "Difficulty",
            Remembered.Difficulty.ToString(),
            Remembered.CycleDifficulty
        );
        y = Row(
            ui,
            body,
            y,
            "Squad rank",
            Remembered.Rank == Firewall.Rules.Data.Rank.Rookie
                ? "Rookie (the story's squad)"
                : Remembered.Rank.ToString(),
            Remembered.CycleRank
        );
        ui.Label(
            new UiRect(body.X, y + 6f, body.W, 60f),
            "Quiet Night always uses its four named rookies.",
            ui.Theme.Small,
            wrap: true
        );

        if (
            ui.Button(
                new UiRect(body.Right - 220f, body.Bottom - 44f, 220f, 44f),
                "Launch",
                ButtonStyle.Primary
            )
        )
            Ctx.Scenes.Replace(
                new SkirmishScene(
                    Remembered.ToSpec(Ctx.Seeds.Next() % 100_000),
                    Remembered.MissionId == "quiet_night" ? null : Remembered.BuildSquad(Ctx.Data)
                )
            );
        if (ui.Button(new UiRect(body.X, body.Bottom - 44f, 120f, 44f), "Back"))
            Ctx.Scenes.Pop();
    }

    private static float Row(
        UiContext ui,
        UiRect body,
        float y,
        string label,
        string value,
        Action<int> change
    )
    {
        ui.Label(new UiRect(body.X, y, 130f, RowHeight), label, ui.Theme.Body);
        if (ui.Button(new UiRect(body.X + 140f, y, ArrowWidth, RowHeight - 4f), "<"))
            change(-1);
        ui.Label(
            new UiRect(body.X + 140f + ArrowWidth, y, 330f - ArrowWidth, RowHeight),
            value,
            ui.Theme.Body,
            Yaeger.Platform.TextAlignment.Center
        );
        if (ui.Button(new UiRect(body.X + 470f, y, ArrowWidth, RowHeight - 4f), ">"))
            change(1);
        return y + RowHeight;
    }
}
