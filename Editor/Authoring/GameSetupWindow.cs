using System;
using System.IO;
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

        internal Func<string, string[]> FindAssets { get; set; }
        private Action refreshGames;

        private void ProjectChanged()
        {
            ClearReport();
            EditorApplication.delayCall -= RefreshGames;
            EditorApplication.delayCall += RefreshGames;
        }

        internal void RefreshGames()
        {
            EditorApplication.delayCall -= RefreshGames;
            refreshGames?.Invoke();
        }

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
            EditorApplication.projectChanged += ProjectChanged;
            AdventureCanvasWindow.WorkspaceOpened += RefreshGames;
            Undo.undoRedoPerformed += ClearReport;
            EditorSceneManager.sceneSaved += SceneSaved;
            EditorSceneManager.sceneDirtied += SceneSaved;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= ProjectChanged;
            AdventureCanvasWindow.WorkspaceOpened -= RefreshGames;
            EditorApplication.delayCall -= RefreshGames;
            refreshGames = null;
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
            var template = new DropdownField("Template", new() { "Blank", "Puzzle Room", "NPC Dialogue" }, 0);
            var hint = new HelpBox("", HelpBoxMessageType.Info);
            bool blankDevices = minimal.value;
            int blankMenu = menu.index;
            void Explain()
            {
                string parent = folder.value ? AssetDatabase.GetAssetPath(folder.value) : "Assets";
                var choice = (GameTemplate)template.index;
                hint.text = $"{parent}/{title.value?.Trim()}\n" + string.Join("\n", GameTemplates.Files(choice, menu.index == 0)) +
                    "\n" + GameTemplates.Description(choice) +
                    (minimal.value ? "\nEntry includes a 2D Camera and AudioListener." :
                    "\nBefore Generate, add a Camera and AudioListener to an active child of inactive Gameplay in Entry.") +
                    (menu.index == 0 ? "\nPreview opens the New Game menu." :
                    "\nPreview starts Entry automatically. Supply your own UI.");
            }
            template.RegisterValueChangedCallback(change =>
            {
                if (change.previousValue == "Blank")
                {
                    blankDevices = minimal.value;
                    blankMenu = menu.index;
                }
                bool blank = template.index == 0;
                minimal.SetEnabled(blank);
                menu.SetEnabled(blank);
                minimal.SetValueWithoutNotify(!blank || blankDevices);
                menu.SetValueWithoutNotify(menu.choices[blank ? blankMenu : 0]);
                Explain();
            });
            root.Add(template);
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
                var result = GameTemplates.Create(parent, title.value, (GameTemplate)template.index,
                    minimal.value ? Setup2DMode.Minimal : Setup2DMode.Manual,
                    menu.index == 0 ? SetupUIMode.Default : SetupUIMode.SelfManaged);
                if (result.Value && AssetDatabase.Contains(result.Value))
                    game.value = result.Value;
                if (result.Value)
                    CheckConfig(result.Value);
                if (result.Status == CommandStatus.PartialSuccess && template.index != 0)
                {
                    Show(result, "");
                    message.text += "\nTemplate incomplete. Repair restores structure only. Open the listed assets to finish manually or create another game.";
                    return;
                }
                Show(result, "Game created. Save → Open Validate Game → Generate Game Catalog → Preview.");
            }) { text = "Create Adventure Game" });
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.marginTop = 10;
            var heading = new Label("Project Games");
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.flexGrow = 1;
            header.Add(heading);
            header.Add(new Button(RefreshGames) { text = "Refresh", name = "refresh-games" });
            root.Add(header);
            var list = new ScrollView { name = "project-games" };
            list.style.maxHeight = 230;
            list.style.flexShrink = 0;
            root.Add(list);
            root.Add(game);
            var destination = new Label { name = "workspace-path" };
            destination.style.whiteSpace = WhiteSpace.Normal;
            root.Add(destination);
            var open = new Button(() =>
            {
                var result = GameSetup.Open(SelectedGame());
                if (result.Status == CommandStatus.Success)
                    result = AdventureCanvasWindow.OpenFor(result.Value);
                Show(result, "Workspace opened.");
            }) { text = "Open Existing", name = "open-existing" };
            root.Add(open);
            root.Add(new Button(() =>
            {
                var target = SelectedGame();
                if (target)
                    CanvasPreferences.Reset(() => SelectedGame() == target ? ProjectGames.Workspaces().FirstOrDefault(w => w.Game == target) : null);
            }) { text = "Reset Local Preferences" });
            root.Add(message);

            GameRow[] rows = Array.Empty<GameRow>();
            void Highlight()
            {
                var selected = rows.FirstOrDefault(row => row.ConfigGuid == selectedGameGuid);
                destination.text = selected == null ? "" : selected.WorkspacePath ?? "Missing workspace · Repair Setup";
                foreach (var button in list.Children().OfType<Button>())
                    button.style.unityFontStyleAndWeight = button.name == selectedGameGuid ? FontStyle.Bold : FontStyle.Normal;
            }

            void PopulateGames()
            {
                rows = ProjectGames.Query(FindAssets);
                list.Clear();
                if (rows.Length == 0)
                    list.Add(new Label("No games found. Choose Create Adventure Game to start."));
                foreach (var row in rows)
                {
                    string opened = row.LastOpened?.ToLocalTime().ToString("g") ?? "Never opened";
                    string scene = row.EntryPath == null ? "Broken Entry" :
                        $"Entry · {Path.GetFileNameWithoutExtension(row.EntryPath)} · {row.EntryPath}";
                    var button = new Button(() =>
                    {
                        var path = AssetDatabase.GUIDToAssetPath(row.ConfigGuid);
                        game.value = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameConfig>(path);
                    })
                    {
                        name = row.ConfigGuid, tooltip = row.Path, enableRichText = false,
                        text = $"{row.Name}  ·  {opened}" + (row.NeedsRepair ? "  ·  Repair Setup" : "") +
                            $"\n{row.Path}\n{scene}" +
                            (row.DuplicateId ? "\nDuplicate GameId · These games may share saves." : "")
                    };
                    button.style.height = StyleKeyword.Auto;
                    button.style.whiteSpace = WhiteSpace.Normal;
                    button.style.unityTextAlign = TextAnchor.MiddleLeft;
                    button.style.paddingTop = button.style.paddingBottom = 4;
                    list.Add(button);
                }
                var current = SelectedGame();
                game.SetValueWithoutNotify(current);
                if (!current && !string.IsNullOrEmpty(selectedGameGuid))
                {
                    selectedGameGuid = null;
                    message.style.display = DisplayStyle.None;
                    Invalidate();
                }
                Refresh();
            }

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
            GameConfig displayedGame = null;
            ContentConfig displayedContent = null;
            string displayedPath = null;
            string[] displayedOwners = Array.Empty<string>();

            void RefreshContent(GameConfig config)
            {
                var content = config ? config.ContentConfig : null;
                var path = content ? AssetDatabase.GetAssetPath(content) : null;
                var owners = content ? rows.Where(row => row.Content == content).Select(row => row.Path)
                    .OrderBy(owner => owner, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
                // Keep the existing controls and assignment feedback when only the list order changed.
                if (ReferenceEquals(displayedGame, config) && ReferenceEquals(displayedContent, content) &&
                    displayedPath == path && displayedOwners.SequenceEqual(owners))
                    return;

                displayedGame = config;
                displayedContent = content;
                displayedPath = path;
                displayedOwners = owners;
                contentFields.Clear();
                if (content)
                {
                    contentFields.Add(ContentConfigInspector.Fields(content,
                        () => config && SelectedGame() == config && config.ContentConfig == content,
                        owners.Contains(AssetDatabase.GetAssetPath(config)) ? owners : null));
                }
                else if (config) contentFields.Add(new Label("Content missing · Repair Setup"));
            }

            void Refresh()
            {
                Highlight();
                var config = SelectedGame();
                RefreshContent(config);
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
            refreshGames = PopulateGames;
            RefreshGames();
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
        }
    }
}
