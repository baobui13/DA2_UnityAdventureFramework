using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class SceneRecoveryHud : IDisposable
    {
        private readonly AdventureBootstrap bootstrap;
        private readonly SceneCoordinator coordinator;
        private readonly VisualElement panel;
        private readonly Button toggle;
        private readonly Button newGame;
        private readonly Button returnMenu;
        private readonly Label message;
        private readonly SaveSlotHud slots;
        private SessionStatus renderedStatus;
        private bool openInGame;

        internal SceneRecoveryHud(UIDocument document, AdventureBootstrap bootstrap, SceneCoordinator coordinator)
        {
            this.bootstrap = bootstrap;
            this.coordinator = coordinator;
            toggle = new Button(() =>
            {
                openInGame = !openInGame;
                slots?.Cancel();
                Refresh(bootstrap.Session.Read());
            }) { text = "Save / Load", name = "adventure-slot-toggle" };
            toggle.AddToClassList(InventoryHud.BlockingClass);
            toggle.style.position = Position.Absolute;
            toggle.style.top = 12;
            toggle.style.left = 12;
            document.rootVisualElement.Add(toggle);

            panel = new ScrollView { name = "adventure-scene-menu", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            panel.AddToClassList(InventoryHud.BlockingClass);
            panel.style.position = Position.Absolute;
            panel.style.left = 12;
            panel.style.width = 380;
            panel.style.maxWidth = Length.Percent(90);
            panel.style.maxHeight = Length.Percent(85);
            panel.style.paddingTop = 8;
            panel.style.paddingBottom = 8;
            panel.style.paddingLeft = 8;
            panel.style.paddingRight = 8;
            panel.style.backgroundColor = new Color(.12f, .14f, .17f, .96f);
            panel.style.color = Color.white;

            message = new Label { name = "adventure-scene-message" };
            message.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(message);
            newGame = new Button(() =>
            {
                if (coordinator.TryNewGame())
                {
                    openInGame = false;
                    panel.style.display = DisplayStyle.None;
                }
            }) { text = "New Game", name = "adventure-new-game" };
            panel.Add(newGame);
            returnMenu = new Button(() =>
            {
                if (coordinator.TryReturnToMenu())
                    panel.style.display = DisplayStyle.None;
            }) { text = "Return to Menu", name = "adventure-return-menu" };
            panel.Add(returnMenu);
            if (bootstrap.Saves != null)
                slots = new SaveSlotHud(bootstrap, coordinator, panel, () => openInGame = true);

            document.rootVisualElement.Add(panel);
            coordinator.Finished += Refresh;
            bootstrap.LoadFinished += ReportLoad;
            Refresh(bootstrap.Session.Read());
        }

        internal void Tick()
        {
            var view = bootstrap.Session.Read();
            if (view.Status != renderedStatus)
                Refresh(view);
        }

        private void ReportLoad(SaveResult result) => slots?.Report(result);

        private void Refresh(SessionView _)
        {
            var status = bootstrap.Session.Read().Status;
            renderedStatus = status;
            bool show = status is SessionStatus.Menu or SessionStatus.Faulted ||
                openInGame && status is (SessionStatus.Ready or SessionStatus.Busy);
            panel.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            panel.style.top = status == SessionStatus.Ready ? 42 : 12;
            toggle.style.display = slots != null && status == SessionStatus.Ready ? DisplayStyle.Flex : DisplayStyle.None;
            toggle.text = openInGame ? "Close slots" : "Save / Load";
            message.text = coordinator.LastError ?? string.Empty;
            message.style.display = string.IsNullOrEmpty(message.text) ? DisplayStyle.None : DisplayStyle.Flex;
            newGame.style.display = status is SessionStatus.Menu or SessionStatus.Faulted ? DisplayStyle.Flex : DisplayStyle.None;
            returnMenu.style.display = status == SessionStatus.Faulted ? DisplayStyle.Flex : DisplayStyle.None;
            slots?.Refresh(status, show);
        }

        public void Dispose()
        {
            coordinator.Finished -= Refresh;
            bootstrap.LoadFinished -= ReportLoad;
            toggle.RemoveFromHierarchy();
            panel.RemoveFromHierarchy();
        }
    }
}
