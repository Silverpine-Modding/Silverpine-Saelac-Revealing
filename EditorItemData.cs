#nullable enable

using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace SilverpineMods.Revealing;

// The loader's extension data is the source of truth for saving, duplication,
// discard and dirty-state tracking. Only the editor thread touches it.
internal static class EditorItemData
{
    private const string Key = "revealing";
    private static FieldInfo? extensionField;

    internal static FieldInfo GetExtensionField(Type definitionType)
    {
        if (extensionField?.DeclaringType == definitionType) return extensionField;
        FieldInfo field = definitionType.GetField("extensionData") ??
            throw new MissingFieldException(definitionType.FullName, "extensionData");
        if (field.IsStatic || !typeof(IDictionary<string, JToken>).IsAssignableFrom(field.FieldType) ||
            !field.FieldType.IsAssignableFrom(typeof(Dictionary<string, JToken>)) || field.IsInitOnly)
            throw new NotSupportedException("The loader's addon data format has changed.");
        return extensionField = field;
    }

    private static IDictionary<string, JToken>? Data(object definition) =>
        (IDictionary<string, JToken>?)GetExtensionField(definition.GetType()).GetValue(definition);

    internal static JToken? Block(object definition) => FindBlock(Data(definition));

    private static JToken? FindBlock(IDictionary<string, JToken>? data)
    {
        if (data == null || data.Count == 0) return null;
        if (data.TryGetValue(Key, out var token)) return token;
        foreach (var pair in data)
            if (pair.Key.Equals(Key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        return null;
    }

    internal static RevealingSettings? Read(object definition) =>
        Block(definition) is JToken token ? RevealingSettings.FromJson(token) : null;

    internal static void Write(object definition, RevealingSettings? settings)
    {
        var data = Data(definition);
        if (data == null)
        {
            if (settings == null) return;
            data = new Dictionary<string, JToken>(StringComparer.Ordinal);
            GetExtensionField(definition.GetType()).SetValue(definition, data);
        }

        var block = FindBlock(data) as JObject;
        List<string>? aliases = null;
        foreach (string key in data.Keys)
            if (key != Key && key.Equals(Key, StringComparison.OrdinalIgnoreCase))
                (aliases ??= new()).Add(key);
        if (aliases != null)
            foreach (var key in aliases) data.Remove(key);

        if (settings == null)
        {
            data.Remove(Key);
            return;
        }

        // Keep canonical properties in place. Reordering them on every edit
        // makes the loader's serialized dirty check report phantom changes.
        block ??= new JObject();
        if (!data.TryGetValue(Key, out var current) || !ReferenceEquals(current, block)) data[Key] = block;
        for (var property = block.First as JProperty; property != null;)
        {
            var next = property.Next as JProperty;
            var name = property.Name;
            if (IsAlias(name, "fullyCoversChest") || IsAlias(name, "fullyCoversWaist") || IsAlias(name, "description"))
                property.Remove();
            property = next;
        }
        if (block["fullyCoversChest"] is not JValue { Value: bool chest } || chest != settings.FullyCoversChest)
            block["fullyCoversChest"] = settings.FullyCoversChest;
        if (block["fullyCoversWaist"] is not JValue { Value: bool waist } || waist != settings.FullyCoversWaist)
            block["fullyCoversWaist"] = settings.FullyCoversWaist;
        if (block["description"] is not JValue { Value: string text } || text != settings.Description)
            block["description"] = settings.Description;
    }

    private static bool IsAlias(string name, string key) =>
        name != key && name.Equals(key, StringComparison.OrdinalIgnoreCase);
}

internal sealed class EditorItemState
{
    internal bool Expanded = true;
    internal RevealingSettings? Settings { get; private set; }
    internal string? Error { get; private set; }
    private JToken? lastBlock;

    internal void Refresh(object definition)
    {
        // The loader replaces the definition on reload/duplicate. Own field
        // edits update Settings and its JSON together, including hidden text.
        var block = EditorItemData.Block(definition);
        if (ReferenceEquals(lastBlock, block)) return;
        lastBlock = block;
        Error = null;
        Settings = null;
        if (block == null) return;
        try { Settings = RevealingSettings.FromJson(block); }
        catch (InvalidDataException error) { Error = error.Message; }
    }
}
