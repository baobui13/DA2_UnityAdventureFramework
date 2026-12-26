using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class CanvasNavigationTests : CanvasFixture
    {
        AdventureCanvasWindow window;

        [TearDown]
        public void CloseWindow()
        {
            if (!window) return;
            if (window.rootVisualElement.panel != null) window.Close();
            else UnityEngine.Object.DestroyImmediate(window);
        }

        void Show()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Requires an attached Editor window with graphics.");
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.position = new Rect(50, 50, 1120, 650);
            window.ShowUtility();
            window.rootVisualElement.style.width = 1120;
            window.rootVisualElement.style.height = 650;
            window.Repaint();
        }

        [UnityTest, Explicit("Run in an isolated graphics Editor")]
        public IEnumerator FiltersKeepCoordinatesAndRespectNewHierarchySelection()
        {
            var guid = GuidOf(garden);
            workspace.SetCollapsed(workspace.Find(guid), false);
            var nodes = new ObjectCatalog().Project(workspace)[guid];
            var hidden = nodes.Single(n => n.Title == "Sleeping");
            var visible = nodes.Single(n => n.Object == door);
            workspace.CommitObjectLayout(guid, hidden.LayoutId, new Rect(-320, -180, 236, 112));
            Selection.activeGameObject = null;
            Show();
            yield return null;
            yield return null;

            var root = window.rootVisualElement;
            var view = root.Q<CanvasViewport>();
            Vector2 FrameDoor()
            {
                Assert.That(view.FrameKeys(new[] { visible.ViewKey }, out _), Is.True);
                return view.GraphToView(Vector2.zero);
            }
            var before = FrameDoor();
            view.SetSelection(hidden.ViewKey);
            root.Q<ToolbarToggle>("filter-registered").value = true;
            Assert.That(view.Selection, Is.Empty);
            var after = FrameDoor();
            Selection.activeGameObject = door.gameObject;
            yield return null;
            Assert.That(view.Selection, Does.Contain(visible.ViewKey));
            window.ClearFilters();
            Assert.That((after, view.Selection.Single()), Is.EqualTo((before, visible.ViewKey)));
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator FiltersKeepProxiesAndRestoreSelectionAfterBack()
        {
            string guid = GuidOf(garden);
            var parent = workspace.Find(guid);
            var other = workspace.Find(GuidOf(kitchen));
            workspace.SetCollapsed(parent, false);
            workspace.SetCollapsed(other, true);
            var set = Rules(door, "Audio");
            var catalog = new ObjectCatalog();
            var nodes = catalog.Project(workspace)[guid];
            var source = nodes.Single(n => n.Object == door);
            var target = catalog.KnownNodes.Single(n => n.SceneGuid == other.SceneGuid && n.Object);
            var edge = workspace.ConnectPresentation(source, target);
            Show();
            yield return null;
            yield return null;
            var root = window.rootVisualElement;
            var view = root.Q<CanvasViewport>();
            var toggle = root.Query<ToolbarToggle>().ToList().Single(t => t.text == "Filters (0)");
            toggle.value = true;
            var errors = root.Q<ToolbarToggle>("filter-errors");
            var rules = root.Q<ToolbarToggle>("filter-rules");
            var registered = root.Q<ToolbarToggle>("filter-registered");
            var prefab = root.Q<ObjectField>("filter-prefab");
            Assert.That(errors.enabledSelf, Is.False);
            var saved = EditorJsonUtility.ToJson(workspace);
            view.SetSelection(source.ViewKey);
            registered.value = true;
            prefab.value = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Gate.prefab");
            Assert.That(view.EdgeVisuals.Any(v => v.Edge.EdgeId == edge.EdgeId && v.ToProxy == other.NodeId));
            rules.value = true;
            Assert.That(view.EdgeVisuals.Any(v => v.Edge.EdgeId == edge.EdgeId), Is.False);
            window.ValidatePreview();
            Assert.That(errors.enabledSelf, Is.True);
            errors.value = true;
            Assert.That(root.Q<Label>("filter-count").text, Does.Contain("1 match"));
            Assert.That(toggle.text, Is.EqualTo("Filters (4)"));
            RuleAuthoring.Edit(set, "Change rule", triggers => triggers.GetArrayElementAtIndex(0)
                .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("enabled").boolValue = false);
            for (int i = 0; i < 30 && errors.enabledSelf; i++) yield return null;
            Assert.That(window.Outdated, Is.True);
            Assert.That(errors.enabledSelf, Is.False, "Stale reports must disable Errors");
            Assert.That(errors.value, Is.False, "Stale reports must clear Errors");
            Assert.That(toggle.text, Is.EqualTo("Filters (3)"));
            var search = root.Q<ToolbarSearchField>();
            search.value = "Door";
            window.ChangeScopeMode(true);
            for (int i = 0; i < 60 && (window.Scan.Running || window.Scan.Processed < 2); i++) yield return null;
            Assert.That(window.Scan.Processed, Is.EqualTo(2), $"Running {window.Scan.Running}, total {window.Scan.Total}, search {search.value}, gesture {view.IsGesturing}");
            window.Navigate(window.Scan.Rows.Single(r => r.Instance == target.Object.InstanceId));
            Assert.That(window.Detail, Is.Not.Null);
            window.Back();
            Assert.That(search.value, Is.EqualTo("Door"));
            Assert.That(rules.value && registered.value && prefab.value, Is.True);
            Assert.That(view.Selection, Does.Contain(source.ViewKey));
            prefab.value = ObjectAuthoring.CreatePrefab(folder + "/Other.prefab");
            Assert.That(root.Q<Label>("filter-count").text, Does.Contain("No matches"));
            Assert.That(view.Selection, Is.Empty);
            window.ClearFilters();
            Assert.That(view.Selection, Does.Contain(source.ViewKey));
            Assert.That(view.EdgeVisuals.Any(v => v.Edge.EdgeId == edge.EdgeId));
            Assert.That(EditorJsonUtility.ToJson(workspace), Is.EqualTo(saved));
        }

        [UnityTest, Explicit("Run in its own graphics Editor.")]
        public IEnumerator PreviewLocatesRuleSetOpensDoorAndBackKeepsFix()
        {
            var set = Rules(door, "GardenRules");
            Rules(ObjectAuthoring.List(kitchen).Single(), "KitchenRules");
            string path = garden.path, id = door.InstanceId;
            EditorSceneManager.SaveScene(garden);
            EditorSceneManager.CloseScene(garden, true);
            Show();
            yield return null;
            yield return null;
            window.ValidatePreview();
            var expected = GameValidator.Validate(game).Diagnostics.Select(d => (d.Code, d.Severity, d.SourceLocator, d.SubjectId));
            Assert.That(window.Report.Diagnostics.Select(d => (d.Code, d.Severity, d.SourceLocator, d.SubjectId)), Is.EquivalentTo(expected));
            var error = window.Report.Diagnostics.First(d => d.Code == "RULE_BAD_REFERENCE" &&
                d.SourceLocator == AssetDatabase.GetAssetPath(set) && d.SubjectId == "shared");
            Assert.That(window.Report.Diagnostics.Any(d => d.SubjectKind == "Game"), Is.True);
            var saved = EditorJsonUtility.ToJson(workspace);
            yield return null;
            yield return null;
            Assert.That(window.Outdated, Is.False);
            window.Locate(error);
            for (int i = 0; i < 60 && window.Detail == null; i++) yield return null;
            Assert.That(window.Detail?.Instance, Is.EqualTo(id), window.rootVisualElement.Q<Label>(className: "adventure-message").text);
            window.Scan.Invalidate(window.Detail.Guid);
            window.OpenDetail(guid => SceneAssetCommands.OpenAdditive(guid));
            garden = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
            Assert.That(garden.isLoaded, Is.True, window.rootVisualElement.Q<Label>(className: "adventure-message").text);
            Assert.That(Selection.activeGameObject.GetComponent<AdventureObjectIdentity>().InstanceId, Is.EqualTo(id));
            Assert.That(window.rootVisualElement.Q("rule-inspector"), Is.Not.Null);
            yield return null;
            yield return null;
            Assert.That(window.rootVisualElement.Q("rule-inspector"), Is.Not.Null);
            RuleAuthoring.Edit(set, "Remove broken rule", triggers =>
                triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules").ClearArray());
            window.Back();
            yield return null;
            yield return null;
            Assert.That(window.Outdated, Is.True);
            Assert.That(EditorJsonUtility.ToJson(workspace), Is.EqualTo(saved));
            Assert.That(set.TriggerBindings[0].Rules, Is.Empty);
            window.ValidatePreview();
            Assert.That(window.Report.Diagnostics.Any(d => d.Code == "RULE_BAD_REFERENCE" &&
                d.SourceLocator == AssetDatabase.GetAssetPath(set)), Is.False);
        }

        [UnityTest, Explicit("Run in its own graphics Editor.")]
        public IEnumerator CurrentCanvasFramesClosedSceneWithoutWorkspaceScan()
        {
            string guid = GuidOf(garden);
            EditorSceneManager.CloseScene(garden, true);
            Show();
            yield return null;
            yield return null;
            var root = window.rootVisualElement;
            root.Q<ToolbarSearchField>().value = "Garden";
            var button = root.Query<Button>().ToList().Single(b => Equals(b.userData, guid));
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
            Assert.That(window.Detail?.Guid, Is.EqualTo(guid));
            Assert.That(window.Scan, Is.Null);
            Assert.That(root.Q<CanvasViewport>().Selection.Single(), Is.EqualTo(guid));
            window.Back();
            Assert.That(window.Detail, Is.Null);

            var view = root.Q<CanvasViewport>();
            view.style.width = 20;
            view.style.flexGrow = 0;
            yield return null;
            yield return null;
            Assert.That(view.Ready, Is.False);
            var result = root.Query<Button>().ToList().Single(b => Equals(b.userData, guid));
            using var pending = NavigationSubmitEvent.GetPooled();
            pending.target = result;
            result.SendEvent(pending);
            root.Q<ToolbarSearchField>().value = "Kitchen";
            view.style.width = 600;
            yield return null;
            yield return null;
            Assert.That(view.Ready, Is.True);
            Assert.That(window.Detail, Is.Null, "A superseded query must not navigate after resize.");
        }

        [Test]
        public void AmbiguousRuleAndMissingGameHaveNoJump()
        {
            var set = Rules(door, "GardenRules");
            var row = Scan().Rows.Single(r => r.Instance == door.InstanceId);
            var issue = new AdventureDiagnostic("RULE_BAD_REFERENCE", AdventureSeverity.Error, "Bad reference",
                game.GameId, "Rule", "shared", AssetDatabase.GetAssetPath(set));
            Assert.That(AdventureCanvasWindow.ResolveDiagnostic(issue, new[] { row, row }), Is.Null);
            Assert.That(AdventureCanvasWindow.ResolveDiagnostic(issue, new[] { row }), Is.SameAs(row));
            workspace.Initialize(null, folder);
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ValidatePreview();
            Assert.That(window.Report.Diagnostics.Single().Code, Is.EqualTo("GAME_CONFIG_MISSING"));
            Assert.That(window.rootVisualElement.Query<Button>().ToList().Any(b => b.text == "Game Setup"), Is.True);
        }

        [UnityTest, Explicit("Run each graphics window in a separate Editor invocation.")]
        public IEnumerator PageTwoAndNegativeChildLayoutSurviveBack()
        {
            string guid = GuidOf(kitchen);
            var other = ObjectAuthoring.List(kitchen).Single();
            for (int i = 0; i < 27; i++) AddChild(door.transform.parent, $"Door {i:00}");
            workspace.CommitObjectLayout(guid, other.InstanceId, new Rect(-280, -110, 236, 112));
            workspace.SetCollapsed(workspace.Find(guid), true);
            Show();
            yield return null;
            yield return null;
            var root = window.rootVisualElement;
            var view = root.Q<CanvasViewport>();
            root.Q<ToolbarSearchField>().value = "Door";
            window.ChangeScopeMode(true);
            for (int i = 0; i < 60 && (window.Scan.Running || window.Scan.Processed < 2); i++) yield return null;
            Assert.That(window.Scan.Processed, Is.EqualTo(2), $"processed {window.Scan.Processed} total {window.Scan.Total} running {window.Scan.Running}");
            var row = window.Scan.Rows.Single(r => r.Instance == other.InstanceId);
            void Submit(Button button)
            {
                using var evt = NavigationSubmitEvent.GetPooled();
                evt.target = button;
                button.SendEvent(evt);
            }
            Submit(root.Query<Button>().ToList().Single(b => b.text == "Next"));
            yield return null;
            var saved = EditorJsonUtility.ToJson(workspace);
            Submit(root.Query<Button>().ToList().Single(b => Equals(b.userData, row.Key)));
            yield return null;
            Assert.That(window.Detail?.Instance, Is.EqualTo(other.InstanceId), root.Q<Label>(className: "adventure-message").text);
            var center = workspace.Find(guid).Layout.position + new Vector2(32 + 118, 96 + 56);
            Assert.That(Vector2.Distance(view.GraphToView(center), view.layout.size * .5f), Is.LessThan(1));
            window.Back();
            Assert.That(root.Query<Button>().ToList().Any(b => Equals(b.userData, row.Key)), Is.True);
            Assert.That(EditorJsonUtility.ToJson(workspace), Is.EqualTo(saved));
            window.Bind(workspace, SceneCatalog.Reader);
            Assert.That(root.Query<Button>().ToList().Single(b => b.text == "Back").enabledSelf, Is.False);
        }

        [UnityTest, Explicit("Run each graphics window in a separate Editor invocation.")]
        public IEnumerator NavigateHiddenDoorBackAndCancel()
        {
            string guid = GuidOf(garden), id = door.InstanceId;
            workspace.SetHidden(guid, true);
            EditorSceneManager.CloseScene(garden, true);
            Show();
            yield return null;
            yield return null;
            var view = window.rootVisualElement.Q<CanvasViewport>();
            view.SetView(new Vector2(10, 20), .7f);
            view.SetSelection(GuidOf(kitchen));
            var field = window.rootVisualElement.Q<ToolbarSearchField>();
            field.value = "Door";
            window.ChangeScopeMode(true);
            for (int i = 0; i < 50 && (window.Scan.Running || window.Scan.Processed < 2); i++) yield return null;
            Assert.That(window.Scan.Processed, Is.EqualTo(2), $"processed {window.Scan.Processed} total {window.Scan.Total} running {window.Scan.Running}");
            var row = window.Scan.Rows.Single(r => r.Instance == id);
            string saved = EditorJsonUtility.ToJson(workspace);
            int undo = Undo.GetCurrentGroup();
            window.Navigate(row);
            Assert.That(view.Selection.Single(), Is.EqualTo(row.Key), $"{view.layout} {window.rootVisualElement.Q<Label>(className: "adventure-message").text}");
            Assert.That(window.Detail.Instance, Is.EqualTo(id));
            Assert.That(window.rootVisualElement.Query<Label>().ToList().Any(l => l.text.Contains("Temporary")), Is.True);
            window.OpenDetail(_ => new CommandResult<string>(CommandStatus.Cancelled));
            Assert.That(window.Detail, Is.SameAs(row));
            window.Back();
            Assert.That(view.Selection.Single(), Is.EqualTo(GuidOf(kitchen)));
            Assert.That(view.GraphToView(Vector2.zero), Is.EqualTo(new Vector2(10, 20)));
            Assert.That(view.Scale, Is.EqualTo(.7f));
            Assert.That(field.value, Is.EqualTo("Door"));
            Assert.That(EditorJsonUtility.ToJson(workspace), Is.EqualTo(saved));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undo));

            window.Navigate(row);
            field.value = "";
            Assert.That(window.Detail, Is.Null);
            Assert.That(view.Selection, Is.Empty);
            Assert.That(window.rootVisualElement.Query<TextField>().ToList().Any(f => f.label == "Name"), Is.False,
                "Leaving a temporary card must not expose an editable hidden scene.");
        }

        [UnityTest, Explicit("Run each graphics window in a separate Editor invocation.")]
        public IEnumerator FrameManyAndRejectDuplicateOrMissing()
        {
            Show();
            yield return null;
            yield return null;
            var view = window.rootVisualElement.Q<CanvasViewport>();
            view.RestoreSelection(workspace.Nodes.Select(n => n.SceneGuid), null);
            var before = view.GraphToView(Vector2.zero);
            window.FrameSelection();
            Assert.That(view.Selection.Count, Is.EqualTo(2));
            window.Back();
            Assert.That(view.GraphToView(Vector2.zero), Is.EqualTo(before));
            var row = Scan().Rows.Single(r => r.Instance == door.InstanceId);
            var copy = UnityEngine.Object.Instantiate(door, door.transform.parent);
            SetId(copy, door.InstanceId);
            window.Navigate(row);
            Assert.That(window.Detail, Is.Null);
            UnityEngine.Object.DestroyImmediate(copy.gameObject);
            UnityEngine.Object.DestroyImmediate(door.gameObject);
            window.Navigate(row);
            Assert.That(window.Detail, Is.Null);
            Assert.That(view.GraphToView(Vector2.zero), Is.EqualTo(before));
        }
    }
}
