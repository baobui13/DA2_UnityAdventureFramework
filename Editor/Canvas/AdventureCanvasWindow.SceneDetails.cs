using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed partial class AdventureCanvasWindow
    {
        SceneDetails cachedDetails;
        VisualElement detailsPanel;
        SceneBuildContext detailsContext;
        BuildProfile detailsProfile;
        string[] explicitScenes;

        void CancelSceneDetails()
        {
            EditorApplication.update -= ReadSceneDetails;
            detailsPanel = null;
        }

        void ResetSceneDetails()
        {
            CancelSceneDetails();
            cachedDetails = null;
            detailsProfile = null;
            detailsContext = SceneBuildContext.None;
            explicitScenes = null;
        }

        void DrawSceneDetails(SceneNode node)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            detailsPanel = new VisualElement { name = "scene-details" };
            inspector.Add(detailsPanel);
            if (cachedDetails?.Info.UnityGuid == node.SceneGuid) RenderSceneDetails();
            else
            {
                cachedDetails = null;
                detailsPanel.Add(new Label("Reading scene details…"));
                EditorApplication.update += ReadSceneDetails;
            }
        }

        void ReadSceneDetails()
        {
            EditorApplication.update -= ReadSceneDetails;
            var panel = detailsPanel;
            if (panel == null || !workspace || selectedGuid == null || cachedDetails != null) return;
            var snapshot = SceneDetails.Read(workspace, selectedGuid);
            if (panel != detailsPanel) return;
            cachedDetails = snapshot;
            RenderSceneDetails();
        }

        void RenderSceneDetails()
        {
            var data = cachedDetails;
            var panel = detailsPanel;
            var game = workspace.Game;
            string guid = data.Info.UnityGuid;
            panel.Clear();
            void Line(string text) => panel.Add(new Label(text) { style = { whiteSpace = WhiteSpace.Normal } });
            void Link(string name, string title, Action action)
            {
                var button = new Button(() =>
                {
                    if (panel == detailsPanel && data == cachedDetails) Run(action);
                }) { name = "details-" + name, text = title, style = { whiteSpace = WhiteSpace.Normal } };
                panel.Add(button);
            }

            var header = new Label("Scene Details");
            header.AddToClassList("adventure-inspector-title");
            panel.Add(header);
            Line($"{data.Registration}\n{guid}");
            Line(data.Info.ScopeStatus == SceneStatus.Missing ? "Missing scene asset" : $"{data.Info.ScopeStatus} · {data.Source}");
            if (game) Link("game", "Game Config · " + game.name, () => Selection.activeObject = game);
            if (data.Info.ScopeStatus != SceneStatus.Missing)
            {
                Line("Devices · " + data.Source);
                if (data.Error != null) panel.Add(new HelpBox(data.Error, HelpBoxMessageType.Warning));
                foreach (var device in data.Devices)
                    Link(device.Kind, $"{device.Kind} · {device.Status}\n{device.Path}", () =>
                    {
                        var result = SceneAssetCommands.OpenAdditive(guid);
                        if (result.Status != CommandStatus.Success) { ShowSceneResult(result); return; }
                        var component = device.Resolve(guid);
                        if (!component) { message.text = "Component changed. Refresh Scene Details."; QueueObjectRefresh(); return; }
                        Selection.activeObject = component;
                        EditorGUIUtility.PingObject(component);
                    });
                if (data.Error != null)
                    Link("open", "Open scene for repair", () => ShowSceneResult(SceneAssetCommands.OpenAdditive(guid)));
            }
            Line("Audio Library\n" + data.Audio);
            if (game && game.ContentConfig && game.ContentConfig.Audio)
                Link("audio", "Show audio profile", () => AudioLibraryInspector.SelectProfile(game.ContentConfig.Audio, data.Id));
            else if (game && game.ContentConfig)
                Link("content", "Assign Audio Library", () => Selection.activeObject = game.ContentConfig);

            var build = new VisualElement { name = "details-context" };
            panel.Add(build);
            RefreshBuildDetails();
        }

        internal void SetSceneBuildContext(SceneBuildContext context, BuildProfile profile = null, string[] paths = null)
        {
            detailsContext = context;
            detailsProfile = profile;
            explicitScenes = paths?.ToArray();
            RefreshBuildDetails();
        }

        void RefreshBuildDetails()
        {
            var build = detailsPanel?.Q("details-context");
            if (build == null || cachedDetails == null) return;
            build.Clear();
            var choices = new EnumField("Build list", detailsContext) { name = "details-list" };
            choices.RegisterValueChangedCallback(evt => SetSceneBuildContext((SceneBuildContext)evt.newValue, detailsProfile, explicitScenes));
            build.Add(choices);
            if (detailsContext == SceneBuildContext.Profile)
            {
                var field = new ObjectField { name = "details-profile", objectType = typeof(BuildProfile), allowSceneObjects = false, value = detailsProfile };
                field.RegisterValueChangedCallback(evt => SetSceneBuildContext(SceneBuildContext.Profile, evt.newValue as BuildProfile, explicitScenes));
                build.Add(field);
            }
            if (detailsContext == SceneBuildContext.Explicit)
            {
                if (explicitScenes == null)
                    build.Add(new Label("Choose a test list or supply paths from the build tool.") { style = { whiteSpace = WhiteSpace.Normal } });
                else
                    build.Add(new Label($"Read-only snapshot · {explicitScenes.Length} scenes")
                        { tooltip = string.Join("\n", explicitScenes) });
                build.Add(new Button(() => SetSceneBuildContext(SceneBuildContext.Explicit, detailsProfile,
                    GameValidator.EffectiveScenes(null))) { text = "Use global list snapshot" });
                if (detailsProfile)
                    build.Add(new Button(() => SetSceneBuildContext(SceneBuildContext.Explicit, detailsProfile,
                        GameValidator.EffectiveScenes(detailsProfile))) { text = "Use snapshot of " + detailsProfile.name });
            }
            build.Add(new Label(cachedDetails.Build(detailsContext, detailsProfile, explicitScenes))
                { tooltip = "Zero-based positions in the enabled list. This checks membership only." });
            if (detailsContext == SceneBuildContext.Explicit) return;
            var profile = detailsContext == SceneBuildContext.Profile ? detailsProfile : null;
            build.Add(new Button(() =>
            {
                if (profile) Selection.activeObject = profile;
                else if (!EditorApplication.ExecuteMenuItem("File/Build Profiles"))
                    message.text = "Open File > Build Profiles > Scene List.";
            }) { name = "details-build", text = profile ? "Select Build Profile" : "Open Build Profiles" });
        }
    }
}
