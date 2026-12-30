using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace VariableMonitor
{
    internal sealed class MonitorValueReader
    {
        private readonly MonitorSettings settings;
        private readonly MonitorMembers members;
        private readonly HashSet<object> path = new HashSet<object>(new ReferenceComparer());
        private int remaining;
        private int remainingCost;
        internal const string BudgetMessage = "Snapshot node/payload budget reached";
        internal bool Exhausted => remaining <= 0 || remainingCost <= 0;

        internal MonitorValueReader(MonitorSettings settings, MonitorMembers members)
        {
            this.settings = settings;
            this.members = members;
            remaining = settings.maxNodes;
            // Conservative JSON budget: allow six bytes per character (escaped controls)
            // plus DTO overhead. The runner still checks exact UTF-8 payload size afterward.
            remainingCost = settings.maxPayloadBytes - 4096;
        }

        internal MonitorValue ReadMember(object target, MonitorMember member, int depth = 0)
        {
            try { return Read(member.Read(target), member.ValueType, member.Id, member.Label, depth); }
            catch (Exception error) { return Error(member.Id, member.Label, member.ValueType, error); }
        }

        internal MonitorValue Read(object value, Type declaredType, string id, string label, int depth = 0)
        {
            if (Exhausted) return Marker(id, label, BudgetMessage);
            remaining--;
            var type = value?.GetType() ?? declaredType;
            var node = new MonitorValue { id = id, label = Clip(label), type = type.FullName, kind = "object", value = "" };
            remainingCost -= 160 + 6 * (id.Length + (node.type?.Length ?? 0));
            if (value == null) { node.kind = "null"; node.value = "null"; return node; }
            if (value is UnityEngine.Object unityObject)
            {
                node.kind = "reference";
                node.value = unityObject == null ? "null (destroyed)" : Clip(unityObject.name) + " (#" + unityObject.GetInstanceID() + ")";
                return node;
            }
            if (value is string text) { node.kind = "string"; node.value = Clip(text); return node; }
            if (type.IsPrimitive || type.IsEnum || value is decimal || value is Guid || value is DateTime || value is DateTimeOffset)
            {
                node.kind = type.IsEnum ? "enum" : "scalar";
                node.value = value is DateTime date ? date.ToString("O", CultureInfo.InvariantCulture)
                    : value is DateTimeOffset offset ? offset.ToString("O", CultureInfo.InvariantCulture)
                    : Clip(Convert.ToString(value, CultureInfo.InvariantCulture));
                return node;
            }
            if (value is Delegate || value is Type)
            {
                node.kind = "unsupported"; node.value = "Executable/reflection metadata is not inspected"; return node;
            }
            if (depth >= settings.maxDepth) return Marker(id, label, "Maximum depth reached");
            var tracked = !type.IsValueType;
            if (tracked && !path.Add(value)) return Marker(id, label, "Circular reference");
            try
            {
                if (value is IDictionary dictionary) ReadDictionary(dictionary, node, depth);
                else if (value is IEnumerable collection) ReadCollection(collection, node, depth);
                else
                {
                    // This also handles Unity vectors, quaternions and colors via their public fields.
                    var fields = members.Get(type, true);
                    foreach (var member in fields)
                    {
                        if (Exhausted) { node.children.Add(Marker("limit", "…", BudgetMessage)); break; }
                        node.children.Add(ReadMember(value, member, depth + 1));
                    }
                    node.value = fields.Count == 0 ? "No inspectable fields" : "";
                }
            }
            catch (Exception error) { node.children.Add(Error("error", "Inspection error", type, error)); }
            finally { if (tracked) path.Remove(value); }
            return node;
        }

        private void ReadCollection(IEnumerable collection, MonitorValue node, int depth)
        {
            node.kind = "list";
            node.value = collection is ICollection counted ? counted.Count.ToString(CultureInfo.InvariantCulture) + " items" : "Enumerable";
            var iterator = collection.GetEnumerator();
            try
            {
                var index = 0;
                while (iterator.MoveNext())
                {
                    if (Exhausted || index >= settings.maxCollectionEntries)
                    {
                        node.children.Add(Marker("limit", "…", Exhausted ? BudgetMessage : "Collection entry limit reached"));
                        break;
                    }
                    var item = iterator.Current;
                    node.children.Add(Read(item, item?.GetType() ?? typeof(object), index.ToString(CultureInfo.InvariantCulture), "[" + index + "]", depth + 1));
                    index++;
                }
            }
            finally { (iterator as IDisposable)?.Dispose(); }
        }

        private void ReadDictionary(IDictionary dictionary, MonitorValue node, int depth)
        {
            node.kind = "dictionary";
            node.value = dictionary.Count.ToString(CultureInfo.InvariantCulture) + " entries";
            var iterator = dictionary.GetEnumerator();
            try
            {
                var index = 0;
                while (iterator.MoveNext())
                {
                    if (Exhausted || remaining < 3 || index >= settings.maxCollectionEntries)
                    {
                        node.children.Add(Marker("limit", "…", Exhausted || remaining < 3 ? BudgetMessage : "Collection entry limit reached"));
                        break;
                    }
                    remaining--; // The entry container also counts toward the snapshot budget.
                    remainingCost -= 256;
                    var entry = new MonitorValue { id = index.ToString(CultureInfo.InvariantCulture), label = "[" + index + "]", kind = "entry", type = "KeyValuePair", value = "" };
                    entry.children.Add(Read(iterator.Key, typeof(object), "key", "Key", depth + 1));
                    entry.children.Add(Read(iterator.Value, typeof(object), "value", "Value", depth + 1));
                    node.children.Add(entry);
                    index++;
                }
            }
            finally { (iterator as IDisposable)?.Dispose(); }
        }

        private MonitorValue Error(string id, string label, Type type, Exception error)
        {
            remaining--;
            remainingCost -= 160 + 6 * (id.Length + (type.FullName?.Length ?? 0));
            if (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
            return new MonitorValue { id = id, label = Clip(label), type = type.FullName, kind = "error", value = Clip(error.GetType().Name + ": " + error.Message) };
        }

        internal static MonitorValue Marker(string id, string label, string reason)
        {
            return new MonitorValue { id = id, label = label, type = "", kind = "truncated", value = reason };
        }

        private string Clip(string value)
        {
            if (value == null) return "";
            var limit = Math.Min(settings.maxStringLength, Math.Max(0, remainingCost / 6));
            var clipped = value.Length > limit ? value.Substring(0, limit) + "… [truncated]" : value;
            remainingCost -= clipped.Length * 6;
            return clipped;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
        }
    }
}
