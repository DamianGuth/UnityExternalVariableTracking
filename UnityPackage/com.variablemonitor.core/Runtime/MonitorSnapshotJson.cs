using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VariableMonitor
{
    // Encodes only the fixed protocol DTOs. Avoids imposing Unity's general serialization
    // depth behavior on deeper snapshots, without a third-party JSON dependency.
    internal static class MonitorSnapshotJson
    {
        internal static string Serialize(MonitorSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (double.IsNaN(snapshot.elapsedSeconds) || double.IsInfinity(snapshot.elapsedSeconds))
                throw new ArgumentException("Snapshot elapsed time must be finite.", nameof(snapshot));
            var json = new StringBuilder(4096);
            json.Append("{\"protocolVersion\":").Append(snapshot.protocolVersion.ToString(CultureInfo.InvariantCulture));
            Property(json, "project", snapshot.project);
            Property(json, "session", snapshot.session);
            json.Append(",\"sequence\":").Append(snapshot.sequence.ToString(CultureInfo.InvariantCulture));
            Property(json, "capturedAt", snapshot.capturedAt);
            json.Append(",\"elapsedSeconds\":").Append(snapshot.elapsedSeconds.ToString("R", CultureInfo.InvariantCulture));
            Property(json, "status", snapshot.status);
            json.Append(",\"objects\":[");
            if (snapshot.objects != null)
            {
                for (var index = 0; index < snapshot.objects.Count; index++)
                {
                    if (index != 0) json.Append(',');
                    WriteObject(json, snapshot.objects[index]);
                }
            }
            return json.Append("]}").ToString();
        }

        private static void WriteObject(StringBuilder json, MonitoredComponent component)
        {
            json.Append("{\"id\":");
            String(json, component.id);
            Property(json, "gameObjectId", component.gameObjectId);
            Property(json, "scene", component.scene);
            Property(json, "path", component.path);
            Property(json, "type", component.type);
            json.Append(",\"active\":").Append(component.active ? "true" : "false");
            json.Append(",\"members\":");
            WriteValues(json, component.members, 0);
            json.Append('}');
        }

        private static void WriteValues(StringBuilder json, List<MonitorValue> values, int depth)
        {
            json.Append('[');
            if (values != null)
            {
                for (var index = 0; index < values.Count; index++)
                {
                    if (depth > MonitorSnapshot.MaximumNodeDepth)
                        throw new InvalidOperationException("Snapshot exceeds the protocol node-depth limit.");
                    if (index != 0) json.Append(',');
                    var value = values[index];
                    json.Append("{\"id\":");
                    String(json, value.id);
                    Property(json, "label", value.label);
                    Property(json, "type", value.type);
                    Property(json, "kind", value.kind);
                    Property(json, "value", value.value);
                    json.Append(",\"children\":");
                    WriteValues(json, value.children, depth + 1);
                    json.Append('}');
                }
            }
            json.Append(']');
        }

        private static void Property(StringBuilder json, string name, string value)
        {
            json.Append(',');
            String(json, name);
            json.Append(':');
            String(json, value);
        }

        private static void String(StringBuilder json, string value)
        {
            json.Append('"');
            if (value != null)
            {
                foreach (var character in value)
                {
                    switch (character)
                    {
                        case '"': json.Append("\\\""); break;
                        case '\\': json.Append("\\\\"); break;
                        case '\b': json.Append("\\b"); break;
                        case '\f': json.Append("\\f"); break;
                        case '\n': json.Append("\\n"); break;
                        case '\r': json.Append("\\r"); break;
                        case '\t': json.Append("\\t"); break;
                        default:
                            if (character < ' ' || char.IsSurrogate(character))
                                json.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                            else json.Append(character);
                            break;
                    }
                }
            }
            json.Append('"');
        }
    }
}
