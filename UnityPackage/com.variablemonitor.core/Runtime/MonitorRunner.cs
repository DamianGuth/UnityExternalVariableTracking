using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace VariableMonitor
{
    [AddComponentMenu("")]
    public sealed class MonitorRunner : MonoBehaviour
    {
        private MonitorSettings settings;
        private readonly MonitorMembers metadata = new MonitorMembers();
        private readonly List<MonoBehaviour> targets = new List<MonoBehaviour>();
        private UnityWebRequest request;
        private string session;
        private int sequence;
        private double startTime;
        private double nextSample;
        private double nextDiscovery;
        private double nextWarning;
        private int failures;
        private bool componentLimitReached;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistryForPlay() { MonitorRegistry.Clear(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        internal static void Bootstrap()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // No persistent static instance/cache: safe with domain reload disabled.
            if (Resources.FindObjectsOfTypeAll<MonitorRunner>().Length != 0) return;
            var loaded = Resources.Load<MonitorSettings>("VariableMonitorSettings");
            var config = loaded != null ? Instantiate(loaded) : ScriptableObject.CreateInstance<MonitorSettings>();
            config.hideFlags = HideFlags.HideAndDontSave;
            config.Sanitize();
#if UNITY_EDITOR
            var enabledHere = config.enableInEditor;
#else
            var enabledHere = config.enableInDevelopmentBuilds;
#endif
            if (!enabledHere) { Destroy(config); return; }
            if (!Uri.TryCreate(config.endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "http" || !uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo))
            {
                Debug.LogWarning("Variable Monitor: endpoint must be a loopback HTTP URL.");
                Destroy(config);
                return;
            }
            var host = new GameObject("[Variable Monitor]") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            var runner = host.AddComponent<MonitorRunner>();
            runner.Initialize(config);
#endif
        }

        private void Initialize(MonitorSettings config)
        {
            settings = config;
            session = Guid.NewGuid().ToString("N");
            startTime = Time.realtimeSinceStartupAsDouble;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode) { nextDiscovery = 0; }
        private void OnSceneUnloaded(Scene scene) { nextDiscovery = 0; }

        private void Update()
        {
            if (settings == null) return;
            var now = Time.realtimeSinceStartupAsDouble;
            if (request != null)
            {
                if (!request.isDone) return; // No queues, overlapping uploads, or stale pending snapshots.
                var success = request.result == UnityWebRequest.Result.Success;
                request.Dispose();
                request = null;
                if (success) failures = 0;
                else
                {
                    failures = Math.Min(failures + 1, 5);
                    nextSample = now + Math.Min(10, Math.Pow(2, failures - 1));
                    if (now >= nextWarning)
                    {
                        Debug.LogWarning("Variable Monitor: local viewer unavailable or rejected a snapshot. Retrying; start the viewer server and check its console.");
                        nextWarning = now + 30;
                    }
                }
            }
            if (now < nextSample) return;
            nextSample = now + settings.sampleIntervalSeconds;
            try
            {
                if (now >= nextDiscovery) Discover(now);
                var snapshot = Capture(now);
                var payload = Encoding.UTF8.GetBytes(MonitorSnapshotJson.Serialize(snapshot));
                if (payload.Length > settings.maxPayloadBytes)
                {
                    snapshot.objects.Clear();
                    snapshot.status = "Snapshot exceeded payload limit; lower collection/depth/component limits in VariableMonitorSettings.";
                    payload = Encoding.UTF8.GetBytes(MonitorSnapshotJson.Serialize(snapshot));
                }
                request = new UnityWebRequest(settings.endpoint, "POST")
                {
                    uploadHandler = new UploadHandlerRaw(payload),
                    downloadHandler = new DownloadHandlerBuffer(),
                    timeout = settings.requestTimeoutSeconds,
                    redirectLimit = 0
                };
                request.SetRequestHeader("Content-Type", "application/json");
                request.SendWebRequest();
            }
            catch (Exception error)
            {
                request?.Dispose();
                request = null;
                nextSample = now + 5;
                if (now >= nextWarning)
                {
                    Debug.LogWarning("Variable Monitor: sampling failed (" + error.GetType().Name + "). Retrying.");
                    nextWarning = now + 30;
                }
            }
        }

        private void Discover(double now)
        {
            targets.Clear();
            componentLimitReached = false;
            foreach (var component in FindObjectsOfType<MonoBehaviour>(true))
            {
                if (component == null || component == this || !component.gameObject.scene.IsValid() || !component.gameObject.scene.isLoaded) continue;
                if (metadata.Get(component.GetType()).Count == 0) continue;
                if (targets.Count >= settings.maxComponents) { componentLimitReached = true; break; }
                targets.Add(component);
            }
            nextDiscovery = now + settings.discoveryIntervalSeconds;
        }

        private MonitorSnapshot Capture(double now)
        {
            var snapshot = new MonitorSnapshot
            {
                project = Application.productName,
                session = session,
                sequence = ++sequence,
                capturedAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                elapsedSeconds = now - startTime,
                status = componentLimitReached ? "Component limit reached; some components are omitted." : ""
            };
            var reader = new MonitorValueReader(settings, metadata);
            foreach (var target in targets)
            {
                if (target == null) continue;
                if (reader.Exhausted) { snapshot.status += " " + MonitorValueReader.BudgetMessage + "; remaining components omitted."; break; }
                var component = new MonitoredComponent
                {
                    id = target.GetInstanceID().ToString(CultureInfo.InvariantCulture),
                    gameObjectId = target.gameObject.GetInstanceID().ToString(CultureInfo.InvariantCulture),
                    scene = target.gameObject.scene.name,
                    path = HierarchyPath(target.transform),
                    type = target.GetType().FullName,
                    active = target.isActiveAndEnabled
                };
                foreach (var member in metadata.Get(target.GetType()))
                {
                    if (reader.Exhausted) { component.members.Add(MonitorValueReader.Marker("limit", "…", MonitorValueReader.BudgetMessage)); break; }
                    component.members.Add(reader.ReadMember(target, member));
                }
                snapshot.objects.Add(component);
            }
            RegisteredObjectCollector.CaptureInto(snapshot, reader, metadata, settings.maxRegisteredObjects);
            return snapshot;
        }

        private static string HierarchyPath(Transform transform)
        {
            var names = new List<string>();
            for (var current = transform; current != null; current = current.parent) names.Add(current.name);
            names.Reverse();
            return string.Join("/", names);
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            DisposeRequest();
            MonitorRegistry.Clear();
            // This is always our transient clone, never the project's settings asset.
            if (settings != null) DestroyImmediate(settings);
            settings = null;
        }

        private void OnDisable() { DisposeRequest(); }

        private void DisposeRequest()
        {
            request?.Abort();
            request?.Dispose();
            request = null;
        }
    }
}
