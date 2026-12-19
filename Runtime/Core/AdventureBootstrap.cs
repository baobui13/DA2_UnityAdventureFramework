using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    [DisallowMultipleComponent]
    public sealed class AdventureBootstrap : MonoBehaviour
    {
        [SerializeField] private string gameplayPressBinding = "<Mouse>/leftButton";
        [SerializeField] private GameCatalog catalog;
        [SerializeField] private LayerMask gameplayLayers = ~0;
        internal static Func<string, LoadSceneParameters, AsyncOperation> PreviewLoader { get; set; }
        public GameCatalog Catalog => catalog;

        private InputAction input;
        private InputAction release;
        private Mouse gestureMouse;
        private InputAction escape;
        private PointerRouter router;
        private InventoryHud hud;
        private AudioVolumeHud audioHud;
        private UIDocument inventoryDocument;
        private SceneRecoveryHud recoveryHud;
        private InteractionRunner runner;
        private SceneObjectRegistry interactionRegistry;
        private readonly AnimationPresentation animationPresentation = new();
        public AdventureAudio Audio { get; private set; }
        public AdventureSessionState State { get; private set; }
        public SceneCoordinator Scenes { get; private set; }
        public event Action<InteractionResult> InteractionResolved;
        public event Action<RuleAction, long> CueEmitted;

        public void ConfigureInteractions(StateCatalog catalog, UIDocument inventoryDocument = null)
        {
            if (Current != this || State != null)
                throw new InvalidOperationException("Configure interactions once on the active Bootstrap.");
            if (inventoryDocument && inventoryDocument.rootVisualElement == null)
                throw new InvalidOperationException("Enable the inventory document before configuring interactions.");
            State = new AdventureSessionState(Session, catalog);
            this.inventoryDocument = inventoryDocument;
            State.Changed += BindPresentation;
            if (inventoryDocument)
                hud = new InventoryHud(inventoryDocument, State);
            if (this.catalog && this.catalog.Audio)
            {
                Audio = new AdventureAudio(transform, this.catalog.GameId, this.catalog.Audio);
                if (inventoryDocument)
                    audioHud = new AudioVolumeHud(inventoryDocument.rootVisualElement, Audio);
            }
            runner = new InteractionRunner(State, (cue, epoch, targetId) =>
            {
                if (cue.Kind == ActionKind.PlayAnimation)
                    animationPresentation.Emit(cue.Args.Operand, cue.Args.Text, epoch, State.Snapshot);
                if (cue.Kind == ActionKind.PlayAudio && Audio != null)
                {
                    Transform target = interactionRegistry != null && interactionRegistry.TryGet(targetId, out var identity)
                        ? identity.transform : null;
                    Audio.Emit(cue.Args.Operand, epoch, cue.Args.GlobalAfterTransition, target);
                }
                if (cue.Kind == ActionKind.ShowFeedback)
                    hud?.ShowFeedback(cue.Args.Text);
                CueEmitted?.Invoke(cue, epoch);
            });
            router = new PointerRouter(State, hud, DispatchPointerInteraction);
        }

        public SceneCoordinator ConfigureScenes(SceneId entry, IEnumerable<KeyValuePair<SceneId, string>> locations,
            LayerMask layers, Func<string, LoadSceneParameters, AsyncOperation> previewLoader = null)
        {
            if (Current != this || State == null || Scenes != null)
                throw new InvalidOperationException("Configure scenes once after configuring interactions.");

            Scenes = new SceneCoordinator(this, entry, locations, layers, previewLoader);
            if (inventoryDocument)
            {
                recoveryHud = new SceneRecoveryHud(inventoryDocument, Scenes);
                audioHud?.BringToFront();
            }
            return Scenes;
        }

        private void DispatchPointerInteraction(InteractionRequest request)
        {
            var sourceRunner = runner;
            var result = TryInteract(request);
            try
            {
                if (InteractionResolved != null)
                    InteractionResolved.Invoke(result);
                else if (result.Status == InteractionStatus.Accepted && Scenes == null)
                    sourceRunner.CompleteTransition(result, false);
            }
            catch (Exception error)
            {
                if (result.Status == InteractionStatus.Accepted && Scenes == null)
                    sourceRunner.CompleteTransition(result, false);
                Debug.LogException(error, this);
            }
        }

        public void BindInteractionScene(Camera camera, SceneObjectRegistry registry, LayerMask layers, float planeZ = 0)
        {
            if (router == null)
                throw new InvalidOperationException("Configure interactions before binding a scene.");
            interactionRegistry = registry;
            router.Bind(camera, registry, layers, planeZ);
            // The same registry can be rebound after its gameplay root was temporarily deactivated.
            animationPresentation.Clear();
            BindPresentation(State.Snapshot, State.Selection);
        }

        public InteractionResult TryInteract(InteractionRequest request)
        {
            if (router == null)
                return new InteractionResult(InteractionStatus.InvalidRequest);
            var view = Session.Read();
            if (request.SceneEpoch != view.SceneEpoch)
                return new InteractionResult(InteractionStatus.StaleTarget);
            if (view.Status != SessionStatus.Ready || State.IsInteractionModal)
                return new InteractionResult(InteractionStatus.Busy);
            var result = router.TryGetInteractable(request.TargetId, out var binding)
                ? runner.TryInteract(request, binding.RuleSet) : new InteractionResult(InteractionStatus.StaleTarget);
            if (result.Status == InteractionStatus.Accepted)
                Scenes?.Accept(result);
            BindAnimation();
            return result;
        }

        public void SetInteractionModal(bool blocked) => router?.SetModal(blocked);

        private void BindPresentation(SessionSnapshot snapshot, SessionSelection _)
        {
            if (interactionRegistry?.SceneId == snapshot.SceneId)
            {
                interactionRegistry.ApplyPresentation(snapshot);
                if (interactionRegistry.IsActive)
                    Audio?.Bind(snapshot.SceneId, Session.Read().SceneEpoch);
            }
            // Epoch changes restore immediately. Within an interaction, cue dispatch takes precedence
            // over the stable pose for that target until the cue finishes.
            if (!animationPresentation.IsBoundTo(interactionRegistry, Session.Read().SceneEpoch))
                BindAnimation();
        }

        private void BindAnimation()
        {
            if (State != null)
            {
                var view = Session.Read();
                if (view.Status is SessionStatus.Ready or SessionStatus.Busy)
                    animationPresentation.Bind(interactionRegistry, State.Snapshot, view.SceneEpoch);
                else
                    animationPresentation.Clear();
            }
        }

        private void LateUpdate()
        {
            router?.Dispatch();
            BindAnimation();
            animationPresentation.Tick();
            if (Audio != null)
            {
                if (Session.Read().Status is SessionStatus.Menu or SessionStatus.Faulted)
                    Audio.ClearScene();
                Audio.Tick(Time.unscaledDeltaTime);
            }
        }

        // A successful handoff requires the active destination. The caller may retry after binding it.
        public InteractionResult CompleteInteractionTransition(InteractionResult accepted, bool prepared)
        {
            if (Scenes != null)
                return new InteractionResult(InteractionStatus.InvalidRequest, accepted?.RuleId,
                    diagnostic: "The scene coordinator owns this transition.");

            if (prepared && accepted?.Status == InteractionStatus.Accepted &&
                (interactionRegistry?.SceneId != accepted.Destination || !interactionRegistry.IsActive))
                return new InteractionResult(InteractionStatus.InvalidRequest, accepted.RuleId,
                    diagnostic: "Bind the active destination registry before completing the transition.");

            return runner?.CompleteTransition(accepted, prepared) ?? new InteractionResult(InteractionStatus.InvalidRequest);
        }

        internal InteractionResult CompleteCoordinatedTransition(InteractionResult accepted) =>
            runner.CompleteTransition(accepted, prepared: true, holdGate: true);

        internal void ResetAudioOneShots() =>
            Audio?.Bind(State.Snapshot.SceneId, Session.Read().SceneEpoch, resetOneShots: true);

        internal void CancelCoordinatedTransition(InteractionResult accepted) =>
            runner.CompleteTransition(accepted, prepared: false, holdGate: true);

        public static AdventureBootstrap Current { get; private set; }
        public SessionGate Session { get; private set; }

        // The input router applies HUD and target rules before starting a gameplay operation.
        public event Action<long> GameplayPressed;
        public event Action<Scene> SceneLoaded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSession()
        {
            SceneManager.sceneLoaded -= DispatchSceneLoaded;
            if (Current)
                Current.Release();
            Current = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitializeLoadedBootstrap()
        {
            foreach (AdventureBootstrap bootstrap in FindObjectsByType<AdventureBootstrap>(FindObjectsSortMode.InstanceID))
                if (bootstrap.isActiveAndEnabled)
                {
                    bootstrap.Initialize();
                    bootstrap.StartCatalog();
                }
        }

        private void OnEnable()
        {
            if (Application.isPlaying)
                Initialize();
        }

        private void Start() => StartCatalog();

        private void StartCatalog()
        {
            if (Current != this || !catalog || State != null)
                return;

            if (catalog.ArtifactSchema != GameCatalog.CurrentSchema)
            {
                Debug.LogError("[CATALOG_SCHEMA] Regenerate the Game Catalog.", this);
                return;
            }

            var document = GetComponent<UIDocument>();
            if (document && document.rootVisualElement == null)
                return;

            ConfigureInteractions(catalog.CreateStateCatalog(), document);
            var coordinator = ConfigureScenes(catalog.EntrySceneId,
                catalog.Scenes.Select(scene => new KeyValuePair<SceneId, string>(scene.SceneId, scene.Path)),
                gameplayLayers, PreviewLoader);
            if (!document)
                coordinator.TryNewGame();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused)
                return;
            Audio?.SaveSettings();
            gestureMouse = null;
            router?.CancelInput();
        }

        private void OnDisable() => Release();
        private void OnDestroy() => Release();

        private void Initialize()
        {
            if (Current == this)
                return;

            if (Current)
            {
                Debug.LogError("[DUPLICATE_BOOTSTRAP] Only one Adventure Bootstrap may be active.", this);
                enabled = false;
                return;
            }

            Current = this;
            Session = new SessionGate();
            SceneManager.sceneLoaded += DispatchSceneLoaded;
            input = new InputAction("Gameplay Press", InputActionType.Button, gameplayPressBinding);
            input.performed += OnGameplayPress;
            input.Enable();
            // A device reset can cancel a button action without performing a release.
            release = new InputAction("Gameplay Release", InputActionType.Button, gameplayPressBinding, "Press(behavior=1)");
            release.performed += OnGameplayRelease;
            release.Enable();
            escape = new InputAction("Clear Inventory Selection", InputActionType.Button, "<Keyboard>/escape");
            escape.performed += OnEscape;
            escape.Enable();
        }

        private void Release()
        {
            if (Current != this)
                return;

            Current = null;
            SceneManager.sceneLoaded -= DispatchSceneLoaded;
            Session?.Close();
            recoveryHud?.Dispose();
            recoveryHud = null;
            Scenes?.Dispose();
            Scenes = null;
            inventoryDocument = null;
            audioHud?.Dispose();
            audioHud = null;
            Audio?.Dispose();
            Audio = null;
            hud?.Dispose();
            hud = null;
            router = null;
            runner = null;
            if (State != null)
                State.Changed -= BindPresentation;
            State = null;
            animationPresentation.Clear();
            interactionRegistry = null;
            InteractionResolved = null;
            CueEmitted = null;
            gestureMouse = null;
            release?.Dispose();
            release = null;
            escape?.Dispose();
            escape = null;
            GameplayPressed = null;
            SceneLoaded = null;
            if (input != null)
            {
                input.performed -= OnGameplayPress;
                input.Dispose();
                input = null;
            }
        }

        private void OnGameplayRelease(InputAction.CallbackContext context)
        {
            if (router == null || context.control.device is not Mouse mouse || mouse != gestureMouse)
                return;
            gestureMouse = null;
            router.Release(mouse.position.ReadValue());
        }

        private void OnEscape(InputAction.CallbackContext _) => router?.Escape();

        private void OnGameplayPress(InputAction.CallbackContext context)
        {
            if (router != null)
            {
                if (context.control.device is Mouse mouse)
                {
                    gestureMouse = mouse;
                    router.Press(mouse.position.ReadValue());
                }
                return;
            }
            var view = Session.Read();
            if (view.Status == SessionStatus.Ready)
                GameplayPressed?.Invoke(view.SceneEpoch);
        }

        private static void DispatchSceneLoaded(Scene scene, LoadSceneMode _)
        {
            var owner = Current;
            var observers = owner ? owner.SceneLoaded : null;
            if (observers == null)
                return;

            foreach (Action<Scene> observer in observers.GetInvocationList())
                try { observer(scene); }
                catch (Exception error) { Debug.LogException(error, owner); }
        }
    }
}
