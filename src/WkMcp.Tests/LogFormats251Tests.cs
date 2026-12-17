using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using WkMcp;
using Xunit;

namespace WkMcp.Tests;

/// <summary>
/// diagnose_logs / game_probe log reading against the 2.51-era formats: redscript 1.x
/// (rustc-style blocks), RED4ext and the psiberx frameworks (one timestamped log per
/// launch), and staleness relative to the last game update. Samples are verbatim.
/// </summary>
public class LogFormats251Tests
{
    private static readonly string[] Redscript1xFailure =
    {
        "[INFO - 2026-12-17T11:10:02Z] Running REDscript 1.0.5",
        "[INFO - 2026-12-17T11:10:02Z] Compiling 2 files:",
        @"red4ext\plugins\Codeware\Scripts\Codeware.Global.reds",
        "[WARN - 2026-12-17T11:10:02Z] warning[UNUSED_ITEM_QUALIFIERS]: `static` qualifier has no effect on this item",
        @" --> C:\G\r6\scripts\Yap\Log.reds:8:27",
        "  |",
        "8 | public native static func Error(msg: String);",
        "  |                           ^^^^^",
        "",
        "[ERROR - 2026-12-17T11:10:02Z] error[UNRESOLVED_TYPE]: `KeyInputEvent` is not a known type",
        @" --> C:\G\r6\scripts\Mod\Input.reds:3:1",
        "[INFO - 2026-12-17T11:10:02Z] Completed with 1 warnings and 1 errors",
        "[ERROR - 2026-12-17T11:10:02Z] Compilation failed: fatal errors found",
    };

    [Fact]
    public void Redscript_1x_errors_are_headers_not_source_snippets()
    {
        var (errs, _) = ModdingTools.ExtractLogErrors(Redscript1xFailure, 30);
        Assert.Equal(2, errs.Count);
        Assert.Contains(errs, e => e.Contains("UNRESOLVED_TYPE"));
        Assert.DoesNotContain(errs, e => e.Contains("func Error(msg"));   // the 2.51 false positive
        var kb = ModdingTools.ClassifyLogText(Redscript1xFailure[^1]);
        Assert.NotNull(kb);
        Assert.Contains("redscript compilation failed", kb!.Value.problem);
    }

    [Fact]
    public void A_successful_compile_listing_codeware_does_not_trigger_the_validation_kb()
    {
        string[] ok =
        {
            "[INFO - 2026-12-17T10:06:03Z] Compiling 39 files:",
            @"red4ext\plugins\Codeware\Scripts\Codeware.Global.reds",
            "[INFO - 2026-12-17T10:06:03Z] Completed with 11 warnings and 0 errors",
        };
        var (errs, significant) = ModdingTools.ExtractLogErrors(ok, 30);
        Assert.Empty(errs);
        Assert.DoesNotContain("Codeware.Global.reds", significant);
    }

    [Fact]
    public void Red4ext_and_framework_levels_are_read_and_warnings_reach_the_kb()
    {
        string[] lines =
        {
            "[2026-12-17 16:35:11.253] [info    ] [ 43740] [RED4ext] RED4ext (v1.32.0) is initializing...",
            "[2026-12-17 16:35:24.388] [warning ] [ 43740] [RED4ext] scc invocation failed with an error: fatal errors found",
            "[2026-12-17 17:06:01.106] [54136] [warning] WorldWidgetComponent limit patch is not applied, expected pattern was not found.",
            "[2026-12-17 17:06:02.000] [54136] [error] Cannot load something",
        };
        var (errs, significant) = ModdingTools.ExtractLogErrors(lines, 30);
        Assert.Equal("[2026-12-17 17:06:02.000] [54136] [error] Cannot load something", Assert.Single(errs));
        Assert.Contains("expected pattern was not found", significant);
        Assert.DoesNotContain("is initializing", significant);
        var kb = ModdingTools.ClassifyLogText(lines[2]);
        Assert.NotNull(kb);
        Assert.Contains("binary patch", kb!.Value.problem);
    }

