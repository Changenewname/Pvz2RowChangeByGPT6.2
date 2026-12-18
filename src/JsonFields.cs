using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RtonTool;

namespace AssetEditor
{
    internal static class JsonFields
    {
        internal static object Get(this JsonObject node, string field)
        {
            foreach (var property in node)
                if (property.Key == field) return property.Value;
            return null;
        }

        internal static string Text(this JsonObject node, string field, string fallback = null)
        {
            object value = node.Get(field);
            if (value == null) return fallback;
            var result = value as string;
            if (result == null) throw new InvalidDataException("字段需要字符串。" + field);
            return result;
        }

        internal static int Int(this JsonObject node, string field, int fallback = 0)
        {
            object value = node.Get(field);
            if (value == null) return fallback;
            if (value is int || value is long || value is ulong)
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            throw new InvalidDataException("字段需要整数。" + field);
        }

        internal static bool Flag(this JsonObject node, string field)
        {
            object value = node.Get(field);
            if (value == null) return false;
            if (value is bool) return (bool)value;
            throw new InvalidDataException("字段需要布尔值。" + field);
        }

        internal static List<object> Array(this JsonObject node, string field, bool optional = false)
        {
            object value = node.Get(field);
            if (optional && value == null) return new List<object>();
            var list = value as List<object>;
            if (list == null) throw new InvalidDataException("字段需要数组。" + field);
            return list;
        }

        internal static void Set(this JsonObject node, string field, object value)
        {
            for (int index = 0; index < node.Count; index++)
            {
                if (node[index].Key != field) continue;
                node[index] = new KeyValuePair<string, object>(field, value);
                return;
            }
            node.Add(new KeyValuePair<string, object>(field, value));
        }

        internal static void RemoveField(this JsonObject node, string field)
        {
            node.RemoveAll(property => property.Key == field);
        }
    }
}
