using System;
using System.IO;
using System.Linq;
using WkMcp;
using Xunit;

namespace WkMcp.Tests;

// R2 — scc output parsing. Samples are taken verbatim from the scc that ships
// with the game (see dev verification run), including the space in the game
// path ("Cyberpunk 2077") and the mixed / \ separators.

public class SccDiagnosticsTests
{
    private const string ErrorBlock = """
        [ERROR - Sat, 20 Jun 2026 20:56:38 +0200] [UNRESOLVED_REF] At C:/Cyberpunk/Cyberpunk 2077/r6\scripts\Atone\Atone_yml.reds:4:1:
        @addMethod(TweakDBManager)
        ^^^^^^^^^^^^^^^^^^^^^^^^^^
        unresolved reference 'TweakDBManager'

        """;

    private const string WarnBlock = """
        [WARN - Sat, 20 Jun 2026 20:56:38 +0200] At C:/Cyberpunk/Cyberpunk 2077/r6\scripts\Better Armor Tooltip\BetterArmorTooltip.reds:1:1:
        @replaceMethod(RipperDocGameController)
        ^^^
        this method replacement overwrites a previous annotation targeting the same method, only one replacement per method can be active at a time

        """;

    [Fact]
    public void Parses_an_error_block_with_code_spaced_path_and_message()
    {
        var d = Assert.Single(SccDiagnostics.Parse(ErrorBlock));
        Assert.Equal("error", d.Severity);
        Assert.Equal("UNRESOLVED_REF", d.Code);
        Assert.EndsWith("Atone_yml.reds", d.File);       // path with a space survived
        Assert.Equal(4, d.Line);
        Assert.Equal(1, d.Col);
        Assert.Equal("unresolved reference 'TweakDBManager'", d.Message);
    }

    [Fact]
    public void Parses_a_warning_block_without_a_code()
    {
        var d = Assert.Single(SccDiagnostics.Parse(WarnBlock));
        Assert.Equal("warning", d.Severity);              // "WARN" normalised, not dropped
        Assert.Null(d.Code);
        Assert.EndsWith("BetterArmorTooltip.reds", d.File);
        Assert.Equal(1, d.Line);
        Assert.StartsWith("this method replacement overwrites", d.Message);
    }

    [Fact]
    public void Captures_the_final_failure_summary_line_with_no_location()
    {
        const string log = "[ERROR - Sat, 20 Jun 2026 20:56:42 +0200] REDScript compilation has failed.";
        var d = Assert.Single(SccDiagnostics.Parse(log));
        Assert.Equal("error", d.Severity);
        Assert.Null(d.File);
        Assert.Equal("REDScript compilation has failed.", d.Message);
    }

    [Fact]
    public void Counts_severities_across_a_mixed_log_and_skips_info_and_file_listing()
    {
        const string log = """
            [INFO - ts] Compiling files in C:/Cyberpunk/Cyberpunk 2077/r6\scripts:
            SomeMod\NoWarningsHere.reds
            [WARN - ts] At C:/g/a.reds:1:1:
            ^
            a warning

            [ERROR - ts] [UNRESOLVED_TYPE] At C:/g/b.reds:7:5:
            ^
            unresolved type 'Foo'

            [ERROR - ts] REDScript compilation has failed.
            """;
        var diags = SccDiagnostics.Parse(log);
        Assert.Equal(2, SccDiagnostics.Count(diags, "error"));
        Assert.Equal(1, SccDiagnostics.Count(diags, "warning"));
        // "NoWarningsHere.reds" in a listing line must NOT be picked up as a diagnostic.
        Assert.DoesNotContain(diags, d => d.File is not null && d.File.Contains("NoWarningsHere"));
    }

