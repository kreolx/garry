namespace Hogsmeade.Server.Modules.MiniGames.Games.Gobstones;

internal sealed class GobstonesBall
{
    public required string Id { get; init; }

    public required string OwnerId { get; init; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Vx { get; set; }

    public double Vy { get; set; }

    public bool Removed { get; set; }

    public bool IsMoving => !Removed && (Vx != 0 || Vy != 0);
}

internal static class GobstonesPhysics
{
    public static bool Step(
        IReadOnlyList<GobstonesBall> balls,
        double dt,
        GobstonesOptions rules,
        Action<GobstonesBall> onPocketed)
    {
        foreach (var ball in balls)
        {
            if (ball.Removed)
            {
                continue;
            }

            ball.X += ball.Vx * dt;
            ball.Y += ball.Vy * dt;
            ApplyFriction(ball, dt, rules);
        }

        ResolveBounds(balls, rules, onPocketed);
        ResolveBallCollisions(balls, rules);
        ResolveBounds(balls, rules, onPocketed);

        foreach (var ball in balls)
        {
            if (!ball.Removed && Math.Sqrt((ball.Vx * ball.Vx) + (ball.Vy * ball.Vy)) < rules.RestSpeedThreshold)
            {
                ball.Vx = 0;
                ball.Vy = 0;
            }
        }

        return balls.All(b => !b.IsMoving);
    }

    private static void ApplyFriction(GobstonesBall ball, double dt, GobstonesOptions rules)
    {
        var speed = Math.Sqrt((ball.Vx * ball.Vx) + (ball.Vy * ball.Vy));
        if (speed <= 0)
        {
            ball.Vx = 0;
            ball.Vy = 0;
            return;
        }

        var nextSpeed = speed - (rules.FrictionDeceleration * dt);
        if (nextSpeed <= rules.RestSpeedThreshold)
        {
            ball.Vx = 0;
            ball.Vy = 0;
            return;
        }

        var scale = nextSpeed / speed;
        ball.Vx *= scale;
        ball.Vy *= scale;
    }

    private static void ResolveBounds(
        IReadOnlyList<GobstonesBall> balls,
        GobstonesOptions rules,
        Action<GobstonesBall> onPocketed)
    {
        var radius = rules.BallRadius;
        var pocketRadius = rules.PocketRadius;
        var mouth = Math.Max(radius, Math.Sqrt(Math.Max(0, (pocketRadius * pocketRadius) - (radius * radius))) * 0.8);
        var width = rules.TableWidth;
        var height = rules.TableHeight;

        foreach (var ball in balls)
        {
            if (ball.Removed)
            {
                continue;
            }

            if (IsPocketed(ball.X, ball.Y, width, height, radius, pocketRadius, mouth))
            {
                ball.Removed = true;
                ball.Vx = 0;
                ball.Vy = 0;
                onPocketed(ball);
                continue;
            }

            if (ball.X < radius && ball.Y >= mouth && ball.Y <= height - mouth)
            {
                ball.X = radius;
                ball.Vx = Math.Abs(ball.Vx) * rules.WallRestitution;
            }
            else if (ball.X > width - radius && ball.Y >= mouth && ball.Y <= height - mouth)
            {
                ball.X = width - radius;
                ball.Vx = -Math.Abs(ball.Vx) * rules.WallRestitution;
            }

            if (ball.Y < radius && ball.X >= mouth && ball.X <= width - mouth)
            {
                ball.Y = radius;
                ball.Vy = Math.Abs(ball.Vy) * rules.WallRestitution;
            }
            else if (ball.Y > height - radius && ball.X >= mouth && ball.X <= width - mouth)
            {
                ball.Y = height - radius;
                ball.Vy = -Math.Abs(ball.Vy) * rules.WallRestitution;
            }
        }
    }

    private static bool IsPocketed(
        double x,
        double y,
        double width,
        double height,
        double radius,
        double pocketRadius,
        double mouth)
    {
        if (x < 0 || x > width || y < 0 || y > height)
        {
            return true;
        }

        if ((x < radius && y < mouth) || (x > width - radius && y < mouth)
            || (x < radius && y > height - mouth) || (x > width - radius && y > height - mouth))
        {
            return true;
        }

        return NearCorner(x, y, 0, 0, pocketRadius)
            || NearCorner(x, y, width, 0, pocketRadius)
            || NearCorner(x, y, 0, height, pocketRadius)
            || NearCorner(x, y, width, height, pocketRadius);
    }

    private static bool NearCorner(double x, double y, double cx, double cy, double radius)
    {
        var dx = x - cx;
        var dy = y - cy;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }

    private static void ResolveBallCollisions(IReadOnlyList<GobstonesBall> balls, GobstonesOptions rules)
    {
        var minDist = rules.BallRadius * 2;
        var minDistSq = minDist * minDist;

        for (var i = 0; i < balls.Count; i++)
        {
            var a = balls[i];
            if (a.Removed)
            {
                continue;
            }

            for (var j = i + 1; j < balls.Count; j++)
            {
                var b = balls[j];
                if (b.Removed)
                {
                    continue;
                }

                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var distSq = (dx * dx) + (dy * dy);
                if (distSq >= minDistSq)
                {
                    continue;
                }

                double nx;
                double ny;
                double dist;
                if (distSq < 1e-9)
                {
                    nx = 1;
                    ny = 0;
                    dist = 0;
                }
                else
                {
                    dist = Math.Sqrt(distSq);
                    nx = dx / dist;
                    ny = dy / dist;
                }

                var overlap = minDist - dist;
                a.X -= nx * overlap * 0.5;
                a.Y -= ny * overlap * 0.5;
                b.X += nx * overlap * 0.5;
                b.Y += ny * overlap * 0.5;

                var relVx = b.Vx - a.Vx;
                var relVy = b.Vy - a.Vy;
                var velAlongNormal = (relVx * nx) + (relVy * ny);
                if (velAlongNormal >= 0)
                {
                    continue;
                }

                var impulse = -(1 + rules.BallRestitution) * velAlongNormal * 0.5;
                a.Vx -= impulse * nx;
                a.Vy -= impulse * ny;
                b.Vx += impulse * nx;
                b.Vy += impulse * ny;
            }
        }
    }
}
