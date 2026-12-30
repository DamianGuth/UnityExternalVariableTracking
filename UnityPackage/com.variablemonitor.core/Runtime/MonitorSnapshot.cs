using System;
using System.Collections.Generic;

namespace VariableMonitor
{
    // Values are tagged strings: JSON/browser number precision never alters large integers or NaN.
    // Only these DTOs, never live objects, are handed to the snapshot JSON writer.
    [Serializable]
    public sealed class MonitorSnapshot
    {
        // Dictionaries add an entry container between each logical traversal level.
        // Keep the viewer server's MAX_NODE_DEPTH in sync with this wire-depth bound.
        public const int MaximumNodeDepth = 128;
        public int protocolVersion = 1;
        public string project;
        public string session;
        public int sequence;
        public string capturedAt;
        public double elapsedSeconds;
        public string status = "";
        public List<MonitoredComponent> objects = new List<MonitoredComponent>();
    }

    [Serializable]
    public sealed class MonitoredComponent
    {
        public string id;
        public string gameObjectId;
        public string scene;
        public string path;
        public string type;
        public bool active;
        public List<MonitorValue> members = new List<MonitorValue>();
    }

    [Serializable]
    public sealed class MonitorValue
    {
        public string id;
        public string label;
        public string type;
        public string kind;
        public string value;
        public List<MonitorValue> children = new List<MonitorValue>();
    }
}