    [Theory]
    [InlineData("Expected <-compile>, pass --help for usage information", true)]
    [InlineData("Expected <SCRIPT_PATH>, pass --help for usage information", true)]
    [InlineData("[ERROR - ts] [UNRESOLVED_REF] At C:/g/a.reds:4:1:\nunresolved reference 'X'", false)]
    public void Detects_a_cli_usage_error_distinct_from_script_errors(string output, bool expected)
        => Assert.Equal(expected, SccDiagnostics.LooksLikeUsageError(output));

    // ── redscript 1.x (2.51 era) — verbatim from a real redscript 1.0.5 log ──

    private const string RustErrorBlock = """
        [ERROR - 2026-12-17T11:10:02Z] error[UNRESOLVED_IMPORT]: imported name `Localization` could not be found
         --> C:\Program Files (x86)\Steam\steamapps\common\Cyberpunk 2077\r6\scripts\Audioware\Codeware.reds:3:1
          |
        3 | import Codeware.Localization.*
          | ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^

        """;

    [Fact]
    public void Parses_a_redscript_1x_error_with_code_and_arrow_location()
    {
        var d = Assert.Single(SccDiagnostics.Parse(RustErrorBlock));
        Assert.Equal("error", d.Severity);
        Assert.Equal("UNRESOLVED_IMPORT", d.Code);
        Assert.EndsWith(@"Audioware\Codeware.reds", d.File);
        Assert.Equal(3, d.Line);
        Assert.Equal(1, d.Col);
        Assert.Equal("imported name `Localization` could not be found", d.Message);
    }

    [Fact]
    public void Parses_a_redscript_1x_log_and_skips_the_failure_summary()
    {
        const string log = """
            [INFO - 2026-12-17T11:10:02Z] Running REDscript 1.0.5
            [INFO - 2026-12-17T11:10:02Z] Compiling 2 files:
            r6\scripts\Audioware\Callback.reds
            [WARN - 2026-12-17T11:10:02Z] warning[UNSAFE_ARRAY_EVALUATION]: this array literal may be evaluated earlier than expected; consider assigning it to a local variable first
             --> C:\Program Files (x86)\Steam\steamapps\common\Cyberpunk 2077\r6\scripts\Audioware\Callback.reds:10:76
               |
            10 |         board.SetVariant(GetAllBlackboardDefs().UIGameData.HideDialogLine, [this.line.id], true);
               |                                                                            ^^^^^^^^^^^^^^

            [ERROR - 2026-12-17T09:05:33Z] error[INACCESSIBLE_FIELD]: private member `m_gameController` of `Codeware.UI.inkCustomController` is not accessible here
             --> C:\Program Files (x86)\Steam\steamapps\common\Cyberpunk 2077\red4ext\plugins\Codeware\Scripts\Codeware.UI.reds:1342:43
                 |
            1342 |         PopupStateUtils.SetBackgroundBlur(this.m_gameController, false);
                 |                                           ^^^^^^^^^^^^^^^^^^^^^

            [INFO - 2026-12-17T11:10:02Z] Completed with 1 warnings and 1 errors
            [ERROR - 2026-12-17T11:10:02Z] Compilation failed: fatal errors found
            """;
        var diags = SccDiagnostics.Parse(log);
        Assert.Equal(1, SccDiagnostics.Count(diags, "error"));     // summary line not counted
        Assert.Equal(1, SccDiagnostics.Count(diags, "warning"));
        var w = diags.Single(d => d.Severity == "warning");
        Assert.Equal("UNSAFE_ARRAY_EVALUATION", w.Code);
        Assert.Equal((10, 76), (w.Line!.Value, w.Col!.Value));
        var e = diags.Single(d => d.Severity == "error");
        Assert.EndsWith(@"Codeware\Scripts\Codeware.UI.reds", e.File);
        Assert.Equal(1342, e.Line);
    }

    // ── SccInvocation: never let redscript's scc write into the game folder ──

