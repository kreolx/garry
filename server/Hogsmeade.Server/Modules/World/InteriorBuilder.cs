using System.Numerics;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

internal static class InteriorBuilder
{
    private const float WallThickness = 8f;

    public static InteriorDescriptor Build(
        BuildingTemplate template,
        string buildingId,
        string doorId,
        string interiorId,
        Vector2 returnPoint,
        ref DeterministicStream stream)
    {
        var width = template.InteriorWidthTiles;
        var height = template.InteriorHeightTiles;
        var exitTileX = width / 2;
        var exitTileY = height - 1;

        var interior = new InteriorDescriptor
        {
            InteriorId = interiorId,
            BuildingId = buildingId,
            WidthTiles = (uint)width,
            HeightTiles = (uint)height,
            SpawnPoint = new Vec2 { X = exitTileX * 32f + 16f, Y = (height - 2) * 32f + 16f },
            ReturnPoint = new Vec2 { X = returnPoint.X, Y = returnPoint.Y },
        };

        var doorwayLeft = exitTileX * 32f;
        var doorwayRight = doorwayLeft + 32f;
        var bottomY = height * 32f;

        interior.Collisions.Add(Wall($"{interiorId}_wall_n", 0, 0, width * 32f, WallThickness));
        interior.Collisions.Add(Wall($"{interiorId}_wall_s_left", 0, bottomY - WallThickness, doorwayLeft, WallThickness));
        interior.Collisions.Add(Wall($"{interiorId}_wall_s_right", doorwayRight, bottomY - WallThickness, width * 32f - doorwayRight, WallThickness));
        interior.Collisions.Add(Wall($"{interiorId}_wall_w", 0, WallThickness, WallThickness, bottomY - WallThickness * 2f));
        interior.Collisions.Add(Wall($"{interiorId}_wall_e", width * 32f - WallThickness, WallThickness, WallThickness, bottomY - WallThickness * 2f));

        interior.Exits.Add(new DoorDescriptor
        {
            DoorId = $"{doorId}_exit",
            BuildingId = buildingId,
            Position = new Vec2 { X = exitTileX * 32f + 16f, Y = bottomY - WallThickness / 2f },
            ApproachTile = new TileCoord { X = exitTileX, Y = height - 2 },
            TargetInteriorId = string.Empty,
            Facing = Direction.Down,
        });

        var ctx = new PlacementContext(width, height, exitTileX, interior);

        switch (template.Style)
        {
            case BuildingStyle.Inn:
                BuildInn(ctx, template.Variant, ref stream);
                break;
            case BuildingStyle.Shop:
                BuildShop(ctx, template.Variant, ref stream);
                break;
            default:
                BuildHouse(ctx, template.Variant, ref stream);
                break;
        }

        return interior;
    }

    private static void BuildInn(PlacementContext ctx, int variant, ref DeterministicStream stream)
    {
        var barOnLeft = variant != 1;
        if (barOnLeft)
        {
            ctx.AddFurniture("bar_counter", 1, 2, 3, 1);
            ctx.AddFurniture("bar_counter", 5, 2, 2, 1);
            ctx.AddFurniture("shelf", 1, 1, 1, 1);
            ctx.AddFurniture("barrel", 6, 1, 1, 1);
        }
        else
        {
            ctx.AddFurniture("bar_counter", 9, 2, 2, 1);
            ctx.AddFurniture("bar_counter", 12, 2, 3, 1);
            ctx.AddFurniture("bar_counter", 14, 3, 1, 2);
            ctx.AddFurniture("shelf", 9, 1, 1, 1);
            ctx.AddFurniture("barrel", 14, 1, 1, 1);
        }

        var keeperX = barOnLeft ? 4 : 11;
        var barkeeperName = BuildingCatalog.PickBarkeeper(variant);
        ctx.AddNpc("npc_barkeeper", barkeeperName.Value, barkeeperName.Gender, "barkeeper", keeperX, 2, Direction.Down,
            $"dlg_{ctx.Interior.BuildingId}_barkeeper");

        var leftTableX = 2;
        var rightTableX = ctx.Width - 4;
        ctx.AddFurniture("table_round", leftTableX, 5, 2, 2);
        ctx.AddFurniture("table_round", rightTableX, 5, 2, 2);

        AddTableSeats(ctx, leftTableX, 5);
        AddTableSeats(ctx, rightTableX, 5);

        if (variant == 0)
        {
            ctx.AddFurniture("table", 9, 2, 2, 1);
            AddSeat(ctx, 9, 3, Direction.Up);
        }

        var fireplaceX = barOnLeft ? ctx.Width - 3 : 1;
        ctx.AddFurniture("fireplace", fireplaceX, 1, 2, 1);
        ctx.AddFurniture("barrel", barOnLeft ? ctx.Width - 2 : 1, 8, 1, 1);
        ctx.AddDecor("rug", ctx.ExitTileX - 1, 3, 3, 2);
        ctx.AddDecor("lamp", 1, 4, 1, 1, solid: false);
        ctx.AddDecor("lamp", ctx.Width - 2, 4, 1, 1, solid: false);

        var patronName = BuildingCatalog.PickPatron(ref stream);
        var patronX = barOnLeft ? ctx.Width - 3 : 2;
        ctx.AddNpc("npc_patron", patronName.Value, patronName.Gender, "patron", patronX, 4,
            barOnLeft ? Direction.Left : Direction.Right,
            $"dlg_{ctx.Interior.BuildingId}_patron");
    }

