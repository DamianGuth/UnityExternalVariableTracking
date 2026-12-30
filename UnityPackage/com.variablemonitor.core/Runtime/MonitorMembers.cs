using System;
using System.Collections.Generic;
using System.Reflection;

namespace VariableMonitor
{
    internal sealed class MonitorMember
    {
        internal string Id;
        internal string Label;
        internal Type ValueType;
        internal FieldInfo Field;
        internal PropertyInfo Property;

        internal object Read(object target)
        {
            return Field != null ? Field.GetValue(target) : Property.GetValue(target, null);
        }
    }

    internal sealed class MonitorMembers
    {
        private readonly Dictionary<Type, List<MonitorMember>> annotated = new Dictionary<Type, List<MonitorMember>>();
        private readonly Dictionary<Type, List<MonitorMember>> nested = new Dictionary<Type, List<MonitorMember>>();

        internal List<MonitorMember> Get(Type type, bool nestedData = false)
        {
            var cache = nestedData ? nested : annotated;
            if (cache.TryGetValue(type, out var result)) return result;
            result = new List<MonitorMember>();
            for (var current = type; current != null && current != typeof(object); current = current.BaseType)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                foreach (var field in current.GetFields(flags))
                {
                    var attribute = field.GetCustomAttribute<MonitorAttribute>(true);
                    if (attribute == null && !(nestedData && field.IsPublic)) continue;
                    result.Add(new MonitorMember
                    {
                        Id = current.FullName + "." + field.Name,
                        Label = attribute?.Label ?? field.Name,
                        ValueType = field.FieldType,
                        Field = field
                    });
                }
                foreach (var property in current.GetProperties(flags))
                {
                    var attribute = property.GetCustomAttribute<MonitorAttribute>(true);
                    if (attribute == null || property.GetIndexParameters().Length != 0 || property.GetGetMethod(true) == null) continue;
                    result.Add(new MonitorMember
                    {
                        Id = current.FullName + "." + property.Name,
                        Label = attribute.Label ?? property.Name,
                        ValueType = property.PropertyType,
                        Property = property
                    });
                }
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            cache[type] = result;
            return result;
        }
    }
}
