using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class GameSetupWindow : EditorWindow
    {
        [UnityEngine.SerializeField] private string selectedGameGuid;

        private GameConfig SelectedGame()
        {
            if (string.IsNullOrEmpty(selectedGameGuid))
                return null;
            string path = AssetDatabase.GUIDToAssetPath(selectedGameGuid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameConfig>(path);
        }

        [MenuItem("Window/Adventure Framework/Game Setup")]
        internal static void Open()
        {
            GetWindow<GameSetupWindow>("Adventure Game Setup");
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var root = new ScrollView();
            rootVisualElement.Add(root);
            root.style.paddingLeft = 12;
            root.style.paddingRight = 12;
            root.style.paddingTop = 10;
            var title = new TextField("New game name");
            var folder = new ObjectField("Parent folder") { objectType = typeof(DefaultAsset), allowSceneObjects = false };
            var game = new ObjectField("Existing GameConfig") { objectType = typeof(GameConfig), allowSceneObjects = false };
            game.SetValueWithoutNotify(SelectedGame());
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
            var minimal = new Toggle("Add 2D Camera & Listener") { value = true };
            var menu = new DropdownField("UI Mode", new() { "Default UI", "Self-managed" }, 0);
            var hint = new HelpBox("", HelpBoxMessageType.Info);
            void Explain()
            {
                string parent = folder.value ? AssetDatabase.GetAssetPath(folder.value) : "Assets";
                hint.text = $"{parent}/{title.value?.Trim()}\nGameConfig, Bootstrap, Entry, ContentConfig, workspace" +
                    (menu.index == 0 ? ", panel and theme." : ".") + "\n" +
                    (minimal.value ? "Entry includes a 2D Camera and AudioListener." :
                    "Before Generate, add a Camera and AudioListener to an active child of inactive Gameplay in Entry.") +
                    "\n" + (menu.index == 0 ? "Preview opens the New Game menu." :
                    "Preview starts Entry automatically. Supply your own UI.");
            }
            title.RegisterValueChangedCallback(_ => Explain());
            folder.RegisterValueChangedCallback(_ => Explain());
            minimal.RegisterValueChangedCallback(_ => Explain());
            menu.RegisterValueChangedCallback(_ => Explain());
            Explain();
            root.Add(minimal);
            root.Add(menu);
            root.Add(hint);
            root.Add(new Button(() =>
            {
                string parent = folder.value ? AssetDatabase.GetAssetPath(folder.value) : "Assets";
                var result = GameSetup.CreateBlank(parent, title.value,
                    minimal.value ? Setup2DMode.Minimal : Setup2DMode.Manual,
                    menu.index == 0 ? SetupUIMode.Default : SetupUIMode.SelfManaged);
                if (result.Value && AssetDatabase.Contains(result.Value))
                    game.value = result.Value;
                Show(result, "Game created. Save → Open Validate Game → Generate Game Catalog → Preview.");
            }) { text = "Create Adventure Game" });
            root.Add(game);
            var saved = new Label();
            saved.style.whiteSpace = WhiteSpace.Normal;
            root.Add(saved);
            var entry = new Button(() =>
            {
                if (SelectedGame() is GameConfig config && GameSetup.ResolveEntry(config) is string path)
                    AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<SceneAsset>(path));
            }) { text = "Open Entry" };
            var validate = new Button(() =>
            {
                if (SelectedGame() is GameConfig config)
                    AdventureValidationWindow.OpenFor(config);
            }) { text = "Open Validate Game" };
            void Refresh()
            {
                var config = SelectedGame();
                saved.text = config ? $"Saved options: {config.Setup2D} / {config.SetupUI}" : "";
                if (config && config.Setup2D == Setup2DMode.Manual)
                    saved.text += "\nEnsure Entry has a Camera and AudioListener under Gameplay before Generate.";
                entry.SetEnabled(config && GameSetup.ResolveEntry(config) != null);
                validate.SetEnabled(config);
            }
            game.RegisterValueChangedCallback(evt =>
            {
                selectedGameGuid = evt.newValue
                    ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(evt.newValue))
                    : null;
                message.style.display = DisplayStyle.None;
                Refresh();
            });
            Refresh();
            root.Add(entry);
            root.Add(validate);
            root.Add(new Button(() =>
            {
                var result = GameSetup.Open(SelectedGame());
                Show(result, "Workspace opened.");
                if (result.Status == CommandStatus.Success)
                    AdventureCanvasWindow.OpenFor(result.Value);
            }) { text = "Open Existing" });
            root.Add(new Button(() =>
            {
                var result = GameSetup.Repair(SelectedGame());
                Refresh();
                Show(result, "Setup is ready. Open Existing to edit its workspace.");
            }) { text = "Repair Setup" });
            root.Add(message);
        }
    }
}
