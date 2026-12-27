using System;
using System.Collections.Generic;

internal static class DockPinEditorTests
{
    private static int failed;

    private static DockConfig Make(params string[] names)
    {
        var c = new DockConfig { maxVisible = 3, items = new List<DockItem>() };
        foreach (string n in names) c.items.Add(new DockItem { name = n, lnk = n + ".exe" });
        return c;
    }

    private static void Eq(DockConfig c, string expected, string label)
    {
        var names = new List<string>();
        foreach (DockItem i in c.items) names.Add(i.name);
        string actual = string.Join(",", names.ToArray());
        if (actual == expected) Console.WriteLine("PASS " + label);
        else
        {
            failed++;
            Console.WriteLine("FAIL " + label + ": expected " + expected + ", got " + actual);
        }
    }

    private static DockItem Item(string n) { return new DockItem { name = n }; }

    private static int Main()
    {
        DockConfig c = Make("A", "B");
        DockItem d = DockPinEditor.Place(c, Item("C"), 1);
        Eq(c, "A,C,B", "insert into available space");
        if (d != null) failed++;

        d = DockPinEditor.Place(c, Item("D"), 0);
        Eq(c, "D,A,C,B", "full dock pushes last app to overflow");
        if (d == null || d.name != "B") { failed++; Console.WriteLine("FAIL displaced app"); }

        d = DockPinEditor.Place(c, Item("B"), 3);
        Eq(c, "D,A,B,C", "promote overflow to end of full dock");
        if (d == null || d.name != "C") { failed++; Console.WriteLine("FAIL promoted displacement"); }

        d = DockPinEditor.Place(c, Item("D"), 3);
        Eq(c, "A,B,D,C", "move first app to end");
        if (d != null) failed++;

        DockPinEditor.Place(c, Item("D"), 0);
        Eq(c, "D,A,B,C", "move last app to beginning");

        DockPinEditor.Place(c, Item("A"), 2);
        Eq(c, "D,A,B,C", "drop after itself keeps order");

        DockPinEditor.Remove(c, "A");
        Eq(c, "D,B,C", "removing visible app promotes overflow");

        DockPinEditor.Move(c, 0, 1);
        Eq(c, "B,D,C", "move to adjacent position on actual dock");

        c = Make();
        DockPinEditor.Place(c, Item("A"), 0);
        Eq(c, "A", "insert into empty dock");

        return failed == 0 ? 0 : 1;
    }
}
