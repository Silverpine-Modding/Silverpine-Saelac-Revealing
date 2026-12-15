using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using SilverpineMods.CustomItemLoader;
using UnityEngine;

[BepInPlugin("revealing.checks", "Revealing checks", "1.0.0")]
[BepInDependency(Addon)]
public sealed class Checks : BaseUnityPlugin
{
    private const string Addon = "renegadex.silverpine.revealing";
    private const string Slots = "renegadex.silverpine.additionalequipmentslots";
    private const EquipmentSlotType Chest = EquipmentSlotType.Chest, Legs = EquipmentSlotType.Legs;
    private readonly List<string> report = new();

    private void Awake()
    {
        if (!Application.isBatchMode || !File.Exists(Path.Combine(Paths.GameRootPath, "revealing-test-only"))) return;
        try
        {
            Run();
            report.Add("PASS");
        }
        catch (Exception error) { report.Add("FAIL: " + error); }
        string path = Path.Combine(Paths.GameRootPath, "results.log");
        File.WriteAllLines(path + ".pending", report);
        File.Move(path + ".pending", path);
        // The runner stops this disposable process before any game scene loads.
        Thread.Sleep(Timeout.Infinite);
    }

    private void Check(bool passed, string label)
    {
        if (!passed) throw new Exception(label);
        report.Add("OK: " + label);
    }

    private static Item Custom(string id) =>
        CustomItemApi.TryCreateItem("reveal.checks:" + id, out var item) ? item :
            throw new Exception("Missing item: " + id);

    private static Item Plain(EquipmentSlotType slot) =>
        new("Plain " + slot, "plain", "", 1, ItemCategory.Clothing, ItemSound.Cloth, 0,
            new ItemComponent_Clothing(slot, false, ItemComponent_Clothing.ClothingTier.Leather));

    private static Player CreatePlayer(string name)
    {
        var go = new GameObject(name);
        go.SetActive(false);
        var player = go.AddComponent<Player>();
        player.playerName = name;
        player.sex = Sex.Female;
        player.pronouns = Pronouns.Female;
        player.damagable = go.AddComponent<Damagable>();
        player.statusEffectsTarget = go.AddComponent<StatusEffectsTarget>();
        return player;
    }

    private void Measure(string name, int count, Action action)
    {
        for (int i = 0; i < 100; i++) action();
        var timer = new Stopwatch();
        double[] trials = new double[5];
        for (int trial = 0; trial < trials.Length; trial++)
        {
            timer.Restart();
            for (int i = 0; i < count; i++) action();
            timer.Stop();
            trials[trial] = timer.Elapsed.TotalMilliseconds;
        }
        Array.Sort(trials);
        report.Add($"{name}: {count} calls, median of 5 runs: {trials[2]:F1} ms");
    }

