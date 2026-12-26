using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed partial class AdventureCanvasWindow
    {
        internal ValidationReport Report { get; private set; }
        internal bool Outdated { get; private set; }
        bool showingReport;
        int reportVersion;
        AdventureDiagnostic locating;
        string focusedRule;

        internal void ValidatePreview()
        {
            if (!workspace || viewport.IsGesturing) return;
            ClearDetail();
            scan?.Stop();
            locating = null;
            cachedDetails = null;
            Report = GameValidator.Validate(workspace.Game);
            reportVersion++;
            Outdated = false;
            showingReport = true;
            page = 0;
            UpdateSummaries();
            RenderNodes();
            DrawInspector();
        }

        void MarkOutdated()
        {
            Usages.Invalidate();
            if (Report == null || Outdated) return;
            Outdated = true;
            if (errorsFilter != null) SyncFilters();
            if (showingReport)
            {
                pendingNavigation = null;
                if (locating != null) scan?.Stop();
            }
            locating = null;
            QueueRefresh();
        }

        void DrawReport()
        {
            if (!workspace.Game)
            {
                Note("Assign a Game Config to this workspace in Game Setup.");
                inspector.Add(new Button(GameSetupWindow.Open) { text = "Game Setup" });
                return;
            }
            if (Outdated) Note("Out of date · Validate again to locate issues.");
            var issues = Report.Diagnostics;
            Note(string.Join(" · ", Enum.GetValues(typeof(AdventureSeverity)).Cast<AdventureSeverity>()
                .Select(s => $"{s} {issues.Count(d => d.Severity == s)}")));
            if (locating != null) Progress();
            Pagination(issues.Count);
            foreach (int index in CanvasSearch.Page(Enumerable.Range(0, issues.Count), page))
            {
                var d = issues[index];
                var button = new Button(() => Locate(d)) { text = $"{d.Severity} · {d.Code}", userData = (reportVersion, index) };
                button.SetEnabled(!Outdated && d.SubjectKind is "Scene" or "Rule" or "Object");
                inspector.Add(button);
                Note(d.SubjectKind);
                Copyable(d.SubjectId);
                Note(d.Message);
                if (!string.IsNullOrEmpty(d.FixAction)) Note(d.FixAction);
                Copyable(d.SourceLocator);
                if (ValidationReport.CanLocate(d))
                {
                    var asset = new Button(() => ValidationReport.SelectSource(d)) { text = "Select source asset" };
                    asset.SetEnabled(!Outdated);
                    inspector.Add(asset);
                }
                else Note("No source asset identified.");
            }
        }

        internal void Locate(AdventureDiagnostic issue)
        {
            if (Outdated || !workspace.Game || issue.GameId != workspace.Game.GameId ||
                !Report.Diagnostics.Contains(issue)) return;
            pendingNavigation = null;
            locating = issue;
            BeginScan();
            if (scan == null) return;
            if (scan.Running) DrawInspector();
            else FinishLocate();
        }

        void FinishLocate()
        {
            var issue = locating;
            if (issue == null || Outdated || scan.Running || stopped) return;
            var target = ResolveDiagnostic(issue, scan.Rows);
            if (target == null || scan.Errors.Count != 0 && issue.SubjectKind != "Scene")
            {
                message.text = "No unique verified owner. Select the source asset or retry the scan.";
                if (scan.Errors.Count == 0) locating = null;
                DrawInspector();
                return;
            }
            locating = null;
            Navigate(target, issue.SubjectKind == "Rule" ? issue.SubjectId : null);
        }

        internal static CanvasResult ResolveDiagnostic(AdventureDiagnostic issue, IEnumerable<CanvasResult> rows)
        {
            string path = issue.SourceLocator?.Split(new[] { " :: " }, StringSplitOptions.None)[0];
            string asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
            bool scene = path?.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) == true;
            string id = issue.SubjectId;
            if (scene) rows = rows.Where(r => r.Guid == asset);
            bool Match(CanvasResult r)
            {
                if (issue.SubjectKind == "Scene")
                    return r.IsScene && (scene && string.IsNullOrEmpty(id) || Same(r.SceneId, id) && !string.IsNullOrEmpty(id));
                if (r.IsScene || string.IsNullOrEmpty(id) || !ObjectAuthoring.IsValidId(r.Instance)) return false;
                if (issue.SubjectKind == "Object") return Same(r.Instance, id);
                if (issue.SubjectKind != "Rule" || !scene && string.IsNullOrEmpty(asset)) return false;
                return r.Rules.Count(rule => rule.Rule == id && Same(rule.Owner, r.Instance) &&
                    (scene || rule.Asset == asset)) == 1;
            }
            var matches = rows.Where(Match).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }
}