    private static void BuildShop(PlacementContext ctx, int variant, ref DeterministicStream stream)
    {
        var counterLeft = variant == 0 ? 1 : ctx.Width - 5;
        var keeperX = counterLeft + 2;
        ctx.AddFurniture("shop_counter", counterLeft, 2, 2, 1);
        ctx.AddFurniture("shop_counter", counterLeft + 3, 2, 1, 1);

        var mainShelfX = variant == 0 ? ctx.Width - 4 : 1;
        ctx.AddFurniture("shelf", mainShelfX, 1, 3, 1);
        ctx.AddFurniture("shelf", 1, 4, 1, 3);
        ctx.AddFurniture("shelf", ctx.Width - 2, 4, 1, 3);
        ctx.AddFurniture("crate", 1, 7, 1, 1);
        ctx.AddFurniture("barrel", ctx.Width - 2, 7, 1, 1);
        ctx.AddDecor("rug", ctx.ExitTileX - 1, 4, 3, 2);
        ctx.AddDecor("lamp", ctx.Width / 2, 1, 1, 1, solid: false);

        var shopkeeperName = BuildingCatalog.PickShopkeeper(ref stream);
        ctx.AddNpc("npc_shopkeeper", shopkeeperName.Value, shopkeeperName.Gender, "shopkeeper", keeperX, 2,
            Direction.Down, $"dlg_{ctx.Interior.BuildingId}_shopkeeper");

        AddSeat(ctx, ctx.Width / 2 + 2, 7, Direction.Left);
    }

    private static void BuildHouse(PlacementContext ctx, int variant, ref DeterministicStream stream)
    {
        ctx.AddFurniture("bed", 1, 1, 2, 3);
        ctx.AddFurniture("wardrobe", ctx.Width - 2, 1, 1, 2);
        ctx.AddFurniture("fireplace", ctx.Width / 2 - 1, 1, 2, 1);
        ctx.AddFurniture("table", 2, 5, 2, 1);
        AddSeat(ctx, 2, 4, Direction.Down);
        AddSeat(ctx, 3, 6, Direction.Up);
        ctx.AddFurniture("crate", ctx.Width - 2, ctx.Height - 3, 1, 1);
        ctx.AddDecor("rug", ctx.ExitTileX - 1, 3, 3, 2);
        ctx.AddDecor("lamp", ctx.Width - 2, 3, 1, 1, solid: false);

        if (variant != 1)
        {
            var residentName = BuildingCatalog.PickHouseholder(ref stream);
            ctx.AddNpc("npc_resident", residentName.Value, residentName.Gender, "resident", ctx.Width - 3, 4,
                Direction.Left, $"dlg_{ctx.Interior.BuildingId}_resident");
        }
    }

    private static void AddTableSeats(PlacementContext ctx, int tableX, int tableY)
    {
        AddSeat(ctx, tableX - 1, tableY, Direction.Right);
        AddSeat(ctx, tableX + 2, tableY, Direction.Left);
        AddSeat(ctx, tableX, tableY + 2, Direction.Up);
        AddSeat(ctx, tableX + 1, tableY + 2, Direction.Up);
    }

