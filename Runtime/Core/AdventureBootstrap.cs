using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework
{
    [DisallowMultipleComponent]
    public sealed class AdventureBootstrap : MonoBehaviour
    {
        [SerializeField] private string gameplayPressBinding = "<Mouse>/leftButton";
        private InputAction input;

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
                    bootstrap.Initialize();
        }

        private void OnEnable()
        {
            if (Application.isPlaying)
                Initialize();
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
        }

        private void Release()
        {
            if (Current != this)
                return;

            Current = null;
            SceneManager.sceneLoaded -= DispatchSceneLoaded;
            Session?.Close();
            GameplayPressed = null;
            SceneLoaded = null;
            if (input != null)
            {
                input.performed -= OnGameplayPress;
                input.Dispose();
                input = null;
            }
        }

        private void OnGameplayPress(InputAction.CallbackContext _)
        {
            var view = Session.Read();
            if (view.Status == SessionStatus.Ready)
                GameplayPressed?.Invoke(view.SceneEpoch);
        }

        private static void DispatchSceneLoaded(Scene scene, LoadSceneMode _)
        {
            var owner = Current;
            if (owner && owner.Session != null)
                owner.SceneLoaded?.Invoke(scene);
        }
    }
}
