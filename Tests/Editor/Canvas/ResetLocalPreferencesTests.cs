using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using NUnit.Framework;
using UnityEditor;

namespace DA2.AdventureFramework.Editor.Tests.Canvas
{
    public class ResetLocalPreferencesTests
    {
        [Test]
        public void ResetTwiceOnlyClearsTargetViewAndProjectHistory()
        {
            string key = System.Guid.NewGuid().ToString("N");
            string view = key + ".A.View";
            string[] keys = { key, key + ".History", view + ".X", view + ".Y",
                view + ".Zoom", view + ".Snap", key + ".B.View.Zoom", key + "-other" };
            try
            {
                foreach (var item in keys)
                    EditorPrefs.SetString(item, "saved");
                CanvasPreferences.ClearLocal(key, view);
                CanvasPreferences.ClearLocal(key, view);
                foreach (var item in keys)
                    Assert.AreEqual(item.EndsWith(".B.View.Zoom") || item.EndsWith("-other"),
                        EditorPrefs.HasKey(item), item);
            }
            finally
            {
                foreach (var item in keys)
                    EditorPrefs.DeleteKey(item);
            }
        }

        [Test]
        public void BookmarkNamesReloadAndWorkspaceReset()
        {
            string a = System.Guid.NewGuid().ToString("N"), b = a + "B";
            var data = new CanvasPreferences.Options { minimap = true, thumbnails = true };
            try
            {
                data.Put("  Home ", Vector2.one, 1);
                Assert.Throws<System.InvalidOperationException>(() => data.Put("HOME", Vector2.zero, 1));
                Assert.Throws<System.InvalidOperationException>(() => data.Put("  ", Vector2.zero, 1));
                data.Put("Garden", Vector2.one, 1, data.bookmarks[0]);
                CanvasPreferences.SaveOptions(a, data);
                CanvasPreferences.SaveOptions(b, data);
                CanvasPreferences.ClearLocal(a, a + ".View", id: a);
                Assert.IsEmpty(CanvasPreferences.ReadOptions(a).bookmarks);
                Assert.IsFalse(CanvasPreferences.ReadOptions(a).minimap);
                var loaded = CanvasPreferences.ReadOptions(b);
                Assert.IsTrue(loaded.minimap && loaded.thumbnails);
                Assert.AreEqual("Garden", loaded.bookmarks[0].name);
                Assert.AreEqual(Vector2.one, loaded.bookmarks[0].pan);
                loaded.bookmarks.Clear();
                CanvasPreferences.SaveOptions(b, loaded);
                Assert.IsEmpty(CanvasPreferences.ReadOptions(b).bookmarks);
                EditorPrefs.SetString(CanvasPreferences.OptionsKey(b), "{broken");
                Assert.IsFalse(CanvasPreferences.ReadOptions(b).thumbnails);
            }
            finally
            {
                EditorPrefs.DeleteKey(CanvasPreferences.OptionsKey(a));
                EditorPrefs.DeleteKey(CanvasPreferences.OptionsKey(b));
            }
        }
    }

    internal sealed class MapNavigationTests : CanvasFixture
    {
        [UnityTest]
        public IEnumerator MapClickAndBookmarkUseBackWithoutWorkspaceWrites()
        {
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            try
            {
                window.Bind(workspace, SceneCatalog.Reader);
                window.position = new Rect(50, 50, 1100, 640);
                window.ShowUtility();
                window.rootVisualElement.style.width = 1100;
                window.rootVisualElement.style.height = 640;
                window.Repaint();
                yield return null;
                var view = window.rootVisualElement.Q<CanvasViewport>();
                view.ShowMap = true;
                yield return null;
                yield return null;
                Assert.IsTrue(view.Ready, view.layout.ToString());
                view.SetView(Vector2.zero, 1);
                var before = EditorJsonUtility.ToJson(workspace);
                var map = view.Q("canvas-minimap");
                Assert.IsTrue(map.layout.width > 0);
                using var click = PointerDownEvent.GetPooled(new Event
                    { type = EventType.MouseDown, button = 0, mousePosition = map.worldBound.center + Vector2.right * 25 });
                click.target = map;
                map.SendEvent(click);
                Assert.Less(view.GraphToView(Vector2.zero).x, 0);
                window.Back();
                Assert.AreEqual(Vector2.zero, view.GraphToView(Vector2.zero));
                window.VisitView(Vector2.one, .5f);
                Assert.AreEqual(.5f, view.Scale);
                window.Back();
                Assert.AreEqual(1, view.Scale);
                Assert.AreEqual(before, EditorJsonUtility.ToJson(workspace));

                view.SetNodes(System.Array.Empty<SceneNode>(), null,
                    new Dictionary<string, IReadOnlyList<ICanvasNode>>(),
                    null, System.Array.Empty<CanvasEdge>(), new Dictionary<string, string>());
                Assert.IsFalse(map.enabledSelf);
                using var emptyClick = PointerDownEvent.GetPooled(new Event
                    { type = EventType.MouseDown, button = 0, mousePosition = map.worldBound.center + Vector2.right * 25 });
                emptyClick.target = map;
                map.SendEvent(emptyClick);
                Assert.AreEqual(Vector2.zero, view.GraphToView(Vector2.zero));
            }
            finally { window.Close(); }
        }
    }
}
