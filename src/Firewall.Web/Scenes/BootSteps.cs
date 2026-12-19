using Firewall.Rules.Data;
using Firewall.Rules.Tactical;
using Firewall.Web.Assets;
using Firewall.Web.Rendering;
using Yaeger.Browser;
using Yaeger.Platform;

namespace Firewall.Web.Scenes;

/// <summary>The loading sequence the boot scene runs: fonts, atlas manifests, textures, game data.</summary>
public static class BootSteps
{
    public static IReadOnlyList<BootStep> Create(
        SceneContext ctx,
        HttpClient http,
        BrowserRenderSurface surface
    )
    {
        AssetRegistry? registry = null;
        return
        [
            // First, so the progress label can be drawn from the second step on.
            new("Loading fonts", _ => TextStyles.LoadAsync()),
            new(
                "Loading atlas manifests",
                async _ => registry = await AssetRegistry.LoadAsync(http)
            ),
            new(
                "Loading textures",
                async progress =>
                {
                    // tiles.png has no spacing between tiles, so Linear bleeds neighbours at
                    // fractional camera positions. Must be set before the texture loads.
                    surface.SetSampling("assets/tiles.png", TextureSampling.Pixelated);
                    await surface.PreloadAsync(registry!.TexturePaths, progress);
                }
            ),
            new(
                "Loading game data",
                async _ =>
                {
                    var files = new Dictionary<string, string>();
                    foreach (var file in GameDataFiles.All)
                        files[file] = await http.GetStringAsync($"data/{file}");
                    var data = GameData.Load(f => files[f]);
                    var errors = data.Validate();
                    if (errors.Count > 0)
                        throw new InvalidDataException(
                            "Game data is invalid:\n" + string.Join('\n', errors)
                        );
                    var maps = new List<MapSource>();
                    foreach (var file in GameDataFiles.Maps)
                    {
                        var json = await http.GetStringAsync($"data/{file}");
                        // Parse now so a broken map fails the boot with its line and column.
                        maps.Add(new MapSource(data.LoadMap(json).Id, json));
                    }
                    ctx.MapSources = maps;

                    var stories = new List<StorySource>();
                    foreach (var file in GameDataFiles.Stories)
                    {
                        var script = GameData.LoadStory(await http.GetStringAsync($"data/{file}"));
                        var storyErrors = StoryValidator.Validate(
                            data,
                            script,
                            data.LoadMap(maps.First(m => m.Id == script.Map).Json)
                        );
                        if (storyErrors.Count > 0)
                            throw new InvalidDataException(
                                $"Story '{script.Id}' is invalid:\n"
                                    + string.Join('\n', storyErrors)
                            );
                        stories.Add(new StorySource(script.Id, script));
                    }
                    ctx.StorySources = stories;

                    var blockJson = new Dictionary<string, string>();
                    foreach (var file in GameDataFiles.Blocks)
                        blockJson[file] = await http.GetStringAsync($"data/{file}");
                    var blocks = BlockLibrary.Load(f => blockJson[f], GameDataFiles.Blocks);
                    var blockErrors = blocks.Validate(data.Tiles);
                    if (blockErrors.Count > 0)
                        throw new InvalidDataException(
                            "Map blocks are invalid:\n" + string.Join('\n', blockErrors)
                        );
                    ctx.Blocks = blocks;
                    ctx.Install(registry!, data);
                }
            ),
        ];
    }
}