    [Fact]
    public void Unleveled_logs_fall_back_to_error_words()
    {
        string[] lines = { "SilentSilencers.script(249): Cannot access private property", "all good" };
        var (errs, _) = ModdingTools.ExtractLogErrors(lines, 30);
        Assert.Single(errs);
    }

    [Fact]
    public void Timestamped_logs_resolve_to_the_newest_and_old_logs_are_stale()
    {
        var game = Path.Combine(Path.GetTempPath(), "wkmcp-logs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logs = Path.Combine(game, "red4ext", "logs");
            var exeDir = Path.Combine(game, "bin", "x64");
            var redmod = Path.Combine(game, "tools", "redmod", "bin");
            Directory.CreateDirectory(logs); Directory.CreateDirectory(exeDir); Directory.CreateDirectory(redmod);

            var older = Path.Combine(logs, "red4ext-2026-12-17-16-35-11.log");
            var newer = Path.Combine(logs, "red4ext-2026-12-17-17-05-57.log");
            File.WriteAllText(older, "[2026-12-17 16:35:11.253] [error   ] [1] [RED4ext] old\n");
            File.WriteAllText(newer, "[2026-12-17 17:05:57.882] [info    ] [1] [RED4ext] Product version: 2.51\n");
            File.SetLastWriteTimeUtc(older, new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(newer, new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
            Assert.Equal(newer, ModdingTools.ResolveLogPath(game, @"red4ext\logs\red4ext-*.log"));
            Assert.Null(ModdingTools.ResolveLogPath(game, @"red4ext\logs\nope-*.log"));
            Assert.Null(ModdingTools.ResolveLogPath(game, @"missing\x-*.log"));

            // REDmod log from before the game update: listed but stale, not counted.
            var exe = Path.Combine(exeDir, "Cyberpunk2077.exe");
            File.WriteAllText(exe, "");
            File.SetLastWriteTimeUtc(exe, new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc));
            var redmodLog = Path.Combine(redmod, "REDmodLog.txt");
            File.WriteAllText(redmodLog, "Compile mod scripts failed!\nCommandlet validate-mod-scripts has failed.\n");
            File.SetLastWriteTimeUtc(redmodLog, new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc));

            var d = ModdingTools.DiagnoseLogsCore(game);
            var red = d.Sources.Single(s => s.Source == "REDmod");
            Assert.True(red.Stale);
            Assert.Equal(2, red.ErrorCount);
            Assert.False(d.Sources.Single(s => s.Source == "RED4ext").Stale);
            Assert.Equal(0, d.TotalErrors);
            Assert.Empty(d.Diagnoses);

            using var doc = JsonDocument.Parse(ModdingTools.DiagnoseLogs(game));
            Assert.Contains(doc.RootElement.GetProperty("sources").EnumerateArray(),
                s => s.GetProperty("stale").GetBoolean());
        }
        finally { Directory.Delete(game, true); }
    }

    [Fact]
    public void Mixed_redmod_log_keeps_its_bare_error_lines()
    {
        string[] lines =
        {
            "[INFO] Blob 'final.redscripts' not found in Redmod directory, trying in the provided root",
            @"r6\scripts\Mod\Error.reds",
            "SilentSilencersAndKnives.script(185): Could not find valid function 'GetSquadInterface'. Possible candidates:",
            "------------ Failed - 6 errors, 0 warnings ------------",
            "Compile mod scripts failed!",
        };
        var (errs, significant) = ModdingTools.ExtractLogErrors(lines, 30);
        Assert.Equal(3, errs.Count);
        Assert.DoesNotContain(errs, e => e.EndsWith("Error.reds"));
        Assert.Contains("Compile mod scripts failed!", significant);
    }

    [Fact]
    public void Pattern_not_found_degrades_rather_than_breaks()
    {
        var kb = ModdingTools.ClassifyLogText("[warning] patch is not applied, expected pattern was not found.");
        Assert.Equal("medium", ModdingTools.DiagnosisSeverity(kb!.Value.problem));
        Assert.Equal("high", ModdingTools.DiagnosisSeverity("unknown problem"));
    }
}
