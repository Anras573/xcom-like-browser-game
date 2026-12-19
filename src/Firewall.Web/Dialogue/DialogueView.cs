using System.Numerics;
using Firewall.Web.Assets;
using Firewall.Web.Rendering;
using Firewall.Web.Ui;
using Yaeger.Graphics;
using Yaeger.Platform;

namespace Firewall.Web.Dialogue;

/// <summary>Draws the <see cref="DialogueBox"/> in the bottom third of the screen.</summary>
public static class DialogueView
{
    // The sprites are top-down: the head sits in the middle of the 64 px cell.
    private const float CropU0 = 0.16f,
        CropU1 = 0.84f,
        CropV0 = 0.10f,
        CropV1 = 0.84f;

    private const float Height = 200f;
    private const float PortraitSize = 128f;

    public static void Draw(
        DialogueBox box,
        AssetRegistry assets,
        ScreenCanvas canvas,
        UiContext ui,
        float time
    )
    {
        if (box.Current is not { } line)
            return;
        var style = SpeakerStyle.Of(line.Speaker);
        var meridian = style.Glitchy;
        var canvasRect = ui.Space.CanvasRect;
        // A soft dim over the whole canvas (letterbox bars included) draws the eye to the panel.
        ui.Fill(canvasRect, new Vector4(0f, 0f, 0f, 0.25f));

        var panel = new UiRect(
            60f,
            UiSpace.LogicalHeight - Height - 24f,
            UiSpace.LogicalWidth - 120f,
            Height
        );
        ui.Panel(panel);
        var accent = meridian ? new Vector4(0.25f, 0.9f, 1f, 1f) : ui.Theme.Accent;
        ui.Fill(new UiRect(panel.X, panel.Y, panel.W, 3f), accent);

        var portrait = new UiRect(panel.X + 20f, panel.Y + 20f, PortraitSize, PortraitSize);
        ui.Fill(portrait, new Vector4(0.05f, 0.07f, 0.1f, 1f));
        DrawPortrait(assets, canvas, style, portrait, time);

        var name = style.Name;
        var textLeft = portrait.Right + 24f;
        var textWidth = panel.Right - 24f - textLeft;
        ui.Label(
            new UiRect(textLeft, panel.Y + 14f, textWidth, 28f),
            meridian ? Glitch(name, time) : name,
            ui.Theme.Title with
            {
                Color = new Color(style.TextColor.R, style.TextColor.G, style.TextColor.B),
            }
        );

        var body = ui.Theme.Body with
        {
            Size = 20,
            Color = new Color(style.TextColor.R, style.TextColor.G, style.TextColor.B),
        };
        var text = meridian && !box.FullyShown ? Glitch(box.VisibleText, time) : box.VisibleText;
        ui.Label(
            new UiRect(textLeft, panel.Y + 52f, textWidth, Height - 90f),
            meridian && box.FullyShown ? Flicker(box.VisibleText, time) : text,
            body,
            wrap: true
        );

        var hint = box.FullyShown
            ? (box.Pending > 0 ? "Click / Space: next" : "Click / Space: close")
            : "Click / Space: skip";
        ui.Label(
            new UiRect(panel.Right - 260f, panel.Bottom - 30f, 240f, 20f),
            hint,
            ui.Theme.Small,
            TextAlignment.Right
        );
    }

    private static void DrawPortrait(
        AssetRegistry assets,
        ScreenCanvas canvas,
        SpeakerStyle style,
        UiRect rect,
        float time
    )
    {
        var frame = assets.Frame(style.Frame);
        var col = frame.FrameIndex % frame.Columns;
        var row = frame.FrameIndex / frame.Columns;
        var u0 = (col + CropU0) / frame.Columns;
        var u1 = (col + CropU1) / frame.Columns;
        // UV v runs up the texture: the top of the cell is the larger v.
        var v0 = 1f - (row + CropV1) / frame.Rows;
        var v1 = 1f - (row + CropV0) / frame.Rows;
        var tint = new Vector4(style.Tint.R / 255f, style.Tint.G / 255f, style.Tint.B / 255f, 1f);
        var shift = style.Glitchy && MathF.Sin(time * 23f) > 0.85f ? 4f : 0f;
        canvas.Image(
            frame.TexturePath,
            rect.Position + new Vector2(shift, 0f),
            rect.Size,
            new Vector2(u0, v0),
            new Vector2(u1, v1),
            tint
        );
    }

    // Now and then a character of MERIDIAN's text is swapped for static.
    private static string Glitch(string text, float time)
    {
        const string noise = "#%@&01";
        var tick = (int)(time * 12f);
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] != ' ' && (i * 31 + tick * 17) % 41 == 0)
                chars[i] = noise[(i + tick) % noise.Length];
        return new string(chars);
    }

    private static string Flicker(string text, float time) =>
        MathF.Sin(time * 7f) > 0.97f ? Glitch(text, time) : text;
}
