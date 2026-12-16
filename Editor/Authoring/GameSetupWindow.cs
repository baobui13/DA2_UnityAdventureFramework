using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class GameSetupWindow : EditorWindow
    {
        [MenuItem("Window/Adventure Framework/Game Setup")]
        internal static void Open()
        {
            GetWindow<GameSetupWindow>("Adventure Game Setup");
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = 12;
            root.style.paddingRight = 12;
            root.style.paddingTop = 10;
            var title = new TextField("New game name");
            var folder = new ObjectField("Parent folder") { objectType = typeof(DefaultAsset), allowSceneObjects = false };
            var game = new ObjectField("Existing GameConfig") { objectType = typeof(GameConfig), allowSceneObjects = false };
            var message = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            message.style.display = DisplayStyle.None;

            void Show<T>(CommandResult<T> result, string success)
            {
                message.style.display = DisplayStyle.Flex;
                message.messageType = result.Status == CommandStatus.Success ? HelpBoxMessageType.Info : HelpBoxMessageType.Warning;
                message.text = result.Diagnostic == null ? success : $"{result.Status} · {result.Step}\n{result.Diagnostic.Message}";
                if (result.Changes.Count > 0)
                    message.text += "\n" + string.Join("\n", result.Changes);
            }

            root.Add(title);
            root.Add(folder);
            root.Add(new Button(() =>
            {
                string parent = folder.value ? AssetDatabase.GetAssetPath(folder.value) : "Assets";
                var result = GameSetup.Create(parent, title.value);
                if (result.Value && AssetDatabase.Contains(result.Value))
                    game.value = result.Value;
                Show(result, "Game created. Open Existing to edit its workspace.");
            }) { text = "Create Adventure Game" });
            root.Add(game);
            root.Add(new Button(() =>
            {
                var result = GameSetup.Open(game.value as GameConfig);
                Show(result, "Workspace opened.");
                if (result.Status == CommandStatus.Success)
                    AdventureCanvasWindow.OpenFor(result.Value);
            }) { text = "Open Existing" });
            root.Add(new Button(() =>
            {
                var result = GameSetup.Repair(game.value as GameConfig);
                Show(result, "Setup is ready. Open Existing to edit its workspace.");
            }) { text = "Repair Setup" });
            root.Add(message);
        }
    }
}
