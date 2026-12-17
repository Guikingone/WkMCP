using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WkMcp;

// ════════════════════════════════════════════════════════════════════════
// R2 — type-check REDscript via the bundled `scc` compiler.
//
// Pure parsing of scc's console output into structured diagnostics, calibrated
// against the real format emitted by the scc that ships with the game:
//
//   [ERROR - <ts>] [UNRESOLVED_REF] At C:/…/r6\scripts\Mod\File.reds:4:1:
//   @addMethod(TweakDBManager)
//   ^^^^^^^^^^^^^^^^^^^^^^^^^^
//   unresolved reference 'TweakDBManager'
//
//   [WARN - <ts>] At C:/…/File.reds:1:1:           (no error code)
//   …
//
//   [ERROR - <ts>] REDScript compilation has failed.   (final summary, no location)
//
// redscript 1.x (it replaces scc.exe, adding scc_lib.dll) logs rustc-style:
//
//   [ERROR - <ts>] error[UNRESOLVED_IMPORT]: imported name `Localization` could not be found
//    --> C:\…\r6\scripts\Audioware\Codeware.reds:3:1
//     |
//   3 | import Codeware.Localization.*
//     | ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^
//
//   [ERROR - <ts>] Compilation failed: fatal errors found   (summary — skipped)
//
// Each header line ("[SEVERITY …]") opens a diagnostic; the human-readable
// message is the last non-empty, non-caret line of the block that follows
// (legacy) or the header's own text (redscript 1.x).
// Note the path embeds spaces ("Cyberpunk 2077") and mixed slashes — handled.
// The process plumbing (locating scc, the safe temp-output invocation) lives in
// the tool; this stays unit-testable.
// ════════════════════════════════════════════════════════════════════════
internal static class SccDiagnostics
{
    internal sealed record Diagnostic(string Severity, string? Code, string Message, string? File, int? Line, int? Col);

