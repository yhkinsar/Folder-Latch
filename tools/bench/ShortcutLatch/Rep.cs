namespace ShortcutLatch;

/// <summary>CSV + console reporter for the recycle-bin and multi-folder checks: utc,case,phase,step,wall_ms,note.</summary>
internal static class Rep
{
    private static string csv = "";

    public static void Init(string path)
    {
        csv = path;
        if (!File.Exists(csv))
        {
            File.WriteAllText(csv, "utc,case,phase,step,wall_ms,note\n");
        }
    }

    public static void Row(string cs, string phase, string step, double ms, string note = "")
    {
        File.AppendAllText(csv, string.Join(',', DateTime.UtcNow.ToString("s"), Csv(cs), phase, Csv(step), ms.ToString("F2"), Csv(note)) + "\n");
        Console.WriteLine($"{phase,-8} {step,-34} {ms,10:F2} ms  {note}");
    }

    public static void Info(string cs, string what, string note)
    {
        File.AppendAllText(csv, string.Join(',', DateTime.UtcNow.ToString("s"), Csv(cs), "info", Csv(what), "", Csv(note)) + "\n");
        Console.WriteLine($"  [info] {cs}: {what}: {note}");
    }

    public static bool Check(string cs, string what, string got, string expected, string detail = "")
    {
        var ok = got == expected;
        var note = $"{(ok ? "PASS" : "DIFF")} got={got} expected={expected}" + (detail.Length > 0 ? " | " + detail : "");
        File.AppendAllText(csv, string.Join(',', DateTime.UtcNow.ToString("s"), Csv(cs), "check", Csv(what), "", Csv(note)) + "\n");
        Console.WriteLine($"  [{(ok ? "PASS" : "DIFF")}] {cs}: {what}: {got}" + (ok ? "" : $" (expected {expected})") + (detail.Length > 0 ? "  -- " + detail : ""));
        return ok;
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"").Replace("\n", " ") + "\"" : s;
}
