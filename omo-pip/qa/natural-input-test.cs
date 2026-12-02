using System;
using System.Collections.Generic;
using System.Drawing;

// Run: natural-input-test.exe. Exit code 0 = all checks pass. Pure logic only:
// no pip host, no input, no message loop.
// Compile (temp dir):
//   csc /nologo /main:NaturalInputTest /r:System.Drawing.dll /out:natural-input-test.exe natural-input.cs qa/natural-input-test.cs
internal static class NaturalInputTest
{
    private static int failed;
    private static int passed;

    private static int Main()
    {
        try
        {
            Endpoints();
            MonotonicTiming();
            CurveActuallyBends();
            Deterministic();
            Durations();
            Typing();
            Wheel();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    private static readonly Point[] Spots =
    {
        new Point(0, 0), new Point(1, 1), new Point(100, 200), new Point(400, 500),
        new Point(1919, 1079), new Point(1079, 1919), new Point(-50, 60), new Point(60, -50),
        new Point(int.MaxValue - 10, int.MinValue + 10), new Point(int.MinValue + 10, int.MaxValue - 10)
    };

    private static IEnumerable<Point[]> Pairs()
    {
        for (int i = 0; i < Spots.Length; i++)
        {
            for (int j = 0; j < Spots.Length; j++)
            {
                yield return new Point[] { Spots[i], Spots[j] };
            }
        }
    }

    private static void Endpoints()
    {
        bool exact = true;
        bool inside = true;
        foreach (Point[] pair in Pairs())
        {
            foreach (int steps in new int[] { 1, 2, 7, 40 })
            {
                foreach (bool curve in new bool[] { false, true })
                {
                    Point first = NaturalInput.Sample(pair[0], pair[1], 0, steps, curve);
                    Point last = NaturalInput.Sample(pair[0], pair[1], steps, steps, curve);
                    Point before = NaturalInput.Sample(pair[0], pair[1], -3, steps, curve);
                    Point after = NaturalInput.Sample(pair[0], pair[1], steps + 5, steps, curve);
                    exact &= first == pair[0] && before == pair[0] && last == pair[1] && after == pair[1];
                    for (int s = 0; s <= steps; s++)
                    {
                        Point p = NaturalInput.Sample(pair[0], pair[1], s, steps, curve);
                        inside &= InBox(p, pair[0], pair[1]);
                    }
                }
                inside &= InBox(NaturalInput.Sample(pair[0], pair[1], 1, 0, true), pair[0], pair[1]);
            }
        }
        Check("first and last samples are the exact endpoints", exact);
        Check("every sample stays inside the endpoint box", inside);
        Check("zero steps behaves as one step", NaturalInput.Sample(new Point(3, 4), new Point(9, 1), 1, 0, true) == new Point(9, 1));
    }

    private static bool InBox(Point p, Point a, Point b)
    {
        return p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X)
            && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);
    }

    // A straight move is the eased line: the middle sample is the midpoint and
    // the first and last sixths of the steps cover less distance than the middle.
    private static void MonotonicTiming()
    {
        Point start = new Point(0, 0);
        Point end = new Point(600, 300);
        const int steps = 60;
        bool monotonic = true;
        bool eased = true;
        int previous = -1;
        int lastGap = 0;
        for (int s = 1; s <= steps; s++)
        {
            int x = NaturalInput.Sample(start, end, s, steps, false).X;
            monotonic &= x >= previous;
            int gap = x - previous;
            if (s <= 5 || s > steps - 5) eased &= gap <= 5;
            else if (s > steps / 2 - 5 && s <= steps / 2 + 5) eased &= gap >= 9;
            if (s == steps / 2) eased &= Math.Abs(x - 300) <= 1;
            previous = x;
            lastGap = gap;
        }
        Check("straight move advances every step", monotonic);
        Check("straight move eases in and out", eased);
        Check("a 1px move has one step to the end", NaturalInput.Sample(new Point(5, 5), new Point(6, 5), 1, 1, true) == new Point(6, 5));
    }

