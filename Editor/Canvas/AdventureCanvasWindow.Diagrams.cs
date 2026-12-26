using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed partial class AdventureCanvasWindow
    {
        SceneId SceneForRules(string guid) =>
            workspace.Game ? workspace.Game.Scenes.FirstOrDefault(s => s?.UnityGuid == guid)?.SceneId ?? default : default;

        internal static void ShowChoiceRelations(ContentConfig content, UsageRow row)
        {
            var matches = Resources.FindObjectsOfTypeAll<AdventureCanvasWindow>()
                .Where(w => w.workspace && w.workspace.Game && w.workspace.Game.ContentConfig == content).ToArray();
            if (!content || matches.Length != 1)
                throw new System.InvalidOperationException("Open one Canvas for the dialogue's game.");
            matches[0].Focus();
            matches[0].ShowRelations(row);
        }

        void ShowRelations(UsageRow row)
        {
            if (!workspace || !workspace.Game) return;
            if (string.IsNullOrWhiteSpace(row.Key.Id) || row.Key.Kind == ReferenceKind.AnimationCue &&
                string.IsNullOrWhiteSpace(row.Key.Scope)) { ShowRuleUsages(row); return; }
            if (!Usages.Rows.Any(r => r.Location.Equals(row.Location) &&
                r.Context.MemberSnapshot == row.Context.MemberSnapshot)) Usages.Invalidate();
            ShowRelations(new ReferenceKey(workspace.Game.GameId, row.Key.Kind, row.Key.Id, row.Key.Scope));
        }

        internal void ShowRelations(ReferenceKey key)
        {
            if (!workspace || !workspace.Game || workspace.Game.GameId != key.Game) return;
            if (!Usages.Matches(workspace) || !Usages.Complete && !Usages.Running) ScanUsages();
            var view = CanvasViewport.OpenDiagram(rootVisualElement, "Relations");
            long revision = -1;
            void Render()
            {
                if (revision == Usages.Revision) return;
                revision = Usages.Revision;
                var generation = Usages.Generation;
                view.Clear();
                view.Add(new Label(Usages.Status));
                if (!Usages.Complete && !Usages.Running)
                    view.Add(new Button(() => { ScanUsages(); Render(); })
                        { name = "retry-relations", text = "Refresh / Retry" });
                var rows = Usages.Sources.Where(s => s.State == UsageIndex.Freshness.Current)
                    .SelectMany(s => s.Rows).Where(r => r.Key.Equals(key)).ToArray();
                var definitions = rows.Count(r => r.Role == UsageRole.Definition);
                var uses = rows.Where(r => r.Role == UsageRole.Direct).GroupBy(r =>
                    (r.Context.SceneGuid, r.Context.OwnerId, r.Location.Source, r.Location.NodeId, r.Location.ChoiceId)).ToArray();
                var graph = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                view.Add(graph);
                var left = new VisualElement();
                var right = new VisualElement();
                graph.Add(left);
                var center = new Label($"{key.Kind} · {key.Id}\n{key.Scope}\n{uses.Sum(g => g.Count())} uses · {definitions} definitions")
                    { name = "resource-node", userData = key };
                center.style.marginLeft = center.style.marginRight = 16;
                graph.Add(center);
                graph.Add(right);
                graph.AddToClassList("resource-graph");
                graph.generateVisualContent += context =>
                {
                    var pen = context.painter2D;
                    pen.strokeColor = new Color(.42f, .77f, .92f);
                    pen.lineWidth = 2;
                    foreach (var side in new[] { left, right })
                    foreach (var card in side.Children())
                    {
                        var from = card.ChangeCoordinatesTo(graph, card.contentRect.center);
                        var to = center.layout.center;
                        from.x = side == left ? side.layout.xMax : side.layout.xMin;
                        to.x = side == left ? center.layout.xMin : center.layout.xMax;
                        pen.BeginPath();
                        pen.MoveTo(from);
                        pen.LineTo(to);
                        pen.Stroke();
                    }
                };
                if (definitions != 1)
                    view.Add(new Label(Usages.Complete ? "Missing or ambiguous definition" : "Definition not verified"));
                for (int i = 0; i < uses.Length; i++)
                {
                    var group = uses[i];
                    var card = new VisualElement { name = "resource-owner" };
                    card.style.marginBottom = 12;
                    (i % 2 == 0 ? left : right).Add(card);
                    var owner = group.First().Context.Hierarchy ?? group.Key.OwnerId ?? System.IO.Path.GetFileName(group.First().Context.AssetPath);
                    card.Add(new Label($"{owner} {group.Key.NodeId} {group.Key.ChoiceId} · {group.Count()}"));
                    foreach (var row in group)
                    {
                        var loc = row.Location;
                        var label = $"{loc.Trigger} {row.Context.RuleOrdinal} · {loc.ExpectedKind} {row.Context.StepOrdinal} · {loc.Field} {row.Error}";
                        card.Add(new Button(() =>
                        {
                            // An import or Undo may invalidate the source between scheduled repaints.
                            if (generation != Usages.Generation || !workspace || !workspace.Game ||
                                !Usages.Matches(workspace) || workspace.Game.GameId != key.Game)
                            {
                                Render();
                                return;
                            }
                            rootVisualElement.Q("canvas-diagram")?.RemoveFromHierarchy();
                            Reveal(row);
                        }) { text = i % 2 == 0 ? label + "  →" : "←  " + label, userData = row, name = "resource-use" });
                    }
                }
            }
            Render();
            view.schedule.Execute(Render).Every(120);
        }
    }
}
