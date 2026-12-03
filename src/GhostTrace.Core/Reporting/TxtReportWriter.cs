using System;
using System.IO;
using System.Text;
using GhostTrace.Core.Enums;
using GhostTrace.Core.Localization;
using GhostTrace.Core.Reports;

namespace GhostTrace.Core.Reporting;

public static class TxtReportWriter
{
    public static void Write(FullScanReport report, string outputPath)
    {
        var s = Loc.Current;
        var sb = new StringBuilder();

        sb.AppendLine(s.RptTitle);
        sb.AppendLine("============================================================");
        sb.AppendLine($"{s.RptHost,-10} : {report.MachineName}");
        sb.AppendLine($"{s.RptOs,-10} : {report.OsVersion}");
        sb.AppendLine($"{s.RptStarted,-10} : {report.ScanStartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"{s.RptFinished,-10} : {report.ScanFinishedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"{s.RptDuration,-10} : {report.Duration.ToString(@"hh\:mm\:ss\.fff")}");

        if (report.FilterTerm != null)
        {
            sb.AppendLine($"{s.RptFilter,-10} : {report.FilterTerm}");
        }

        sb.AppendLine($"{s.RptFindings,-10} : {report.TotalFindings}");
        sb.AppendLine($"{s.RptMatches,-10} : {(report.FilterTerm != null ? report.TotalMatches : 0)}");
        sb.AppendLine($"{s.RptStatus,-10} : {report.WorstStatus.ToString().ToUpper()}");
        sb.AppendLine();
        sb.AppendLine(s.RptModules);
        sb.AppendLine(Rule);

        int nameWidth = Math.Max(s.RptColName.Length, 20);
        foreach (var m in report.ModuleResults)
            nameWidth = Math.Max(nameWidth, m.ModuleName.Length);
        string rowFormat = "{0,-" + nameWidth + "} {1,-15} {2,8} {3,8} {4,7}  {5}";

        sb.AppendLine(string.Format(rowFormat,
            s.RptColName, s.RptColStatus, s.RptColFindings, s.RptColMatches, s.RptColErrors, s.RptColDuration));

        foreach (var m in report.ModuleResults)
        {
            sb.AppendLine(string.Format(rowFormat,
                m.ModuleName,
                m.Status.ToString(),
                m.TotalFindings,
                m.TotalMatches,
                m.Errors.Count,
                m.ModuleDuration.ToString(@"mm\:ss\.fff")));
        }

        if (report.FilterTerm != null)
        {
            // Targeted hunt: the record lists the traces of the hunted software.
            sb.AppendLine();
            sb.AppendLine(s.RptMatchedFindings);
            sb.AppendLine(Rule);

            foreach (var m in report.ModuleResults)
                foreach (var f in m.MatchedFindings)
                    AppendFinding(sb, s, m.ModuleName, f);
        }
        else
        {
            // Full triage: there is no name to filter on, so the record lists everything
            // that was collected (previously it held only the per-module counts).
            sb.AppendLine();
            sb.AppendLine(s.RptAllFindings);
            sb.AppendLine(Rule);

            foreach (var m in report.ModuleResults)
                foreach (var f in m.Findings)
                    AppendFinding(sb, s, m.ModuleName, f);
        }

        // Coverage gaps: an analyst must see which sources could not be fully read
        // before treating an absent result as a clean source.
        sb.AppendLine();
        sb.AppendLine(s.RptErrors);
        sb.AppendLine(Rule);
        bool anyError = false;
        foreach (var m in report.ModuleResults)
        {
            foreach (var err in m.Errors)
            {
                sb.AppendLine($"[{m.ModuleName}] {err}");
                anyError = true;
            }
        }
        if (!anyError) sb.AppendLine(s.RptNoErrors);

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }

    private const string Rule = "------------------------------------------------------------";

    private static void AppendFinding(StringBuilder sb, LocaleStrings s, string moduleName, Models.ScanFinding f)
    {
        sb.AppendLine($"[{moduleName}] {f.TimestampUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ") ?? "-"}");
        sb.AppendLine($"  {s.RptCategory,-11}: {f.Category}");
        sb.AppendLine($"  {s.RptDescription,-11}: {f.Description}");
        sb.AppendLine($"  {s.RptSource,-11}: {f.Source}");
        if (f.RawValue != null)
        {
            sb.AppendLine($"  {s.RptRawValue,-11}: {f.RawValue}");
        }
        sb.AppendLine();
    }
}
