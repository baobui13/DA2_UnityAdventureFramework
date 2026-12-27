using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor.Tests.Canvas
{
    public sealed class CanvasAcceptanceTests
    {
        private const string Kitchen = "fixture-kitchen";
        private const string Garden = "fixture-garden";
        private const string Hall = "fixture-hall";
        private string folder;
        private CanvasWorkspace workspace;
        private AdventureCanvasWindow window;
        private CanvasDockAnchor dockAnchor;

        [SetUp]
        public void Prepare()
        {
            string name = "DA2CanvasAcceptance_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            folder = "Assets/" + name;
            workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.SetFolder("Assets");
            AssetDatabase.CreateAsset(workspace, folder + "/Workspace.asset");
            workspace.Upgrade();
        }

        [TearDown]
        public void Cleanup()
        {
            if (window)
                window.Close();
            if (dockAnchor)
                dockAnchor.Close();
            if (workspace)
            {
                Undo.ClearUndo(workspace);
                var key = $"DA2.AdventureWorkspace.{Application.dataPath}.{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(workspace))}.View";
                foreach (var suffix in new[] { ".X", ".Y", ".Zoom", ".Snap" })
                    EditorPrefs.DeleteKey(key + suffix);
            }
            AssetDatabase.DeleteAsset(folder);
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator SocketDragCommitsOnlyOnAnotherCard()
        {
            workspace.Reconcile(new FakeSceneCatalog(), "Assets");
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.position = new Rect(20, 20, 1200, 600);
            window.Bind(workspace, new FakeSceneCatalog());
            window.ShowUtility();
            yield return null;
            yield return null;
            var view = window.rootVisualElement.Q<CanvasViewport>();
            view.SetView(Vector2.zero, 1);
            yield return null;
            VisualElement Card(string guid) => view.Query<Label>("node-title").ToList()
                .Single(t => t.parent.parent.userData is SceneNode n && n.SceneGuid == guid).parent.parent;
            var socket = Card(Kitchen).Q(className: "adventure-out");
            var start = socket.worldBound.center;
            var end = Card(Garden).Q<Label>("node-title").worldBound.center;
            Send(socket, EventType.MouseDown, start);
            Send(view, EventType.MouseDrag, end);
            Assert.IsTrue(view.IsGesturing);
            view.CancelGesture();
            Assert.IsEmpty(workspace.PresentationEdges);
            Send(socket, EventType.MouseDown, start);
            Send(view, EventType.MouseDrag, end);
            Send(view, EventType.MouseUp, end);
            Assert.IsFalse(view.IsGesturing);
            var link = workspace.PresentationEdges.Single();
            Assert.AreEqual(workspace.Find(Kitchen).NodeId, link.From.NodeId);
            Assert.AreEqual(workspace.Find(Garden).NodeId, link.To.NodeId);
            Undo.PerformUndo();
            Assert.IsEmpty(workspace.PresentationEdges);
        }

        [Test]
        public void PointerCenteredZoomAndPanInvertTheViewportTransform()
        {
            var viewport = new CanvasViewport();
            var pan = new Vector2(42f, -28f);
            var cursor = new Vector2(113f, 204f);
            viewport.SetView(pan, 1f);
            var anchor = viewport.ViewToGraph(cursor);
            viewport.ZoomAt(cursor, 1.75f);
            Assert.That(Vector2.Distance(viewport.ViewToGraph(cursor), anchor), Is.LessThan(0.001f));
            Assert.That(Vector2.Distance(viewport.GraphToView(anchor), cursor), Is.LessThan(0.001f));
            viewport.SetView(pan, 100f);
            Assert.That(viewport.GraphToView(Vector2.one), Is.EqualTo(pan + Vector2.one * CanvasViewport.MaximumZoom));
        }

        [Test]
        public void PickingALongBezierFollowsTheDrawnCurveAtHighZoom()
        {
            workspace.Reconcile(new FakeSceneCatalog(), "Assets");
            var kitchen = workspace.Find(Kitchen);
            var garden = workspace.Find(Garden);
            workspace.CommitLayout(kitchen, new Rect(0, 0, 240, 112));
            workspace.CommitLayout(garden, new Rect(640, 5000, 240, 112));
            var edge = workspace.ConnectPresentation(kitchen, garden);
            var viewport = new CanvasViewport();
            viewport.SetView(new Vector2(30, -10), CanvasViewport.MaximumZoom);
            viewport.SetNodes(workspace.Nodes, null, new Dictionary<string, IReadOnlyList<ICanvasNode>>(),
                _ => { }, workspace.PresentationEdges, new Dictionary<string, string>());

            var drawn = viewport.GraphToView(viewport.EdgeVisuals.Single().Point(0.025f));
            Assert.That(viewport.PickEdge(drawn), Is.EqualTo(edge.EdgeId));
            Assert.That(viewport.PickEdge(drawn + new Vector2(-28, 0)), Is.Null);
        }

        [Test]
        public void WorkspaceReopensWithIndependentGroupSizeChildLayoutAndPresentationEdges()
        {
            var source = new FakeSceneCatalog();
            workspace.Reconcile(source, "Assets");
            var kitchen = workspace.Find(Kitchen);
            var garden = workspace.Find(Garden);
            var hall = workspace.Find(Hall);
            var childLayout = new Rect(-40, -12, 180, 78);
            workspace.CommitObjectLayout(Kitchen, "key", childLayout);
            workspace.CommitObjectLayout(Kitchen, "door", new Rect(150, 22, 180, 78));
            var child = new FixtureChild(workspace.ObjectLayouts.First(), kitchen.NodeId);
            var door = new FixtureChild(workspace.ObjectLayouts.Last(), kitchen.NodeId);
            var gardenLink = workspace.ConnectPresentation(child, garden);
            var hallLink = workspace.ConnectPresentation(door, hall);
            var internalLink = workspace.ConnectPresentation(child, door);
            Assert.That(workspace.ConnectPresentation(child, garden).EdgeId, Is.EqualTo(gardenLink.EdgeId));
            Assert.Throws<InvalidOperationException>(() => workspace.ConnectPresentation(child, child));
            Assert.That(gardenLink.From.PortKey, Is.EqualTo(CanvasPortKey.Out));
            Assert.That(gardenLink.To.PortKey, Is.EqualTo(CanvasPortKey.In));

            workspace.SetCollapsed(kitchen, false);
            var originalSize = kitchen.Layout.size;
            var groupPosition = new Vector2(480, 56);
            workspace.CommitLayouts(new[] { new CanvasLayoutChange(kitchen, new Rect(groupPosition, originalSize)) });
            workspace.CommitLayouts(new[] { new CanvasLayoutChange(kitchen,
                new Rect(groupPosition, new Vector2(640, 370)), true) });
            workspace.SetCollapsed(kitchen, true);
            workspace.SetHidden(Garden, true);

            var id = workspace.WorkspaceId;
            var kitchenId = kitchen.NodeId;
            var childId = child.NodeId;
            var path = AssetDatabase.GetAssetPath(workspace);
            Undo.ClearUndo(workspace);
            Resources.UnloadAsset(workspace);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            workspace.Reconcile(source, "Assets");

            Assert.That(workspace.WorkspaceId, Is.EqualTo(id));
            Assert.That(workspace.SchemaVersion, Is.EqualTo(CanvasWorkspace.CurrentSchemaVersion));
            Assert.That(workspace.Find(Kitchen).NodeId, Is.EqualTo(kitchenId));
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(new Rect(groupPosition, originalSize)));
            Assert.That(workspace.Find(Kitchen).ExpandedSize, Is.EqualTo(new Vector2(640, 370)));
            Assert.That(workspace.Find(Kitchen).Collapsed, Is.True);
            Assert.That(workspace.HiddenSceneGuids, Does.Contain(Garden));
            Assert.That(workspace.TryGetObjectLayout(Kitchen, "key", out var layout) && layout == childLayout, Is.True);
            Assert.That(workspace.ObjectLayouts.First().NodeId, Is.EqualTo(childId));
            Assert.That(workspace.PresentationEdges.Select(edge => edge.EdgeId), Is.EquivalentTo(
                new[] { gardenLink.EdgeId, hallLink.EdgeId, internalLink.EdgeId }));

            workspace.SetHidden(Garden, false);
            var viewport = new CanvasViewport();
            var proxies = workspace.ObjectLayouts.ToDictionary(layoutItem => layoutItem.NodeId, _ => kitchenId);
            var groups = new Dictionary<string, IReadOnlyList<ICanvasNode>>();
            viewport.SetNodes(workspace.Nodes, null, groups, _ => { }, workspace.PresentationEdges, proxies);
            Assert.That(viewport.EdgesAtProxy(kitchenId, CanvasPortKey.Out).Select(edge => edge.EdgeId),
                Is.EquivalentTo(new[] { gardenLink.EdgeId, hallLink.EdgeId }));
            Assert.That(viewport.EdgeVisuals.Select(item => item.Edge.EdgeId), Does.Not.Contain(internalLink.EdgeId));
            viewport.SetNodes(workspace.Nodes.Where(node => node.SceneGuid != Garden).ToArray(), null, groups, _ => { },
                workspace.PresentationEdges, proxies);
            var stub = viewport.EdgeVisuals.Single(item => item.Edge.EdgeId == gardenLink.EdgeId);
            Assert.That(stub.MissingTo, Is.True);
            Assert.That(stub.MissingFrom, Is.False);
            Assert.That(viewport.PickEdge(stub.Point(0.6f)), Is.EqualTo(stub.Edge.EdgeId));

            workspace.SetCollapsed(workspace.Find(Kitchen), false);
            groups[Kitchen] = workspace.ObjectLayouts.Select(item => (ICanvasNode)new FixtureChild(item, kitchenId)).ToArray();
            viewport.SetNodes(workspace.Nodes, null, groups, _ => { }, workspace.PresentationEdges,
                new Dictionary<string, string>());
            Assert.That(viewport.EdgeVisuals.Select(item => item.Edge.EdgeId), Does.Contain(internalLink.EdgeId));
        }

        [Test]
        public void LegacyUpgradeKeepsSceneAndObjectLayout()
        {
            var source = new FakeSceneCatalog();
            workspace.Reconcile(source, "Assets");
            var node = workspace.Find(Kitchen);
            var nodeId = node.NodeId;
            var rect = node.Layout;
            var child = new Rect(-25, 37, 236, 112);
            workspace.CommitObjectLayout(Kitchen, "Legacy", child);
            var serialized = new SerializedObject(workspace);
            serialized.FindProperty("schemaVersion").intValue = 1;
            serialized.FindProperty("workspaceId").stringValue = string.Empty;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(workspace.Upgrade(new[] { Kitchen }), Is.True);
            Assert.That(workspace.WorkspaceId, Is.Not.Empty);
            Assert.That(node.NodeId, Is.EqualTo(nodeId));
            Assert.That(node.Layout, Is.EqualTo(rect));
            Assert.That(node.Collapsed, Is.False);
            Assert.That(workspace.TryGetObjectLayout(Kitchen, "Legacy", out var restored) && restored == child, Is.True);
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator SceneReviewNavigatesToDoorAndCancelPreservesGame()
        {
            RequireGraphics();
            var previous = Selection.activeObject;
            var game = KitchenGardenFixture.Create(folder, sceneManagement: true);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var target = game.Scenes.Last();
            try
            {
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                for (int i = 0; i < 6; i++) yield return null;
                var root = window.rootVisualElement;
                var before = EditorJsonUtility.ToJson(game);
                window.ReviewScene(target.UnityGuid, false);
                Submit(root.Query<Button>().ToList().Single(button => button.text == "Cancel"));
                Assert.That(EditorJsonUtility.ToJson(game), Is.EqualTo(before));
                Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(folder + "/Garden.unity"), Is.Not.Null);
                window.ReviewScene(target.UnityGuid, false);
                var load = root.Query<Button>("scene-impact-row").ToList().Single(button =>
                    button.text.Contains("DoorWest") && button.text.Contains("LoadScene"));
                Submit(load);
                for (int i = 0; i < 6; i++) yield return null;
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity").isLoaded, Is.True);
                Assert.That(EditorJsonUtility.ToJson(game), Is.EqualTo(before));
            }
            finally
            {
                Selection.activeObject = previous;
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity");
                if (scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                Undo.ClearUndo(game);
            }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator ResourceDiagramsPreserveCanvasAndRevealEveryUse()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            ReferenceFieldsTests.SetChoice(dialogue, new RuleCondition(ConditionKind.HasItem, "brassKey"));
            AssetDatabase.CreateAsset(dialogue, folder + "/Choice.asset");
            using (var config = new SerializedObject(game.ContentConfig))
            {
                var dialogues = config.FindProperty("dialogues");
                dialogues.arraySize = 1;
                dialogues.GetArrayElementAtIndex(0).objectReferenceValue = dialogue;
                config.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(game.ContentConfig);
            }
            var pickup = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
            using (var data = new SerializedObject(pickup))
            {
                var actions = data.FindProperty("triggerBindings.Array.data[0].rules.Array.data[0].actions");
                actions.arraySize += 3;
                for (int n = 1; n <= 2; n++)
                    actions.GetArrayElementAtIndex(actions.arraySize - 1 - n).boxedValue =
                        new RuleAction("bell" + n, ActionKind.PlayAudio, new ActionArgs("doorLocked"));
                actions.GetArrayElementAtIndex(actions.arraySize - 1).boxedValue =
                    new RuleAction("talk", ActionKind.StartDialogue, new ActionArgs(dialogue.DialogueId));
                data.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(pickup);
            }
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            var root = window.rootVisualElement;
            for (int i = 0; i < 6; i++) yield return null;
            Submit(root.Query<Button>().ToList().Single(b => b.text == "Edges"));
            root.Q<EnumField>("edge-filter").value = AdventureCanvasWindow.EdgeFilter.Gameplay;
            Submit(root.Q<Button>("find-usages"));
            for (int i = 0; i < 30 && window.Usages.Running; i++) yield return null;
            Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
            var viewport = root.Q<CanvasViewport>();
            viewport.SetView(new Vector2(46, 38), .65f);
            viewport.SetSelection(workspace.Nodes[0].SceneGuid);
            var before = EditorJsonUtility.ToJson(workspace);
            var path = AssetDatabase.GetAssetPath(workspace);
            var saved = System.IO.File.ReadAllBytes(path);
            var rows = window.Usages.Rows.Where(r => r.Role == UsageRole.Direct).ToArray();
            foreach (var kind in new[] { ReferenceKind.Item, ReferenceKind.Flag, ReferenceKind.Dialogue,
                         ReferenceKind.AudioCue, ReferenceKind.AnimationCue })
            {
                var key = rows.First(r => r.Key.Kind == kind &&
                    (kind != ReferenceKind.AudioCue || r.Raw == "doorLocked")).Key;
                root.Q<EnumField>("usage-kind").value = kind;
                root.Q<TextField>("usage-id").value = key.Id;
                if (key.Scope != null) root.Q<TextField>("usage-owner").value = key.Scope;
                Submit(root.Q<Button>("show-relations"));
                yield return null;
                Assert.AreEqual(key, root.Q("resource-node").userData);
                if (kind == ReferenceKind.AudioCue)
                {
                    Assert.AreEqual(2, root.Query("resource-owner").ToList().Count);
                    Assert.AreEqual(3, root.Query<Button>("resource-use").ToList().Count);
                }
                CollectionAssert.AreEquivalent(rows.Where(r => r.Key.Equals(key)).Select(r => r.Location),
                    root.Query<Button>("resource-use").ToList().Select(b => ((UsageRow)b.userData).Location));
                Submit(root.Q<Button>("close-diagram"));
                Assert.IsNull(root.Q("canvas-diagram"));
                Assert.AreEqual(new Vector2(46.65f, 38.65f), viewport.GraphToView(Vector2.one));
                CollectionAssert.AreEqual(new[] { workspace.Nodes[0].SceneGuid }, viewport.Selection);
                Assert.AreEqual(before, EditorJsonUtility.ToJson(workspace));
                CollectionAssert.AreEqual(saved, System.IO.File.ReadAllBytes(path));
            }
            Submit(root.Query<Button>().ToList().Single(b => b.text == "Edges"));
            Assert.AreEqual(AdventureCanvasWindow.EdgeFilter.Gameplay, root.Q<EnumField>("edge-filter").value);
            var previous = Selection.activeObject;
            try
            {
                var item = rows.First(r => r.Key.Kind == ReferenceKind.Item && r.Location.Trigger.HasValue);
                window.ShowRelations(item.Key);
                Button ItemUse() => root.Query<Button>("resource-use").ToList()
                    .SingleOrDefault(b => ((UsageRow)b.userData).Location.Equals(item.Location));
                var stale = ItemUse();
                window.Usages.Invalidate();
                Submit(stale);
                Assert.NotNull(root.Q("canvas-diagram"), "Stale links must not navigate.");
                Submit(root.Q<Button>("retry-relations"));
                for (int i = 0; i < 90 && (window.Usages.Running || ItemUse() == null); i++)
                    yield return null;
                Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
                Assert.NotNull(ItemUse());
                Submit(ItemUse());
                Assert.IsNull(root.Q("canvas-diagram"), "A completed scan should allow navigation immediately.");
                for (int i = 0; i < 12; i++) yield return null;
                Assert.IsTrue(root.Query<TextField>().ToList().Any(f => item.Location.Equals(f.userData)));
                var pick = root.Query<Button>("pick-reference").ToList().First(b => item.Location.Equals(b.userData));
                Submit(pick);
                Assert.NotNull(pick.parent.Q<Button>("pick-option"));
                Submit(pick.parent.Q<Button>("cancel-picker"));
                Assert.IsNull(pick.parent.Q<Button>("pick-option"));
                Submit(pick.parent.Q<Button>("reference-relations"));
                Assert.AreEqual(item.Key, root.Q("resource-node").userData);
                Submit(root.Q<Button>("close-diagram"));
                var unchanged = EditorJsonUtility.ToJson(workspace);
                foreach (var field in new[] { "enabled", item.Location.Field })
                {
                    var trigger = root.Query<Button>("rule-flow").ToList().Single(b => Equals(b.userData, item.Location.Trigger));
                    Submit(trigger);
                    yield return null;
                    var layer = root.panel.visualTree.Q("canvas-diagram");
                    Assert.NotNull(layer);
                    var steps = layer.Query<Button>("flow-step").ToList();
                    var step = field == "enabled" ? steps.Single(b => b.text == "AND" &&
                        ((FieldLocator)b.userData).RuleId == item.Location.RuleId) :
                        steps.Single(b => item.Location.Equals(b.userData));
                    Submit(step);
                    for (int i = 0; i < 4; i++) yield return null;
                    Assert.IsNull(root.panel.visualTree.Q("canvas-diagram"));
                    Assert.IsTrue(root.Query<VisualElement>().ToList().Any(f => Equals(f.userData, step.userData) &&
                        f.style.borderLeftWidth.value == 3), field);
                    Assert.AreEqual(unchanged, EditorJsonUtility.ToJson(workspace));
                }
            }
            finally
            {
                Selection.activeObject = previous;
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity");
                if (scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
            }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator FindUsagesRevealsBoundChoiceAndProfileFields()
        {
            RequireGraphics();
            var previous = Selection.activeObject;
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            ReferenceFieldsTests.SetChoice(dialogue, new RuleCondition(ConditionKind.HasItem, "choice-key"));
            AssetDatabase.CreateAsset(dialogue, folder + "/Choice.asset");
            using (var data = new SerializedObject(game.ContentConfig))
            {
                var list = data.FindProperty("dialogues");
                list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = dialogue;
                data.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(game.ContentConfig);
            }
            try
            {
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                var root = window.rootVisualElement;
                for (int i = 0; i < 6; i++) yield return null;
                Submit(root.Q<Button>("find-usages"));
                for (int i = 0; i < 20 && window.Usages.Running; i++) yield return null;
                foreach (var (kind, id, field) in new[] { (ReferenceKind.Item, "choice-key", "condition.operand"),
                             (ReferenceKind.AudioCue, "gardenMusic", "profiles.music") })
                {
                    root.Q<EnumField>("usage-kind").value = kind;
                    root.Q<TextField>("usage-id").value = id;
                    var result = root.Query<Button>("usage-row").ToList().Single(b => ((UsageRow)b.userData).Location.Field == field);
                    var row = (UsageRow)result.userData;
                    Submit(result);
                    for (int i = 0; i < 6; i++) yield return null;
                    var input = root.Q<TextField>("asset-reference");
                    Assert.NotNull(input, string.Join(" | ", root.Query<Label>().ToList().Select(label => label.text)));
                    Assert.AreEqual(row.Location, input.userData);
                    Assert.AreEqual(id, input.value);
                    Assert.AreEqual(row.Location.Source, ReferenceFields.Source(Selection.activeObject));
                    Assert.IsTrue(input == root.panel.focusController.focusedElement ||
                        input.Contains(root.panel.focusController.focusedElement as VisualElement));
                    Debug.Log($"I04 {row.Location.ChoiceId} {field} → {input.bindingPath}");
                }
            }
            finally { Selection.activeObject = previous; }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator CollapsedLinksResolveAfterReorderReloadCancellationAndDeletion()
        {
            RequireGraphics();
            var previous = Selection.activeObject;
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(folder + "/Kitchen.unity",
                UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                var door = GameplayLinkTests.PrepareLinks(workspace, game, scene);
                var kitchen = workspace.Find(door.SceneGuid);
                workspace.SetCollapsed(kitchen, true);
                var set = door.Rules;
                var first = new GameplayPort(set, "click", "first", CanvasNodeKind.Scene);
                RuleAuthoring.Edit(set, "Add another Click rule", triggers =>
                {
                    var rules = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules");
                    rules.arraySize = 2;
                    var added = rules.GetArrayElementAtIndex(1);
                    added.FindPropertyRelative("ruleId").stringValue = "other";
                    added.FindPropertyRelative("conditions").arraySize = 0;
                    var actions = added.FindPropertyRelative("actions");
                    actions.arraySize = 1;
                    actions.GetArrayElementAtIndex(0).FindPropertyRelative("actionId").stringValue = "other-load";
                    rules.MoveArrayElement(1, 0);
                });
                var other = new GameplayPort(set, "other", "other-load", CanvasNodeKind.Scene);
                var key = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ObjectBinding>(true))
                    .Single(b => b.name == "BrassKey").RuleSet;
                RuleAuthoring.Edit(key, "Same rule ID on different owner", triggers =>
                    triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules").GetArrayElementAtIndex(0)
                        .FindPropertyRelative("ruleId").stringValue = "click");
                AssetDatabase.SaveAssetIfDirty(workspace);
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(set), ImportAssetOptions.ForceUpdate);
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                var root = window.rootVisualElement;
                Button Named(string label) => root.Query<Button>().ToList().First(b => b.text == label);
                for (int i = 0; i < 6; i++) yield return null;
                Submit(Named("Edges"));
                Submit(Named("Scan links"));
                for (int i = 0; i < 20 && window.Usages.Running; i++) yield return null;
                Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
                var view = root.Q<CanvasViewport>();
                Assert.That(root.Q<Button>("edge-" + first.EdgeId).text, Does.Contain("File"));
                Submit(root.Q<Button>("find-usages"));
                Submit(root.Q<Button>("usage-retry"));
                Submit(Named("Cancel scan"));
                Submit(Named("Edges"));
                Assert.That(root.Q<Button>("edge-" + first.EdgeId).text, Does.Contain("Stale"));
                Submit(Named("Scan links"));
                for (int i = 0; i < 20 && window.Usages.Running; i++) yield return null;
                Assert.That(root.Q<Button>("edge-" + first.EdgeId).text, Does.Contain("File"));
                var visual = view.EdgeVisuals.Single(v => v.Edge.EdgeId == first.EdgeId);
                Assert.AreEqual(kitchen.NodeId, visual.FromProxy);
                var position = view.LocalToWorld(view.GraphToView(visual.Point(.5f)));
                Send(view, EventType.MouseDown, position);
                var open = window.OpenLinkScene;
                var original = Selection.activeObject;
                window.OpenLinkScene = _ => new CommandResult<string>(CommandStatus.Cancelled);
                Submit(root.Q<Button>("edge-" + first.EdgeId));
                Assert.AreEqual(original, Selection.activeObject);
                Assert.IsFalse(UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity").isLoaded);
                window.OpenLinkScene = open;
                foreach (var port in new[] { other, first })
                {
                    Submit(root.Q<Button>("edge-" + port.EdgeId));
                    for (int i = 0; i < 8; i++) yield return null;
                    var focused = root.panel.focusController.focusedElement as VisualElement;
                    Assert.IsTrue(focused?.userData is FieldLocator, focused?.ToString() ?? "No focus");
                    var loc = (FieldLocator)focused.userData;
                    Assert.AreEqual(port.MemberId, loc.MemberId);
                    Assert.AreEqual(port.RuleId, loc.RuleId);
                    Assert.AreEqual(set.RuleSetId, loc.SetId);
                    window.Back();
                    Submit(Named("Edges"));
                }
                var stale = root.Q<Button>("edge-" + other.EdgeId);
                RuleAuthoring.Edit(set, "Remove member", triggers => triggers.GetArrayElementAtIndex(0)
                    .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("actions").arraySize = 0);
                Submit(stale);
                Assert.IsNull(root.Q("rule-inspector"));
                Assert.IsTrue(root.Query<Label>().ToList().Any(l => l.text?.Contains("Missing") == true));
            }
            finally
            {
                if (window) window.Close();
                scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity");
                if (scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                Selection.activeObject = previous;
            }
        }

        [UnityTest, Explicit("Requires an attached Editor window with graphics.")]
        public IEnumerator EdgeFiltersOverlapAndRevealUseLogicalMemberIds()
        {
            RequireGraphics();
            var previous = Selection.activeObject;
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(folder + "/Kitchen.unity",
                UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                var door = GameplayLinkTests.PrepareLinks(workspace, game, scene);
                var kitchen = workspace.Find(door.SceneGuid);
                workspace.SetCollapsed(kitchen, false);
                var presentation = workspace.PresentationEdges.Single();
                AssetDatabase.SaveAssetIfDirty(workspace);
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                var root = window.rootVisualElement;
                var view = root.Q<CanvasViewport>();
                Button Named(string text) => root.Query<Button>().ToList().First(b => b.text == text);
                for (int i = 0; i < 8; i++) yield return null;
                Selection.activeGameObject = door.Target;
                yield return null;
                Submit(Named("Edges"));
                var all = view.EdgeVisuals.Select(v => v.Edge).ToArray();
                Assert.AreEqual(7, all.Length);
                Assert.IsTrue(view.EdgeVisuals.Single(v => v.Edge.EdgeId.EndsWith(":broken")).MissingTo);
                var point = view.GraphToView(view.EdgeVisuals.Single(v => v.Edge.EdgeId == presentation.EdgeId).Point(.5f));
                var hits = view.PickEdges(point);
                Assert.AreEqual(3, hits.Count);
                Assert.AreEqual(presentation.EdgeId, hits.Last().EdgeId);
                bool dirty = EditorUtility.IsDirty(workspace);
                root.Q<Toggle>("edge-scope").value = true;
                int[] counts = { 7, 6, 1, 1, 3, 1 };
                foreach (AdventureCanvasWindow.EdgeFilter filter in Enum.GetValues(typeof(AdventureCanvasWindow.EdgeFilter)))
                {
                    root.Q<EnumField>("edge-filter").value = filter;
                    var ids = view.EdgeVisuals.Select(v => v.Edge.EdgeId).ToArray();
                    Assert.AreEqual(counts[(int)filter], ids.Length, filter.ToString());
                    CollectionAssert.AreEquivalent(ids, all.Where(e => root.Q<Button>("edge-" + e.EdgeId) != null).Select(e => e.EdgeId));
                    foreach (var visual in view.EdgeVisuals)
                        Assert.Contains(visual.Edge, view.PickEdges(view.GraphToView(visual.Point(.5f))));
                    Assert.IsTrue(view.PickEdges(point).All(e => ids.Contains(e.EdgeId)));
                }
                Submit(Named("Reset links"));
                Assert.AreEqual(dirty, EditorUtility.IsDirty(workspace));
                foreach (var hit in hits.Take(2))
                {
                    Send(view, EventType.MouseDown, view.LocalToWorld(point));
                    Assert.NotNull(root.Q<Button>("edge-" + presentation.EdgeId));
                    Assert.IsNull(root.Q<Button>("edge-" + all.First(e => e.EdgeId.EndsWith(":broken")).EdgeId));
                    Submit(root.Q<Button>("edge-" + hit.EdgeId));
                    for (int i = 0; i < 8; i++) yield return null;
                    var focused = root.panel.focusController.focusedElement as VisualElement;
                    Assert.IsTrue(focused?.userData is FieldLocator, focused?.ToString() ?? "No focus");
                    var loc = (FieldLocator)focused.userData;
                    Assert.AreEqual(hit.EdgeId.Split(':').Last(), loc.MemberId);
                    Assert.AreEqual("action.args.scene.value", loc.Field);
                    Debug.Log($"I04 focused {loc.Trigger}/{loc.RuleId}/{loc.MemberId}/{loc.Field}");
                    window.Back();
                    Submit(Named("Edges"));
                }
                Submit(root.Q<Button>("edge-" + presentation.EdgeId));
                Submit(Named("Remove Link"));
                Assert.IsEmpty(workspace.PresentationEdges);
                Assert.AreEqual(2, view.EdgeVisuals.Count(v => v.Edge.To.NodeId == presentation.To.NodeId));
                var key = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ObjectBinding>(true))
                    .Single(b => b.name == "BrassKey");
                Selection.activeGameObject = key.gameObject;
                yield return null;
                Submit(Named("Edges"));
                root.Q<Toggle>("edge-scope").value = true;
                Assert.AreEqual(2, view.EdgeVisuals.Count, "Both incoming object references");
                var groupTitle = view.Query<Label>("node-title").ToList().First(l =>
                    l.parent.parent.userData is SceneNode n && n.NodeId == kitchen.NodeId);
                Send(groupTitle, EventType.MouseDown, groupTitle.worldBound.center);
                Send(groupTitle, EventType.MouseUp, groupTitle.worldBound.center);
                Submit(Named("Edges"));
                Assert.AreEqual(6, view.EdgeVisuals.Count, "Kitchen includes Door and BrassKey");
                root.Q<EnumField>("edge-filter").value = AdventureCanvasWindow.EdgeFilter.Errors;
                window.Bind(workspace, SceneCatalog.Reader);
                Submit(Named("Edges"));
                Assert.AreEqual(AdventureCanvasWindow.EdgeFilter.All, root.Q<EnumField>("edge-filter").value);
                Assert.IsFalse(root.Q<Toggle>("edge-scope").value);
            }
            finally
            {
                if (window) window.Close();
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                Selection.activeObject = previous;
            }
        }

        [UnityTest, Explicit("Requires an attached Editor window with graphics.")]
        public IEnumerator MixedDragSkipsLockedNodeAndInspectorRejectsPosition()
        {
            RequireGraphics();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, new FakeSceneCatalog());
            workspace.SetLocked(new ICanvasNode[] { workspace.Find(Garden) }, true);
            window.position = new Rect(40, 40, 950, 590);
            window.Show();
            yield return null;
            yield return null;
            var view = window.rootVisualElement.Q<CanvasViewport>();
            view.SetView(Vector2.zero, 1);
            yield return null;
            Label Title(string key) => view.Query<Label>("node-title").ToList()
                .Single(label => (label.parent.parent.userData as ICanvasNode)?.ViewKey == key);
            var fixedRect = workspace.Find(Garden).Layout;
            var original = workspace.Find(Kitchen).Layout;
            Send(Title(Garden), EventType.MouseDown, Title(Garden).worldBound.center);
            Assert.IsFalse(view.IsGesturing);
            var position = window.rootVisualElement.Query<UnityEngine.UIElements.Vector2Field>().ToList()
                .Single(f => f.label == "Canvas position");
            Assert.IsFalse(position.enabledSelf);
            Send(Title(Kitchen), EventType.MouseDown, Title(Kitchen).worldBound.center, true);
            Assert.AreEqual(2, view.Selection.Count);
            var point = Title(Kitchen).worldBound.center;
            var delta = new Vector2(31, 25);
            Send(Title(Kitchen), EventType.MouseDown, point);
            Send(view, EventType.MouseDrag, point + delta);
            Send(view, EventType.MouseUp, point + delta);
            Assert.AreEqual(fixedRect, workspace.Find(Garden).Layout);
            Assert.AreEqual(original.position + delta, workspace.Find(Kitchen).Layout.position);
            Undo.PerformUndo();
            Assert.AreEqual(original, workspace.Find(Kitchen).Layout);
            Assert.IsTrue(workspace.IsLocked(workspace.Find(Garden).NodeId));
        }

        [UnityTest, Explicit("Run this graphics case in its own Editor invocation.")]
        public IEnumerator CanvasWindowRoutesGesturesAndCommitsThreeNodesAsOneUndo()
        {
            RequireGraphics();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, new FakeSceneCatalog());
            window.position = new Rect(40, 40, 950, 590);
            window.Show();
            yield return null;
            yield return null;

            var viewport = window.rootVisualElement.Q<CanvasViewport>();
            Assert.That(viewport.panel, Is.Not.Null);
            viewport.SetView(Vector2.zero, 1f);
            var cursor = viewport.worldBound.min + new Vector2(12, 18);
            var panDelta = new Vector2(24f, 20f);
            Send(viewport, EventType.MouseDown, cursor, button: 2);
            Send(viewport, EventType.MouseDrag, cursor + panDelta, button: 2);
            Send(viewport, EventType.MouseUp, cursor + panDelta, button: 2);
            Assert.That(viewport.GraphToView(Vector2.zero), Is.EqualTo(panDelta));
            window.CreateGUI();
            viewport = window.rootVisualElement.Q<CanvasViewport>();
            Assert.That(viewport.GraphToView(Vector2.zero), Is.EqualTo(panDelta));
            viewport.SetView(Vector2.zero, 1f);
            yield return null;
            var parent = viewport.parent;
            var original = workspace.Nodes.ToDictionary(node => node.ViewKey, node => node.Layout);
            var keys = new[] { Kitchen, Garden, Hall };

            void Down(string key, bool shift)
            {
                var title = viewport.Query<VisualElement>(name: "node-title").ToList().Single(element =>
                    (element.parent.parent.userData as ICanvasNode)?.ViewKey == key);
                var position = title.worldBound.center;
                Send(title, EventType.MouseDown, position, shift);
            }

            Down(Kitchen, false);
            Send(viewport, EventType.MouseUp, viewport.worldBound.center);
            Down(Garden, true);
            Down(Hall, true);
            Assert.That(viewport.Selection, Is.EquivalentTo(keys));

            Down(Kitchen, false);
            Assert.That(viewport.IsGesturing, Is.True);
            var title = viewport.Query<VisualElement>(name: "node-title").ToList().Single(element =>
                (element.parent.parent.userData as ICanvasNode)?.ViewKey == Kitchen);
            var titlePoint = title.worldBound.center;
            Vector2 delta = new(35f, 26f);
            Send(viewport, EventType.MouseDrag, titlePoint + delta);
            Assert.That(title.parent.parent.style.translate.value.x.value, Is.EqualTo(delta.x).Within(0.01f));
            Assert.That(workspace.Nodes.All(node => node.Layout == original[node.ViewKey]), Is.True);
            Send(viewport, EventType.MouseUp, titlePoint + delta);
            Assert.That(viewport.IsGesturing, Is.False);
            Assert.That(workspace.Nodes.All(node => node.Layout.position == original[node.ViewKey].position + delta), Is.True);
            Undo.PerformUndo();
            Assert.That(workspace.Nodes.All(node => node.Layout == original[node.ViewKey]), Is.True);

            Down(Kitchen, false);
            Send(viewport, EventType.MouseDrag, titlePoint + delta);
            using (var escape = KeyDownEvent.GetPooled('\0', KeyCode.Escape, EventModifiers.None))
            {
                escape.target = viewport;
                viewport.SendEvent(escape);
            }
            Assert.That(viewport.IsGesturing, Is.False);
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(original[Kitchen]));
            var restored = viewport.Query<VisualElement>(name: "node-title").ToList().Single(element =>
                (element.parent.parent.userData as ICanvasNode)?.ViewKey == Kitchen);
            Assert.That(restored.parent.parent.style.translate.keyword, Is.EqualTo(StyleKeyword.None));

            Down(Kitchen, false);
            Send(viewport, EventType.MouseDrag, titlePoint + delta);
            viewport.ReleasePointer(PointerId.mousePointerId);
            Send(viewport, EventType.MouseMove, titlePoint + delta);
            Assert.That(viewport.IsGesturing, Is.False, "Unexpected release must cancel the preview.");
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(original[Kitchen]));

            Down(Kitchen, false);
            Send(viewport, EventType.MouseDrag, titlePoint + delta);
            viewport.RemoveFromHierarchy();
            Assert.That(viewport.IsGesturing, Is.False);
            parent.Insert(0, viewport);
            yield return null;
            Assert.That(viewport.panel, Is.Not.Null);
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(original[Kitchen]));
        }

        [UnityTest, Explicit("Run this graphics case in its own Editor invocation.")]
        public IEnumerator GroupMoveAndChildResizeKeepPreviewEdgesInSyncWithPicking()
        {
            RequireGraphics();
            workspace.Reconcile(new FakeSceneCatalog(), "Assets");
            var kitchen = workspace.Find(Kitchen);
            var garden = workspace.Find(Garden);
            var hall = workspace.Find(Hall);
            var original = new Rect(32, 32, 240, 112);
            workspace.CommitLayout(kitchen, original);
            workspace.CommitLayout(garden, new Rect(600, 96, 240, 112));
            workspace.CommitLayout(hall, new Rect(400, 440, 240, 112));
            workspace.SetCollapsed(kitchen, false);
            workspace.CommitObjectLayout(Kitchen, "key", new Rect(0, 0, 160, 80));
            workspace.CommitObjectLayout(Kitchen, "door", new Rect(220, 128, 160, 80));
            var key = new FixtureChild(workspace.ObjectLayouts.First(), kitchen.NodeId);
            var door = new FixtureChild(workspace.ObjectLayouts.Last(), kitchen.NodeId);
            var inside = workspace.ConnectPresentation(key, door);
            var outside = workspace.ConnectPresentation(door, garden);
            var stationary = workspace.ConnectPresentation(hall, garden);
            var groups = new Dictionary<string, IReadOnlyList<ICanvasNode>> { [Kitchen] = new[] { key, door } };

            dockAnchor = ScriptableObject.CreateInstance<CanvasDockAnchor>();
            dockAnchor.position = new Rect(40, 40, 920, 630);
            dockAnchor.rootVisualElement.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.da2.adventure-framework/Editor/Canvas/AdventureCanvas.uss"));
            var viewport = new CanvasViewport { Snap = true };
            dockAnchor.rootVisualElement.Add(viewport);
            var proxies = new Dictionary<string, string>();
            void Project() => viewport.SetNodes(workspace.Nodes, null, groups, _ => { }, workspace.PresentationEdges, proxies);
            Project();
            viewport.SetView(Vector2.zero, 1f);
            dockAnchor.Show();
            yield return null;
            yield return null;

            CanvasEdgeVisual Visual(CanvasEdge edge) => viewport.EdgeVisuals.Single(item => item.Edge == edge);
            VisualElement Card(ICanvasNode node) => viewport.Query<VisualElement>(name: "node-title").ToList()
                .Single(title => title.parent.parent.userData == node).parent.parent;

            viewport.LayoutCommitted += changes => workspace.CommitLayouts(changes);
            var internalBefore = Visual(inside);
            var externalBefore = Visual(outside);
            var stationaryBefore = Visual(stationary);
            var title = Card(kitchen).Q<Label>("node-title");
            var start = title.worldBound.center;
            Send(title, EventType.MouseDown, start);
            Send(viewport, EventType.MouseDrag, start + new Vector2(3, 3));
            Assert.That(Visual(inside).From, Is.EqualTo(internalBefore.From));
            Assert.That(Visual(outside).To, Is.EqualTo(externalBefore.To));

            var delta = new Vector2(32, 48);
            Send(viewport, EventType.MouseDrag, start + delta);
            Assert.That(Visual(inside).From, Is.EqualTo(internalBefore.From + delta));
            Assert.That(Visual(inside).To, Is.EqualTo(internalBefore.To + delta));
            Assert.That(Visual(outside).From, Is.EqualTo(externalBefore.From + delta));
            Assert.That(Visual(outside).To, Is.EqualTo(externalBefore.To));
            Assert.That(Visual(stationary).From, Is.EqualTo(stationaryBefore.From));
            // Replacing a filter mid-gesture must invalidate cached indices, even on cancel.
            viewport.SetEdges(new[] { stationary, outside });
            Send(viewport, EventType.MouseDrag, start + 2 * delta);
            Assert.That(Visual(outside).From, Is.EqualTo(externalBefore.From + 2 * delta));
            Assert.That(Visual(stationary).From, Is.EqualTo(stationaryBefore.From));
            viewport.SetEdges(workspace.PresentationEdges);
            Send(viewport, EventType.MouseDrag, start + delta);
            Assert.That(Visual(inside).To, Is.EqualTo(internalBefore.To + delta));
            Assert.That(viewport.PickEdge(viewport.GraphToView(Visual(inside).Point(0.5f))), Is.EqualTo(inside.EdgeId));
            Assert.That(viewport.PickEdge(viewport.GraphToView(Visual(outside).Point(0.5f))), Is.EqualTo(outside.EdgeId));
            Assert.That(kitchen.Layout, Is.EqualTo(original));
            Send(viewport, EventType.MouseUp, start + delta);
            Assert.That(workspace.Find(Kitchen).Layout.position, Is.EqualTo(original.position + delta));

            // A new gesture can begin while the view still holds the previous projection.
            var grip = Card(door).Q("node-resize");
            start = grip.worldBound.center;
            var afterMove = Visual(outside);
            Send(grip, EventType.MouseDown, start);
            Send(viewport, EventType.MouseDrag, start + new Vector2(32, 16));
            Assert.That(Visual(outside).From, Is.EqualTo(afterMove.From + new Vector2(32, 0)));
            Assert.That(Visual(inside).To, Is.EqualTo(internalBefore.To + delta));
            viewport.CancelGesture();
            Assert.That(Visual(outside).From, Is.EqualTo(afterMove.From));
            Assert.That(workspace.ObjectLayouts.Last().Layout.size, Is.EqualTo(new Vector2(160, 80)));
            Undo.PerformUndo();
            Project();
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(original));
            Assert.That(Visual(outside).From, Is.EqualTo(externalBefore.From));
            Undo.PerformRedo();
            Project();
            Assert.That(workspace.Find(Kitchen).Layout.position, Is.EqualTo(original.position + delta));
            Assert.That(Visual(outside).From, Is.EqualTo(externalBefore.From + delta));
        }

        [UnityTest, Explicit("Run this graphics case in its own Editor invocation.")]
        public IEnumerator SelectingCollapsedProxyListsAndSelectsIndividualEdges()
        {
            RequireGraphics();
            var catalog = new FakeSceneCatalog();
            workspace.Reconcile(catalog, "Assets");
            var kitchen = workspace.Find(Kitchen);
            workspace.CommitObjectLayout(Kitchen, "Door", new Rect(40, 40, 180, 80));
            workspace.CommitObjectLayout(Kitchen, "Key", new Rect(50, 140, 180, 80));
            var endpoints = workspace.ObjectLayouts.Select(layout => new FixtureChild(layout, kitchen.NodeId)).ToArray();
            var first = workspace.ConnectPresentation(endpoints[0], workspace.Find(Garden));
            var second = workspace.ConnectPresentation(endpoints[1], workspace.Find(Hall));
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, catalog);
            window.Show();
            yield return null;
            yield return null;

            var root = window.rootVisualElement;
            var proxy = root.Q<Button>($"proxy-{kitchen.NodeId}-Out");
            Assert.That(proxy, Is.Not.Null);
            Assert.That(proxy.text, Is.EqualTo("Out 2"));
            Submit(proxy);
            var firstChoice = root.Q<Button>("edge-" + first.EdgeId);
            Assert.That(firstChoice, Is.Not.Null);
            Submit(firstChoice);
            Assert.That(root.Q<Button>("edge-" + first.EdgeId).ClassListContains("adventure-edge-selected"), Is.True);
            Submit(root.Q<Button>("edge-" + second.EdgeId));
            Assert.That(root.Q<Button>("edge-" + second.EdgeId).ClassListContains("adventure-edge-selected"), Is.True);
            Assert.That(root.Q<Button>("edge-" + first.EdgeId).ClassListContains("adventure-edge-selected"), Is.False);
        }

        [UnityTest, Explicit("Run native dock/undock in a separate Editor invocation.")]
        public IEnumerator DockedWindowUndocksWithoutCommittingItsActiveDrag()
        {
            RequireGraphics();
            dockAnchor = EditorWindow.CreateWindow<CanvasDockAnchor>();
            yield return null;
            var parent = typeof(EditorWindow).GetField("m_Parent", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(parent, Is.Not.Null);
            var dock = parent.GetValue(dockAnchor);
            Assert.That(dock, Is.Not.Null);
            var addTab = dock.GetType().GetMethod("AddTab", new[] { typeof(EditorWindow), typeof(bool) });
            Assert.That(addTab, Is.Not.Null);
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.titleContent = new GUIContent("Canvas Dock Fixture");
            addTab.Invoke(dock, new object[] { window, true });
            window.CreateGUI();
            Assert.That(window.rootVisualElement.Query<Button>().ToList().Any(button => button.text == "Game Setup"), Is.True);
            window.Bind(workspace, new FakeSceneCatalog());
            yield return null;
            yield return null;
            Assert.That(parent.GetValue(window), Is.SameAs(dock));
            Assert.That(window.docked, Is.True);
            var viewport = window.rootVisualElement.Q<CanvasViewport>();
            var node = workspace.Find(Kitchen);
            var original = node.Layout;
            var title = viewport.Query<VisualElement>(name: "node-title").ToList().Single(element =>
                (element.parent.parent.userData as ICanvasNode)?.ViewKey == Kitchen);
            Send(title, EventType.MouseDown, title.worldBound.center);
            Send(viewport, EventType.MouseDrag, title.worldBound.center + new Vector2(25f, 20f));
            Assert.That(viewport.IsGesturing, Is.True);

            // Drive the same DockArea removal Unity uses for dragging a tab out, without OS mouse automation.
            var removeTab = dock.GetType().GetMethod("RemoveTab", new[] { typeof(EditorWindow) });
            Assert.That(removeTab, Is.Not.Null);
            removeTab.Invoke(dock, new object[] { window });
            window.Show();
            yield return null;
            yield return null;

            Assert.That(window.docked, Is.False);
            Assert.That(window.rootVisualElement.Q<CanvasViewport>().panel, Is.Not.Null);
            Assert.That(viewport.IsGesturing, Is.False);
            Assert.That(workspace.Find(Kitchen).Layout, Is.EqualTo(original));
            window.Close();
            yield return null;
            dockAnchor.Close();
            yield return null;
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator FindUsagesOpensLastRowWithoutRescanning()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
            RuleAuthoring.Edit(set, "Add usages", triggers =>
            {
                var actions = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules")
                    .GetArrayElementAtIndex(0).FindPropertyRelative("actions");
                actions.arraySize = 26;
                for (int i = 0; i < actions.arraySize; i++)
                {
                    var action = actions.GetArrayElementAtIndex(i);
                    action.FindPropertyRelative("kind").intValue = (int)ActionKind.GiveItem;
                    action.FindPropertyRelative("actionId").stringValue = "give-" + i;
                    action.FindPropertyRelative("args").FindPropertyRelative("operand").stringValue = "missing-id";
                }
            });
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            var root = window.rootVisualElement;
            try
            {
                for (int i = 0; i < 6; i++) yield return null;
                Submit(root.Q<Button>("find-usages"));
                for (int i = 0; i < 12 && window.Usages.Running; i++) yield return null;
                Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
                int count = window.Usages.Inspections;
                root.Q<EnumField>("usage-kind").value = ReferenceKind.Item;
                var field = root.Q<TextField>("usage-id");
                Assert.IsTrue(root.Query<Label>().ToList().Any(l => l.text?.Contains("Enter an ID") == true));
                field.value = "unused";
                Assert.IsTrue(root.Query<Label>().ToList().Any(l => l.text == "No results"));
                field.value = "";
                foreach (char c in "missing-id") field.value += c;
                var view = root.Q<CanvasViewport>();
                var point = view.worldBound.center;
                Send(view, EventType.MouseDown, point, button: 2);
                Send(view, EventType.MouseDrag, point + Vector2.right * 30, button: 2);
                Send(view, EventType.MouseUp, point + Vector2.right * 30, button: 2);
                view.ZoomAt(view.WorldToLocal(point), 1.1f);
                yield return null;
                var rows = root.Query<Button>("usage-row").ToList();
                Assert.AreEqual(25, rows.Count);
                Submit(root.Q<Button>("usage-next"));
                rows = root.Query<Button>("usage-row").ToList();
                Assert.AreEqual(1, rows.Count);
                Assert.AreEqual(count, window.Usages.Inspections);
                Submit(rows.Last());
                yield return null;
                Assert.IsTrue(root.Query<Foldout>().ToList().Any(f => f.userData is ValueTuple<string, string> member &&
                    member.Item2 == "give-25" && f.value));
                var find = root.Query<Button>().ToList().First(b => b.text == "Find Usages · Item");
                // A bound edit and a click can happen before the next Canvas refresh.
                using (var data = new SerializedObject(set))
                {
                    var actions = data.FindProperty("triggerBindings").GetArrayElementAtIndex(0)
                        .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("actions");
                    actions.GetArrayElementAtIndex(0).FindPropertyRelative("args.operand").stringValue = "changed-id";
                    actions.MoveArrayElement(0, 1);
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                Submit(find);
                Assert.AreEqual("changed-id", root.Q<TextField>("usage-id").value);
                window.Back();
                Assert.AreEqual("missing-id", root.Q<TextField>("usage-id")?.value);
                var last = root.Query<Button>("usage-row").ToList().Single();
                Assert.AreEqual("give-25", ((UsageRow)last.userData).Location.MemberId);
                Assert.AreEqual(count, window.Usages.Inspections);

                root.Q<EnumField>("usage-kind").value = ReferenceKind.Scene;
                root.Q<TextField>("usage-id").value = game.Scenes[0].SceneId.ToString();
                var entry = root.Query<Button>("usage-row").ToList().Single(b =>
                    ((UsageRow)b.userData).Location.Field == "sceneId.value");
                Submit(entry);
                yield return null;
                Assert.IsTrue(window.Detail?.IsScene);
                Assert.IsTrue(root.Query<Button>().ToList().Any(b => b.text == "Open for Editing"));
                window.Back();
                Assert.AreEqual(game.Scenes[0].SceneId.ToString(), root.Q<TextField>("usage-id")?.value);
            }
            finally
            {
                window.Close();
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(folder + "/Kitchen.unity");
                if (scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
            }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator LinkDecisionsFromInspectorAndEdges()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(folder + "/Garden.unity",
                UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                workspace.SetCollapsed(workspace.Find(game.Scenes[1].UnityGuid), false);
                var gate = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ObjectBinding>(true))
                    .Single(b => b.name == "ReturnGate");
                var set = gate.RuleSet;
                var rule = set.TriggerBindings[0].Rules[0];
                var port = new GameplayPort(set, rule.RuleId, rule.Actions[0].ActionId, CanvasNodeKind.Scene);
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                var root = window.rootVisualElement;
                Button Named(string label) => root.Query<Button>().ToList().First(b => b.text == label);
                for (int i = 0; i < 6; i++) yield return null;
                Selection.activeGameObject = gate.gameObject;
                yield return null;
                Submit(root.Q<Button>("find-object-usages"));
                Assert.AreEqual(gate.TargetId, root.Q<TextField>("usage-id").value);
                Submit(Named("Cancel scan"));
                Assert.IsFalse(window.Usages.Complete);
                Submit(Named("Back to Inspector"));
                Submit(Named("Clear Link"));
                Assert.NotNull(root.Q<Button>("link-cancel"));
                Assert.IsTrue(root.Query<Label>().ToList().Any(l => l.text?.Contains("empty rule") == true));
                Submit(root.Q<Button>("link-cancel"));
                Assert.AreEqual(1, set.TriggerBindings[0].Rules[0].Actions.Count);
                Submit(Named("Edges"));
                Submit(root.Q<Button>("edge-" + port.EdgeId));
                Submit(Named("Remove Link"));
                Submit(root.Q<Button>("link-delete"));
                Assert.IsEmpty(set.TriggerBindings[0].Rules[0].Actions);
                Assert.IsTrue(RuleAuthoring.Warnings(set).Any(w => w.Contains(rule.RuleId)));
                Undo.PerformUndo();
                Assert.AreEqual(port.MemberId, set.TriggerBindings[0].Rules[0].Actions.Single().ActionId);
                AssetDatabase.SaveAssetIfDirty(set);
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(set), ImportAssetOptions.ForceUpdate);
                Assert.AreEqual(port.Original, set.TriggerBindings[0].Rules[0].Actions.Single().Args.Scene.ToString());
            }
            finally
            {
                window.Close();
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
            }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator RenameFromTwoWindowsLeavesSourcesUnsaved()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var other = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            try
            {
                foreach (var canvas in new[] { other, window })
                {
                    canvas.Bind(workspace, SceneCatalog.Reader);
                    canvas.ShowUtility();
                }
                for (int i = 0; i < 8; i++) yield return null;
                var root = window.rootVisualElement;
                var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
                var state = game.ContentConfig.StateDefinitions;
                var original = System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(set));
                var originalState = System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(state));
                void AssertUnsaved()
                {
                    CollectionAssert.AreEqual(original, System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(set)));
                    CollectionAssert.AreEqual(originalState, System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(state)));
                }
                using (var data = new SerializedObject(set))
                {
                    data.FindProperty("triggerBindings").GetArrayElementAtIndex(0)
                        .FindPropertyRelative("fallback").stringValue = "unsaved";
                    data.ApplyModifiedProperties();
                }
                Undo.IncrementCurrentGroup();
                for (int i = 0; i < 4; i++) yield return null;
                Submit(root.Q<Button>("find-usages"));
                for (int i = 0; i < 20 && window.Usages.Running; i++) yield return null;
                Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
                root.Q<EnumField>("usage-kind").value = ReferenceKind.Item;
                root.Q<TextField>("usage-id").value = "brassKey";
                root.Q<Foldout>("usage-tools").value = true;
                root.Q<TextField>("usage-new").value = "item005";
                root.Q<Toggle>("unpublished").value = true;
                Submit(root.Q<Button>("usage-rename"));
                AssertUnsaved();
                Submit(root.Q<Button>("usage-apply"));
                for (int i = 0; i < 4; i++) yield return null;
                string Item() => set.TriggerBindings[0].Rules[0].Actions[0].Args.Operand;
                Assert.AreEqual("item005", Item());
                AssertUnsaved();
                Undo.PerformUndo();
                for (int i = 0; i < 4; i++) yield return null;
                Assert.AreEqual("brassKey", Item());
                AssertUnsaved();
                Undo.PerformRedo();
                for (int i = 0; i < 4; i++) yield return null;
                Assert.AreEqual("item005", Item());
                other.Close();
                AssertUnsaved();
                Assert.AreEqual("unsaved", set.TriggerBindings[0].Fallback);
                Undo.PerformUndo();
                Undo.PerformUndo();
                Assert.AreNotEqual("unsaved", set.TriggerBindings[0].Fallback);
            }
            finally
            {
                if (other) other.Close();
            }
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator UsagesWithoutAGameExplainsHowToStart()
        {
            RequireGraphics();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            yield return null;
            Submit(window.rootVisualElement.Q<Button>("find-usages"));
            Assert.IsTrue(window.rootVisualElement.Query<Label>().ToList().Any(l =>
                l.text?.Contains("Choose a game") == true));
            Assert.IsFalse(window.Usages.Complete);
            Assert.AreEqual(0, window.Usages.Inspections);
        }

        [UnityTest, Explicit("Reload the graphics Editor domain in isolation")]
        public IEnumerator ReloadDropsUsageSnapshot()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            workspace.Save();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            for (int i = 0; i < 6; i++) yield return null;
            Submit(window.rootVisualElement.Q<Button>("find-usages"));
            for (int i = 0; i < 20 && window.Usages.Running; i++) yield return null;
            Assert.IsTrue(window.Usages.Complete, window.Usages.Status);
            const string key = "DA2.Tests.UsageReload";
            SessionState.SetString(key, folder);
            window.name = folder;
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            // The runner reconstructs the fixture after domain reload. Resolve only our temporary assets.
            string originalFolder = SessionState.GetString(key, "");
            if (folder != originalFolder && workspace && AssetDatabase.GetAssetPath(workspace) == folder + "/Workspace.asset")
                AssetDatabase.DeleteAsset(folder);
            folder = originalFolder;
            SessionState.EraseString(key);
            Assert.That(folder, Does.StartWith("Assets/DA2CanvasAcceptance_"));
            workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(folder + "/Workspace.asset");
            window = Resources.FindObjectsOfTypeAll<AdventureCanvasWindow>().Single(w => w.name == folder);
            Assert.IsTrue(window);
            Assert.IsFalse(window.Usages.Complete);
            Assert.IsEmpty(window.Usages.Rows);
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator RepairBrokenTargetAndConfirmLastCondition()
        {
            RequireGraphics();
            var game = KitchenGardenFixture.Create(folder, false);
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(folder + "/Garden.unity",
                UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                workspace.SetCollapsed(workspace.Find(game.Scenes[1].UnityGuid), false);
                var gate = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ObjectBinding>(true))
                    .Single(b => b.name == "ReturnGate");
                var set = gate.RuleSet;
                var condition = new RuleCondition(ConditionKind.ObjectStateEquals, "broken",
                    objectState: new ObjectStateKey("Available"));
                RuleAuthoring.Edit(set, "Add condition", triggers =>
                {
                    var rules = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules");
                    RuleAuthoring.Append(rules.GetArrayElementAtIndex(0).FindPropertyRelative("conditions")).boxedValue = condition;
                });
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                var root = window.rootVisualElement;
                Button Named(string label) => root.Query<Button>().ToList().Single(b => b.text == label);
                for (int i = 0; i < 6; i++) yield return null;
                Selection.activeGameObject = gate.gameObject;
                yield return null;
                void Clear() => Submit(root.Q("rule-port-" + condition.ConditionId).Query<Button>().ToList()
                    .Single(b => b.text == "Clear Link"));
                Clear();
                Assert.IsTrue(root.Query<Label>().ToList().Any(l => l.text?.Contains("unconditional") == true));
                root.Q<TextField>("link-target").value = gate.TargetId;
                Submit(Named("Replace target"));
                Assert.AreEqual(gate.TargetId, set.TriggerBindings[0].Rules[0].Conditions.Single().Operand);
                Clear();
                Submit(root.Q<Button>("link-delete"));
                Assert.IsEmpty(set.TriggerBindings[0].Rules[0].Conditions);
                Assert.AreEqual(1, set.TriggerBindings[0].Rules[0].Actions.Count);
                Undo.PerformUndo();
                Assert.AreEqual(condition.ConditionId, set.TriggerBindings[0].Rules[0].Conditions.Single().ConditionId);
            }
            finally
            {
                window.Close();
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void RequireGraphics()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Run without -nographics to exercise an attached EditorWindow and pointer capture.");
        }

        private static void Submit(Button button)
        {
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }

        private static void Send(VisualElement target, EventType type, Vector2 position, bool shift = false, int button = 0)
        {
            var mouse = new Event { type = type, mousePosition = position, button = button,
                modifiers = shift ? EventModifiers.Shift : EventModifiers.None };
            using EventBase evt = type switch
            {
                EventType.MouseDown => PointerDownEvent.GetPooled(mouse),
                EventType.MouseUp => PointerUpEvent.GetPooled(mouse),
                _ => PointerMoveEvent.GetPooled(mouse)
            };
            evt.target = target;
            target.SendEvent(evt);
        }

        private sealed class FixtureChild : ICanvasNode
        {
            private readonly ObjectNodeLayout saved;
            public FixtureChild(ObjectNodeLayout saved, string parent) { this.saved = saved; ParentNodeId = parent; }
            public string ViewKey => saved.NodeId;
            public string NodeId => saved.NodeId;
            public string SubjectKey => saved.SubjectKey;
            public string ParentNodeId { get; }
            public CanvasNodeKind Kind => CanvasNodeKind.Object;
            public string Title => saved.SubjectKey;
            public string Subtitle => "Fixture Object";
            public string Tooltip => Title;
            public bool HasWarning => false;
            public bool CanEditLayout => true;
            public Rect Layout => saved.Layout;
        }

        private sealed class FakeSceneCatalog : ISceneCatalog
        {
            private readonly SceneInfo[] scenes =
            {
                new(Kitchen, "Assets/Kitchen.unity", SceneStatus.Available, SceneOpenStatus.Unloaded),
                new(Garden, "Assets/Garden.unity", SceneStatus.Available, SceneOpenStatus.Unloaded),
                new(Hall, "Assets/Hall.unity", SceneStatus.Available, SceneOpenStatus.Unloaded)
            };

            public SceneInfo Resolve(string unityGuid, string scope) => scenes.Single(scene => scene.UnityGuid == unityGuid);
            public SceneCatalogSnapshot Read(string scope, IEnumerable<string> includeGuids) => new(1, scenes);
        }
    }
    internal sealed class CanvasDockAnchor : EditorWindow
    {
    }
}

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class CanvasSummaryTests : CanvasFixture
    {
        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator IndicatorRefreshOpensAudioActionOnce()
        {
            workspace.SetCollapsed(workspace.Find(GuidOf(garden)), false);
            var set = Rules(door, "Audio");
            RuleAuthoring.Edit(set, "Add second rule", triggers =>
                RuleAuthoring.AddRule(triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules")));
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            try
            {
                yield return null;
                yield return null;
                var view = window.rootVisualElement.Q<CanvasViewport>();
                int calls = 0;
                view.IndicatorClicked += (_, _) => calls++;
                window.ValidatePreview();
                var button = view.Query<Button>("indicator-PlayAudio").ToList().Single(b => b.text == "PlayAudio 1");
                using var evt = NavigationSubmitEvent.GetPooled();
                evt.target = button;
                button.SendEvent(evt);
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(window.rootVisualElement.Query<Foldout>().ToList()
                    .Any(f => Equals(f.userData, ("shared", "audio")) && f.value));
                Assert.That(view.IsGesturing, Is.False);
                var click = button.parent.Q<Button>("indicator-Click");
                using var choose = NavigationSubmitEvent.GetPooled();
                choose.target = click;
                click.SendEvent(choose);
                Assert.That(window.rootVisualElement.Query<Button>("indicator-target").ToList().Count, Is.EqualTo(2));
            }
            finally { window.Close(); }
        }

        [Test]
        public void EntryCountsAndReportRowsSurviveRefreshUndoAndReopen()
        {
            string path = garden.path, guid = GuidOf(garden);
            var registration = game.Scenes.Single(s => s.UnityGuid == guid);
            game.RemoveScene(registration);
            game.AssignInitialEntry(registration);
            var rows = CanvasSearch.Read(workspace, garden, guid);
            var parent = rows[0];
            var child = rows.Single(r => r.Instance == door.InstanceId);
            Assert.That(parent.Entry && parent.Live && parent.Registered, Is.True);
            var report = new ValidationReport(game.GameId);
            report.Error("SCENE", "Scene", parent.SceneId, path, "Parent");
            report.Error("OBJECT", "Object", child.Instance, path, "Child");
            report.Add(new AdventureDiagnostic("WARN", AdventureSeverity.Warning, "Warning",
                game.GameId, "Object", child.Instance, path));
            for (int i = 0; i < 2; i++)
            {
                CanvasSearch.Summarize(rows, report, false);
                Assert.That(parent.DirectErrors.Count, Is.EqualTo(1));
                Assert.That(child.ErrorIds.Count, Is.EqualTo(1));
                Assert.That(parent.ErrorIds.Count, Is.EqualTo(2));
            }
            int count = parent.Count;
            Undo.IncrementCurrentGroup();
            var extra = AddChild(door.transform.parent, "Extra");
            Undo.RegisterCreatedObjectUndo(extra, "Add extra");
            Assert.That(CanvasSearch.Read(workspace, garden, guid).Count, Is.EqualTo(count + 2));
            Undo.PerformUndo();
            Assert.That(CanvasSearch.Read(workspace, garden, guid).Count, Is.EqualTo(count + 1));
            UnityEditor.SceneManagement.EditorSceneManager.CloseScene(garden, true);
            var closed = Scan().Rows.Where(r => r.Guid == guid).ToList();
            CanvasSearch.Summarize(closed, report, false);
            Assert.That(closed[0].Live, Is.False);
            Assert.That(closed[0].Count, Is.EqualTo(count));
            Assert.That(closed[0].ErrorIds.Count, Is.EqualTo(2));
            garden = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path,
                UnityEditor.SceneManagement.OpenSceneMode.Additive);
            Assert.That(CanvasSearch.Read(workspace, garden, guid)[0].Live);
        }

        [Test]
        public void EmptyUseItemBindingIsDistinctFromHavingRules()
        {
            var set = Rules(door, "UseItem");
            var serialized = new SerializedObject(set);
            var binding = serialized.FindProperty("triggerBindings").GetArrayElementAtIndex(0);
            binding.FindPropertyRelative("trigger").intValue = (int)InteractionTrigger.UseItem;
            binding.FindPropertyRelative("rules").ClearArray();
            serialized.ApplyModifiedProperties();
            var rows = CanvasSearch.Read(workspace, garden, GuidOf(garden));
            var row = rows.Single(r => r.Instance == door.InstanceId);
            Assert.That(row.Triggers, Is.EquivalentTo(new[] { "UseItem" }));
            Assert.That(row.Rules, Is.Empty);
            Assert.That(row.Audio, Is.Empty);
            Assert.That(row.State, Is.EqualTo(door.AuthoredDefaults.State.ToString()));
            rows.Add(new CanvasResult { Guid = row.Guid, Managed = true, Instance = row.Instance.ToUpperInvariant() });
            CanvasSearch.Summarize(rows, null, false);
            Assert.That(row.ValidRegistration, Is.False);
        }

        [Test]
        public void LiveSummaryUsesOwnAnimatorBindingsAndAudioBeforeSearch()
        {
            var guid = GuidOf(garden);
            CanvasResult Read() => CanvasSearch.Read(workspace, garden, guid).Single(r => r.Instance == door.InstanceId);
            AddChild(door.transform, "Child").AddComponent<Animator>();
            door.gameObject.AddComponent<AudioSource>();
            var before = Read();
            Assert.That(before.Animator, Is.False);
            Assert.That(before.Audio, Is.Empty);
            Assert.That(before.Triggers, Is.Empty);
            door.gameObject.AddComponent<Animator>();
            Rules(door, "Summary");
            var rows = CanvasSearch.Read(workspace, garden, guid);
            CanvasSearch.Summarize(rows, null, false);
            var row = rows.Single(r => r.Instance == door.InstanceId);
            Assert.That(row.Animator, Is.True);
            Assert.That(row.Triggers, Does.Contain("Click"));
            Assert.That(row.Audio.Single().Cue, Is.EqualTo("chime-id"));
            Assert.That(rows[0].Count, Is.EqualTo(rows.Count - 1));
            Assert.That(rows[0].Dirty, Is.True);
            Assert.That(row.Errors, Is.EqualTo("Not validated"));
            Assert.That(row.ValidRegistration, Is.True);
            var report = GameValidator.Validate(game);
            CanvasSearch.Summarize(rows, report, false);
            Assert.That(rows[0].ErrorIds.IsSupersetOf(row.ErrorIds));
            CanvasSearch.Summarize(rows, report, true);
            Assert.That(row.Errors, Is.EqualTo("Out of date"));
        }

        [Test]
        public void NodeStateChangeValidatesAndUndoesWithoutChangingOwner()
        {
            string original = door.AuthoredDefaults.State.ToString();
            string id = door.InstanceId;
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.SetDefaultState(door, game, "  "));
            Undo.IncrementCurrentGroup();
            ObjectAuthoring.SetDefaultState(door, game, "  locked  ");
            Undo.FlushUndoRecordObjects();
            Assert.AreEqual("locked", door.AuthoredDefaults.State.ToString());
            Undo.PerformUndo();
            Assert.AreEqual(original, door.AuthoredDefaults.State.ToString());
            Assert.AreEqual(id, door.InstanceId);
            Assert.AreEqual(garden, door.gameObject.scene);
        }

        [UnityTest, Explicit("Attached graphics Editor")]
        public IEnumerator NodeEditorExposesOwnerAndPreservesLayout()
        {
            var scene = workspace.Find(GuidOf(garden));
            workspace.SetCollapsed(scene, false);
            var before = scene.Layout;
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.ShowUtility();
            try
            {
                yield return null;
                yield return null;
                string key = door.gameObject.GetInstanceID().ToString();
                window.EditNode(key);
                var root = window.rootVisualElement;
                Assert.That(root.Q<Button>("node-owner").text, Does.Contain(scene.Title));
                Assert.AreEqual(door.AuthoredDefaults.State.ToString(), root.Q<TextField>("node-default-state").value);
                window.EditNode(key);
                Assert.IsNull(root.Q(className: "adventure-inline"));
                window.EditNode(scene.SceneGuid);
                Assert.IsNotNull(root.Q<Button>("node-place"));
                Assert.AreEqual(before, scene.Layout);
            }
            finally { window.Close(); }
        }

        [Test]
        public void ReusedCardsRespectDensityAndMinimumSize()
        {
            var scene = workspace.Find(GuidOf(garden));
            workspace.SetCollapsed(scene, false);
            var view = new CanvasViewport();
            var rows = CanvasSearch.Read(workspace, garden, scene.SceneGuid);
            CanvasSearch.Summarize(rows, null, false);
            var groups = new ObjectCatalog().Project(workspace)
                .ToDictionary(p => p.Key, p => (IReadOnlyList<ICanvasNode>)p.Value);
            view.Summaries = rows.ToDictionary(r => r.IsScene ? r.Guid : r.ViewKey);
            void Draw() => view.SetNodes(new[] { scene }, null, groups, _ => { }, workspace.PresentationEdges,
                new Dictionary<string, string>());
            Draw();
            var button = view.Q<Button>("indicator-Click");
            Assert.That(button, Is.Not.Null);
            Draw();
            Assert.That(view.Q<Button>("indicator-Click"), Is.SameAs(button));
            foreach (float scale in new[] { .25f, .75f, 1f, 2f })
            {
                view.SetView(Vector2.zero, scale);
                Assert.That(button.parent.style.display.value, Is.EqualTo(scale < .75f ? DisplayStyle.None : DisplayStyle.Flex));
                if (scale < .75f)
                    Assert.IsNull(view.Q<Button>("indicator-Click"));
                else
                    Assert.AreSame(button, view.Q<Button>("indicator-Click"));
                Assert.That(CanvasViewport.IndicatorSlots(new Vector2(120, 64), scale), Is.Zero);
            }
        }
    }
}

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class CanvasThumbnailTests : CanvasFixture
    {
        [Test]
        public void PreviewCacheStopsAtTimeoutAndEvictsLeastRecentlyUsed()
        {
            var cache = new CanvasPreviewCache { Load = _ => null, Loading = _ => true };
            cache.Get(game, 0, out bool pending);
            Assert.IsTrue(pending);
            cache.Get(game, 2, out pending);
            Assert.IsFalse(pending);
            cache.Get(game, 3, out _);
            Assert.AreEqual(1, cache.Requests);
            cache.Clear();
            cache.Loading = _ => false;
            var assets = new Texture2D[65];
            for (int i = 0; i < assets.Length; i++)
            {
                assets[i] = new Texture2D(2, 2);
                if (i == 0) AssetDatabase.CreateAsset(assets[i], folder + "/Icons.asset");
                else AssetDatabase.AddObjectToAsset(assets[i], assets[0]);
            }
            AssetDatabase.SaveAssetIfDirty(assets[0]);
            foreach (var asset in assets.Take(64)) cache.Get(asset, 4, out _);
            cache.Get(assets[0], 4, out _);
            cache.Get(assets[64], 4, out _);
            Assert.AreEqual(64, cache.Count);
            Assert.AreEqual(66, cache.Requests);
            cache.Get(assets[1], 5, out _);
            Assert.AreEqual(67, cache.Requests);

            cache.Clear();
            cache.Loading = _ => true;
            foreach (var asset in assets) cache.Get(asset, 10, out _);
            int requests = cache.Requests;
            foreach (var asset in assets)
            {
                cache.Get(asset, 12, out pending, retryOnly: true);
                Assert.IsFalse(pending, "Polling an evicted key must not restart its deadline.");
            }
            Assert.AreEqual(requests, cache.Requests);
        }

        [UnityTest]
        public IEnumerator OnlyVisibleDetailedCardsLoadAndClosingReleasesPreviews()
        {
            var guid = GuidOf(garden);
            var scene = workspace.Find(guid);
            workspace.SetCollapsed(scene, false);
            var texture = new Texture2D(16, 16);
            AssetDatabase.CreateAsset(texture, folder + "/Image.asset");
            workspace.Annotate(guid, "Garden", texture);
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            CanvasViewport view = null;
            try
            {
                window.Bind(workspace, SceneCatalog.Reader);
                window.ShowUtility();
                window.rootVisualElement.style.width = 1200;
                window.rootVisualElement.style.height = 700;
                window.Repaint();
                yield return null;
                yield return null;
                view = window.rootVisualElement.Q<CanvasViewport>();
                Assert.IsTrue(view.Ready);
                var pan = -scene.Layout.position;
                view.SetView(pan, 1);
                view.UpdateThumbnails();
                Assert.AreEqual(0, view.Previews.Requests);
                view.ShowThumbnails = true;
                view.SetView(Vector2.one * 9999, 1);
                view.UpdateThumbnails();
                view.SetView(pan, .5f);
                view.UpdateThumbnails();
                Assert.AreEqual(0, view.Previews.Requests);
                view.SetView(pan, 1);
                view.UpdateThumbnails();
                Assert.IsTrue(view.Query<Image>("node-thumbnail").ToList().Any(i => i.image == texture));
                Assert.AreEqual(1, view.Previews.Requests);
                var node = ObjectGraphNode.Build(workspace, guid, new[] { door.gameObject }).Single();
                Assert.IsInstanceOf<GameObject>(CanvasViewport.PreviewSource(node));
                var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 16), Vector2.zero);
                AssetDatabase.AddObjectToAsset(sprite, texture);
                if (!door.TryGetComponent<SpriteRenderer>(out var renderer))
                    renderer = door.gameObject.AddComponent<SpriteRenderer>();
                renderer.sprite = sprite;
                Assert.AreEqual(sprite, CanvasViewport.PreviewSource(node));
                view.UpdateThumbnails();
                Assert.AreEqual(2, view.Previews.Count);
                workspace.Annotate(guid, "", null);
                view.ShowThumbnails = false;
                Assert.AreEqual(0, view.Previews.Count);
                view.ShowThumbnails = true;
                view.UpdateThumbnails();
                Assert.IsTrue(view.Query<Image>("node-thumbnail").ToList().All(i => i.image != texture));
                Assert.Greater(view.Previews.Count, 0);
            }
            finally { window.Close(); }
            yield return null;
            Assert.AreEqual(0, view.Previews.Count);
        }
    }
}