    private static void AddSeat(PlacementContext ctx, int tileX, int tileY, Direction facing)
    {
        if (!ctx.IsFreeForActor(tileX, tileY))
        {
            return;
        }

        var (x, y) = TileCenter(tileX, tileY);
        var seatIndex = ctx.Interior.Seats.Count;
        ctx.Interior.Decor.Add(new DecorInstance
        {
            DecorId = $"{ctx.Interior.InteriorId}_stool_{seatIndex}",
            TemplateId = "stool",
            Position = new Vec2 { X = x, Y = y },
        });
        ctx.Interior.Seats.Add(new SeatDescriptor
        {
            SeatId = $"{ctx.Interior.InteriorId}_seat_{seatIndex}",
            Position = new Vec2 { X = x, Y = y },
            Facing = facing,
        });
    }

    private static (float X, float Y) TileCenter(int tileX, int tileY) => (tileX * 32f + 16f, tileY * 32f + 16f);

    private static CollisionRect Wall(string id, float x, float y, float width, float height) =>
        new() { ColliderId = id, Bounds = new Rect { X = x, Y = y, Width = width, Height = height } };

    private sealed class PlacementContext
    {
        public PlacementContext(int width, int height, int exitTileX, InteriorDescriptor interior)
        {
            Width = width;
            Height = height;
            ExitTileX = exitTileX;
            Interior = interior;
        }

        public int Width { get; }
        public int Height { get; }
        public int ExitTileX { get; }
        public InteriorDescriptor Interior { get; }

        public void AddFurniture(string templateId, int tileX, int tileY, int widthTiles, int heightTiles)
        {
            var box = new Aabb(tileX * 32f + 6f, tileY * 32f + 6f, widthTiles * 32f - 12f, heightTiles * 32f - 12f);
            var decorId = $"{Interior.InteriorId}_{templateId}_{Interior.Decor.Count}";
            Interior.Decor.Add(new DecorInstance
            {
                DecorId = decorId,
                TemplateId = templateId,
                Position = new Vec2 { X = (tileX + widthTiles / 2f) * 32f, Y = (tileY + heightTiles / 2f) * 32f },
                FlipX = (Interior.Decor.Count & 1) == 1,
                Collision = new CollisionRect { ColliderId = $"{decorId}_col", Bounds = box.ToRect() },
            });
            Interior.Collisions.Add(new CollisionRect { ColliderId = $"{decorId}_col", Bounds = box.ToRect() });
        }

        public void AddDecor(string templateId, int tileX, int tileY, int widthTiles, int heightTiles, bool solid = false)
        {
            var decorId = $"{Interior.InteriorId}_{templateId}_{Interior.Decor.Count}";
            var decor = new DecorInstance
            {
                DecorId = decorId,
                TemplateId = templateId,
                Position = new Vec2 { X = (tileX + widthTiles / 2f) * 32f, Y = (tileY + heightTiles / 2f) * 32f },
            };
            if (solid)
            {
                var box = new Aabb(tileX * 32f + 6f, tileY * 32f + 6f, widthTiles * 32f - 12f, heightTiles * 32f - 12f);
                decor.Collision = new CollisionRect { ColliderId = $"{decorId}_col", Bounds = box.ToRect() };
                Interior.Collisions.Add(decor.Collision.Clone());
            }

            Interior.Decor.Add(decor);
        }

        public void AddNpc(string suffix, string name, NpcGender gender, string role, int tileX, int tileY, Direction facing, string dialogueId)
        {
            if (!IsFreeForActor(tileX, tileY))
            {
                return;
            }

            var (x, y) = TileCenter(tileX, tileY);
            Interior.Npcs.Add(new NpcDescriptor
            {
                NpcId = $"{Interior.InteriorId}_{suffix}",
                DisplayName = name,
                Role = role,
                Position = new Vec2 { X = x, Y = y },
                Facing = facing,
                DialogueId = dialogueId,
                Gender = gender,
            });
        }

        public bool IsFreeForActor(int tileX, int tileY)
        {
            if (tileX < 1 || tileY < 1 || tileX >= Width - 1 || tileY >= Height - 1)
            {
                return false;
            }

            var (x, y) = TileCenter(tileX, tileY);
            foreach (var collision in Interior.Collisions)
            {
                if (WorldCollision.CircleIntersectsRect(x, y, 10f, collision.Bounds))
                {
                    return false;
                }
            }

            foreach (var seat in Interior.Seats)
            {
                if (MathF.Abs(seat.Position.X - x) < 1f && MathF.Abs(seat.Position.Y - y) < 1f)
                {
                    return false;
                }
            }

            foreach (var npc in Interior.Npcs)
            {
                if (MathF.Abs(npc.Position.X - x) < 1f && MathF.Abs(npc.Position.Y - y) < 1f)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
