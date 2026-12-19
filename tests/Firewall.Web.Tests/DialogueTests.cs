using Firewall.Rules;
using Firewall.Rules.Data;
using Firewall.Rules.Tactical;
using Firewall.Web.Dialogue;
using Firewall.Web.Playback;
using Firewall.Web.Scenes;

namespace Firewall.Web.Tests;

public class DialogueTests
{
    [Fact]
    public void TextTypesOutAndFirstAdvanceRevealsTheRest()
    {
        var box = new DialogueBox();
        box.Enqueue("kaur", "Hold the line.");
        Assert.True(box.IsOpen);
        Assert.Equal("", box.VisibleText);

        box.Update(0.25f);
        Assert.NotEqual("", box.VisibleText);
        Assert.False(box.FullyShown);

        box.Advance();
        Assert.Equal("Hold the line.", box.VisibleText);
        Assert.True(box.IsOpen);

        box.Advance();
        Assert.False(box.IsOpen);
    }

    [Fact]
    public void LinesPlayInOrderAndTypingRestartsForEachOne()
    {
        var box = new DialogueBox();
        box.Enqueue("kaur", "One.");
        box.Enqueue("okafor", "Two.");
        Assert.Equal(1, box.Pending);

        box.Advance();
        box.Advance();
        Assert.Equal("okafor", box.Current!.Value.Speaker);
        Assert.Equal("", box.VisibleText);
        box.Advance();
        box.Advance();
        Assert.False(box.IsOpen);
    }

    [Fact]
    public void AdvanceOnAnEmptyBoxDoesNothing()
    {
        var box = new DialogueBox();
        box.Advance();
        Assert.False(box.IsOpen);
    }

    [Fact]
    public void EverySpeakerHasAStyleAndMeridianGlitches()
    {
        foreach (var id in new[] { "kaur", "okafor", "voss", "meridian" })
            Assert.StartsWith("unit.", SpeakerStyle.Of(id).Frame);
        Assert.True(SpeakerStyle.Of("meridian").Glitchy);
        Assert.False(SpeakerStyle.Of("kaur").Glitchy);
        Assert.Equal("MERIDIAN", SpeakerStyle.Of("meridian").Name);
    }

    [Fact]
    public void PlaybackWaitsForTheDialogueToBeDismissed()
    {
        var box = new DialogueBox();
        var ctx = new EventPlayerContext
        {
            SceneEvent = e =>
            {
                if (e is DialogueRequested d)
                    box.Enqueue(d.Speaker, d.Text);
            },
            IsDialogueOpen = () => box.IsOpen,
        };
        var player = new EventPlayer(new ViewModel(), ctx, AnimationFactory.Create);
        player.Enqueue([new DialogueRequested("meridian", "Hello."), new MissionStarted()]);

        for (var i = 0; i < 100; i++)
            player.Update(0.05f);
        Assert.True(player.IsBusy);
        Assert.True(box.IsOpen);

        box.Advance();
        box.Advance();
        for (var i = 0; i < 10; i++)
            player.Update(0.05f);
        Assert.False(player.IsBusy);
    }

    [Fact]
    public void StoryMenuBuildsASquadOfTheChosenRank()
    {
        var model = new StoryMenuModel();
        Assert.Equal("quiet_night", model.MissionId);
        model.CycleMission(1);
        Assert.Equal("relay_hunt", model.MissionId);
        model.CycleMission(-2);
        Assert.Equal("hard_shutdown", model.MissionId);

        var spec = model.ToSpec(7);
        Assert.Equal(MissionType.Story, spec.Type);
        Assert.Equal("hard_shutdown", spec.StoryId);

        while (model.Rank != Rank.Rookie)
            model.CycleRank(1);
        Assert.Null(model.BuildSquad(GameData.Empty));
    }
}
