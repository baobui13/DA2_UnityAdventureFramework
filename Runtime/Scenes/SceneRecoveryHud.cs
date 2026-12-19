using System;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class SceneRecoveryHud : IDisposable
    {
        private readonly SceneCoordinator coordinator;
        private readonly VisualElement panel;
        private readonly Label message;

        internal SceneRecoveryHud(UIDocument document, SceneCoordinator coordinator)
        {
            this.coordinator = coordinator;
            panel = new VisualElement { name = "adventure-scene-menu" };
            panel.AddToClassList("adventure-block-world");
            message = new Label { name = "adventure-scene-message" };
            panel.Add(message);
            panel.Add(new Button(() =>
            {
                if (coordinator.TryNewGame())
                    panel.style.display = DisplayStyle.None;
            }) { text = "New Game", name = "adventure-new-game" });
            var menu = new Button(() =>
            {
                if (coordinator.TryReturnToMenu())
                    panel.style.display = DisplayStyle.None;
            }) { text = "Return to Menu", name = "adventure-return-menu" };
            panel.Add(menu);
            document.rootVisualElement.Add(panel);
            coordinator.Finished += Refresh;
            Refresh(default);
        }

        private void Refresh(SessionView view)
        {
            panel.style.display = view.Status is SessionStatus.Menu or SessionStatus.Faulted ? DisplayStyle.Flex : DisplayStyle.None;
            message.text = coordinator.LastError ?? string.Empty;
            panel.Q<Button>("adventure-return-menu").style.display =
                view.Status == SessionStatus.Faulted ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public void Dispose()
        {
            coordinator.Finished -= Refresh;
            panel.RemoveFromHierarchy();
        }
    }
}
