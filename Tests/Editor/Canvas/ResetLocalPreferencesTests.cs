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
    }
}
