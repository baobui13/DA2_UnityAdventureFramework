using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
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

        private void ClearReport()
        {
            rootVisualElement.Q("setup-actions")?.Clear();
            var report = rootVisualElement.Q<Label>("setup-report");
            if (report != null)
                report.text = "";
        }

        private void OnEnable()
        {
            EditorApplication.projectChanged += ClearReport;
            Undo.undoRedoPerformed += ClearReport;
            EditorSceneManager.sceneSaved += SceneSaved;
            EditorSceneManager.sceneDirtied += SceneSaved;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= ClearReport;
            Undo.undoRedoPerformed -= ClearReport;
            EditorSceneManager.sceneSaved -= SceneSaved;
            EditorSceneManager.sceneDirtied -= SceneSaved;
        }

        private void SceneSaved(UnityEngine.SceneManagement.Scene scene) => ClearReport();

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var root = new ScrollView();
            rootVisualElement.Add(root);
            root.style.paddingLeft = 12;
            root.style.paddingRight = 12;
            root.style.paddingTop = 10;
            var report = new Label { name = "setup-report" };
            report.style.whiteSpace = WhiteSpace.Normal;
            var actions = new VisualElement { name = "setup-actions" };
            void CheckConfig(GameConfig config)
            {
                actions.Clear();
                var status = SetupReport.Check(config);
                report.text = status.ToString();
                foreach (var item in status.Diagnostics.Where(ValidationReport.CanLocate))
                {
                    actions.Add(new Button(() =>
                    {
                        if (config && SelectedGame() == config && ValidationReport.CanLocate(item))
                            ValidationReport.OpenFix(item);
                    }) { text = "Open Fix · " + item.Code });
                }
            }
            var preview = new VisualElement();
            void Invalidate()
            {
                report.text = "";
                actions.Clear();
                preview.Clear();
            }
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
                if (result.Value)
                    CheckConfig(result.Value);
                Show(result, "Game created. Save → Open Validate Game → Generate Game Catalog → Preview.");
            }) { text = "Create Adventure Game" });
            root.Add(game);
            var contentFields = new VisualElement();
            root.Add(contentFields);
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
                contentFields.Clear();
                if (config && config.ContentConfig)
                {
                    var content = config.ContentConfig;
                    contentFields.Add(ContentConfigInspector.Fields(content, () => config && SelectedGame() == config && config.ContentConfig == content));
                }
                else if (config) contentFields.Add(new Label("Content missing · Repair Setup"));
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
            game.RegisterValueChangedCallback(_ => Invalidate());
            root.Add(new Button(() =>
            {
                Invalidate();
                CheckConfig(SelectedGame());
            }) { text = "Check Setup" });
            root.Add(report);
            root.Add(actions);
            root.Add(new Button(() =>
            {
                var config = SelectedGame();
                var path = config ? GameSetup.ResolveEntry(config) : null;
                if (!string.IsNullOrEmpty(path))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<SceneAsset>(path));
            }) { text = "Locate Entry" });
            root.Add(new Button(() =>
            {
                var config = SelectedGame();
                if (!config)
                    return;
                var errors = GameValidator.ValidateBuild(config, null).Diagnostics
                    .Where(item => item.Code == "SCENE_PROFILE_EXCLUDED")
                    .Select(item => item.SourceLocator).ToArray();
                report.text = errors.Length == 0 ? "Global scene list: no exclusions reported."
                    : "SCENE_PROFILE_EXCLUDED (global)\n" + string.Join("\n", errors);
            }) { text = "Check Global Scene List" });
            root.Add(new Button(() => EditorGUIUtility.PingObject(SelectedGame())) { text = "Locate GameConfig" });
            root.Add(new Button(() =>
            {
                var config = SelectedGame();
                if (config && config.BootstrapScene)
                    EditorGUIUtility.PingObject(config.BootstrapScene);
            }) { text = "Locate Bootstrap" });
            root.Add(new Button(() =>
            {
                var result = GameSetup.Open(SelectedGame());
                Show(result, "Workspace opened.");
                if (result.Status == CommandStatus.Success)
                    AdventureCanvasWindow.OpenFor(result.Value);
            }) { text = "Open Existing" });
            root.Add(new Button(() =>
            {
                Invalidate();
                var config = SelectedGame();
                if (!config)
                    return;
                var devices = new Toggle("Add missing Camera / AudioListener") { value = config.Setup2D == Setup2DMode.Minimal };
                var menuRepair = new Toggle("Restore default menu") { value = config.SetupUI == SetupUIMode.Default };
                var panel = new ObjectField("Existing panel") { objectType = typeof(PanelSettings), allowSceneObjects = false };
                var summary = new Label();
                summary.style.whiteSpace = WhiteSpace.Normal;
                string snapshot = null;
                string Snapshot() => string.Join("|", new[] { AssetDatabase.GetAssetPath(config), GameSetup.ResolveEntry(config),
                    AssetDatabase.GetAssetPath(config.BootstrapScene), AssetDatabase.GetAssetPath(panel.value) }
                    .Where(path => !string.IsNullOrEmpty(path))
                    .Select(path => AssetDatabase.AssetPathToGUID(path) + path + AssetDatabase.GetAssetDependencyHash(path)));
                var apply = new Button(() =>
                {
                    if (!config || SelectedGame() != config || snapshot != Snapshot())
                    {
                        Invalidate();
                        report.text = "Source changed. Review Repair Setup again.";
                        return;
                    }
                    var result = GameSetup.Repair(config, devices.value, menuRepair.value, panel.value as PanelSettings);
                    preview.Clear();
                    Refresh();
                    Show(result, result.Changes.Count == 0 ? "No changes." : "Repair saved.");
                    CheckConfig(SelectedGame());
                }) { text = "Apply Repair" };
                void Review()
                {
                    apply.SetEnabled(false);
                    try
                    {
                        var plan = SetupRepair.Plan(config, devices.value, menuRepair.value, panel.value as PanelSettings);
                        summary.text = GameSetup.Open(config).Status == CommandStatus.Success
                            ? "Keep existing structure." : "Repair missing structure using saved options.";
                        summary.text += plan.Summary.Length == 0 ? "\nNo scene additions." : "\nAdd to:\n" + plan.Summary;
                        snapshot = Snapshot();
                        apply.SetEnabled(true);
                    }
                    catch (Exception error)
                    {
                        summary.text = "Blocked: " + error.Message;
                    }
                }
                devices.RegisterValueChangedCallback(_ => Review());
                menuRepair.RegisterValueChangedCallback(_ => Review());
                panel.RegisterValueChangedCallback(_ => Review());
                preview.Add(devices);
                preview.Add(menuRepair);
                preview.Add(panel);
                preview.Add(summary);
                preview.Add(apply);
                preview.Add(new Button(preview.Clear) { text = "Cancel" });
                Review();
            }) { text = "Repair Setup" });
            root.Add(preview);
            root.Add(message);
        }
    }
}
