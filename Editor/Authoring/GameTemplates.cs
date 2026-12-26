using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal enum GameTemplate { Blank, PuzzleRoom, NpcDialogue }

    internal sealed class GameTemplates
    {
        internal static IEnumerable<string> Files(GameTemplate template, bool menu)
        {
            yield return "GameConfig.asset";
            yield return "Bootstrap.unity";
            yield return "Scenes/Entry.unity";
            yield return "ContentConfig.asset";
            yield return "Editor/AdventureWorkspace.asset";
            if (menu)
            {
                yield return BootstrapSetup.PanelPath("UI");
                yield return BootstrapSetup.ThemePath("UI");
            }
            if (template == GameTemplate.PuzzleRoom)
            {
                yield return "StateDefinitions.asset";
                yield return "SwitchRules.asset";
                yield return "DoorRules.asset";
            }
            if (template == GameTemplate.NpcDialogue)
            {
                yield return "Dialogue.asset";
                yield return "GuideRules.asset";
            }
        }

        internal static string Description(GameTemplate template) => template switch
        {
            GameTemplate.PuzzleRoom => "Minimal and Default locked for visuals, input and feedback. New Game: click Door, Switch, Door.",
            GameTemplate.NpcDialogue => "Minimal and Default locked for visuals, input and dialogue. New Game: click Guide, close and click again.",
            _ => "Empty gameplay. Open Entry to add your own objects."
        };

        internal static CommandResult<GameConfig> Create(string parent, string name, GameTemplate template,
            Setup2DMode devices = Setup2DMode.Minimal, SetupUIMode ui = SetupUIMode.Default) =>
            GameSetup.CreateChecked(parent, name, true, devices: devices, ui: ui, template: template);

        private readonly string folder;
        private readonly List<string> changes;
        private readonly Action<string> beforeWrite;
        private readonly List<Action<Transform>> objects = new();
        private readonly ContentConfig content;

        private GameTemplates(string folder, List<string> changes, Action<string> beforeWrite, ContentConfig content)
        {
            this.folder = folder;
            this.changes = changes;
            this.beforeWrite = beforeWrite;

            this.content = content;
        }

        internal static void Apply(GameTemplate template, GameConfig game, string folder, string path,
            List<string> changes, Action<string> beforeWrite)
        {
            var writer = new GameTemplates(folder, changes, beforeWrite, game.ContentConfig);
            if (template == GameTemplate.PuzzleRoom)
                PuzzleRoomTemplate.Populate(writer);
            else
                NpcDialogueTemplate.Populate(writer);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                var root = ObjectAuthoring.GetGameplayRoot(scene, game.EntrySceneId);
                foreach (var create in writer.objects)
                    create(root);
                beforeWrite(path);
                if (!EditorSceneManager.SaveScene(scene, path))
                    throw new InvalidOperationException("Could not save template objects.");
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        internal void Assign(ScriptableObject asset, string file, string field)
        {
            string path = folder + "/" + file;
            beforeWrite(path);
            GameSetup.CreateAsset(asset, path, changes);
            AssetDatabase.SaveAssetIfDirty(asset);
            var result = new ContentAssignment(content, field).Assign(asset);
            if (result.Status != CommandStatus.Success)
                throw new InvalidOperationException(result.Diagnostic?.Message ?? result.Step);
        }

        [Serializable]
        private class RuleData
        {
            public string ruleSetId;
            public string ownerObjectId;
            public TriggerBinding[] triggerBindings;
        }

        internal void Add(string name, float x, Color color, params InteractionRule[] rules) =>
            objects.Add(root => CreateObject(root, name, x, color, rules));

        private void CreateObject(Transform root, string name, float x, Color color, InteractionRule[] rules)
        {
            string path = $"{folder}/{name}Rules.asset";
            beforeWrite(path);
            GameSetup.EnsureAvailable(path);
            var obj = new GameObject(name);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(obj, root.gameObject.scene);
            obj.transform.SetParent(root, false);
            obj.transform.localPosition = Vector3.right * x;
            var renderer = obj.AddComponent<SpriteRenderer>();
            renderer.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            if (!renderer.sprite)
                throw new InvalidOperationException("Missing built-in UI sprite.");
            renderer.color = color;
            obj.transform.localScale = Vector3.one * (1.6f / renderer.sprite.bounds.size.x);
            obj.AddComponent<BoxCollider2D>().size = renderer.sprite.bounds.size;
            var owner = ObjectAuthoring.Register(obj, obj.scene);
            var set = RuleAuthoring.Create(owner, path);
            changes.Add(path);
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RuleData
            {
                ruleSetId = set.RuleSetId,
                ownerObjectId = owner.InstanceId,
                triggerBindings = new[] { new TriggerBinding(InteractionTrigger.Click, null, rules),
                    new TriggerBinding(InteractionTrigger.UseItem, null) }
            }), set);
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssetIfDirty(set);
        }
    }
}