    private static void CurveActuallyBends()
    {
        Point start = new Point(100, 100);
        Point end = new Point(900, 500);
        Point mid = NaturalInput.Sample(start, end, 50, 100, true);
        Check("curved midpoint leaves the straight line", DistanceFromLine(mid, start, end) > 20);
        Check("curved midpoint is still well inside the box", mid.X > 100 && mid.X < 900 && mid.Y > 100 && mid.Y < 500);
        Check("straight midpoint sits on the line", DistanceFromLine(NaturalInput.Sample(start, end, 50, 100, false), start, end) <= 1);

        bool bends = false;
        for (int s = 1; s < 40; s++)
        {
            Point p = NaturalInput.Sample(new Point(100, 400), new Point(800, 200), s, 40, true);
            bends |= DistanceFromLine(p, new Point(100, 400), new Point(800, 200)) > 10;
        }
        Check("reverse-direction pairs bend too", bends);

        bool axisStaysStraight = true;
        for (int s = 0; s <= 40; s++)
        {
            axisStaysStraight &= NaturalInput.Sample(new Point(0, 50), new Point(400, 50), s, 40, true).Y == 50;
            axisStaysStraight &= NaturalInput.Sample(new Point(50, 0), new Point(50, 400), s, 40, true).X == 50;
        }
        Check("horizontal and vertical moves cannot leave the line", axisStaysStraight);

        // A shallow diagonal has little room sideways: the bow must stay small.
        bool shallow = true;
        for (int s = 0; s <= 40; s++)
        {
            Point p = NaturalInput.Sample(new Point(0, 0), new Point(2000, 2), s, 40, true);
            shallow &= p.Y >= 0 && p.Y <= 2;
        }
        Check("shallow diagonal keeps its bow inside a 2px band", shallow);
    }

    private static double DistanceFromLine(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / Math.Sqrt(dx * dx + dy * dy);
    }

    private static void Deterministic()
    {
        bool same = true;
        foreach (Point[] pair in Pairs())
        {
            for (int s = 0; s <= 30; s++)
            {
                same &= NaturalInput.Sample(pair[0], pair[1], s, 30, true) == NaturalInput.Sample(pair[0], pair[1], s, 30, true);
            }
            same &= NaturalInput.MoveDuration(pair[0], pair[1]) == NaturalInput.MoveDuration(pair[1], pair[0]);
        }
        Check("repeated calls give identical samples", same);
    }

    private static void Durations()
    {
        Check("no move takes 0ms", NaturalInput.MoveDuration(new Point(7, 7), new Point(7, 7)) == 0);
        bool bounded = true;
        bool grows = true;
        int previous = -1;
        foreach (Point[] pair in Pairs())
        {
            int ms = NaturalInput.MoveDuration(pair[0], pair[1]);
            bool still = pair[0] == pair[1];
            bounded &= still ? ms == 0 : ms >= NaturalInput.MoveMinMs && ms <= NaturalInput.MoveMaxMs;
        }
        for (int d = 1; d <= 5000; d += 7)
        {
            int ms = NaturalInput.MoveDuration(new Point(0, 0), new Point(d, 0));
            bounded &= ms >= NaturalInput.MoveMinMs && ms <= NaturalInput.MoveMaxMs;
            grows &= ms >= previous;
            previous = ms;
            grows &= NaturalInput.MoveDuration(new Point(0, 0), new Point(d, 0)) == NaturalInput.MoveDuration(new Point(0, 0), new Point(0, d));
        }
        Check("every move is within 100..1200ms or 0", bounded);
        Check("extreme endpoints do not overflow", NaturalInput.MoveDuration(new Point(int.MinValue, 0), new Point(int.MaxValue, 0)) == NaturalInput.MoveMaxMs
            && NaturalInput.MoveDuration(new Point(0, int.MinValue), new Point(0, int.MaxValue)) == NaturalInput.MoveMaxMs);
        Check("duration grows with distance, same for x and y", grows);
        Check("very long moves cap at the maximum", NaturalInput.MoveDuration(new Point(int.MinValue, int.MinValue), new Point(int.MaxValue, int.MaxValue)) == NaturalInput.MoveMaxMs);
        Check("a short move is quick", NaturalInput.MoveDuration(new Point(0, 0), new Point(20, 0)) <= 140);
    }

    private static void Typing()
    {
        Check("letters share one steady pace", NaturalInput.TypingDelay('a') == NaturalInput.TypingDelay('Z')
            && NaturalInput.TypingDelay('a') == NaturalInput.TypingDelay('7') && NaturalInput.TypingDelay('a') == NaturalInput.TypingDelay('中'));
        Check("steady pace is readable", NaturalInput.TypingDelay('a') >= 60 && NaturalInput.TypingDelay('a') <= 140);
        Check("sentence ends pause", NaturalInput.TypingDelay('.') > NaturalInput.TypingDelay('a') && NaturalInput.TypingDelay('!') == NaturalInput.TypingDelay('.')
            && NaturalInput.TypingDelay('?') == NaturalInput.TypingDelay('.') && NaturalInput.TypingDelay('.') >= 200);
        Check("Chinese punctuation pauses the same way", NaturalInput.TypingDelay('。') == NaturalInput.TypingDelay('.') && NaturalInput.TypingDelay('！') == NaturalInput.TypingDelay('!')
            && NaturalInput.TypingDelay('？') == NaturalInput.TypingDelay('?') && NaturalInput.TypingDelay('，') == NaturalInput.TypingDelay(',')
            && NaturalInput.TypingDelay('；') == NaturalInput.TypingDelay(';') && NaturalInput.TypingDelay('：') == NaturalInput.TypingDelay(':'));
        Check("clause marks pause less than sentence ends", NaturalInput.TypingDelay(',') > NaturalInput.TypingDelay('a') && NaturalInput.TypingDelay(',') < NaturalInput.TypingDelay('.')
            && NaturalInput.TypingDelay(';') == NaturalInput.TypingDelay(',') && NaturalInput.TypingDelay(':') == NaturalInput.TypingDelay(','));
        Check("newline pauses", NaturalInput.TypingDelay('\n') >= 150 && NaturalInput.TypingDelay('\r') == NaturalInput.TypingDelay('\n'));
        Check("space does not slow below letters", NaturalInput.TypingDelay(' ') <= NaturalInput.TypingDelay('a'));
        Check("both halves of a surrogate pair keep the base pace", NaturalInput.TypingDelay('\uD83D') == NaturalInput.TypeBaseMs
            && NaturalInput.TypingDelay('\uDE42') == NaturalInput.TypeBaseMs);
        bool positive = true;
        for (int c = 0; c < 65536; c++) positive &= NaturalInput.TypingDelay((char)c) > 0;
        Check("every char has a positive delay", positive);
    }

