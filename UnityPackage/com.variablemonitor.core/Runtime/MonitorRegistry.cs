using System;
using System.Collections.Generic;
using System.Threading;

namespace VariableMonitor
{
    /// <summary>A registration handle. Dispose it to stop monitoring; disposal is thread-safe.</summary>
    public sealed class MonitorRegistration : IDisposable
    {
        private MonitorRegistryEntry entry;

        internal MonitorRegistration(MonitorRegistryEntry entry) { this.entry = entry; }

        /// <summary>
        /// Replaces the last snapshot for a RegisterSnapshot registration, from any thread.
        /// Publish only detached data which you will not mutate afterward. Null clears it.
        /// No reflection or Unity APIs run on the publishing thread.
        /// </summary>
        public void PublishSnapshot(object snapshot)
        {
            if (!TryPublishSnapshot(snapshot)) throw new ObjectDisposedException(nameof(MonitorRegistration));
        }

        /// <summary>
        /// Like PublishSnapshot, but returns false if disposed or cleared by Play-mode cleanup.
        /// Useful when worker shutdown races the monitor's shutdown. A direct (non-snapshot)
        /// registration still throws InvalidOperationException, because it cannot publish data.
        /// </summary>
        public bool TryPublishSnapshot(object snapshot)
        {
            var current = Volatile.Read(ref entry);
            return current != null && current.TryPublish(snapshot);
        }

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref entry, null);
            if (current != null) MonitorRegistry.Remove(current);
        }
    }

    /// <summary>
    /// Explicit monitoring without a GameObject. Registration and removal may run on any thread;
    /// directly registered fields/getters are still read on Unity's main thread.
    /// </summary>
    public static class MonitorRegistry
    {
        private static readonly object gate = new object();
        private static readonly Dictionary<string, MonitorRegistryEntry> entries = new Dictionary<string, MonitorRegistryEntry>();
        internal const int MaximumRegistrations = 4096;

        /// <summary>
        /// Monitors [Monitor] members on an ordinary reference-type instance. Keeps only a weak
        /// reference: the application must own the object. Does not synchronize its mutable state.
        /// Register after construction, not from a base constructor before initialization finishes.
        /// </summary>
        public static MonitorRegistration Register(object target, string name = null)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (target.GetType().IsValueType) throw new ArgumentException("Register a reference-type instance, not a boxed value type.", nameof(target));
            return Add(new MonitorRegistryEntry(target, DisplayName(name, target.GetType().Name), false));
        }

        /// <summary>
        /// Creates a named snapshot stream. PublishSnapshot accepts detached data with [Monitor]
        /// members. The registry retains only the latest snapshot until replaced or disposed.
        /// </summary>
        public static MonitorRegistration RegisterSnapshot(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A snapshot stream needs a name.", nameof(name));
            return Add(new MonitorRegistryEntry(null, DisplayName(name, "Snapshot"), true));
        }

        /// <summary>Removes all direct registrations of this same instance, using reference identity.</summary>
        public static bool Unregister(object target)
        {
            if (target == null) return false;
            lock (gate)
            {
                var ids = new List<string>();
                foreach (var pair in entries)
                    if (pair.Value.Matches(target)) ids.Add(pair.Key);
                foreach (var id in ids)
                {
                    entries[id].Deactivate();
                    entries.Remove(id);
                }
                return ids.Count != 0;
            }
        }

        /// <summary>Removes every registration and releases published snapshots. Thread-safe.</summary>
        public static void Clear()
        {
            lock (gate)
            {
                foreach (var entry in entries.Values) entry.Deactivate();
                entries.Clear();
            }
        }

        private static MonitorRegistration Add(MonitorRegistryEntry entry)
        {
            lock (gate)
            {
                if (entries.Count >= MaximumRegistrations) PruneDeadEntries();
                if (entries.Count >= MaximumRegistrations)
                    throw new InvalidOperationException("Variable Monitor registration limit reached (4096). Dispose unused registrations.");
                entries.Add(entry.Id, entry);
            }
            return new MonitorRegistration(entry);
        }

        internal static void Remove(MonitorRegistryEntry entry)
        {
            lock (gate)
            {
                entry.Deactivate();
                entries.Remove(entry.Id);
            }
        }

        // Takes short-lived strong references only for this sample. Never invokes user code,
        // reflection, getters, or Unity APIs while holding the registry lock.
        internal static List<RegisteredMonitorTarget> GetTargets(int maximum, out bool omitted)
        {
            lock (gate)
            {
                var targets = new List<RegisteredMonitorTarget>();
                var dead = new List<string>();
                omitted = false;
                foreach (var entry in entries.Values)
                {
                    if (!entry.TryRead(out var target)) { dead.Add(entry.Id); continue; }
                    if (targets.Count >= maximum) { omitted = true; continue; }
                    targets.Add(new RegisteredMonitorTarget { Id = entry.Id, Name = entry.Name, Target = target, IsSnapshot = entry.IsSnapshot });
                }
                foreach (var id in dead)
                {
                    entries[id].Deactivate();
                    entries.Remove(id);
                }
                return targets;
            }
        }

        private static void PruneDeadEntries()
        {
            var dead = new List<string>();
            foreach (var entry in entries.Values)
                if (!entry.TryRead(out _)) dead.Add(entry.Id);
            foreach (var id in dead)
            {
                entries[id].Deactivate();
                entries.Remove(id);
            }
        }

        private static string DisplayName(string name, string fallback)
        {
            var result = string.IsNullOrWhiteSpace(name) ? fallback : name;
            return result.Length > 2048 ? result.Substring(0, 2047) + "…" : result;
        }
    }

    internal sealed class MonitorRegistryEntry
    {
        internal readonly string Id = "registered:" + Guid.NewGuid().ToString("N");
        internal readonly string Name;
        internal readonly bool IsSnapshot;
        private readonly WeakReference<object> target;
        private readonly object gate = new object();
        private object snapshot;
        private bool active = true;

        internal MonitorRegistryEntry(object target, string name, bool isSnapshot)
        {
            Name = name;
            IsSnapshot = isSnapshot;
            if (!isSnapshot) this.target = new WeakReference<object>(target);
        }

        internal bool Matches(object value)
        {
            return !IsSnapshot && target.TryGetTarget(out var instance) && ReferenceEquals(instance, value);
        }

        internal bool TryRead(out object value)
        {
            lock (gate)
            {
                value = null;
                if (!active) return false;
                if (!IsSnapshot) return target.TryGetTarget(out value);
                value = snapshot;
                return true; // A stream with no publication yet is still a visible registration.
            }
        }

        internal bool TryPublish(object value)
        {
            lock (gate)
            {
                if (!active) return false;
                if (!IsSnapshot) throw new InvalidOperationException("Use MonitorRegistry.RegisterSnapshot to publish snapshots.");
                snapshot = value;
                return true;
            }
        }

        internal void Deactivate()
        {
            lock (gate) { active = false; snapshot = null; }
        }
    }

    internal sealed class RegisteredMonitorTarget
    {
        internal string Id;
        internal string Name;
        internal object Target;
        internal bool IsSnapshot;
    }
}
