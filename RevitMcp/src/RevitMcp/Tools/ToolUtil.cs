using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;

namespace RevitMcp.Tools
{
    internal static class ToolUtil
    {
        /// <summary>Add extra properties to a schema object.</summary>
        public static JsonObject With(JsonObject schema, params S.Prop[] extra)
        {
            var props = (JsonObject)schema["properties"];
            var req = schema["required"] as JsonArray;
            foreach (var p in extra)
            {
                props[p.Name] = p.Schema;
                if (p.Required)
                {
                    if (req == null) { req = new JsonArray(); schema["required"] = req; }
                    req.Add(p.Name);
                }
            }
            return schema;
        }

        public static JsonArray Summaries(IEnumerable<Element> elements, int limit = int.MaxValue)
        {
            var a = new JsonArray();
            foreach (var e in elements.Take(limit)) a.Add(RevitHelpers.Summary(e));
            return a;
        }

        public static JsonObject DocBrief(Document d, Document active) => new JsonObject
        {
            ["title"] = d.Title,
            ["path"] = d.PathName,
            ["isActive"] = active != null && d.Equals(active),
            ["isFamilyDocument"] = d.IsFamilyDocument,
            ["isWorkshared"] = d.IsWorkshared,
            ["isLinked"] = d.IsLinked,
            ["isModified"] = d.IsModified,
            ["isReadOnly"] = d.IsReadOnly
        };
    }
}
