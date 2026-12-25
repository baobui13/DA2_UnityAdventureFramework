using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class SetupReport
    {
        internal enum State { Unchecked, Pass, Warning, Error }
        internal State Structure, Source, UI, Catalog;
        private readonly List<string> messages = new();
        internal IReadOnlyList<AdventureDiagnostic> Diagnostics { get; private set; } = Array.Empty<AdventureDiagnostic>();
        internal string Details => string.Join("\n", messages);

        private State Inspect(Func<State> check)
        {
            try { return check(); }
            catch (Exception error)
            {
                messages.Add(error.Message);
                return State.Error;
            }
        }

        internal static SetupReport Check(GameConfig game)
        {
            var report = new SetupReport();
            if (!game || !AssetDatabase.Contains(game))
                return report;
            report.Structure = report.Inspect(() =>
            {
                if (EditorUtility.IsDirty(game))
                    throw new InvalidOperationException("Save GameConfig before checking.");
                var structure = GameSetup.Open(game);
                if (structure.Diagnostic != null)
                    report.messages.Add(structure.Diagnostic.Code + ": " + structure.Diagnostic.Message);
                return structure.Status == CommandStatus.Success ? State.Pass : State.Error;
            });
            report.Source = report.Inspect(() =>
            {
                SetupRepair.Inspect(GameSetup.ResolveEntry(game), scene =>
                {
                    var entry = SetupRepair.Entry(scene, game.EntrySceneId);
                    var root = entry.GameplayRoot.transform;
                    if (!SetupRepair.Device<Camera>(scene, root))
                        report.messages.Add("SETUP_CAMERA_MISSING");
                    if (!SetupRepair.Device<AudioListener>(scene, root))
                        report.messages.Add("SETUP_LISTENER_MISSING");
                    AdventureSceneContent.GetStagedCamera(entry);
                });
                return State.Pass;
            });
            report.UI = report.Inspect(() =>
            {
                var state = State.Pass;
                SetupRepair.Inspect(AssetDatabase.GetAssetPath(game.BootstrapScene), scene =>
                {
                    var bootstrap = SetupRepair.Components<AdventureBootstrap>(scene).Single();
                    var document = SetupRepair.Components<UIDocument>(scene).SingleOrDefault();
                    if (!bootstrap.isActiveAndEnabled)
                        throw new InvalidOperationException("Activate Bootstrap.");
                    if (!document && game.SetupUI != SetupUIMode.Default)
                        return;
                    if (!document)
                        throw new InvalidOperationException("SETUP_UI_MISSING: Add a document to Bootstrap.");
                    if (document.gameObject != bootstrap.gameObject || !document.isActiveAndEnabled)
                        throw new InvalidOperationException("SETUP_UI_INVALID: Enable the document on Bootstrap.");
                    if (!document.panelSettings || !GameCatalogCompiler.IsRuntimeAssetPath(AssetDatabase.GetAssetPath(document.panelSettings)))
                        throw new InvalidOperationException("SETUP_PANEL_MISSING: Assign a runtime panel.");
                    if (!document.panelSettings.themeStyleSheet)
                    {
                        if (game.SetupUI != SetupUIMode.Legacy)
                            throw new InvalidOperationException("SETUP_THEME_MISSING: Check the panel theme.");
                        state = State.Warning;
                        report.messages.Add("Check the legacy panel theme.");
                    }
                    if (game.SetupUI == SetupUIMode.SelfManaged)
                    {
                        state = State.Warning;
                        report.messages.Add("SETUP_UI_MODE_MISMATCH: Bootstrap will show the menu.");
                    }
                });
                return state;
            });
            if (report.Structure == State.Pass && report.Source == State.Pass && report.UI != State.Error)
                report.Inspect(() =>
                {
                    var validation = GameCatalogCompiler.Verify(game, null, out var fingerprint);
                    report.Diagnostics = validation.Diagnostics.OrderByDescending(item => item.Severity)
                        .ThenBy(item => item.SourceLocator, StringComparer.Ordinal)
                        .ThenBy(item => item.Code, StringComparer.Ordinal).ToArray();
                    report.messages.AddRange(report.Diagnostics.Select(item => item.Code + ": " + item.Message));
                    if (validation.Diagnostics.Any(item => item.Severity == AdventureSeverity.Error &&
                        item.Code != "CATALOG_MISSING" && item.Code != "CATALOG_STALE" && item.Code != "CATALOG_DIRTY"))
                        return State.Unchecked;
                    if (!string.IsNullOrEmpty(fingerprint))
                        report.Catalog = State.Pass;
                    else if (validation.Diagnostics.Any(item => item.Code.StartsWith("CATALOG_", StringComparison.Ordinal)))
                        report.Catalog = State.Error;
                    return report.Catalog;
                });
            return report;
        }

        public override string ToString() =>
            $"Structure: {Structure} · Entry: {Source} · UI: {UI} · Catalog: {Catalog}\n{Details}";
    }
}
