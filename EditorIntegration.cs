#nullable enable

using HarmonyLib;
using SilverpineMods.CustomItemLoader;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SilverpineMods.Revealing;

internal sealed class EditorIntegration
{
    private static readonly Type EditorType = typeof(CustomItemApi).Assembly.GetType(
        "SilverpineMods.CustomItemLoader.CustomItemEditorUI", throwOnError: true)!;
    private static readonly Type DefinitionType = typeof(CustomItemApi).Assembly.GetType(
        "SilverpineMods.CustomItemLoader.ItemDefinition", throwOnError: true)!;

    internal static readonly MethodInfo AppearanceMethod = RequiredMethod("DrawVisuals", typeof(void), DefinitionType);
    private static readonly MethodInfo Foldout = RequiredMethod(
        "DrawFoldout", typeof(bool), typeof(string), typeof(bool).MakeByRefType());
    private static readonly MethodInfo BeginField = RequiredMethod("BeginField", typeof(void), typeof(string));
    private static readonly Action EndField = (Action)(AccessTools.Method(EditorType, "EndField", Type.EmptyTypes)
        ?? throw new MissingMethodException(EditorType.FullName, "EndField")).CreateDelegate(typeof(Action));
    private static readonly MethodInfo DrawHelp = RequiredMethod("DrawHelp", typeof(void), typeof(string));
    private static readonly MethodInfo DrawTextArea = RequiredMethod(
        "DrawWrappedTextInput", typeof(string), typeof(string), typeof(bool), typeof(float), typeof(float?), typeof(float));
    private static readonly GUILayoutOption[] ToggleSize = { GUILayout.MinHeight(44) };
    private static readonly ConditionalWeakTable<object, EditorIntegration> Editors = new();
    private static readonly ConditionalWeakTable<object, EditorItemState> Items = new();

    private delegate bool FoldoutControl(string label, ref bool expanded);
    private delegate string TextControl(string value, bool multiline, float minHeight, float? width, float reserved);
    private readonly FoldoutControl foldout;
    private readonly TextControl textArea;
    private readonly Action<string> beginField;
    private readonly Action<string> help;

    private EditorIntegration(object editor)
    {
        // Bind once per editor instead of allocating argument arrays, boxing
        // values and wrapping ExitGUIException on every IMGUI event.
        foldout = (FoldoutControl)Foldout.CreateDelegate(typeof(FoldoutControl), editor);
        textArea = (TextControl)DrawTextArea.CreateDelegate(typeof(TextControl), editor);
        beginField = (Action<string>)BeginField.CreateDelegate(typeof(Action<string>), editor);
        help = (Action<string>)DrawHelp.CreateDelegate(typeof(Action<string>), editor);
    }

    internal static void ValidateContract() => EditorItemData.GetExtensionField(DefinitionType);

    internal static void Draw(object editor, object definition) =>
        Editors.GetValue(editor, instance => new EditorIntegration(instance)).DrawItem(definition);

    private void DrawItem(object definition)
    {
        var state = Items.GetValue(definition, _ => new EditorItemState());
        bool wasExpanded = state.Expanded;
        bool expanded = foldout("Revealing", ref state.Expanded);
        if (expanded != wasExpanded) GUIUtility.ExitGUI();
        if (!expanded) return;

        state.Refresh(definition);
        if (state.Error != null)
        {
            help("The saved Revealing settings could not be read: " + state.Error);
            if (GUILayout.Button("Clear invalid Revealing settings"))
            {
                EditorItemData.Write(definition, null);
                GUIUtility.ExitGUI();
            }
            return;
        }

        var settings = state.Settings;
        bool enabled = settings != null;
        bool nextEnabled = GUILayout.Toggle(enabled, "Revealing", ToggleSize);
        if (nextEnabled != enabled)
        {
            EditorItemData.Write(definition, nextEnabled ? new RevealingSettings() : null);
            GUIUtility.ExitGUI();
        }
        if (settings == null)
        {
            help("Uses this item's base-game chest and waist coverage.");
            return;
        }

        bool chest = GUILayout.Toggle(settings.FullyCoversChest, "Fully covers chest", ToggleSize);
        bool waist = GUILayout.Toggle(settings.FullyCoversWaist, "Fully covers waist", ToggleSize);
        if (chest != settings.FullyCoversChest || waist != settings.FullyCoversWaist)
        {
            settings.FullyCoversChest = chest;
            settings.FullyCoversWaist = waist;
            EditorItemData.Write(definition, settings);
            GUIUtility.ExitGUI();
        }

        if (!settings.FullyCoversChest && !settings.FullyCoversWaist)
        {
            beginField("Revealing Description");
            string description;
            try { description = textArea(settings.Description, true, 100f, null, 0f); }
            finally { EndField(); }
            if (description != settings.Description)
            {
                settings.Description = description;
                EditorItemData.Write(definition, settings);
            }
            help("Describe what is visible while this item is worn. " +
                "The LLM receives the player's name, equipment slot, item name, and this description.");
            help("Player variables: %NAME% = player name, %HE% = he/she, " +
                "%HIM% = him/her, %HIS% = his/her. Example: A hole in the sock shows %HIS% heel.");
            help("A blank description uses the game's generic exposure wording " +
                "when no other equipped item covers that area.");
        }
        else
            help("Revealing Description is available when neither coverage box is selected.");
    }

    // Check return type and calling convention during patch installation so a
    // loader update cannot break the Appearance tab on every draw.
    private static MethodInfo RequiredMethod(string name, Type result, params Type[] parameters)
    {
        var method = AccessTools.Method(EditorType, name, parameters);
        if (method == null || method.IsStatic || method.ReturnType != result)
            throw new MissingMethodException(EditorType.FullName, name);
        return method;
    }
}

[HarmonyPatch]
internal static class CustomItemEditorAppearancePatch
{
    private static MethodBase TargetMethod()
    {
        EditorIntegration.ValidateContract();
        return EditorIntegration.AppearanceMethod;
    }

    private static void Prefix(object __instance, object __0) =>
        EditorIntegration.Draw(__instance, __0);
}
