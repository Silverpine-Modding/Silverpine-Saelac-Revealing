#nullable enable

using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using SilverpineMods.CustomItemLoader;
using System;
using System.Text;

namespace SilverpineMods.Revealing;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency(CustomItemLoaderGuid, "3.0.7")]
[BepInDependency(AdditionalEquipmentSlotsGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "renegadex.silverpine.revealing";
    public const string PluginName = "Revealing";
    public const string PluginVersion = "1.1.1";
    public const string CustomItemLoaderGuid = "renegadex.silverpine.customitemloader";
    public const string AdditionalEquipmentSlotsGuid = "renegadex.silverpine.additionalequipmentslots";

    internal static ManualLogSource Log { get; private set; } = null!;
    private static bool initialized;

    private void Awake()
    {
        // Silverpine destroys the bootstrap host on entering gameplay. These
        // subscriptions and patches must survive it and must not be doubled.
        if (initialized) return;
        initialized = true;
        Log = Logger;
        RevealingRuntime.Initialize();
        Harmony.CreateAndPatchAll(typeof(PlayerExposurePatch), PluginGuid);
        Harmony.CreateAndPatchAll(typeof(PlayerVisibleDescriptionPatch), PluginGuid);
        try
        {
            Harmony.CreateAndPatchAll(typeof(CustomItemEditorAppearancePatch), PluginGuid);
        }
        catch (Exception error)
        {
            Logger.LogError("Revealing editor integration unavailable; existing pack settings " +
                "remain active. Check the Custom Item Loader version. " + error);
        }

        Logger.LogInfo($"Loaded {PluginName} {PluginVersion}. Found " +
            $"{RevealingRuntime.DefinitionCount} configured custom item(s).");
    }
}

[Flags]
internal enum Coverage { None = 0, Chest = 1, Waist = 2, Both = Chest | Waist }

internal static class RevealingRuntime
{
    private const string UnderTopId = "silverpine.equipslots.under-top";
    private const string UnderWaistId = "silverpine.equipslots.under-waist";
    private static CustomEquipmentSlotInfo? underTop, underWaist;
    private static readonly DefinitionCatalog Definitions = new(message => Plugin.Log.LogWarning(message));
    internal static int DefinitionCount => Definitions.Count;

    internal static void Initialize()
    {
        CustomEquipmentSlotRegistry.SlotRegistered += (_, args) => RememberSlot(args.Slot);
        foreach (var slot in CustomEquipmentSlotRegistry.GetSlots()) RememberSlot(slot);
        CustomItemApi.ItemRegistered += (_, args) => Register(args.Item);
        foreach (var info in CustomItemApi.GetRegisteredItems()) Register(info);
    }

    private static void Register(CustomItemInfo info) =>
        Definitions.Register(info.SourceJsonPath, info.PackId, info.ItemId, info.DisplayName, info.SpriteKey);

    private static void RememberSlot(CustomEquipmentSlotInfo slot)
    {
        if (slot.Id.Equals(UnderTopId, StringComparison.OrdinalIgnoreCase)) underTop = slot;
        if (slot.Id.Equals(UnderWaistId, StringComparison.OrdinalIgnoreCase)) underWaist = slot;
    }

    // Companion Party also resolves these three methods by name.
    internal static bool IsUnderTop(EquipmentSlotType slotType) => underTop?.SlotType == slotType;
    internal static bool IsUnderWaist(EquipmentSlotType slotType) => underWaist?.SlotType == slotType;

    internal static bool TryGet(Item? item, out RevealingSettings settings)
    {
        if (Definitions.Count != 0 && item?.spriteName is string key &&
            key.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            return Definitions.TryGet(key, out settings);
        settings = null!;
        return false;
    }

    internal static bool HasUnderLayer(Player player, Coverage area)
    {
        var slot = area == Coverage.Chest ? underTop : underWaist;
        return slot != null && player.equippedItems.TryGetValue(slot.SlotType, out var item) && item != null;
    }

    private static Coverage NativeCoverage(EquipmentSlotType slot, Item item)
    {
        Coverage result = Coverage.None;
        if (slot == EquipmentSlotType.Chest || IsUnderTop(slot)) result |= Coverage.Chest;
        if (slot == EquipmentSlotType.Legs || IsUnderWaist(slot)) result |= Coverage.Waist;
        if (item.TryGetItemComponent<ItemComponent_Accessory>(out var accessory) &&
            accessory.coveredSlots != null)
        {
            if (accessory.coveredSlots.Contains(EquipmentSlotType.Chest)) result |= Coverage.Chest;
            if (accessory.coveredSlots.Contains(EquipmentSlotType.Legs)) result |= Coverage.Waist;
        }
        return result;
    }

    private static Coverage OverrideCoverage(RevealingSettings settings) =>
        (settings.FullyCoversChest ? Coverage.Chest : Coverage.None) |
        (settings.FullyCoversWaist ? Coverage.Waist : Coverage.None);

    internal static bool IsExposed(Player player, Coverage area)
    {
        var primary = area == Coverage.Chest ? EquipmentSlotType.Chest : EquipmentSlotType.Legs;
        var equipment = player.equippedItems;
        if (equipment == null) return true;
        // The common case: native clothing directly occupies the requested slot.
        if (equipment.TryGetValue(primary, out var outer) && outer != null &&
            (!TryGet(outer, out var own) || (OverrideCoverage(own) & area) != 0))
            return false;

        foreach (var pair in equipment)
        {
            if (pair.Key == primary || pair.Value == null) continue;
            var covered = TryGet(pair.Value, out var settings)
                ? OverrideCoverage(settings) : NativeCoverage(pair.Key, pair.Value);
            if ((covered & area) != 0) return false;
        }
        return true;
    }

    private static bool ShowsLayer(Player player, EquipmentSlotType outer, Coverage area) =>
        player.equippedItems.TryGetValue(outer, out var item) && TryGet(item, out var settings) &&
        (OverrideCoverage(settings) & area) == 0;

    internal static DescriptionContext Describe(Player player)
    {
        // Native prompt building calls IsNude and IsExposed up to four times.
        // Compute both areas and any authored replacements in a single pass.
        Coverage covered = Coverage.None;
        StringBuilder? details = null;
        string? wearer = null;
        if (player.equippedItems == null) return new DescriptionContext(player, covered, null);
        foreach (var pair in player.equippedItems)
        {
            Item item = pair.Value;
            if (item == null) continue;
            if (!TryGet(item, out var settings))
            {
                covered |= NativeCoverage(pair.Key, item);
                continue;
            }

            Coverage actual = OverrideCoverage(settings);
            covered |= actual;
            if (actual != Coverage.None || settings.Description.Length == 0) continue;
            if (IsUnderTop(pair.Key) && !ShowsLayer(player, EquipmentSlotType.Chest, Coverage.Chest))
                continue;
            if (IsUnderWaist(pair.Key) && !ShowsLayer(player, EquipmentSlotType.Legs, Coverage.Waist))
                continue;

            wearer ??= PromptText.Normalize(player.playerName);
            if (wearer.Length == 0) wearer = "Player";
            string description = PromptText.Expand(settings.Description, wearer,
                player.pronouns.He(), player.pronouns.Him(), player.pronouns.His());
            string slotName = CustomEquipmentSlotRegistry.TryGetSlot((int)pair.Key, out var slot)
                ? slot.DisplayName : pair.Key.ToString();
            PromptText.AddRow(ref details, wearer, slotName, item.name, description);
            // Suppress generic wording for this item only in this prompt.
            // Sprite/gameplay exposure continues to use the actual overrides.
            covered |= NativeCoverage(pair.Key, item);
        }
        return new DescriptionContext(player, covered, details);
    }
}

internal readonly struct DescriptionContext
{
    internal DescriptionContext(Player player, Coverage covered, StringBuilder? details)
    {
        Player = player;
        Covered = covered;
        Details = details;
    }

    internal readonly Player? Player;
    internal readonly Coverage Covered;
    internal readonly StringBuilder? Details;
}

[HarmonyPatch(typeof(Player), "IsExposed")]
internal static class PlayerExposurePatch
{
    private static bool Prefix(Player __instance, EquipmentSlotType equipmentSlotType,
        ref bool __result, out bool __state)
    {
        __state = false;
        if (equipmentSlotType != EquipmentSlotType.Chest && equipmentSlotType != EquipmentSlotType.Legs)
            return true;

        var area = equipmentSlotType == EquipmentSlotType.Chest ? Coverage.Chest : Coverage.Waist;
        var context = PlayerVisibleDescriptionPatch.Current;
        __result = ReferenceEquals(context.Player, __instance)
            ? (context.Covered & area) == 0
            : RevealingRuntime.IsExposed(__instance, area);
        __state = __result && __instance.equippedItems != null && RevealingRuntime.HasUnderLayer(__instance, area);
        return false;
    }

    // Additional Equipment Slots treats any occupied under-slot as covered.
    // Correct that one case after its postfix, without uninstalling another mod.
    [HarmonyAfter(Plugin.AdditionalEquipmentSlotsGuid)]
    private static void Postfix(bool __state, ref bool __result)
    {
        if (__state) __result = true;
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.GetNPCVisibleObjectDescription))]
internal static class PlayerVisibleDescriptionPatch
{
    [ThreadStatic] internal static DescriptionContext Current;

    private static void Prefix(Player __instance, out DescriptionContext __state)
    {
        __state = Current;
        Current = RevealingRuntime.Describe(__instance);
    }

    private static void Postfix(Player __instance, ref string __result, DescriptionContext __state)
    {
        var context = Current;
        Current = __state;
        if (context.Details != null && ReferenceEquals(context.Player, __instance))
            __result = PromptText.Insert(__result, __instance.playerName, context.Details);
    }

    private static void Finalizer(DescriptionContext __state) => Current = __state;
}
