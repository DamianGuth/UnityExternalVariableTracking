namespace VariableMonitor
{
    internal static class RegisteredObjectCollector
    {
        internal const string GroupName = "Registered Objects";

        internal static void CaptureInto(MonitorSnapshot snapshot, MonitorValueReader reader, MonitorMembers metadata, int maximum)
        {
            // Protocol v1 allows at most 1024 objects across scene and registered objects.
            var available = System.Math.Max(0, System.Math.Min(maximum, 1024 - snapshot.objects.Count));
            var targets = MonitorRegistry.GetTargets(available, out var omitted);
            if (omitted) snapshot.status += " Registered object/total object limit reached; some registrations omitted.";
            foreach (var registration in targets)
            {
                if (reader.Exhausted) { snapshot.status += " " + MonitorValueReader.BudgetMessage + "; remaining registrations omitted."; break; }
                var target = registration.Target;
                var component = new MonitoredComponent
                {
                    id = registration.Id,
                    gameObjectId = registration.Id,
                    scene = GroupName,
                    path = registration.Name,
                    type = target?.GetType().FullName ?? "Snapshot",
                    active = true
                };
                if (target == null)
                {
                    component.members.Add(Status("Waiting for a published snapshot."));
                }
                else
                {
                    foreach (var member in metadata.Get(target.GetType()))
                    {
                        if (reader.Exhausted) { component.members.Add(MonitorValueReader.Marker("limit", "…", MonitorValueReader.BudgetMessage)); break; }
                        component.members.Add(reader.ReadMember(target, member));
                    }
                    if (component.members.Count == 0) component.members.Add(Status("No [Monitor] fields or readable properties found."));
                }
                snapshot.objects.Add(component);
            }
        }

        private static MonitorValue Status(string text)
        {
            return new MonitorValue { id = "$status", label = "Status", type = "", kind = "scalar", value = text };
        }
    }
}
