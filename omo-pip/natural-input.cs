using System;
using System.Drawing;

// Pure, deterministic pacing and geometry for pointer moves, typing and wheel
// input. Nothing here reads the clock or a random source: the same arguments
// always give the same answer. The purpose is readability for the person
// watching the pip session, not disguise.
internal static class NaturalInput
{
    internal const int WheelTick = 120;
    internal const int MaxWheelParts = 8;

    internal const int MoveMinMs = 100;
    internal const int MoveMaxMs = 1200;

    internal const int TypeBaseMs = 90;

    // The point at `step` of `steps` on the way from start to end. Step 0 and
    // any step below 0 is the start; a step at or past `steps` is exactly the
    // end. With curve the path is a cubic Bezier that bows to one side of the
    // straight line; every sample stays inside the box the two endpoints span,
    // so a curved move never leaves the screen region the caller aimed at.
    internal static Point Sample(Point start, Point end, int step, int steps, bool curve)
    {
        if (steps < 1) steps = 1;
        if (step <= 0) return start;
        if (step >= steps) return end;

        // Ease in and out: slow at both ends, quickest in the middle.
        double t = (double)step / steps;
        t = t * t * (3 - 2 * t);
        double x = start.X + (end.X - start.X) * t;
        double y = start.Y + (end.Y - start.Y) * t;

        if (curve)
        {
            // Widen before subtracting: the endpoints can be int extremes.
            double dx = (double)end.X - start.X;
            double dy = (double)end.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length > 0)
            {
                // Control points on the chord, pushed along its normal by the
                // same amount. The bow is then deviation * 3t(1-t), which peaks
                // at three quarters of the offset, so the offset is limited to
                // what the box allows (half its width in each direction).
                double offset = Math.Min(length / 6, Math.Min(Slack(dx, dy), Slack(dy, dx)));
                double nx = -dy / length * offset;
                double ny = dx / length * offset;
                double u = 1 - t;
                double b0 = u * u * u;
                double b1 = 3 * u * u * t;
                double b2 = 3 * u * t * t;
                double b3 = t * t * t;
                x = b0 * start.X + b1 * (start.X + dx / 3 + nx) + b2 * (start.X + 2 * dx / 3 + nx) + b3 * end.X;
                y = b0 * start.Y + b1 * (start.Y + dy / 3 + ny) + b2 * (start.Y + 2 * dy / 3 + ny) + b3 * end.Y;
            }
        }

        return new Point(Clamp((int)Math.Round(x), start.X, end.X), Clamp((int)Math.Round(y), start.Y, end.Y));
    }

    // Largest normal offset whose bow stays within half of `along` when the
    // chord covers `across` in the other direction. Zero when the chord has no
    // extent across, which keeps a purely horizontal or vertical move straight.
    private static double Slack(double along, double across)
    {
        if (along == 0) return 0.0;
        return 2.0 / 3 * Math.Abs(across) * Math.Sqrt(along * along + across * across) / Math.Abs(along);
    }

    private static int Clamp(int value, int a, int b)
    {
        int lo = Math.Min(a, b);
        int hi = Math.Max(a, b);
        return value < lo ? lo : value > hi ? hi : value;
    }

    // Milliseconds a pointer move from start to end should take: 0 when there
    // is nothing to move, otherwise 100ms growing with distance, capped at 1200.
    internal static int MoveDuration(Point start, Point end)
    {
        // Widen before subtracting: the endpoints can be int extremes.
        double dx = (double)end.X - start.X;
        double dy = (double)end.Y - start.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < 0.5) return 0;
        int ms = MoveMinMs + (int)Math.Round(Math.Min(distance * 0.4, MoveMaxMs));
        return ms > MoveMaxMs ? MoveMaxMs : ms;
    }

    // Milliseconds to wait after typing `last`, so the text appears at a steady
    // readable pace and halts briefly at sentence and clause boundaries.
    internal static int TypingDelay(char last)
    {
        if (last == '\n' || last == '\r') return 200;
        if (last == '.' || last == '!' || last == '?' || last == '。' || last == '！' || last == '？') return 260;
        if (last == ',' || last == ';' || last == ':' || last == '，' || last == '；' || last == '：') return 140;
        if (last == ' ') return 50;
        if (char.IsControl(last)) return 60;
        // Both halves of a supplementary character (emoji etc.) keep the
        // base pace; neither is a boundary.
        if (char.IsSurrogate(last)) return TypeBaseMs;
        return TypeBaseMs;
    }

    // Splits a wheel delta into at most 8 parts whose signed sum is exactly
    // `delta`, for any int including int.MinValue and int.MaxValue. Each part
    // has the sign of the delta. An amount within one tick goes as it is, and a
    // whole number of ticks that fits is sent tick by tick; anything else is
    // spread evenly.
    internal static int[] WheelParts(int delta)
    {
        if (delta == 0) return new int[0];

        long total = delta;
        long magnitude = Math.Abs(total);
        int count;
        if (magnitude <= WheelTick)
        {
            return new int[] { delta };
        }
        if (magnitude % WheelTick == 0 && magnitude / WheelTick <= MaxWheelParts)
        {
            count = (int)(magnitude / WheelTick);
        }
        else
        {
            // At most one part per tick, and never more than MaxWheelParts.
            count = (int)Math.Min(MaxWheelParts, (magnitude + WheelTick - 1) / WheelTick);
        }

        int[] parts = new int[count];
        long previous = 0;
        for (int i = 1; i <= count; i++)
        {
            // Integer division truncates toward zero, so the running share keeps
            // the sign, and the last share is the full delta by construction.
            long share = total * i / count;
            parts[i - 1] = (int)(share - previous);
            previous = share;
        }
        return parts;
    }
}