    private void Run()
    {
        var plugin = Chainloader.PluginInfos[Addon];
        report.Add("Revealing " + plugin.Metadata.Version);
        var assembly = plugin.Instance.GetType().Assembly;
        var player = CreatePlayer("Mira");
        Player.Instance = player;
        var gear = player.equippedItems;
        string Prompt() => player.GetNPCVisibleObjectDescription();
        gear[Chest] = Plain(Chest);
        gear[Legs] = Plain(Legs);
        Measure("Plain description", 5000, () => Prompt());
        Measure("Plain IsNude", 50000, () => player.IsNude());
        gear[Chest] = Custom("shirt");
        gear[Legs] = Custom("pants");
        report.Add(Prompt());
        Measure("Two-item description", 5000, () => Prompt());
        Measure("Two-item IsNude", 50000, () => player.IsNude());
        if (Environment.GetCommandLineArgs().Contains("-benchmark-only")) return;
        Check(Chainloader.PluginInfos.ContainsKey(Slots) == Environment.GetCommandLineArgs().Contains("-expect-slots"),
            "Expected equipment-slot provider configuration loaded");

        string prompt = Prompt();
        Check(prompt.Contains("Wearer: Mira | Slot: Chest | Item: Check Shirt | Visible detail: She wears a shirt. A tear shows her back.") &&
              prompt.Contains("Wearer: Mira | Slot: Legs | Item: Check Pants | Visible detail: Mira has a visible knee.") &&
              !prompt.Contains("not wearing"), "Real prompt uses the correct wearer, items, slots and variables");
        Check(player.IsNude(), "Prompt-only suppression does not change the sprite");
        gear[Chest].spriteName = gear[Chest].spriteName.ToUpperInvariant();
        Check(player.IsNude() && Prompt().Contains("A tear shows her back"), "Older save-key casing works in game");
        gear[Chest] = Plain(Chest);
        Check(!player.IsNude() && !Prompt().Contains("not wearing") && Prompt().Contains("visible knee"),
            "Plain chest with described pants");
        gear[Chest] = Custom("blank");
        Check(Prompt().Contains("not wearing a top"), "Whitespace falls back to native text for the right area");
        gear[Legs] = Custom("blank");
        Check(Prompt().Contains("completely naked"), "Blank overrides preserve generic combined exposure");
        gear[EquipmentSlotType.Ring] = Custom("coat");
        Check(!player.IsNude() && !Prompt().Contains("not wearing") && !Prompt().Contains("Hidden text"),
            "Full coverage from another equipped item is cumulative and hides its description");
        gear.Clear();
        var accessory = Plain(EquipmentSlotType.Neck);
        accessory.AddItemComponent(new ItemComponent_Accessory(new List<EquipmentSlotType> { Chest }));
        gear[EquipmentSlotType.Neck] = accessory;
        Check(!player.IsNude() && Prompt().Contains("not wearing pants"), "Native accessory coverage is preserved");
        var detailed = Custom("lining");
        gear[EquipmentSlotType.Neck] = detailed;
        Check(Prompt().Contains("completely naked") && Prompt().Contains("Striped lining"),
            "An unrelated item does not hide native exposure");
        detailed.AddItemComponent(new ItemComponent_Accessory(new List<EquipmentSlotType> { Chest }));
        Check(player.IsNude() && Prompt().Contains("not wearing pants"),
            "A configured accessory replaces cloned coverage and suppresses only its own exposure text");
        gear.Clear();
        Check(!CustomItemApi.TryGetItem("reveal.checks:late", out _), "Unknown custom slot starts deferred");
        var late = CustomEquipmentSlotRegistry.RegisterSlot("checks.late", "Test late", 12345);
        gear[late.SlotType] = Custom("late");
        Check(!player.IsNude() && Prompt().Contains("not wearing a top"), "Deferred slot activates waist-only settings");
        var exposed = AccessTools.Method(typeof(Player), "IsExposed");
        Check(!(bool)exposed.Invoke(player, new object[] { late.SlotType }) &&
            (bool)exposed.Invoke(player, new object[] { EquipmentSlotType.Neck }),
            "Slot checks unrelated to chest and legs still use the base game");
        gear.Clear();
        if (Chainloader.PluginInfos.ContainsKey(Slots))
        {
            var patches = Harmony.GetPatchInfo(exposed);
            Check(patches.Postfixes.Any(p => p.owner == Slots), "Additional Equipment Slots remains patched");
            var top = (EquipmentSlotType)10007;
            var waist = (EquipmentSlotType)10008;
            gear[top] = Custom("lining");
            gear[waist] = Custom("belt");
            Check(player.IsNude() && Prompt().Contains("check lining") && !Prompt().Contains("Visible detail"),
                "Without outer garments, names remain but under-layer details stay hidden");
            gear[Chest] = Custom("shirt");
            gear[Legs] = Plain(Legs);
            Check(Prompt().Contains("Slot: Under-top") && !Prompt().Contains("Blue ribbon"),
                "Only the visible under-top is described");
            gear[Chest] = Plain(Chest);
            gear[Legs] = Custom("pants");
            Check(!Prompt().Contains("Striped lining") && Prompt().Contains("Slot: Under-waist"),
                "Only the visible under-waist is described");
            gear[Legs] = Custom("coat");
            Check(!Prompt().Contains("Visible detail"), "A covering outer override conceals under-layer descriptions");
            gear.Clear();
            gear[top] = Plain(top);
            Check(!player.IsNude() && Prompt().Contains("not wearing pants"), "A normal under-top still covers the chest");
        }

        gear.Clear();
        gear[Chest] = Custom("shirt");
        var other = CreatePlayer("Rowan");
        var patch = assembly.GetType("SilverpineMods.Revealing.PlayerVisibleDescriptionPatch", true);
        object[] args = { player, null };
        AccessTools.Method(patch, "Prefix").Invoke(null, args);
        try
        {
            Check(!player.IsNude() && other.IsNude(), "Prompt coverage applies only to the owner");
            Check(other.GetNPCVisibleObjectDescription().Contains("completely naked") && !player.IsNude(),
                "A nested description restores its caller's coverage");
            // Make the native description throw after the prefix ran. Its Harmony
            // finalizer must restore the outer context and not swallow the exception.
            other.statusEffectsTarget = null;
            bool threw = false;
            try { other.GetNPCVisibleObjectDescription(); }
            catch (NullReferenceException) { threw = true; }
            Check(threw && !player.IsNude() && other.IsNude(), "Failed nested prompts restore the caller too");
        }
        finally { AccessTools.Method(patch, "Finalizer").Invoke(null, new[] { args[1] }); }
        Check(player.IsNude(), "Finalizer restores normal gameplay exposure");

        var editor = typeof(CustomItemApi).Assembly.GetType("SilverpineMods.CustomItemLoader.CustomItemEditorUI", true);
        Check(Harmony.GetPatchInfo(AccessTools.Method(editor, "DrawVisuals")).Prefixes.Any(p => p.owner == Addon),
            "Appearance hook is installed");
        var integration = assembly.GetType("SilverpineMods.Revealing.EditorIntegration", true);
        var instance = Activator.CreateInstance(integration, BindingFlags.NonPublic | BindingFlags.Instance,
            null, new object[] { player.gameObject.AddComponent(editor) }, null);
        Check(instance != null, "Private editor controls bind under Unity Mono");
    }
}
