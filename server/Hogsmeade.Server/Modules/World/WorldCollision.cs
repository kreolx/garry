using System.Numerics;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public readonly record struct Aabb(float X, float Y, float Width, float Height)
{
    public float Left => X;
    public float Top => Y;
    public float Right => X + Width;
    public float Bottom => Y + Height;

    public static Aabb FromRect(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    public static Aabb FromTile(long globalTileX, long globalTileY) =>
        new(globalTileX * WorldMath.TileSizePx, globalTileY * WorldMath.TileSizePx, WorldMath.TileSizePx, WorldMath.TileSizePx);

    public Rect ToRect() => new() { X = X, Y = Y, Width = Width, Height = Height };

    public bool Intersects(Aabb other) =>
        Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0 &&
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;

    public bool Contains(float px, float py) =>
        Width > 0 && Height > 0 && px >= X && px < Right && py >= Y && py < Bottom;

    public Aabb Inflate(float amount) => new(X - amount, Y - amount, Width + amount * 2f, Height + amount * 2f);
}

public static class WorldCollision
{
    public const float DefaultPlayerRadiusPx = 10f;
    private const float Epsilon = 1e-4f;

    public static bool AabbIntersects(Aabb a, Aabb b) => a.Intersects(b);

    public static bool CircleIntersectsAabb(Vector2 center, float radius, Aabb box) =>
        CircleIntersectsAabb(center.X, center.Y, radius, box);

    public static bool CircleIntersectsAabb(float cx, float cy, float radius, Aabb box)
    {
        if (radius < 0f || box.Width <= 0f || box.Height <= 0f)
        {
            return false;
        }

        var closestX = Math.Clamp(cx, box.Left, box.Right);
        var closestY = Math.Clamp(cy, box.Top, box.Bottom);
        var dx = cx - closestX;
        var dy = cy - closestY;
        return dx * dx + dy * dy < radius * radius - Epsilon;
    }

    public static bool CircleIntersectsRect(float cx, float cy, float radius, Rect rect) =>
        CircleIntersectsAabb(cx, cy, radius, Aabb.FromRect(rect));

    public static bool IsCircleFree(Vector2 center, float radius, IEnumerable<CollisionRect> collisions) =>
        IsCircleFree(center.X, center.Y, radius, collisions);

    public static bool IsCircleFree(float cx, float cy, float radius, IEnumerable<CollisionRect> collisions)
    {
        foreach (var collision in collisions)
        {
            if (CircleIntersectsRect(cx, cy, radius, collision.Bounds))
            {
                return false;
            }
        }

        return true;
    }

    public static Vector2 MoveCircle(
        Vector2 position,
        Vector2 delta,
        float radius,
        IEnumerable<CollisionRect> collisions,
        float maxSubstepPx = 8f)
    {
        var colliders = collisions as IReadOnlyList<CollisionRect> ?? collisions.ToArray();
        if (delta.LengthSquared() <= Epsilon * Epsilon)
        {
            return position;
        }

        var maxStep = Math.Max(1f, maxSubstepPx);
        var steps = Math.Max(1, (int)MathF.Ceiling(delta.Length() / maxStep));
        var step = delta / steps;
        var current = position;

        for (var i = 0; i < steps; i++)
        {
            if (step.X != 0f)
            {
                var candidateX = new Vector2(current.X + step.X, current.Y);
                if (IsCircleFree(candidateX, radius, colliders))
                {
                    current = candidateX;
                }
            }

            if (step.Y != 0f)
            {
                var candidateY = new Vector2(current.X, current.Y + step.Y);
                if (IsCircleFree(candidateY, radius, colliders))
                {
                    current = candidateY;
                }
            }
        }

        return current;
    }

    public static Vector2 DepenetrateCircle(Vector2 position, float radius, IEnumerable<CollisionRect> collisions)
    {
        var current = position;
        for (var iteration = 0; iteration < 8; iteration++)
        {
            var moved = false;
            foreach (var collision in collisions)
            {
                var box = Aabb.FromRect(collision.Bounds);
                if (!CircleIntersectsAabb(current, radius, box))
                {
                    continue;
                }

                var closestX = Math.Clamp(current.X, box.Left, box.Right);
                var closestY = Math.Clamp(current.Y, box.Top, box.Bottom);
                var dx = current.X - closestX;
                var dy = current.Y - closestY;
                var distSq = dx * dx + dy * dy;

                if (distSq > Epsilon * Epsilon)
                {
                    var dist = MathF.Sqrt(distSq);
                    var push = radius - dist + Epsilon;
                    current += new Vector2(dx / dist, dy / dist) * push;
                }
                else
                {
                    var pushLeft = current.X - (box.Left - radius);
                    var pushRight = (box.Right + radius) - current.X;
                    var pushUp = current.Y - (box.Top - radius);
                    var pushDown = (box.Bottom + radius) - current.Y;
                    var minPush = MathF.Min(MathF.Min(pushLeft, pushRight), MathF.Min(pushUp, pushDown));

                    if (minPush == pushLeft)
                    {
                        current.X = box.Left - radius - Epsilon;
                    }
                    else if (minPush == pushRight)
                    {
                        current.X = box.Right + radius + Epsilon;
                    }
                    else if (minPush == pushUp)
                    {
                        current.Y = box.Top - radius - Epsilon;
                    }
                    else
                    {
                        current.Y = box.Bottom + radius + Epsilon;
                    }
                }

                moved = true;
            }

            if (!moved)
            {
                break;
            }
        }

        return current;
    }

    public static bool IsSegmentBlocked(Vector2 start, Vector2 end, float radius, IEnumerable<CollisionRect> collisions)
    {
        var delta = end - start;
        var distance = delta.Length();
        var steps = Math.Max(1, (int)MathF.Ceiling(distance / Math.Max(1f, radius * 0.5f)));
        for (var i = 0; i <= steps; i++)
        {
            var point = start + delta * (i / (float)steps);
            if (!IsCircleFree(point, radius, collisions))
            {
                return true;
            }
        }

        return false;
    }
}