    // "[ERROR - …]" / "[WARN - …]" / "[INFO - …]" opening a line, then the rest.
    private static readonly Regex Header = new(
        @"^\s*\[\s*(?<sev>ERROR|ERR|WARNING|WARN|INFO)\b[^\]]*\]\s*(?<rest>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Optional "[CODE]" then optional "At <path>.reds:line:col" inside the rest.
    private static readonly Regex Code = new(@"^\[(?<code>[A-Za-z0-9_]+)\]\s*", RegexOptions.Compiled);
    private static readonly Regex Location = new(
        @"\bAt\s+(?<file>.+?\.reds):(?<line>\d+)(?::(?<col>\d+))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // redscript 1.x: "error[CODE]: message" / "warning[CODE]: message" …
    private static readonly Regex RustStyle = new(
        @"^(?:error|warning)\[(?<code>[A-Za-z0-9_]+)\]:\s*(?<msg>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // … followed by " --> <path>.reds:line:col".
    private static readonly Regex Arrow = new(
        @"^\s*-->\s*(?<file>.+?\.reds):(?<line>\d+)(?::(?<col>\d+))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // redscript 1.x end-of-run summary, not a diagnostic of its own.
    private static readonly Regex RustSummary = new(
        @"^Compilation failed\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Parses scc console output into structured diagnostics.</summary>
    public static List<Diagnostic> Parse(string output)
    {
        var diags = new List<Diagnostic>();
        if (string.IsNullOrEmpty(output)) return diags;

        var lines = output.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var h = Header.Match(lines[i]);
            if (!h.Success) continue;

            var severity = Normalize(h.Groups["sev"].Value);
            if (severity is null) continue;                     // INFO and friends are not diagnostics

            var rest = h.Groups["rest"].Value;

            var rs = RustStyle.Match(rest.Trim());
            if (rs.Success)
            {
                var (rf, rl, rc) = ArrowLocation(lines, i);
                diags.Add(new Diagnostic(severity, rs.Groups["code"].Value, rs.Groups["msg"].Value.Trim(), rf, rl, rc));
                continue;
            }
            if (RustSummary.IsMatch(rest.Trim())) continue;

            string? code = null;
            var cm = Code.Match(rest);
            if (cm.Success) { code = cm.Groups["code"].Value; rest = rest[cm.Length..]; }

            string? file = null; int? line = null, col = null;
            var loc = Location.Match(rest);
            if (loc.Success)
            {
                file = loc.Groups["file"].Value.Trim();
                if (int.TryParse(loc.Groups["line"].Value, out var l)) line = l;
                if (loc.Groups["col"].Success && int.TryParse(loc.Groups["col"].Value, out var c)) col = c;
                rest = rest[(loc.Index + loc.Length)..];
            }

            // Message: trailing prose on the header line (e.g. "… compilation has
            // failed."), else the last meaningful line of the following block.
            var inline = rest.Trim().TrimEnd(':').Trim();
            var message = inline.Length > 0 ? inline : BlockMessage(lines, i) ?? code ?? lines[i].Trim();

            diags.Add(new Diagnostic(severity, code, message, file, line, col));
        }
        return diags;
    }

    // Last non-empty, non-caret line of the block between this header and the
    // next blank line / next header — the actual error text in scc's layout.
    private static string? BlockMessage(string[] lines, int headerIndex)
    {
        string? msg = null;
        for (var j = headerIndex + 1; j < lines.Length; j++)
        {
            var t = lines[j].Trim();
            if (t.Length == 0) break;
            if (Header.IsMatch(lines[j])) break;
            if (t.All(ch => ch == '^')) continue;               // caret underline
            msg = t;
        }
        return msg;
    }

    // The " --> file:line:col" line of a redscript 1.x block, if any.
    private static (string? File, int? Line, int? Col) ArrowLocation(string[] lines, int headerIndex)
    {
        for (var j = headerIndex + 1; j < lines.Length; j++)
        {
            if (lines[j].Trim().Length == 0 || Header.IsMatch(lines[j])) break;
            var m = Arrow.Match(lines[j]);
            if (!m.Success) continue;
            int? line = int.TryParse(m.Groups["line"].Value, out var l) ? l : null;
            int? col = m.Groups["col"].Success && int.TryParse(m.Groups["col"].Value, out var c) ? c : null;
            return (m.Groups["file"].Value.Trim(), line, col);
        }
        return (null, null, null);
    }

    private static string? Normalize(string sev) => sev.ToUpperInvariant() switch
    {
        "ERROR" or "ERR" => "error",
        "WARNING" or "WARN" => "warning",
        _ => null,                                              // INFO, etc.
    };

    public static int Count(IEnumerable<Diagnostic> diags, string severity)
        => diags.Count(d => string.Equals(d.Severity, severity, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Heuristic: did scc reject our command line itself (wrong flag form for
    /// this scc generation), as opposed to reporting script errors? Lets the
    /// tool surface "the CLI form wasn't accepted" instead of a false
    /// "your scripts are broken". scc prints e.g.
    /// "Expected &lt;-compile&gt;, pass --help for usage information".
    /// </summary>
    public static bool LooksLikeUsageError(string output)
        => !string.IsNullOrEmpty(output) && Regex.IsMatch(
            output,
            @"\b(usage:|pass --help for usage|expected <|unrecognized option|unexpected argument|unknown (?:flag|option|argument)|invalid (?:option|argument))",
            RegexOptions.IgnoreCase);
}

// ════════════════════════════════════════════════════════════════════════
// How type_check_scripts invokes scc without writing to the game folder.
//
// redscript 1.x replaces engine/tools/scc.exe (and adds scc_lib.dll). Its CLI
// only understands -compile (repeatable), -compilePathsFile, -threads and a few
// flags; unknown options such as -outputCacheFile are IGNORED. It derives its
// root from the FIRST -compile dir (root = that dir's grandparent) and always
// reads/writes <root>/r6/cache/final.redscripts(.bk/.ts) and logs to
// <root>/r6/logs (rotating, keeping 4). So the only safe invocation is a temp
// sandbox root whose r6/scripts comes first; the real folders follow.
// ════════════════════════════════════════════════════════════════════════
internal static class SccInvocation
{
    /// <summary>redscript 1.x's scc ships scc_lib.dll next to scc.exe.</summary>
    public static bool IsRedscriptScc(string sccExe)
        => File.Exists(Path.Combine(Path.GetDirectoryName(sccExe) ?? "", "scc_lib.dll"));

    /// <summary>RED4ext plugins' script folders (red4ext/plugins/*/Scripts), which the
    /// game adds to the compile at launch (e.g. Codeware's types).</summary>
    public static List<string> FindPluginScriptDirs(string gamePath)
    {
        var plugins = Path.Combine(gamePath, "red4ext", "plugins");
        if (!Directory.Exists(plugins)) return new List<string>();
        return Directory.EnumerateDirectories(plugins)
            .Select(d => Path.Combine(d, "Scripts"))
            .Where(Directory.Exists)                     // case-insensitive on Windows
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>scc arguments. redscript: sandbox r6/scripts first (sets the root),
    /// then the real folders. Legacy: output redirected to a temp bundle.</summary>
    public static List<string> BuildArgs(bool redscript, string tempRoot, string scripts, IEnumerable<string> extraDirs)
    {
        var args = new List<string>();
        if (redscript)
        {
            args.Add("-compile"); args.Add(Path.Combine(tempRoot, "r6", "scripts"));
            args.Add("-compile"); args.Add(scripts);
            foreach (var d in extraDirs) { args.Add("-compile"); args.Add(d); }
            args.Add("-no-exec");
            return args;
        }
        args.Add("-compile"); args.Add(scripts);
        args.Add("-outputCacheFile"); args.Add(Path.Combine(tempRoot, "typecheck.redscripts"));
        args.Add("-no-exec");                            // skip the post-compile deploy/exec phase (else it hangs)
        return args;
    }

    /// <summary>Is <paramref name="file"/> inside <paramref name="root"/> (separator/case-insensitive)?</summary>
    public static bool IsUnder(string? file, string root)
    {
        if (string.IsNullOrEmpty(file)) return false;
        var f = file.Replace('\\', '/');
        var r = root.Replace('\\', '/').TrimEnd('/') + "/";
        return f.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The plugin folder name of a file under red4ext/plugins (e.g. "Codeware").</summary>
    public static string PluginName(string? file, string pluginsRoot)
    {
        if (!IsUnder(file, pluginsRoot)) return "?";
        var rest = file!.Replace('\\', '/')[(pluginsRoot.Replace('\\', '/').TrimEnd('/').Length + 1)..];
        var slash = rest.IndexOf('/');
        return slash > 0 ? rest[..slash] : rest;
    }

    /// <summary>name → (size, mtime) for the files of the given folders (missing folders ignored).</summary>
    public static Dictionary<string, (long Size, DateTime Mtime)> Snapshot(params string[] dirs)
    {
        var snap = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { var fi = new FileInfo(f); snap[f] = (fi.Length, fi.LastWriteTimeUtc); }
                catch { /* vanished mid-scan */ }
            }
        }
        return snap;
    }

    /// <summary>File names added, removed or modified between two snapshots.</summary>
    public static List<string> Diff(
        Dictionary<string, (long Size, DateTime Mtime)> before,
        Dictionary<string, (long Size, DateTime Mtime)> after)
    {
        var changed = new List<string>();
        foreach (var (k, v) in after)
            if (!before.TryGetValue(k, out var b) || b != v) changed.Add(Path.GetFileName(k));
        foreach (var k in before.Keys)
            if (!after.ContainsKey(k)) changed.Add(Path.GetFileName(k) + " (removed)");
        return changed;
    }
}
