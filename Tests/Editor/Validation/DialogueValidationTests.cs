using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed partial class GameValidationTests
    {
        [Test]
        public void DialogueAssetDiagnosticsLocateMissingDuplicateEditorOnlyAndBrokenGraphs()
        {
            AssetDatabase.CreateFolder(folder, "Editor");
            var first = Dialogue("shared", folder + "/Shared.asset");
            var duplicate = Dialogue("shared", folder + "/Duplicate.asset");
            var editorOnly = Dialogue("editor-only", folder + "/Editor/Hidden.asset");
            var subAsset = Dialogue("broken", invalidNext: "gone");
            AssignDialogues(null, first, duplicate, editorOnly, subAsset);

            var report = GameValidator.Validate(game);
            Assert.That(report.HasErrors, Is.True);
            var missing = report.Diagnostics.Single(item => item.Code == "DIALOGUE_DEFINITION_MISSING");
            Assert.That(missing.SourceLocator, Is.EqualTo(AssetDatabase.GetAssetPath(game.ContentConfig)));
            Assert.That(missing.Message, Does.Contain("slot 1"));
            Assert.That(report.Diagnostics.Single(item => item.Code == "DIALOGUE_ID_DUPLICATE").SourceLocator,
                Does.StartWith(AssetDatabase.GetAssetPath(duplicate) + " :: "));
            Assert.That(report.Diagnostics.Single(item => item.Code == "DIALOGUE_ASSET_UNAVAILABLE").SourceLocator,
                Does.StartWith(AssetDatabase.GetAssetPath(editorOnly) + " :: "));

            var graph = report.Diagnostics.Single(item => item.Code == "DIALOGUE_GRAPH_INVALID");
            Assert.That(graph.SubjectId, Is.EqualTo("entry"));
            Assert.That(graph.Message, Does.Contain("gone"));
            Assert.That(graph.FixAction, Is.Not.Empty);
            Assert.That(ValidationReport.CanLocate(graph), Is.True);

            var previous = Selection.objects;
            UnityEditor.Editor inspector = null;
            try
            {
                Assert.That(ValidationReport.OpenFix(graph), Is.True);
                Assert.That(Selection.activeObject, Is.EqualTo(subAsset));
                inspector = UnityEditor.Editor.CreateEditor(subAsset);
                Assert.That(inspector.CreateInspectorGUI().Query<PropertyField>().ToList().Any(field => field.label == "entry"), Is.True);
            }
            finally
            {
                if (inspector)
                    Object.DestroyImmediate(inspector);
                DialogueDefinitionInspector.OpenNode(subAsset, null);
                Selection.objects = previous;
            }
        }

        [Test]
        public void DialogueOperandsAreValidatedForDraftAssetsAndForEachRuleOwner()
        {
            var global = Dialogue("draft", folder + "/Draft.asset", ConditionKind.FlagEquals, "unknown-flag");
            var local = Dialogue("contextual", folder + "/Contextual.asset", ConditionKind.ObjectStateEquals, "");
            AssignDialogues(global, local);
            StartDialogue("BackDoor", "contextual");
            StartDialogue("BrassKey", "contextual");

            var issues = GameValidator.Validate(game).Diagnostics.Where(item => item.Code == "DIALOGUE_CHOICE_INVALID").ToArray();
            Assert.That(issues, Has.Length.EqualTo(2));
            var missingFlag = issues.Single(item => item.Message.Contains("unknown-flag"));
            Assert.That(missingFlag.SourceLocator, Does.StartWith(AssetDatabase.GetAssetPath(global) + " :: ").And.EndWith(" :: entry"));
            var self = issues.Single(item => item.SourceLocator.StartsWith(AssetDatabase.GetAssetPath(local)));
            var pickup = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
            Assert.That(self.Message, Does.Contain(pickup.OwnerObjectId));
            Assert.That(self.Message, Does.Contain("hint"));
        }

        [Test]
        public void DialogueFixFollowsMovedAssetAndDisablesDeletedTarget()
        {
            var subAsset = Dialogue("broken", invalidNext: "gone");
            AssignDialogues(subAsset);
            var issue = GameValidator.Validate(game).Diagnostics.Single(item => item.Code == "DIALOGUE_GRAPH_INVALID");
            var previous = Selection.objects;
            string moved = folder + "/RenamedContent.asset";
            try
            {
                Assert.That(AssetDatabase.MoveAsset(AssetDatabase.GetAssetPath(subAsset), moved), Is.Empty);
                Assert.That(ValidationReport.CanLocate(issue), Is.True);
                Assert.That(ValidationReport.OpenFix(issue), Is.True);
                Assert.That(Selection.activeObject, Is.EqualTo(subAsset));

                DialogueDefinitionInspector.OpenNode(subAsset, null);
                Selection.activeObject = game;
                Object.DestroyImmediate(subAsset, allowDestroyingAssets: true);
                AssetDatabase.SaveAssets();
                Assert.That(AssetDatabase.LoadMainAssetAtPath(moved), Is.EqualTo(game.ContentConfig));
                Assert.That(ValidationReport.CanLocate(issue), Is.False);
                Assert.That(ValidationReport.OpenFix(issue), Is.False);
                Assert.That(Selection.activeObject, Is.EqualTo(game));
            }
            finally
            {
                if (subAsset)
                    DialogueDefinitionInspector.OpenNode(subAsset, null);
                Selection.objects = previous;
            }
        }

        [Test]
        public void UnreachableChoicesMayKeepRetiredProgressWithoutRuntimeOperands()
        {
            var dialogue = Dialogue("archive", folder + "/Archive.asset", ConditionKind.FlagEquals, "removed-flag");
            AssignDialogues(dialogue);
            using var serialized = new SerializedObject(dialogue);
            var nodes = serialized.FindProperty("nodes");
            nodes.InsertArrayElementAtIndex(0);
            var entry = nodes.GetArrayElementAtIndex(0);
            entry.FindPropertyRelative("nodeId").stringValue = "entry";
            entry.FindPropertyRelative("text").stringValue = "Hello.";
            entry.FindPropertyRelative("choices").ClearArray();
            entry.FindPropertyRelative("next").stringValue = DialogueDefinition.End;
            var retired = nodes.GetArrayElementAtIndex(1);
            retired.FindPropertyRelative("nodeId").stringValue = "retired";
            retired.FindPropertyRelative("choices").GetArrayElementAtIndex(0)
                .FindPropertyRelative("progressId").stringValue = "previous-hint";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();

            var report = GameCatalogCompiler.Generate(game);
            AssertValid(report);
            Assert.That(report.Diagnostics.Single(item => item.Code == "DIALOGUE_CHOICE_INVALID").Severity,
                Is.EqualTo(AdventureSeverity.Warning));

            entry.FindPropertyRelative("next").stringValue = "retired";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var linked = GameValidator.Validate(game);
            Assert.That(linked.Diagnostics.Single(item => item.Code == "DIALOGUE_CHOICE_INVALID").Severity,
                Is.EqualTo(AdventureSeverity.Error));
        }

        [Test]
        public void DialogueRuleReportsMissingDefinitionAndNonTerminalAction()
        {
            StartDialogue("BrassKey", "unknown", enabled: false);
            StartDialogue("BackDoor", "unknown", appendAction: true);

            var report = GameValidator.Validate(game);
            var missing = report.Diagnostics.Single(item => item.Code == "DIALOGUE_RULE_TARGET_MISSING");
            Assert.That(missing.Severity, Is.EqualTo(AdventureSeverity.Warning));
            Assert.That(missing.SourceLocator, Is.EqualTo(folder + "/BrassKey.asset"));
            Assert.That(missing.FixAction, Does.Contain("Content Config"));
            var terminal = report.Diagnostics.Single(item => item.Code == "DIALOGUE_RULE_NOT_TERMINAL");
            Assert.That(terminal.Severity, Is.EqualTo(AdventureSeverity.Error));
            Assert.That(terminal.SourceLocator, Is.EqualTo(folder + "/BackDoor.asset"));
        }

        [Test]
        public void EditingSavedDialogueRequiresCatalogRegeneration()
        {
            var dialogue = Dialogue("caretaker", folder + "/Caretaker.asset");
            AssignDialogues(dialogue);
            StartDialogue("BackDoor", "caretaker");
            AssetDatabase.SaveAssets();
            using var serialized = new SerializedObject(dialogue);
            var nodes = serialized.FindProperty("nodes");
            nodes.arraySize = 2;
            var retired = nodes.GetArrayElementAtIndex(1);
            retired.FindPropertyRelative("nodeId").stringValue = "retired";
            retired.FindPropertyRelative("text").stringValue = "An unused line.";
            retired.FindPropertyRelative("next").stringValue = DialogueDefinition.End;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();

            var generated = GameCatalogCompiler.Generate(game);
            AssertValid(generated);
            var warning = generated.Diagnostics.Single(item => item.Code == "DIALOGUE_NODE_UNREACHABLE");
            Assert.That(warning.Severity, Is.EqualTo(AdventureSeverity.Warning));
            Assert.That(warning.SourceLocator, Does.StartWith(AssetDatabase.GetAssetPath(dialogue) + " :: ").And.EndWith(" :: retired"));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out string original));

            nodes.GetArrayElementAtIndex(0).FindPropertyRelative("text").stringValue = "A different greeting.";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();

            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Select(item => item.Code),
                Does.Contain("CATALOG_STALE"));
            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out string regenerated));
            Assert.That(regenerated, Is.Not.EqualTo(original));
        }

        private DialogueDefinition Dialogue(string id, string path = null, ConditionKind? kind = null, string operand = null,
            string invalidNext = null)
        {
            var definition = ScriptableObject.CreateInstance<DialogueDefinition>();
            definition.name = id;
            if (path == null)
                AssetDatabase.AddObjectToAsset(definition, game.ContentConfig);
            else
                AssetDatabase.CreateAsset(definition, path);

            using var serialized = new SerializedObject(definition);
            serialized.FindProperty("dialogueId").stringValue = id;
            serialized.FindProperty("entryNodeId").stringValue = "entry";
            var nodes = serialized.FindProperty("nodes");
            nodes.arraySize = 1;
            var node = nodes.GetArrayElementAtIndex(0);
            node.FindPropertyRelative("nodeId").stringValue = "entry";
            node.FindPropertyRelative("text").stringValue = "Hello.";
            node.FindPropertyRelative("canClose").boolValue = true;
            if (kind == null)
                node.FindPropertyRelative("next").stringValue = invalidNext ?? DialogueDefinition.End;
            else
            {
                var choices = node.FindPropertyRelative("choices");
                choices.arraySize = 1;
                var choice = choices.GetArrayElementAtIndex(0);
                choice.FindPropertyRelative("choiceId").stringValue = "hint";
                choice.FindPropertyRelative("label").stringValue = "Ask for a hint.";
                choice.FindPropertyRelative("next").stringValue = DialogueDefinition.End;
                var conditions = choice.FindPropertyRelative("conditions");
                conditions.arraySize = 1;
                var condition = conditions.GetArrayElementAtIndex(0);
                condition.FindPropertyRelative("kind").intValue = (int)kind;
                condition.FindPropertyRelative("operand").stringValue = operand;
                condition.FindPropertyRelative("objectState.value").stringValue = "Locked";
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            return definition;
        }

        private void AssignDialogues(params DialogueDefinition[] assets)
        {
            using var serialized = new SerializedObject(game.ContentConfig);
            var entries = serialized.FindProperty("dialogues");
            entries.arraySize = assets.Length;
            for (int index = 0; index < assets.Length; index++)
                entries.GetArrayElementAtIndex(index).objectReferenceValue = assets[index];
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        private void StartDialogue(string objectName, string id, bool enabled = true, bool appendAction = false)
        {
            var rules = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>($"{folder}/{objectName}.asset");
            using var serialized = new SerializedObject(rules);
            var rule = serialized.FindProperty("triggerBindings").GetArrayElementAtIndex(0)
                .FindPropertyRelative("rules").GetArrayElementAtIndex(0);
            rule.FindPropertyRelative("enabled").boolValue = enabled;
            rule.FindPropertyRelative("conditions").arraySize = 0;
            var actions = rule.FindPropertyRelative("actions");
            actions.arraySize = appendAction ? 2 : 1;
            var first = actions.GetArrayElementAtIndex(0);
            first.FindPropertyRelative("kind").intValue = (int)ActionKind.StartDialogue;
            first.FindPropertyRelative("args.operand").stringValue = id;
            if (appendAction)
            {
                var second = actions.GetArrayElementAtIndex(1);
                second.FindPropertyRelative("actionId").stringValue = "feedback";
                second.FindPropertyRelative("kind").intValue = (int)ActionKind.ShowFeedback;
                second.FindPropertyRelative("args.text").stringValue = "Goodbye";
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
