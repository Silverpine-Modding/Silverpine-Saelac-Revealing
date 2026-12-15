#nullable enable

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace SilverpineMods.Revealing;

// Resolve only items the loader actually published. It chooses the winning
// file for duplicate IDs and may register more items after a slot appears.
internal sealed class DefinitionCatalog
{
    private readonly Dictionary<string, Dictionary<(string Id, string Name), RevealingSettings>> sources =
        new(StringComparer.OrdinalIgnoreCase);
    // The loader writes exact sprite keys on normal items. Mono's case-insensitive
    // hash is comparatively expensive on every sprite check; keep it as a fallback
    // for older saves whose key casing differs from the installed pack.
    private readonly Dictionary<string, RevealingSettings> active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RevealingSettings> insensitive =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> warn;

    internal DefinitionCatalog(Action<string> warn) => this.warn = warn;
    internal int Count => active.Count;

    internal bool TryGet(string spriteKey, out RevealingSettings settings) =>
        active.TryGetValue(spriteKey, out settings!) || insensitive.TryGetValue(spriteKey, out settings!);

    internal void Register(string path, string packId, string itemId, string displayName, string spriteKey)
    {
        if (!sources.TryGetValue(path, out var entries))
        {
            // Keep only the small overrides, not the parsed JSON or item templates.
            // Items deferred to a later slot registration can reuse this snapshot.
            entries = new();
            sources.Add(path, entries);
            try
            {
                using var input = File.OpenText(path);
                using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
                ReadPack(JObject.Load(reader), packId, entries);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                warn($"Could not read Revealing settings from '{path}': {error.Message}");
            }
        }

        if (entries.TryGetValue((itemId, displayName), out var settings))
            active[spriteKey] = insensitive[spriteKey] = settings;
    }

    private void ReadPack(JObject pack, string packId,
        Dictionary<(string Id, string Name), RevealingSettings> entries)
    {
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        if (pack.GetValue("packId", ignoreCase) is not JValue { Value: string id } ||
            !id.Equals(packId, ignoreCase) ||
            pack.GetValue("enabled", ignoreCase) is JValue { Value: false } ||
            pack.GetValue("items", ignoreCase) is not JArray items)
            return;

        var seen = new HashSet<(string, string)>();
        foreach (var token in items)
        {
            if (token is not JObject item ||
                item.GetValue("id", ignoreCase) is not JValue { Value: string itemId } ||
                item.GetValue("name", ignoreCase) is not JValue { Value: string name })
                continue;

            // Match the loader's trimmed display name as well as the ID: a
            // rejected or deferred duplicate can precede the winning definition.
            var key = (itemId, name.Trim());
            if (!seen.Add(key) || item.GetValue("revealing", ignoreCase) is not JToken block)
                continue;
            try
            {
                var settings = RevealingSettings.FromJson(block);
                settings.Description = PromptText.Normalize(settings.Description);
                entries.Add(key, settings);
            }
            catch (InvalidDataException error)
            {
                warn($"Ignoring invalid Revealing settings for '{packId}:{itemId}': {error.Message}");
            }
        }
    }
}
