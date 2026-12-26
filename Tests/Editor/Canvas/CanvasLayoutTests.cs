using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class CanvasLayoutTests : CanvasFixture
    {
        [Test]
        public void SchemaTwoStaysCollapsedAndNotesUndo()
        {
            var guid = GuidOf(garden);
            var node = workspace.Find(guid);
            var id = node.NodeId;
            var rect = node.Layout;
            workspace.SetCollapsed(node, true);
            workspace.SetHidden(guid, true);
            var edge = workspace.ConnectPresentation(node, workspace.Find(GuidOf(kitchen)));
            var copy = UnityEngine.Object.Instantiate(workspace);
            var path = folder + "/Workspace.asset";
            AssetDatabase.CreateAsset(copy, path);
            JsonUtility.FromJsonOverwrite("{\"schemaVersion\":2}", copy);
            Assert.IsTrue(copy.Upgrade(new[] { guid }));
            Assert.IsFalse(copy.Upgrade(new[] { guid }));
            Assert.IsFalse(EditorUtility.IsDirty(copy));
            Assert.IsTrue(copy.Find(guid).Collapsed && copy.IsHidden(guid));
            Assert.AreEqual(id, copy.Find(guid).NodeId);
            Assert.AreEqual(rect, copy.Find(guid).Layout);
            Assert.AreEqual(game, copy.Game);
            Assert.AreEqual(edge.From, copy.PresentationEdges.Single().From);
            var image = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(image, folder + "/Image.asset");
            Undo.IncrementCurrentGroup();
            copy.Annotate(guid, "Garden", image);
            Undo.PerformUndo();
            Assert.IsNull(copy.GetAnnotation(guid));
            Undo.PerformRedo();
            Assert.AreEqual("Garden", copy.GetAnnotation(guid).note);
            copy.Save();
            Undo.ClearUndo(copy);
            Resources.UnloadAsset(copy);
            copy = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            Assert.AreEqual(image, copy.GetAnnotation(guid).image);
            copy.Annotate(guid, "", null);
            Assert.IsNull(copy.GetAnnotation(guid));
            JsonUtility.FromJsonOverwrite("{\"schemaVersion\":4}", copy);
            Assert.Throws<InvalidOperationException>(() => copy.Upgrade());
            Assert.Throws<InvalidOperationException>(() => copy.Annotate(guid, "bad", null));
            Assert.IsNull(copy.GetAnnotation(guid));
        }

        [Test]
        public void LocksGuardAllPositionWritesButPermitResize()
        {
            var guid = GuidOf(garden);
            var scene = workspace.Find(guid);
            var rect = scene.Layout;
            var child = ObjectGraphNode.Build(workspace, guid, new[] { door.gameObject }).Single();
            var targets = new ICanvasNode[] { scene, child };
            workspace.SetLocked(targets, true);
            var moved = new Rect(777, 555, 222, 111);
            workspace.CommitObjectLayout(guid, child.LayoutId, moved);
            workspace.CommitLayout(scene, moved);
            Assert.IsFalse(workspace.CommitLayouts(new[] { new CanvasLayoutChange(child, moved) }));
            Assert.AreEqual(rect, scene.Layout);
            Assert.IsTrue(workspace.TryGetObjectLayout(guid, child.LayoutId, out var saved));
            Assert.AreEqual(child.Layout, saved);
            rect.width += 10;
            Assert.IsTrue(workspace.CommitLayouts(new[] { new CanvasLayoutChange(scene, rect) }));
            workspace.SetLocked(targets, false);
            workspace.CommitLayout(scene, moved);
            Assert.AreEqual(moved, scene.Layout);
        }

        [Test]
        public void StaleCardCannotMoveALockedEndpoint()
        {
            var guid = GuidOf(garden);
            var original = ObjectGraphNode.Build(workspace, guid, new[] { door.gameObject }).Single();
            var moved = new Rect(777, 555, 222, 111);
            var changes = new[] { new CanvasLayoutChange(original, moved) };
            Assert.IsTrue(workspace.CommitLayouts(changes));
            workspace.SetLocked(new[] { original }, true);
            Assert.AreEqual(moved, workspace.FindObjectLayout(guid, original.LayoutId).Layout);
            workspace.ConnectPresentation(original, workspace.Find(GuidOf(kitchen)));
            Assert.AreEqual(moved, workspace.FindObjectLayout(guid, original.LayoutId).Layout);
        }

        [Test]
        public void RepeatedBatchChecksTheSavedObjectLayout()
        {
            var guid = GuidOf(garden);
            var child = ObjectGraphNode.Build(workspace, guid, new[] { door.gameObject }).Single();
            var changes = new[] { new CanvasLayoutChange(child, new Rect(777, 555, 222, 111)) };
            Assert.IsTrue(workspace.CommitLayouts(changes));
            int group = Undo.GetCurrentGroup();
            Assert.IsFalse(workspace.CommitLayouts(changes));
            Assert.AreEqual(group, Undo.GetCurrentGroup());
            Assert.IsTrue(workspace.CommitLayouts(new[] { new CanvasLayoutChange(child, child.Layout) }));
            Assert.AreEqual(child.Layout, workspace.FindObjectLayout(guid, child.LayoutId).Layout);
        }

        [Test]
        public void DistributionGridAndAtomicRejections()
        {
            var guid = GuidOf(garden);
            var objects = Enumerable.Range(0, 4).Select(i =>
                ObjectAuthoring.Place(PrefabCatalog.GetReference(AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Gate.prefab")), game, guid, "Item" + i).gameObject).ToArray();
            var nodes = ObjectGraphNode.Build(workspace, guid, objects).ToArray();
            for (int i = 0; i < 4; i++)
            {
                int start = new[] { 0, 150, 480, 900 }[i];
                int size = i == 1 ? 160 : 120;
                nodes[i].Layout = new Rect(start, start, size, size);
            }
            var three = nodes.Take(3).ToArray();
            workspace.SetLocked(new[] { nodes[3] }, true);
            bool Apply(CanvasWorkspace.Arrangement mode) => workspace.Arrange(mode, nodes, nodes, n => n.Layout, true);
            Rect Saved(int i) => workspace.FindObjectLayout(guid, nodes[i].LayoutId)?.Layout ?? nodes[i].Layout;
            Assert.IsTrue(Apply(CanvasWorkspace.Arrangement.Horizontal));
            Assert.AreEqual(220, Saved(1).x);
            Assert.AreEqual(480, Saved(2).x);
            Undo.PerformUndo();
            Assert.AreEqual(150, Saved(1).x);
            Assert.IsTrue(Apply(CanvasWorkspace.Arrangement.Vertical));
            Assert.AreEqual(220, Saved(1).y);
            Undo.PerformUndo();
            Assert.IsTrue(Apply(CanvasWorkspace.Arrangement.AlignLeft));
            Assert.AreEqual(0, Saved(1).x);
            Assert.AreEqual(0, Saved(2).x);
            Undo.PerformUndo();
            Assert.AreEqual(480, Saved(2).x);
            Assert.AreEqual(150, Saved(1).x);
            Assert.IsTrue(Apply(CanvasWorkspace.Arrangement.Grid));
            Assert.AreEqual(176, Saved(1).x);
            Assert.AreEqual(176, Saved(2).y);
            Undo.PerformUndo();
            nodes[3].Layout = new Rect(0, 0, 800, 800);
            int group = Undo.GetCurrentGroup();
            Assert.Throws<InvalidOperationException>(() => Apply(CanvasWorkspace.Arrangement.Grid));
            nodes[2].Layout = new Rect(200, 0, 120, 120);
            Assert.Throws<InvalidOperationException>(() => Apply(CanvasWorkspace.Arrangement.Horizontal));
            Assert.Throws<InvalidOperationException>(() => workspace.Arrange(CanvasWorkspace.Arrangement.AlignLeft,
                new ICanvasNode[] { nodes[0], workspace.Find(guid) }, nodes, n => n.Layout, false));
            foreach (var n in three) n.Layout = new Rect(0, 0, 120, 120);
            Assert.IsFalse(Apply(CanvasWorkspace.Arrangement.AlignLeft));
            Assert.AreEqual(group, Undo.GetCurrentGroup());
        }
    }
}
