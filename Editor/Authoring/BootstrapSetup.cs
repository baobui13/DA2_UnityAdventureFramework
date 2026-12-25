using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal static class BootstrapSetup
    {
        internal static string ThemePath(string folder) => folder + "/AdventureTheme.tss";
        internal static string PanelPath(string folder) => folder + "/Panel.asset";

        internal static string CreatePanel(string folder, List<string> changes)
        {
            string themePath = ThemePath(folder);
            string panelPath = PanelPath(folder);
            GameSetup.EnsureAvailable(themePath);
            GameSetup.EnsureAvailable(panelPath);
            using (var stream = new FileStream(themePath, FileMode.CreateNew, FileAccess.Write))
            {
                changes.Add(themePath);
                using var writer = new StreamWriter(stream);
                writer.WriteLine("@import url(\"unity-theme://default\");");
            }
            AssetDatabase.ImportAsset(themePath, ImportAssetOptions.ForceSynchronousImport);
            var theme = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(themePath);
            if (!theme)
                throw new InvalidOperationException($"Unity could not import {themePath}.");

            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.themeStyleSheet = theme;
            GameSetup.CreateAsset(panel, panelPath, changes);
            panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);
            if (!panel || panel.themeStyleSheet != theme)
                throw new InvalidOperationException($"Check the theme reference in {panelPath}.");
            return panelPath;
        }

        internal static void Populate(string panelPath)
        {
            var root = new GameObject("Adventure Bootstrap", typeof(AdventureBootstrap), typeof(AudioSource));
            root.GetComponent<AudioSource>().playOnAwake = false;
            if (panelPath != null)
            {
                // NewScene(Single) can unload the panel created before opening Bootstrap.
                var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);
                if (!panel || !panel.themeStyleSheet)
                    throw new InvalidOperationException($"Cannot resolve {panelPath}.");
                root.AddComponent<UIDocument>().panelSettings = panel;
            }
        }
    }
}
