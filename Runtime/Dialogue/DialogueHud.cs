using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class DialogueHud
    {
        private readonly DialogueSession session;
        private readonly VisualElement overlay = new() { name = "adventure-dialogue" };
        private readonly VisualElement panel = new();
        private readonly Label message = new();
        private DialogueView rendered;

        internal DialogueHud(VisualElement root, DialogueSession session)
        {
            this.session = session;
            overlay.style.position = Position.Absolute;
            overlay.style.left = overlay.style.right = overlay.style.top = overlay.style.bottom = 0;
            overlay.style.justifyContent = Justify.Center;
            overlay.style.alignItems = Align.Center;
            overlay.style.backgroundColor = new Color(0, 0, 0, 0.65f);
            overlay.style.display = DisplayStyle.None;
            panel.style.width = Length.Percent(82);
            panel.style.maxWidth = 560;
            panel.style.maxHeight = Length.Percent(85);
            panel.style.paddingTop = panel.style.paddingBottom = panel.style.paddingLeft = panel.style.paddingRight = 16;
            panel.style.backgroundColor = new Color(0.12f, 0.15f, 0.16f);
            panel.style.color = Color.white;
            overlay.Add(panel);
            root.Add(overlay);
        }

        internal void Tick()
        {
            var view = session.View;
            if (ReferenceEquals(view, rendered))
                return;

            rendered = view;
            overlay.style.display = view == null ? DisplayStyle.None : DisplayStyle.Flex;
            panel.Clear();
            message.text = "";
            if (view == null)
                return;

            overlay.BringToFront();
            if (!string.IsNullOrWhiteSpace(view.Node.Speaker))
                panel.Add(new Label(view.Node.Speaker) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            panel.Add(new Label(view.Node.Text) { style = { whiteSpace = WhiteSpace.Normal } });
            var options = new ScrollView();
            panel.Add(options);
            foreach (var choice in view.Choices)
                AddButton(choice.Label, () => session.TryChoose(view, choice.ChoiceId));

            if (view.Node.Choices.Count == 0)
                AddButton(view.Node.Next == DialogueDefinition.End ? "End conversation" : "Continue",
                    () => session.TryContinue(view));
            if (view.Node.CanClose)
                AddButton("Close", () => session.TryClose(view));
            panel.Add(message);

            void AddButton(string label, System.Func<DialogueStatus> select)
            {
                var button = new Button(() =>
                {
                    var result = select();
                    Tick();
                    if (result is DialogueStatus.Failed or DialogueStatus.Unavailable)
                        message.text = "This choice is unavailable.";
                }) { text = label };
                button.style.whiteSpace = WhiteSpace.Normal;
                button.style.color = new Color(0.10f, 0.13f, 0.14f);
                button.SetEnabled(view.CanAct);
                options.Add(button);
            }
        }

        internal void Dispose() => overlay.RemoveFromHierarchy();
    }
}