    [Fact]
    public void Redscript_args_put_the_sandbox_first_and_never_rely_on_outputCacheFile()
    {
        var args = SccInvocation.BuildArgs(true, @"C:\tmp\sbx", @"G:\CP\r6\scripts", new[] { @"G:\CP\red4ext\plugins\Codeware\Scripts" });
        // scc derives its root (bundle, backup, logs) from the FIRST -compile dir.
        Assert.Equal("-compile", args[0]);
        Assert.Equal(Path.Combine(@"C:\tmp\sbx", "r6", "scripts"), args[1]);
        Assert.Contains(@"G:\CP\r6\scripts", args);
        Assert.Contains(@"G:\CP\red4ext\plugins\Codeware\Scripts", args);
        Assert.DoesNotContain("-outputCacheFile", args);           // ignored by redscript 1.x
        Assert.Equal(3, args.Count(a => a == "-compile"));
    }

    [Fact]
    public void Legacy_args_redirect_the_output_bundle_to_temp()
    {
        var args = SccInvocation.BuildArgs(false, @"C:\tmp\sbx", @"G:\CP\r6\scripts", Array.Empty<string>());
        Assert.Equal(new[] { "-compile", @"G:\CP\r6\scripts", "-outputCacheFile",
            Path.Combine(@"C:\tmp\sbx", "typecheck.redscripts"), "-no-exec" }, args);
    }

    [Fact]
    public void Finds_plugin_script_dirs_and_detects_redscript_scc()
    {
        var game = Path.Combine(Path.GetTempPath(), "wkmcp-scc-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(game, "red4ext", "plugins", "Codeware", "Scripts"));
            Directory.CreateDirectory(Path.Combine(game, "red4ext", "plugins", "TweakXL"));      // no Scripts
            var tools = Path.Combine(game, "engine", "tools");
            Directory.CreateDirectory(tools);
            File.WriteAllText(Path.Combine(tools, "scc.exe"), "");

            var dirs = SccInvocation.FindPluginScriptDirs(game);
            Assert.Single(dirs);
            Assert.EndsWith(Path.Combine("Codeware", "Scripts"), dirs[0]);

            Assert.False(SccInvocation.IsRedscriptScc(Path.Combine(tools, "scc.exe")));
            File.WriteAllText(Path.Combine(tools, "scc_lib.dll"), "");
            Assert.True(SccInvocation.IsRedscriptScc(Path.Combine(tools, "scc.exe")));
            Assert.Empty(SccInvocation.FindPluginScriptDirs(Path.Combine(game, "nope")));
        }
        finally { Directory.Delete(game, true); }
    }

    [Fact]
    public void Snapshot_diff_reports_added_modified_and_removed_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wkmcp-snap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "final.redscripts"), "a");
            File.WriteAllText(Path.Combine(dir, "old.log"), "x");
            var before = SccInvocation.Snapshot(dir, Path.Combine(dir, "missing"));
            Assert.Empty(SccInvocation.Diff(before, SccInvocation.Snapshot(dir)));

            File.WriteAllText(Path.Combine(dir, "final.redscripts"), "abc");
            File.WriteAllText(Path.Combine(dir, "final.redscripts.bk"), "a");
            File.Delete(Path.Combine(dir, "old.log"));
            var changed = SccInvocation.Diff(before, SccInvocation.Snapshot(dir));
            Assert.Contains("final.redscripts", changed);
            Assert.Contains("final.redscripts.bk", changed);
            Assert.Contains("old.log (removed)", changed);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(@"C:\G\red4ext\plugins\Codeware\Scripts\Codeware.UI.reds", true, "Codeware")]
    [InlineData(@"C:/G/RED4EXT/plugins/TweakXL/Scripts/TweakXL.reds", true, "TweakXL")]
    [InlineData(@"C:\G\r6\scripts\Mod\a.reds", false, "?")]
    [InlineData(null, false, "?")]
    public void Classifies_framework_script_files(string? file, bool under, string plugin)
    {
        const string root = @"C:\G\red4ext\plugins";
        Assert.Equal(under, SccInvocation.IsUnder(file, root));
        Assert.Equal(plugin, SccInvocation.PluginName(file, root));
    }
}
