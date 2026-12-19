using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.World;

public sealed record WorldMapOverview(
    int Version,
    int CellTiles,
    int TileMin,
    int TileSize,
    IReadOnlyList<int[]> Buildings,
    IReadOnlyList<int[]> Trees,
    IReadOnlyList<int[]> Ruins);

public sealed class WorldMapOverviewService
{
    public const int OverviewVersion = 1;
    public const int CellTiles = 8;

    private static readonly HashSet<string> TreeTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        "fir",
        "christmas_tree",
    };

    private static readonly HashSet<string> RuinTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        "rubble",
        "castle_tower",
        "castle_wall",
    };

    private readonly IChunkGenerator _generator;
    private readonly IOptions<WorldOptions> _options;
    private readonly Lazy<WorldMapOverview> _overview;

    public WorldMapOverviewService(IChunkGenerator generator, IOptions<WorldOptions> options)
    {
        _generator = generator;
        _options = options;
        _overview = new Lazy<WorldMapOverview>(BuildOverview, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public WorldMapOverview GetOverview() => _overview.Value;

    private WorldMapOverview BuildOverview()
    {
        var options = _options.Value;
        var buildings = new List<BuildingSummary>();
        var trees = new HashSet<(int CellX, int CellY)>();
        var ruins = new HashSet<(int CellX, int CellY)>();

        for (var chunkY = WorldTopology.ChunkMinY; chunkY <= WorldTopology.ChunkMaxY; chunkY++)
        {
            for (var chunkX = WorldTopology.ChunkMinX; chunkX <= WorldTopology.ChunkMaxX; chunkX++)
            {
                if (!WorldTopology.IsPlayableChunk(chunkX, chunkY))
                {
                    continue;
                }

                var chunk = _generator.Generate(options.WorldSeed, options.GeneratorVersion, chunkX, chunkY);

                foreach (var building in chunk.Buildings)
                {
                    var footprint = building.Footprint;
                    if (footprint is null)
                    {
                        continue;
                    }

                    var x = WorldMath.FloorToInt(footprint.X / (double)WorldMath.TileSizePx);
                    var y = WorldMath.FloorToInt(footprint.Y / (double)WorldMath.TileSizePx);
                    var width = WorldMath.FloorToInt(footprint.Width / (double)WorldMath.TileSizePx);
                    var height = WorldMath.FloorToInt(footprint.Height / (double)WorldMath.TileSizePx);
                    buildings.Add(new BuildingSummary(x, y, width, height, (int)building.Style));
                }

                foreach (var decor in chunk.Decor)
                {
                    var template = decor.TemplateId;
                    if (string.IsNullOrEmpty(template))
                    {
                        continue;
                    }

                    var isTree = TreeTemplates.Contains(template);
                    var isRuin = !isTree && RuinTemplates.Contains(template);
                    if (!isTree && !isRuin)
                    {
                        continue;
                    }

                    var position = decor.Position;
                    if (position is null)
                    {
                        continue;
                    }

                    var tileX = WorldMath.FloorToInt(position.X / (double)WorldMath.TileSizePx);
                    var tileY = WorldMath.FloorToInt(position.Y / (double)WorldMath.TileSizePx);
                    var cell = (WorldMath.FloorDiv(tileX, CellTiles), WorldMath.FloorDiv(tileY, CellTiles));
                    if (isTree)
                    {
                        trees.Add(cell);
                    }
                    else
                    {
                        ruins.Add(cell);
                    }
                }
            }
        }

        var buildingEntries = buildings
            .OrderBy(building => building.Y)
            .ThenBy(building => building.X)
            .ThenBy(building => building.Width)
            .ThenBy(building => building.Height)
            .ThenBy(building => building.Style)
            .Select(building => new[] { building.X, building.Y, building.Width, building.Height, building.Style })
            .ToArray();

        return new WorldMapOverview(
            OverviewVersion,
            CellTiles,
            WorldTopology.ChunkMinX * WorldMath.ChunkSizeTiles,
            WorldTopology.ChunkColumns * WorldMath.ChunkSizeTiles,
            buildingEntries,
            SortCells(trees),
            SortCells(ruins));
    }

    private static int[][] SortCells(HashSet<(int CellX, int CellY)> cells) =>
        cells
            .OrderBy(cell => cell.CellY)
            .ThenBy(cell => cell.CellX)
            .Select(cell => new[] { cell.CellX, cell.CellY })
            .ToArray();

    private readonly record struct BuildingSummary(int X, int Y, int Width, int Height, int Style);
}

public static class WorldMapEndpoints
{
    public static IEndpointRouteBuilder MapWorldMapEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/world/map", (WorldMapOverviewService service) =>
                Results.Json(service.GetOverview(), JsonSerializerOptions.Web))
            .AllowAnonymous();
        return endpoints;
    }
}
