using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed partial class AdventureCanvasWindow
    {
        internal readonly UsageIndex Usages = new();
        bool showUsages;
        string usageResult;
        int usagePage;
        ReferenceKind usageKind;
        string usageId = "", usageOwner = "";
        FieldLocator? focusField;
        UsageRow? assetFocus;

        void ResetUsages()
        {
            rootVisualElement.Q("canvas-diagram")?.RemoveFromHierarchy();
            showUsages = false;
            usageResult = null;
            focusField = null;
            assetFocus = null;
            Usages.Begin(null, null);
        }

        void ShowRuleUsages(UsageRow current)
        {
            if (!Usages.Rows.Any(row => row.Location.Equals(current.Location) &&
                row.Context.MemberSnapshot == current.Context.MemberSnapshot && row.Key.Id == current.Key.Id &&
                row.Key.Scope == current.Key.Scope))
                Usages.Invalidate();
            ShowUsages(current.Key);
        }

        void ShowUsages(ReferenceKey key)
        {
            assetFocus = null;
            usagePage = 0;
            usageKind = key.Kind;
            usageId = key.Id ?? "";
            usageOwner = key.Scope ?? "";
            showUsages = true;
            if (!Usages.Sources.Any() || !Usages.Running && !Usages.Complete) ScanUsages();
            DrawInspector();
        }

        void ScanUsages()
        {
            if (!workspace || !workspace.Game || EditorApplication.isPlayingOrWillChangePlaymode) return;
            usageResult = null;
            Usages.Begin(workspace.Game, ReferenceFields.Source(workspace));
            RenderNodes();
        }

        void CancelUsageScan()
        {
            Usages.Cancel();
            RenderNodes();
        }

        void TickUsages()
        {
            if (!workspace || !workspace.Game || !Usages.Matches(workspace) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ResetUsages();
                return;
            }
            Usages.Tick(Usages.Generation);
            if (Usages.Complete) workspace.RecordSceneIdentities(Usages);
            if (!Usages.Running && !viewport.IsGesturing) RenderNodes();
            if (showUsages) RenderUsages();
            else if (inspector.Q("edge-filter") != null) DrawInspector();
        }

        void DrawUsages()
        {
            inspector.Add(new Button(() => { showUsages = false; DrawInspector(); }) { text = "Back to Inspector" });
            if (!workspace || !workspace.Game)
            {
                Note("Choose a game in Game Setup to find usages.");
                inspector.Add(new Button(GameSetupWindow.Open) { text = "Game Setup" });
                return;
            }
            Note("Find Usages · Registered scenes and game content");
            var kind = new EnumField("Type", usageKind) { name = "usage-kind" };
            var id = new TextField("ID") { name = "usage-id", value = usageId };
            var owner = new TextField("Target object") { name = "usage-owner", value = usageOwner };
            inspector.Add(kind);
            inspector.Add(id);
            inspector.Add(owner);
            owner.style.display = usageKind == ReferenceKind.AnimationCue ? DisplayStyle.Flex : DisplayStyle.None;
            kind.RegisterValueChangedCallback(e =>
            {
                usageKind = (ReferenceKind)e.newValue;
                owner.style.display = usageKind == ReferenceKind.AnimationCue ? DisplayStyle.Flex : DisplayStyle.None;
                RenderUsages();
            });
            id.RegisterValueChangedCallback(e => { usagePage = 0; usageId = e.newValue; RenderUsages(); });
            owner.RegisterValueChangedCallback(e => { usageOwner = e.newValue; RenderUsages(); });
            inspector.Add(new Button(() => { ScanUsages(); RenderUsages(); }) { text = "Refresh / Retry", name = "usage-retry" });
            inspector.Add(new Button(() => { CancelUsageScan(); RenderUsages(); }) { text = "Cancel scan" });
            inspector.Add(new VisualElement { name = "usage-results" });
            RenderUsages();
        }

        void RenderUsages()
        {
            var list = inspector?.Q("usage-results");
            if (list == null || !workspace || !workspace.Game) return;
            list.Clear();
            inspector.Q("asset-reference")?.RemoveFromHierarchy();
            if (assetFocus is UsageRow active && active.Key.Kind == usageKind && active.Key.Id == usageId)
            {
                try { DrawAssetReference(active); }
                catch (InvalidOperationException error)
                {
                    assetFocus = null;
                    message.text = error.Message + " Refresh links.";
                }
            }
            else assetFocus = null;
            if (usageResult != null) list.Add(new Label(usageResult) { style = { whiteSpace = WhiteSpace.Normal } });
            foreach (var source in Usages.Sources.Where(s => s.Scene || s.State != UsageIndex.Freshness.Current))
            {
                var status = source.State == UsageIndex.Freshness.Current ? (source.Live ? "Live" : "File") : source.State.ToString();
                list.Add(new Label($"{status} · {source.Path}"));
            }
            list.Add(new Label(Usages.Status) { style = { whiteSpace = WhiteSpace.Normal } });
            if (string.IsNullOrWhiteSpace(usageId) || usageKind == ReferenceKind.AnimationCue &&
                string.IsNullOrWhiteSpace(usageOwner))
            {
                list.Add(new Label("Enter an ID and any required target."));
                return;
            }
            var key = new ReferenceKey(workspace.Game.GameId, usageKind, usageId, usageOwner);
            var rows = Usages.Find(key).ToArray();
            var direct = rows.Where(r => r.Role == UsageRole.Direct).ToArray();
            list.Add(new Label($"{direct.Length} direct · {rows.Count(r => r.Role == UsageRole.Implicit)} implicit · " +
                $"{direct.Select(r => r.Location).Distinct().Count()} direct fields"));
            if (rows.Length == 0) list.Add(new Label(Usages.Complete ? "No results" : "No results in scanned sources yet"));
            if (key.Kind is not (ReferenceKind.Scene or ReferenceKind.Object))
                list.Add(new Button(() => ShowRelations(key)) { name = "show-relations", text = "Relations" });
            ChangeControls(list, key, rows);
            usagePage = Math.Min(usagePage, Math.Max(0, (rows.Length - 1) / CanvasSearch.PageSize));
            if (usagePage > 0)
                list.Add(new Button(() => { usagePage--; RenderUsages(); }) { text = "Previous" });
            if (rows.Length > (usagePage + 1) * CanvasSearch.PageSize)
                list.Add(new Button(() => { usagePage++; RenderUsages(); }) { text = "Next", name = "usage-next" });
            foreach (var row in CanvasSearch.Page(rows, usagePage))
            {
                var loc = row.Location;
                string scene = AssetDatabase.GUIDToAssetPath(row.Context.SceneGuid ?? "");
                string where = row.Context.RuleOrdinal > 0 ? $"{loc.Trigger} · Rule {row.Context.RuleOrdinal}" : loc.NodeId;
                var button = new Button(() => Reveal(row))
                {
                    name = "usage-row", userData = row,
                    text = $"{row.Role} · {row.Context.Hierarchy ?? row.Context.AssetPath}\n" +
                        $"{where} {loc.ChoiceId} {loc.ExpectedKind} {(row.Context.StepOrdinal > 0 ? row.Context.StepOrdinal.ToString() : "")} " +
                        $"{loc.Field} · {row.Raw} {row.Error}",
                    tooltip = $"{row.Context.AssetPath}\n{scene} · {row.Context.OwnerId}\n{loc.RuleId} · {loc.MemberId}\n{row.Raw}",
                    style = { whiteSpace = WhiteSpace.Normal, height = StyleKeyword.Auto }
                };
                list.Add(button);
            }
        }

        void ChangeControls(VisualElement list, ReferenceKey key, UsageRow[] rows)
        {
            if (!Usages.Complete || key.Kind == ReferenceKind.AnimationCue) return;
            var uses = rows.Where(r => r.Role == UsageRole.Direct).GroupBy(r => r.Location).ToArray();
            var selected = uses.Select(g => g.Key).ToHashSet();
            var tools = new Foldout { text = "Rename ID / Retarget Selected", name = "usage-tools", value = false };
            list.Add(tools);
            var next = new TextField("New ID") { name = "usage-new" };
            var unpublished = new Toggle("I confirm this content is unpublished") { name = "unpublished" };
            var version = new IntegerField("Released version");
            var progress = new TextField("Released progress IDs (comma-separated)");
            var known = new Toggle("I confirm this progress list is complete");
            var preview = new VisualElement { name = "change-preview" };
            tools.Add(next);
            if (key.Kind != ReferenceKind.AudioCue)
            {
                tools.Add(unpublished);
                tools.Add(version);
                if (key.Kind == ReferenceKind.Dialogue)
                {
                    tools.Add(progress);
                    tools.Add(known);
                }
            }
            tools.RegisterCallback<ChangeEvent<bool>>(_ => preview.Clear());
            tools.RegisterCallback<ChangeEvent<string>>(_ => preview.Clear());
            tools.RegisterCallback<ChangeEvent<int>>(_ => preview.Clear());
            foreach (var group in uses)
            {
                var loc = group.Key;
                var toggle = new Toggle($"{group.First().Context.Hierarchy ?? group.First().Context.AssetPath} · " +
                    $"{loc.RuleId ?? loc.NodeId} {loc.MemberId} · {loc.Field} × {group.Count()}") { value = true };
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) selected.Add(loc);
                    else selected.Remove(loc);
                });
                tools.Add(toggle);
            }
            void Describe(string text) => preview.Add(new Label(text) { style = { whiteSpace = WhiteSpace.Normal } });
            void Prepare(bool rename)
            {
                preview.Clear();
                if (rename && selected.Count != uses.Length)
                {
                    Describe("Rename requires all direct uses. Choose Retarget Selected for a subset.");
                    return;
                }
                var plan = ReferenceChangePlan.Prepare(workspace, Usages, key, next.value, unpublished.value,
                    rename ? null : selected, version.value, known.value ? (progress.value ?? "").Split(',')
                        .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray() : null);
                Describe($"{(rename ? "Rename" : "Retarget")} {key.Kind} · {key.Id} → {plan.After.Id}");
                if (plan.Blocker != null) { Describe(plan.Blocker); return; }
                Describe($"{plan.Patches.Length} fields · {plan.Contexts.Length} contexts · " +
                    $"{rows.Length - plan.Contexts.Length} unchanged");
                Describe(!rename || key.Kind == ReferenceKind.AudioCue ? "No save key changes." :
                    unpublished.value ? "Unpublished content confirmed." : $"Migration checked from version {version.value}.");
                foreach (var row in plan.Patches)
                    Describe($"{row.Role} · {row.Context.AssetPath} · {row.Location.MemberId} {row.Location.Field}");
                foreach (var guid in plan.OpenScenes) Describe("Open additively: " + AssetDatabase.GUIDToAssetPath(guid));
                preview.Add(new Button(preview.Clear) { text = "Cancel" });
                preview.Add(new Button(() =>
                {
                    var result = ReferenceChangeCommand.Apply(plan, true);
                    usageResult = result.Status + " · " + (result.Diagnostic?.Message ?? "Save these changes explicitly") +
                        "\n" + string.Join("\n", result.Changes);
                    message.text = usageResult;
                    MarkOutdated();
                    QueueSceneRefresh();
                    DrawInspector();
                }) { name = "usage-apply", text = plan.OpenScenes.Length > 0 ? "Open scenes and apply" : "Apply" });
            }
            tools.Add(new Button(() => Prepare(true)) { text = "Preview Rename ID", name = "usage-rename" });
            tools.Add(new Button(() => Prepare(false)) { text = "Preview Retarget Selected", name = "usage-retarget" });
            tools.Add(preview);
        }

        internal Func<string, CommandResult<string>> OpenLinkScene = guid => SceneAssetCommands.OpenAdditive(guid);

        internal void Reveal(UsageRow row)
        {
            try { RevealField(row); }
            catch (InvalidOperationException error) { message.text = error.Message + " Refresh links."; }
        }

        void DrawAssetReference(UsageRow row)
        {
            var loc = row.Location;
            if (!GlobalObjectId.TryParse(loc.Source, out var id) ||
                GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is not UnityEngine.Object asset || !asset)
                throw new InvalidOperationException("Asset unavailable.");
            string path;
            using (var snapshot = new SerializedObject(asset))
                path = ReferenceChangeCommand.Resolve(snapshot, row).propertyPath;
            inspector.Q("asset-reference")?.RemoveFromHierarchy();
            var field = new TextField($"{loc.NodeId} {loc.ChoiceId} · {loc.Field}")
            {
                name = "asset-reference", userData = loc, isReadOnly = true,
                bindingPath = path, tooltip = path
            };
            var data = new SerializedObject(asset);
            field.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target != field) return;
                field.Unbind();
                data.Dispose();
            });
            inspector.Insert(0, field);
            field.Bind(data);
            RuleInspector.FocusReference(field, loc);
        }

        void RevealField(UsageRow row)
        {
            var loc = row.Location;
            if (string.IsNullOrEmpty(row.Context.SceneGuid))
            {
                if (GlobalObjectId.TryParse(loc.Source, out var id) &&
                    GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is UnityEngine.Object asset && asset)
                {
                    if (loc.ChoiceId != null || loc.Field.StartsWith("profiles.", StringComparison.Ordinal))
                    {
                        assetFocus = row;
                        DrawAssetReference(row);
                    }
                    if (asset is DialogueDefinition dialogue) DialogueDefinitionInspector.OpenNode(dialogue, loc.NodeId);
                    Selection.activeObject = asset;
                    EditorGUIUtility.PingObject(asset);
                    message.text = $"{loc.NodeId} {loc.ChoiceId} · {loc.Field}";
                }
                else message.text = "Source unavailable. Refresh and try again.";
                return;
            }
            var guid = row.Context.SceneGuid;
            var result = OpenLinkScene(guid);
            if (result.Status != CommandStatus.Success)
            {
                message.text = result.Diagnostic?.Message ?? result.Status.ToString();
                return;
            }
            var scene = SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(guid));
            CanvasResult[] targets;
            try
            {
                targets = CanvasSearch.Read(workspace, scene, guid).Where(r =>
                    row.Context.OwnerId == null ? r.IsScene : !r.IsScene && Same(r.Instance, row.Context.OwnerId)).ToArray();
            }
            catch (InvalidOperationException error) { message.text = error.Message; return; }
            if (targets.Length != 1) { message.text = "Missing or ambiguous owner. Refresh."; return; }
            if (loc.Trigger.HasValue)
            {
                var owner = LiveObject(targets[0])?.GetComponent<AdventureObjectIdentity>();
                var bindings = ObjectCatalog.Bindings(scene).Where(g => Same(g.Key, row.Context.OwnerId))
                    .SelectMany(group => group).Take(2).ToArray();
                var set = owner && bindings.Length == 1 ? bindings[0].RuleSet : null;
                if (!set || ReferenceFields.Source(set) != loc.Source || set.RuleSetId != loc.SetId ||
                    !Same(set.OwnerObjectId, row.Context.OwnerId) ||
                    set.TriggerBindings.SelectMany(t => t.Rules).Count(r => r.RuleId == loc.RuleId) != 1)
                    throw new InvalidOperationException("Missing or ambiguous rule owner.");
                using var data = new SerializedObject(set);
                ReferenceChangeCommand.Resolve(data, row);
            }
            Navigate(targets[0], loc.RuleId, loc);
        }
    }
}
