using System;

namespace VariableMonitor
{
    /// <summary>Exposes an instance field or readable property to the local, read-only viewer.</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public sealed class MonitorAttribute : Attribute
    {
        public string Label { get; }

        public MonitorAttribute(string label = null)
        {
            Label = label;
        }
    }
}
