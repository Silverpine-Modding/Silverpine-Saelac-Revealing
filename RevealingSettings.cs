#nullable enable

using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace SilverpineMods.Revealing;

internal sealed class RevealingSettings
{
    internal bool FullyCoversChest;
    internal bool FullyCoversWaist;
    internal string Description = "";

    internal static RevealingSettings FromJson(JToken token)
    {
        if (token is not JObject value)
            throw new InvalidDataException("revealing must be a JSON object.");

        var description = value.GetValue("description", StringComparison.OrdinalIgnoreCase);
        if (description != null && description.Type != JTokenType.String && description.Type != JTokenType.Null)
            throw new InvalidDataException("revealing.description must be text or null.");

        return new RevealingSettings
        {
            FullyCoversChest = ReadBoolean(value, "fullyCoversChest"),
            FullyCoversWaist = ReadBoolean(value, "fullyCoversWaist"),
            Description = description?.Value<string>() ?? ""
        };
    }

    private static bool ReadBoolean(JObject value, string propertyName)
    {
        JToken? token = value.GetValue(propertyName, StringComparison.OrdinalIgnoreCase);
        if (token == null)
            return false;
        if (token.Type != JTokenType.Boolean)
            throw new InvalidDataException(
                $"revealing.{propertyName} must be true or false.");
        return token.Value<bool>();
    }
}
