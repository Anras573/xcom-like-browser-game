namespace Firewall.Web.Dialogue;

/// <summary>
/// The story dialogue queue (#34): lines wait their turn, the text types out, and
/// <see cref="Advance"/> first reveals the rest of the line, then dismisses it. No drawing in here.
/// </summary>
public sealed class DialogueBox
{
    public const float CharsPerSecond = 48f;

    private readonly Queue<DialogueLine> _queue = new();
    private float _shown;

    public DialogueLine? Current { get; private set; }

    /// <summary>A line is on screen or waiting: the scene blocks other input.</summary>
    public bool IsOpen => Current is not null;

    public int Pending => _queue.Count;

    public bool FullyShown => Current is { } line && _shown >= line.Text.Length;

    /// <summary>The part of the line typed so far.</summary>
    public string VisibleText =>
        Current is { } line ? line.Text[..Math.Min(line.Text.Length, (int)_shown)] : "";

    public void Enqueue(string speaker, string text)
    {
        var line = new DialogueLine(speaker, text);
        if (Current is null)
            Start(line);
        else
            _queue.Enqueue(line);
    }

    public void Update(float dt)
    {
        if (Current is { } line && _shown < line.Text.Length)
            _shown = MathF.Min(line.Text.Length, _shown + dt * CharsPerSecond);
    }

    /// <summary>Click or Space: finish typing the line, or move to the next one.</summary>
    public void Advance()
    {
        if (Current is not { } line)
            return;
        if (_shown < line.Text.Length)
        {
            _shown = line.Text.Length;
            return;
        }
        if (_queue.Count > 0)
            Start(_queue.Dequeue());
        else
            Current = null;
    }

    private void Start(DialogueLine line)
    {
        Current = line;
        _shown = 0f;
    }
}

/// <summary>One line of dialogue; <paramref name="Speaker"/> is the script's speaker id.</summary>
public readonly record struct DialogueLine(string Speaker, string Text);

/// <summary>How each speaker looks: a head crop of a character sprite, a name and a text colour.</summary>
public readonly record struct SpeakerStyle(
    string Name,
    string Frame,
    (byte R, byte G, byte B) Tint,
    (byte R, byte G, byte B) TextColor,
    bool Glitchy
)
{
    public static SpeakerStyle Of(string speaker) =>
        speaker switch
        {
            "kaur" => new("Kaur", "unit.womanGreen.stand", (255, 255, 255), (225, 230, 240), false),
            "okafor" => new(
                "Okafor",
                "unit.manBrown.stand",
                (255, 255, 255),
                (225, 230, 240),
                false
            ),
            // Voss is the soldier sprite washed out to grey.
            "voss" => new("Voss", "unit.soldier1.stand", (150, 155, 165), (200, 205, 215), false),
            "meridian" => new(
                "MERIDIAN",
                "unit.robot1.stand",
                (90, 230, 255),
                (63, 220, 255),
                true
            ),
            _ => new(speaker, "unit.soldier1.stand", (255, 255, 255), (225, 230, 240), false),
        };
}
