using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class AudioVolumeHud
    {
        private readonly VisualElement container = new();

        internal AudioVolumeHud(VisualElement root, AdventureAudio audio)
        {
            container.name = "adventure-audio";
            container.AddToClassList(InventoryHud.BlockingClass);
            container.style.position = Position.Absolute;
            container.style.top = 12;
            container.style.right = 12;
            container.style.alignItems = Align.FlexEnd;

            var panel = new VisualElement { name = "adventure-audio-settings" };
            panel.style.display = DisplayStyle.None;
            panel.style.width = 220;
            panel.style.paddingLeft = 8;
            panel.style.paddingRight = 8;
            panel.style.paddingBottom = 6;
            panel.style.backgroundColor = new Color(.12f, .14f, .17f, .96f);
            panel.style.color = new StyleColor(Color.white);

            AddSlider("Master", AudioVolume.Master);
            AddSlider("Music", AudioVolume.Music);
            AddSlider("Ambience", AudioVolume.Ambience);
            AddSlider("SFX", AudioVolume.Sfx);

            var toggle = new Button(() =>
            {
                bool open = panel.style.display.value == DisplayStyle.None;
                panel.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                if (!open)
                    audio.SaveSettings();
            }) { text = "Audio", name = "adventure-audio-toggle" };

            container.Add(toggle);
            container.Add(panel);
            root.Add(container);

            void AddSlider(string label, AudioVolume control)
            {
                var slider = new Slider(label, 0, 1) { name = $"adventure-volume-{control}" };
                slider.SetValueWithoutNotify(audio.GetVolume(control));
                slider.RegisterValueChangedCallback(change => audio.SetVolume(control, change.newValue));
                panel.Add(slider);
            }
        }

        internal void BringToFront() => container.BringToFront();

        internal void Dispose() => container.RemoveFromHierarchy();
    }
}
