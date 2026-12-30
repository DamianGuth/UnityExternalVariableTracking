using UnityEngine;

namespace VariableMonitor
{
    [CreateAssetMenu(menuName = "Variable Monitor/Settings", fileName = "VariableMonitorSettings")]
    public sealed class MonitorSettings : ScriptableObject
    {
        public const int MaximumDepth = MonitorSnapshot.MaximumNodeDepth / 2;
        public bool enableInEditor = true;
        public bool enableInDevelopmentBuilds;
        [Tooltip("Local server address. The monitor only accepts loopback HTTP URLs.")]
        public string endpoint = "http://127.0.0.1:8787/api/snapshots";
        [Min(0.1f)] public float sampleIntervalSeconds = 0.5f;
        [Min(0.5f)] public float discoveryIntervalSeconds = 2f;
        [Tooltip("Maximum object/collection traversal depth. Higher values cost more main-thread time; node and payload budgets still apply.")]
        [Range(1, MaximumDepth)] public int maxDepth = 4;
        [Range(1, 1000)] public int maxCollectionEntries = 100;
        [Range(16, 16384)] public int maxStringLength = 2048;
        [Range(100, 20000)] public int maxNodes = 4000;
        [Range(1, 1024)] public int maxComponents = 256;
        [Tooltip("Maximum explicitly registered objects per snapshot; scene and registered objects share a 1024-object protocol cap.")]
        [Range(1, 1024)] public int maxRegisteredObjects = 256;
        [Range(16384, 1048576)] public int maxPayloadBytes = 524288;
        [Range(1, 10)] public int requestTimeoutSeconds = 2;

        internal void Sanitize()
        {
            sampleIntervalSeconds = ValidInterval(sampleIntervalSeconds, 0.1f, 60f, 0.5f);
            discoveryIntervalSeconds = ValidInterval(discoveryIntervalSeconds, 0.5f, 60f, 2f);
            maxDepth = Mathf.Clamp(maxDepth, 1, MaximumDepth);
            maxCollectionEntries = Mathf.Clamp(maxCollectionEntries, 1, 1000);
            maxStringLength = Mathf.Clamp(maxStringLength, 16, 16384);
            maxNodes = Mathf.Clamp(maxNodes, 100, 20000);
            maxComponents = Mathf.Clamp(maxComponents, 1, 1024);
            maxRegisteredObjects = Mathf.Clamp(maxRegisteredObjects, 1, 1024);
            maxPayloadBytes = Mathf.Clamp(maxPayloadBytes, 16384, 1048576);
            requestTimeoutSeconds = Mathf.Clamp(requestTimeoutSeconds, 1, 10);
        }

        private static float ValidInterval(float value, float min, float max, float fallback)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? fallback : Mathf.Clamp(value, min, max);
        }
    }
}
