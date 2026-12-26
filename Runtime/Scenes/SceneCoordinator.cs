using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework
{
    public sealed class SceneCoordinator
    {
        private readonly AdventureBootstrap bootstrap;
        private readonly SessionGate gate;
        private readonly Scene bootstrapScene;
        private readonly Dictionary<SceneId, string> paths;
        private readonly SceneId entry;
        private readonly LayerMask layers;
        private readonly List<Scene> owned = new();
        private readonly Dictionary<string, AdventureSceneLoad> abandoned = new(StringComparer.OrdinalIgnoreCase);
        private AdventureSceneContent current;
        private AdventureSceneLoad pending;
        private Coroutine routine;
        private bool running;
        private bool disposed;

        public string LastError { get; private set; }
        public Scene CurrentScene => current?.Scene ?? default;
        public SceneObjectRegistry CurrentRegistry => current?.Registry;
        public event Action<SessionView> Finished;

        internal Func<Scene, bool> CheckReadiness { get; set; }
        internal Func<string, LoadSceneParameters, AsyncOperation> Load { get; set; }
        internal Func<Scene, AsyncOperation> Unload { get; set; } = scene => SceneManager.UnloadSceneAsync(scene);
        internal float TimeoutSeconds { get; set; } = 30;

        internal SceneCoordinator(AdventureBootstrap bootstrap, SceneId entry, IEnumerable<KeyValuePair<SceneId, string>> scenes,
            LayerMask layers, Func<string, LoadSceneParameters, AsyncOperation> load)
        {
            this.bootstrap = bootstrap;
            gate = bootstrap.Session;
            bootstrapScene = bootstrap.gameObject.scene;
            this.entry = entry;
            this.layers = layers;
            Load = load ?? SceneManager.LoadSceneAsync;
            paths = new Dictionary<SceneId, string>();
            var distinctPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in scenes)
                if (!bootstrap.State.Catalog.ContainsScene(pair.Key) || string.IsNullOrWhiteSpace(pair.Value) ||
                    !distinctPaths.Add(pair.Value) || !paths.TryAdd(pair.Key, pair.Value))
                    throw new ArgumentException("Scene locations need unique catalog IDs and asset paths.", nameof(scenes));

            if (!paths.ContainsKey(entry))
                throw new ArgumentException("The entry scene needs a location.", nameof(entry));
        }

        public bool TryNewGame()
        {
            if (disposed || running || !gate.TryBeginNewGame(out var operation))
                return false;

            var draft = bootstrap.State.BeginDraft(operation);
            if (draft == null || draft.SetScene(entry) != StateMutation.Success)
            {
                gate.TryRollback(operation);
                return false;
            }

            Start(Transition(draft, null));
            return true;
        }

        // The save layer resolves and validates content before submitting a snapshot for handoff.
        internal bool TryRestoreSnapshot(SessionSnapshot snapshot)
        {
            if (!gate.TryBeginRestore(out var operation))
                return false;

            if (TryRestoreSnapshot(snapshot, operation, null))
                return true;

            gate.TryRollback(operation);
            return false;
        }

        internal bool TryRestoreSnapshot(SessionSnapshot snapshot, SessionOperation operation, Action<bool, string> completed)
        {
            if (disposed || running || snapshot == null || !snapshot.BelongsTo(bootstrap.State.Catalog) ||
                !paths.ContainsKey(snapshot.SceneId) || !gate.Owns(operation))
                return false;

            var draft = bootstrap.State.BeginRestore(operation, snapshot);
            if (draft == null)
            {
                return false;
            }

            Start(Transition(draft, null, completed));
            return true;
        }

        public bool TryReturnToMenu()
        {
            if (disposed || running || gate.Read().Status != SessionStatus.Faulted || !gate.TryBeginNewGame(out var operation))
                return false;

            Start(RecoverMenu(operation));
            return true;
        }

        internal void Accept(InteractionResult plan)
        {
            if (!running && !disposed && gate.Owns(plan.Draft.Operation))
                Start(Transition(plan.Draft, plan));
        }

        private void Start(IEnumerator work)
        {
            running = true;
            LastError = null;
            routine = bootstrap.StartCoroutine(work);
        }

        private IEnumerator Transition(SessionDraft draft, InteractionResult plan, Action<bool, string> completed = null)
        {
            yield return null;
            var operation = draft.Operation;
            if (!gate.Owns(operation))
            {
                Finish(completed, false);
                yield break;
            }

            var source = current;
            Scene previousScene = source?.Scene ?? bootstrapScene;
            bool recovering = operation.PreviousStatus == SessionStatus.Faulted;
            bool reuse = !recovering && source != null && source.Registry.SceneId == draft.SceneId;
            AdventureSceneContent target = reuse ? source : null;
            Scene loaded = default;
            string error = null;

            if (recovering)
            {
                if (!ResetSceneBindings())
                    error = "Could not restore Bootstrap for recovery.";
                else
                {
                    foreach (var scene in owned.ToArray())
                        yield return Clean(scene);
                    if (owned.Count > 0)
                        error = "Could not unload all scenes before recovery.";
                }

                current = source = null;
                previousScene = bootstrapScene;
            }

            if (!reuse && error == null)
            {
                if (!paths.TryGetValue(draft.SceneId, out string path))
                    error = "No scene location exists for the requested Scene ID.";
                else
                {
                    foreach (var scene in owned.ToArray())
                        if (scene != previousScene && SamePath(scene.path, path))
                            yield return Clean(scene);

                    if (abandoned.TryGetValue(path, out var oldLoad) && oldLoad.IsDone)
                        abandoned.Remove(path);

                    try
                    {
                        if (abandoned.ContainsKey(path) || SceneManager.GetSceneByPath(path).isLoaded)
                            throw new InvalidOperationException($"A previous load of {path} still owns the scene.");

                        pending = new AdventureSceneLoad(path, Load);
                    }
                    catch (Exception exception) { error = exception.Message; }

                    if (pending != null)
                    {
                        float deadline = Time.realtimeSinceStartup + TimeoutSeconds;
                        while (!pending.IsDone && gate.Owns(operation) && Time.realtimeSinceStartup < deadline)
                            yield return null;

                        if (!pending.IsDone || !gate.Owns(operation))
                        {
                            error = $"Loading {path} did not finish for the current operation.";
                            abandoned[path] = pending;
                            pending.Abandon();
                        }
                        else
                        {
                            loaded = pending.Scene;
                            if (loaded.IsValid() && loaded.isLoaded)
                                owned.Add(loaded);
                            try { target = new AdventureSceneContent(loaded, draft.SceneId); }
                            catch (Exception exception) { error = exception.Message; }
                        }

                        pending = null;
                    }
                }
            }

            bool committed = false;
            if (error == null && gate.Owns(operation))
            {
                try
                {
                    var arrival = reuse ? null : target.ResolveArrival(plan?.DestinationPointId);
                    if (!reuse && source?.Root)
                    {
                        bootstrap.ReleaseSceneAnimation();
                        source.Root.SetActive(false);
                    }
                    if (!MakeActive(target.Scene))
                        throw new InvalidOperationException("Unity rejected the destination active scene.");
                    arrival?.Apply();
                    target.Root.SetActive(true);
                    if (!target.IsReady || (CheckReadiness != null && !CheckReadiness(target.Scene)) || !target.IsReady)
                        throw new InvalidOperationException("Destination readiness check failed.");
                    if (arrival.HasValue && !arrival.Value.IsReady)
                        throw new InvalidOperationException("Destination point changed during activation.");
                    bootstrap.StageInteractionScene(target.Camera, target.Registry, layers);
                    current = target;
                    if (plan == null)
                        committed = bootstrap.State.TryPublish(draft, clearSelection: true, advanceSceneEpoch: true);
                    else
                    {
                        var result = bootstrap.CompleteCoordinatedTransition(plan);
                        committed = result.Status == InteractionStatus.Committed;
                        if (committed && result.Diagnostic != null)
                            Debug.LogWarning($"[PRESENTATION_CUE] Rule '{result.RuleId}': {result.Diagnostic}", bootstrap);
                    }
                    if (!committed)
                        error = "The session rejected the scene commit.";
                }
                catch (Exception exception) { error = exception.Message; }
            }

            if (disposed)
                yield break;

            if (committed)
            {
                if (source != null && source != target)
                    yield return Clean(source.Scene);
                if (target.IsReady)
                    gate.TryCommitPublishedScene(operation);
                else
                    Fault(operation, "The committed scene lost readiness during cleanup.");
            }
            else
            {
                LastError = error ?? "The scene operation is no longer current.";
                if (loaded.IsValid() && loaded.isLoaded)
                    Isolate(loaded);
                current = source;
                bool restored = gate.Owns(operation) && Restore(previousScene, source);
                if (loaded.IsValid() && loaded.isLoaded)
                    yield return Clean(loaded);

                if (plan != null)
                    bootstrap.CancelCoordinatedTransition(plan);
                if (restored && (source == null ? SceneManager.GetActiveScene() == previousScene : source.IsReady))
                    gate.TryRollback(operation);
                else
                    Fault(operation, LastError);
            }

            Finish(completed, committed && gate.Read().Status == SessionStatus.Ready);
        }

        private IEnumerator RecoverMenu(SessionOperation operation)
        {
            yield return null;
            bool restored = ResetSceneBindings();
            if (restored)
                foreach (var scene in owned.ToArray())
                    yield return Clean(scene);

            if (restored && owned.Count == 0)
            {
                current = null;
                gate.TryReturnToMenu(operation);
            }
            else
                Fault(operation, "Could not restore a clean Bootstrap scene.");

            Finish();
        }

        private bool ResetSceneBindings()
        {
            bootstrap.ClearScenePresentation();
            foreach (var scene in owned)
                Isolate(scene);
            return Restore(bootstrapScene, null);
        }

        private bool Restore(Scene scene, AdventureSceneContent source)
        {
            try
            {
                if (!MakeActive(scene))
                    return false;
                if (source != null)
                    source.Root.SetActive(true);
                bootstrap.StageInteractionScene(source?.Camera, source?.Registry, layers);
                bootstrap.RerenderPresentation();
                return source == null || source.IsReady;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private IEnumerator Clean(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                owned.Remove(scene);
                yield break;
            }

            Isolate(scene);
            AsyncOperation cleanup = null;
            string message = null;
            try { cleanup = Unload(scene); }
            catch (Exception error) { message = error.Message; }

            if (cleanup != null)
            {
                float deadline = Time.realtimeSinceStartup + TimeoutSeconds;
                while (!cleanup.isDone && Time.realtimeSinceStartup < deadline)
                    yield return null;
            }

            if (scene.isLoaded)
                LastError = $"Could not unload {scene.path}. Gameplay remains isolated. {message}".TrimEnd();
            else
                owned.Remove(scene);
        }

        private static void Isolate(Scene scene)
        {
            if (scene.IsValid() && scene.isLoaded)
                foreach (var root in scene.GetRootGameObjects())
                    root.SetActive(false);
        }

        private void Fault(SessionOperation operation, string error)
        {
            LastError = error;
            ResetSceneBindings();
            current = null;
            gate.TryFault(operation);
        }

        internal string SceneLabel(SceneId id) =>
            paths.TryGetValue(id, out var path) ? System.IO.Path.GetFileNameWithoutExtension(path) : id.ToString();

        private void Finish(Action<bool, string> completed = null, bool committed = false)
        {
            routine = null;
            running = false;
            var view = gate.Read();
            if (completed != null)
                Notify(() => completed(committed, LastError));
            foreach (Action<SessionView> observer in Finished?.GetInvocationList() ?? Array.Empty<Delegate>())
                Notify(() => observer(view));
        }

        private void Notify(Action callback)
        {
            try { callback(); }
            catch (Exception error) { Debug.LogException(error, bootstrap); }
        }

        internal void Dispose()
        {
            disposed = true;
            if (routine != null)
                bootstrap.StopCoroutine(routine);
            pending?.Abandon();
            if (owned.Contains(SceneManager.GetActiveScene()))
                MakeActive(bootstrapScene);
            foreach (var scene in owned)
            {
                Isolate(scene);
                if (scene.IsValid() && scene.isLoaded && SceneManager.sceneCount > 1)
                    SceneManager.UnloadSceneAsync(scene);
            }
        }

        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool MakeActive(Scene scene) => scene.IsValid() && scene.isLoaded &&
            (SceneManager.GetActiveScene() == scene || SceneManager.SetActiveScene(scene));
    }
}
