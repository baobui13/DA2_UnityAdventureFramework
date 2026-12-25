using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class AdventureValidationWindow : EditorWindow
    {
        [SerializeField] private GameConfig game;
        [SerializeField] private BuildProfile profile;
        private ObjectField gameField;

        [MenuItem("Window/Adventure Framework/Validate Game")]
        private static void Open() => OpenFor(Selection.activeObject as GameConfig);

        internal static void OpenFor(GameConfig selected)
        {
            var window = GetWindow<AdventureValidationWindow>("Game Validation");
            if (selected)
            {
                window.game = selected;
                if (window.gameField != null)
                    window.gameField.value = selected;
            }
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = 12;
            root.style.paddingRight = 12;
            root.style.paddingTop = 10;

            gameField = new ObjectField("Game Config")
            {
                objectType = typeof(GameConfig), allowSceneObjects = false, value = game
            };
            var profileField = new ObjectField("Build Profile")
            {
                objectType = typeof(BuildProfile), allowSceneObjects = false, value = profile
            };
            var results = new ScrollView();
            results.style.flexGrow = 1;
            var preview = new Button(() => Show(results, GameValidator.Validate(game))) { text = "Validate Preview" };
            var build = new Button(() => Show(results, GameValidator.ValidateBuild(game, profile)));
            var generate = new Button(() => Show(results, GameCatalogCompiler.Generate(game))) { text = "Generate Game Catalog" };
            var play = new Button(() => Show(results, AdventurePreview.Start(game))) { text = "Preview" };
            var player = new Button(() =>
            {
                string path = EditorUtility.SaveFilePanel("Build Adventure Player", "", game.DisplayName, "x86_64");
                if (!string.IsNullOrEmpty(path))
                    Show(results, AdventurePlayerBuild.Build(game, profile, path));
            }) { text = "Build Adventure Player" };

            void RefreshControls()
            {
                results.Clear();
                preview.SetEnabled(game);
                build.SetEnabled(game);
                generate.SetEnabled(game);
                play.SetEnabled(game);
                player.SetEnabled(game);
                build.text = profile ? "Validate Selected Profile" : "Validate Global Scene List";
            }

            gameField.RegisterValueChangedCallback(evt =>
            {
                game = evt.newValue as GameConfig;
                RefreshControls();
            });
            profileField.RegisterValueChangedCallback(evt =>
            {
                profile = evt.newValue as BuildProfile;
                RefreshControls();
            });

            root.Add(gameField);
            root.Add(profileField);
            root.Add(preview);
            root.Add(build);
            root.Add(generate);
            root.Add(play);
            root.Add(player);
            root.Add(results);
            RefreshControls();
        }

        private static void Show(VisualElement results, ValidationReport report)
        {
            results.Clear();
            if (report.Diagnostics.Count == 0)
                results.Add(new HelpBox("Validation passed.", HelpBoxMessageType.Info));

            foreach (var diagnostic in report.Diagnostics)
            {
                var type = diagnostic.Severity switch
                {
                    AdventureSeverity.Error => HelpBoxMessageType.Error,
                    AdventureSeverity.Warning => HelpBoxMessageType.Warning,
                    _ => HelpBoxMessageType.Info
                };
                results.Add(new HelpBox(
                    $"[{diagnostic.Code}] {diagnostic.Message}\n{diagnostic.SourceLocator}\n{diagnostic.FixAction}".TrimEnd(), type));
                if (ValidationReport.CanLocate(diagnostic))
                    results.Add(new Button(() => ValidationReport.OpenFix(diagnostic))
                    {
                        text = diagnostic.Severity == AdventureSeverity.Info ? "Locate" : "Open Fix"
                    });
            }
        }
    }
}
