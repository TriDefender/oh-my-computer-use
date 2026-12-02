using System;
using System.Collections.Generic;

// Run: drag-plan-test.exe. Exit code 0 = all checks pass. Pure logic only: no pip
// host, no input, no message loop.
// Compile (temp dir):
//   csc /nologo /main:PipDragPlanTest /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll /out:drag-plan-test.exe pip-host.cs pip-pointer.cs pip-ipc.cs input-gate.cs pip-drag.cs pip-natural.cs natural-input.cs mode-contract.cs qa/drag-plan-test.cs
internal static class PipDragPlanTest
{
    private static int failed;
    private static int passed;

    private static int Main()
    {
        try
        {
            RequiredPoints();
            Duration();
            Interpolation();
            InsideBox();
            EarlyStop();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    private static PipDragPlan Plan(int sx, int sy, int ex, int ey, int duration)
    {
        PipDragPlan plan;
        string error = PipDragPlan.TryCreate(sx, sy, ex, ey, duration >= 0, duration, 1920, 1080, out plan);
        Check("plan accepted", error == null && plan != null);
        return plan;
    }

    private static void RequiredPoints()
    {
        PipDragPlan plan;
        Check("startX out of bounds refused", PipDragPlan.TryCreate(-1, 0, 10, 10, false, 0, 1920, 1080, out plan) != null && plan == null);
        Check("startY out of bounds refused", PipDragPlan.TryCreate(0, 1080, 10, 10, false, 0, 1920, 1080, out plan) != null && plan == null);
        Check("endX out of bounds refused", PipDragPlan.TryCreate(0, 0, 1920, 10, false, 0, 1920, 1080, out plan) != null && plan == null);
        Check("endY out of bounds refused", PipDragPlan.TryCreate(0, 0, 10, -5, false, 0, 1920, 1080, out plan) != null && plan == null);
        Check("right and bottom edges are inside", PipDragPlan.TryCreate(1919, 1079, 0, 0, false, 0, 1920, 1080, out plan) == null);
        Check("unknown desktop refused", PipDragPlan.TryCreate(0, 0, 0, 0, false, 0, 0, 0, out plan) != null);
    }

    private static void Duration()
    {
        Check("default duration is 400", Plan(0, 0, 100, 0, -1).DurationMs == 400);
        Check("supplied duration is kept", Plan(0, 0, 100, 0, 250).DurationMs == 250);
        PipDragPlan plan;
        Check("99 refused", PipDragPlan.TryCreate(0, 0, 10, 0, true, 99, 1920, 1080, out plan) != null && plan == null);
        Check("3001 refused", PipDragPlan.TryCreate(0, 0, 10, 0, true, 3001, 1920, 1080, out plan) != null && plan == null);
        Check("100 accepted", PipDragPlan.TryCreate(0, 0, 10, 0, true, 100, 1920, 1080, out plan) == null);
        Check("3000 accepted", PipDragPlan.TryCreate(0, 0, 10, 0, true, 3000, 1920, 1080, out plan) == null);
        Check("step count capped", plan.Points.Count == PipDragPlan.MaxSteps);
    }

    private static void Interpolation()
    {
        PipDragPlan plan = Plan(100, 200, 400, 500, 400);
        Check("400ms gives 25 steps", plan.Points.Count == 25);
        Check("interval is 16ms", plan.IntervalMs == 16);
        Check("first sample is strictly after start", plan.Points[0].Key > 100 && plan.Points[0].Value > 200);
        Check("last sample is exactly the end", plan.Points[24].Key == 400 && plan.Points[24].Value == 500);
        bool monotonic = true;
        for (int i = 1; i < plan.Points.Count; i++)
        {
            monotonic &= plan.Points[i].Key >= plan.Points[i - 1].Key && plan.Points[i].Value >= plan.Points[i - 1].Value;
        }
        Check("samples are monotonic", monotonic);
        // Sample index 10 is the 11th of 25: 330 of 900 pixels along (100,200)->(400,500).
        Check("line is straight (offset 132,132 after 11/25)", plan.Points[10].Key == 232 && plan.Points[10].Value == 332);

        PipDragPlan reverse = Plan(400, 500, 100, 200, 400);
        bool backwards = reverse.Points[0].Key < 400 && reverse.Points[24].Key == 100 && reverse.Points[24].Value == 200;
        Check("reverse drag ends exactly at the end", backwards);

        PipDragPlan still = Plan(50, 60, 50, 60, 400);
        Check("zero-length drag keeps the pointer still", still.Points.Count == 25 && still.Points[24].Key == 50 && still.Points[24].Value == 60);

        PipDragPlan shortDrag = Plan(0, 0, 10, 0, 100);
        Check("100ms gives 6 steps of 16ms", shortDrag.Points.Count == 6 && shortDrag.IntervalMs == 16);

        PipDragPlan odd = Plan(0, 0, 1919, 1079, 250);
        Check("odd duration keeps end", odd.Points[odd.Points.Count - 1].Key == 1919 && odd.Points[odd.Points.Count - 1].Value == 1079);
        Check("odd duration interval", odd.Points.Count == 16 && odd.IntervalMs == 15);
    }

    private static void InsideBox()
    {
        PipDragPlan plan = Plan(0, 0, 1919, 1079, 3000);
        bool inside = true;
        foreach (KeyValuePair<int, int> point in plan.Points)
        {
            inside &= point.Key >= 0 && point.Key < 1920 && point.Value >= 0 && point.Value < 1080;
        }
        Check("every sample is inside the desktop", inside);
    }

    // A cut in the middle stops the run at the step that was refused; later points are never sent.
    private static void EarlyStop()
    {
        PipDragPlan plan = Plan(0, 0, 400, 400, 400);
        List<KeyValuePair<int, int>> sent = new List<KeyValuePair<int, int>>();
        int done = plan.Run(delegate(int index, int x, int y)
        {
            if (index == 10) return false;
            sent.Add(new KeyValuePair<int, int>(x, y));
            return true;
        });
        Check("stops at the refused step", done == 10);
        Check("refused step is not sent", sent.Count == 10);
        Check("nothing after the refusal is sent", sent[9].Equals(plan.Points[9]));
        Check("no replay: every sent point is distinct", new HashSet<KeyValuePair<int, int>>(sent).Count == sent.Count);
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
