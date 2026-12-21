using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RevitMcp.Core
{
    /// <summary>
    /// Sandbox for the generic reflection tools (api_*).
    /// Only types from the Revit API assemblies (RevitAPI*.dll) plus a small allow-list of value/collection types
    /// can be resolved, constructed or invoked. System.IO, System.Diagnostics, System.Reflection, System.Type,
    /// delegates, GetType() and add-in/macro loading are blocked, so api_* cannot be used to run arbitrary .NET code.
    /// (csharp_execute is NOT sandboxed - that is why it is disabled by default.)
    /// </summary>
    public static class ApiGuard
    {
        public static readonly HashSet<Type> AllowedSystemTypes = new HashSet<Type>
        {
            typeof(object), typeof(string), typeof(bool), typeof(byte), typeof(short), typeof(int), typeof(long),
            typeof(float), typeof(double), typeof(decimal), typeof(Guid), typeof(DateTime), typeof(TimeSpan), typeof(Math)
        };

        public static readonly HashSet<Type> AllowedGenericDefinitions = new HashSet<Type>
        {
            typeof(List<>), typeof(HashSet<>), typeof(Dictionary<,>), typeof(KeyValuePair<,>), typeof(Nullable<>),
            typeof(IList<>), typeof(ICollection<>), typeof(IEnumerable<>), typeof(ISet<>),
            typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>)
        };

        private static readonly string[] DeniedRevitNamespaces = { "Autodesk.Revit.DB.Macros" };

        private static readonly HashSet<string> DeniedMemberNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "GetType", "MemberwiseClone", "Finalize", "LoadAddIn", "LoadAddin"
        };

        private static readonly HashSet<string> SafeObjectMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "ToString", "Equals", "GetHashCode", "HasFlag", "CompareTo"
        };

        public static bool IsRevitAssembly(Assembly a) =>
            (a.GetName().Name ?? "").StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase);

        public static bool IsAllowedType(Type t)
        {
            if (t == null || t.IsPointer) return false;
            if (t.IsByRef || t.IsArray) return IsAllowedType(t.GetElementType());
            if (t.IsGenericParameter) return true;
            if (t.IsGenericType && !t.IsGenericTypeDefinition)
                return IsAllowedType(t.GetGenericTypeDefinition()) && t.GetGenericArguments().All(IsAllowedType);
            if (AllowedSystemTypes.Contains(t) || AllowedGenericDefinitions.Contains(t)) return true;
            if (!IsRevitAssembly(t.Assembly)) return false;
            if (typeof(Delegate).IsAssignableFrom(t)) return false;
            var ns = t.Namespace ?? "";
            return !DeniedRevitNamespaces.Any(d => ns == d || ns.StartsWith(d + ".", StringComparison.Ordinal));
        }

        public static void EnsureType(Type t, string usage)
        {
            if (!IsAllowedType(t))
                throw new McpToolException($"Access to type '{t?.FullName}' is blocked ({usage}). The api_* tools are limited to the Revit API.");
        }

        public static bool IsAllowedMember(MemberInfo m)
        {
            if (m == null || DeniedMemberNames.Contains(m.Name)) return false;
            var dt = m.DeclaringType;
            if (dt == typeof(object) || dt == typeof(ValueType) || dt == typeof(Enum))
                return SafeObjectMembers.Contains(m.Name);
            if (dt == typeof(IDisposable)) return m.Name == "Dispose";
            if (m is MethodInfo mi && (mi.ReturnType == typeof(Type) || typeof(MemberInfo).IsAssignableFrom(mi.ReturnType) ||
                                       typeof(Assembly).IsAssignableFrom(mi.ReturnType) || typeof(Delegate).IsAssignableFrom(mi.ReturnType)))
                return false;
            if (m is PropertyInfo pi && (pi.PropertyType == typeof(Type) || typeof(Assembly).IsAssignableFrom(pi.PropertyType) ||
                                         typeof(Delegate).IsAssignableFrom(pi.PropertyType)))
                return false;
            return IsAllowedType(dt);
        }

        public static void EnsureMember(MemberInfo m)
        {
            if (!IsAllowedMember(m))
                throw new McpToolException($"Member '{m?.DeclaringType?.Name}.{m?.Name}' is blocked by the api_* sandbox.");
        }
    }
}