    private static void Wheel()
    {
        Check("no wheel amount gives no parts", NaturalInput.WheelParts(0).Length == 0);
        Check("one tick is sent as is", Same(NaturalInput.WheelParts(120), 120) && Same(NaturalInput.WheelParts(-120), -120));
        Check("a partial tick is kept, not rounded", Same(NaturalInput.WheelParts(40), 40) && Same(NaturalInput.WheelParts(-1), -1) && Same(NaturalInput.WheelParts(119), 119));
        Check("two ticks go tick by tick", Same(NaturalInput.WheelParts(240), 120, 120) && Same(NaturalInput.WheelParts(-360), -120, -120, -120));
        Check("eight ticks is the tick limit", Parts(NaturalInput.WheelParts(960), 8, 960) && Same(NaturalInput.WheelParts(960), 120, 120, 120, 120, 120, 120, 120, 120));
        Check("ticks beyond the limit are spread evenly", Parts(NaturalInput.WheelParts(-1200), 8, -1200) && Same(NaturalInput.WheelParts(-1200), -150, -150, -150, -150, -150, -150, -150, -150));
        Check("a non-tick multiple is spread evenly", Parts(NaturalInput.WheelParts(1000), 8, 1000) && Same(NaturalInput.WheelParts(1000), 125, 125, 125, 125, 125, 125, 125, 125));
        Check("int.MaxValue sums exactly", Parts(NaturalInput.WheelParts(int.MaxValue), 8, int.MaxValue));
        Check("int.MinValue sums exactly", Parts(NaturalInput.WheelParts(int.MinValue), 8, int.MinValue));
        Check("extremes have no overflow", Parts(NaturalInput.WheelParts(int.MinValue + 1), 8, int.MinValue + 1) && Parts(NaturalInput.WheelParts(int.MaxValue - 1), 8, int.MaxValue - 1));

        bool all = true;
        Random random = new Random(12345);
        for (int i = 0; i < 20000; i++)
        {
            int delta = i < 2 ? (i == 0 ? int.MinValue : int.MaxValue) : random.Next(int.MinValue, int.MaxValue);
            int[] parts = NaturalInput.WheelParts(delta);
            // Checked before Parts reads anything: length and each part are bounded.
            if (parts.Length > NaturalInput.MaxWheelParts || parts.Length < 1)
            {
                all = false;
                break;
            }
            all &= Parts(parts, NaturalInput.MaxWheelParts, delta);
            long magnitude = Math.Abs((long)delta);
            long fewest = (magnitude + NaturalInput.WheelTick - 1) / NaturalInput.WheelTick;
            all &= parts.Length == Math.Min(NaturalInput.MaxWheelParts, Math.Max(1, fewest));
        }
        Check("20000 random amounts sum exactly with at most 8 same-sign parts", all);
    }

    // True when the parts are 1..max parts, all of delta's sign, none zero,
    // and add up to exactly total.
    private static bool Parts(int[] parts, int max, long total)
    {
        if (total == 0) return parts.Length == 0;
        if (parts.Length < 1 || parts.Length > max) return false;
        long sum = 0;
        long previous = 0;
        foreach (int part in parts)
        {
            if (part == 0 || (part > 0) != (total > 0)) return false;
            // Even spread: no part is more than one unit larger than another.
            if (Math.Abs((long)part - previous) > 1 && previous != 0) return false;
            previous = part;
            sum += part;
        }
        return sum == total;
    }

    private static bool Same(int[] parts, params int[] expected)
    {
        if (parts.Length != expected.Length) return false;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] != expected[i]) return false;
        }
        return true;
    }

    private static void Check(string name, bool ok)
    {
        if (ok)
        {
            passed++;
            return;
        }
        failed++;
        Console.WriteLine("FAIL " + name);
    }
}
