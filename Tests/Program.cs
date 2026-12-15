using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Mono.Cecil;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilverpineMods.Revealing;

// Exercise the installed loader's real ItemDefinition and PackDocument types.
// No game process, pack files, or Unity UI objects are modified by these tests.
string root = Path.GetFullPath(args.Length == 0 ? "." : args[0]);
string loaderPath = Path.Combine(root, "BepInEx/plugins/CustomItemLoader/CustomItemLoader.dll");
string[] dependencyDirectories = {
    Path.Combine(root, "BepInEx/core"),
    Path.Combine(root, "Silverpine_Data/Managed"),
    Path.Combine(root, "BepInEx/plugins/ModdingTools")
};
AssemblyLoadContext.Default.Resolving += (_, name) => {
    string? path = dependencyDirectories.Select(dir => Path.Combine(dir, name.Name + ".dll"))
        .FirstOrDefault(File.Exists);
    return path == null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
};
Assembly loader = AssemblyLoadContext.Default.LoadFromAssemblyPath(loaderPath);
Type definitionType = loader.GetType("SilverpineMods.CustomItemLoader.ItemDefinition", true)!;
int passed = 0;

void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS: " + description);
    passed++;
}

object Item(string json = "{}") => JsonConvert.DeserializeObject(json, definitionType)!;
JObject Json(object value) => JObject.Parse(JsonConvert.SerializeObject(value));

object plain = Item("""{"id":"normal","name":"Normal Shirt","unrelatedAddon":{"keep":42}}""");
Check(EditorItemData.Read(plain) == null, "Unconfigured items retain native behavior");
string original = JsonConvert.SerializeObject(plain);
EditorItemData.Write(plain, null);
Check(JsonConvert.SerializeObject(plain) == original, "Disabling a plain item is a no-op");
EditorItemData.Write(plain, new RevealingSettings {
    Description = "A hole reveals %HIS% back muscles."
});
Check(Json(plain)["revealing"]?["description"]?.Value<string>() ==
    "A hole reveals %HIS% back muscles.", "Settings serialize on the item with placeholders intact");
Check(Json(plain)["extensionData"] == null && Json(plain)["unrelatedAddon"]?["keep"]?.Value<int>() == 42,
    "Native extension-data serialization preserves other addons without a nested wrapper");

object legacy = Item("""
    {"id":"sock","revealing":{"fullyCoversChest":false,"fullyCoversWaist":true,
    "description":"Shows their heel through a hole","futureOption":"retain"}}
    """);
RevealingSettings loaded = EditorItemData.Read(legacy)!;
Check(!loaded.FullyCoversChest && loaded.FullyCoversWaist &&
    loaded.Description == "Shows their heel through a hole", "Version 1.0.0 settings load without migration");
loaded.FullyCoversChest = true;
loaded.FullyCoversWaist = false;
loaded.Description = "%NAME% wears this.\nA tear shows %HIS% knee.";
EditorItemData.Write(legacy, loaded);
object reloaded = Item(JsonConvert.SerializeObject(legacy));
RevealingSettings afterSave = EditorItemData.Read(reloaded)!;
Check(afterSave.FullyCoversChest && !afterSave.FullyCoversWaist &&
    afterSave.Description == loaded.Description, "Coverage and multiline descriptions survive save/reload");
Check(Json(reloaded)["revealing"]?["futureOption"]?.Value<string>() == "retain",
    "Unknown Revealing properties survive editing");

// This is the loader's Duplicate path: serialize and deserialize the definition.
object duplicate = Item(JsonConvert.SerializeObject(reloaded));
var duplicateSettings = EditorItemData.Read(duplicate)!;
duplicateSettings.Description = "Duplicate only";
EditorItemData.Write(duplicate, duplicateSettings);
Check(EditorItemData.Read(reloaded)!.Description == loaded.Description &&
    EditorItemData.Read(duplicate)!.Description == "Duplicate only", "Duplicated items have independent settings");
EditorItemData.Write(duplicate, null);
Check(EditorItemData.Read(duplicate) == null && Json(duplicate)["revealing"] == null,
    "Unchecking Revealing removes the saved override");
Check(EditorItemData.Read(Item(JsonConvert.SerializeObject(duplicate))) == null,
    "Removed settings stay removed after reload");

object mixedCase = Item("""
    {"ReVeAlInG":{"FullyCoversChest":true,"Description":"Old"},"anotherAddon":"keep"}
    """);
Check(EditorItemData.Read(mixedCase)!.FullyCoversChest, "Hand-authored casing is read compatibly");
EditorItemData.Write(mixedCase, new RevealingSettings { Description = "New" });
Check(Json(mixedCase)["ReVeAlInG"] == null &&
    Json(mixedCase)["revealing"]?["Description"] == null &&
    Json(mixedCase)["revealing"]?["description"]?.Value<string>() == "New",
    "Editing normalizes known property names without duplicate keys");
EditorItemData.Write(mixedCase, null);
Check(Json(mixedCase)["anotherAddon"]?.Value<string>() == "keep" &&
    !Json(mixedCase).Properties().Any(p => p.Name.Equals("revealing", StringComparison.OrdinalIgnoreCase)),
    "Disabling removes case-insensitive overrides and retains unrelated properties");

object malformed = Item("""{"revealing":{"fullyCoversChest":"yes"}}""");
string malformedJson = JsonConvert.SerializeObject(malformed);
bool rejected = false;
try { EditorItemData.Read(malformed); } catch (InvalidDataException) { rejected = true; }
Check(rejected && JsonConvert.SerializeObject(malformed) == malformedJson,
    "Malformed settings are reported without silently erasing saved data");
EditorItemData.Write(malformed, null);
Check(EditorItemData.Read(malformed) == null, "Explicit clearing recovers malformed data");
Check(EditorItemData.Read(Item("""{"revealing":{}}""")) is {
    FullyCoversChest: false, FullyCoversWaist: false, Description: ""
}, "Omitted fields retain the generic-fallback defaults");

Type packType = loader.GetType("SilverpineMods.CustomItemLoader.ItemPackDefinition", true)!;
Type documentType = loader.GetType("SilverpineMods.CustomItemLoader.CustomItemEditorUI+PackDocument", true)!;
object pack = JsonConvert.DeserializeObject("""{"packId":"test","items":[{"id":"shirt"}]}""", packType)!;
object document = Activator.CreateInstance(documentType, true)!;
const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
documentType.GetField("Pack", fields)!.SetValue(document, pack);
documentType.GetField("SourceText", fields)!.SetValue(document, JsonConvert.SerializeObject(pack));
documentType.GetField("SavedSnapshot", fields)!.SetValue(document, JsonConvert.SerializeObject(pack));
bool Dirty() => (bool)documentType.GetProperty("HasUnsavedChanges", fields)!.GetValue(document)!;
object packItem = ((IList)packType.GetField("items")!.GetValue(pack)!)[0]!;
Check(!Dirty(), "Real loader PackDocument starts clean");
EditorItemData.Write(packItem, new RevealingSettings { Description = "Test" });
Check(Dirty(), "Enabling Revealing triggers the loader's unsaved-change warning");
documentType.GetField("SavedSnapshot", fields)!.SetValue(document, JsonConvert.SerializeObject(pack));
Check(!Dirty(), "Saving the snapshot clears the dirty state");
var changed = EditorItemData.Read(packItem)!;
changed.FullyCoversWaist = true;
EditorItemData.Write(packItem, changed);
Check(Dirty(), "Coverage changes trigger the loader's unsaved-change warning");
documentType.GetField("SavedSnapshot", fields)!.SetValue(document, JsonConvert.SerializeObject(pack));
changed.Description = "Edited description";
EditorItemData.Write(packItem, changed);
Check(Dirty(), "Description changes trigger the loader's unsaved-change warning");
documentType.GetField("SavedSnapshot", fields)!.SetValue(document, JsonConvert.SerializeObject(pack));
EditorItemData.Write(packItem, null);
Check(Dirty(), "Disabling Revealing triggers the loader's unsaved-change warning");

// Inspect actual installed UI IL without constructing Unity objects outside the game.
using var module = ModuleDefinition.ReadModule(loaderPath);
var editor = module.GetType("SilverpineMods.CustomItemLoader.CustomItemEditorUI");
var visuals = editor.Methods.Single(m => m.Name == "DrawVisuals" && m.Parameters.Count == 1);
Check(visuals.Parameters[0].ParameterType.FullName == definitionType.FullName && !visuals.IsStatic,
    "Installed loader exposes the expected Appearance injection target");
Check(editor.Methods.Single(m => m.Name == "DrawDetailsPanel").Body.Instructions.Any(i =>
    i.Operand is MethodReference called && called.FullName == visuals.FullName),
    "Installed tabbed editor actually calls the Appearance injection target");
bool Method(string name, params string[] parameters) => editor.Methods.Any(m =>
    m.Name == name && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));
Check(Method("DrawFoldout", "System.String", "System.Boolean&") &&
    Method("BeginField", "System.String") && Method("EndField") &&
    Method("DrawHelp", "System.String") && Method("DrawWrappedTextInput", "System.String",
        "System.Boolean", "System.Single", "System.Nullable`1<System.Single>", "System.Single"),
    "Native foldout, wrapped description and help bindings match the installed editor");

object ordered = Item("""
    {"revealing":{"description":"Old","future":{"keep":42},"fullyCoversWaist":false,"fullyCoversChest":false}}
    """);
string snapshot = JsonConvert.SerializeObject(ordered);
var state = new EditorItemState();
state.Refresh(ordered);
var bindings = state.Settings!;
var future = EditorItemData.Block(ordered)!["future"];
bindings.Description = "New";
EditorItemData.Write(ordered, bindings);
state.Refresh(ordered);
Check(ReferenceEquals(bindings, state.Settings) && ReferenceEquals(future, EditorItemData.Block(ordered)!["future"]),
    "Redraw and typing reuse the binding and unrelated JSON objects");
bindings.Description = "Old";
EditorItemData.Write(ordered, bindings);
Check(JsonConvert.SerializeObject(ordered) == snapshot, "Undoing a text edit restores exact JSON ordering");
EditorItemData.Write(ordered, null);
state.Refresh(ordered);
Check(state.Settings == null && state.Error == null, "Clearing a block invalidates the editor cache");
var invalid = Item("""{"revealing":{"description":["invalid"]}}""");
state.Refresh(invalid);
Check(state.Settings == null && state.Error != null, "Non-text descriptions produce an editor warning");
EditorItemData.Write(invalid, null);
state.Refresh(invalid);
Check(state.Settings == null && state.Error == null, "Clearing malformed settings also clears the warning");
Check(EditorItemData.Read(Item("""{"Revealing":{"Description":"alias"},"revealing":{"description":"canonical"}}"""))!
    .Description == "canonical", "The canonical addon key wins over aliases");

string Fixture(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", file + ".json");
var warnings = new List<string>();
var catalog = new DefinitionCatalog(warnings.Add);
catalog.Register(Fixture("disabled"), "reveal.checks", "shirt", "Check Shirt", "shirt");
Check(catalog.Count == 0, "Disabled packs cannot contribute settings");
catalog.Register(Fixture("active"), "reveal.checks", "shirt", "Check Shirt", "shirt");
Check(catalog.Count == 1 && catalog.TryGet("shirt", out var shirt) && !shirt.FullyCoversChest &&
    !catalog.TryGet("late", out _), "Only published items from the selected source are active");
catalog.Register(Fixture("active"), "reveal.checks", "late", "Late Registration", "late");
Check(catalog.TryGet("late", out var late) && late.FullyCoversWaist, "Deferred registration activates its settings");
Check(catalog.TryGet("LATE", out var alternate) && ReferenceEquals(late, alternate),
    "Legacy sprite key casing resolves to the same settings");
catalog.Register(Fixture("edge-cases"), "edge", "invalid", "Bad", "bad");
catalog.Register(Fixture("edge-cases"), "edge", "duplicate", "Plain", "plain");
catalog.Register(Fixture("edge-cases"), "edge", "same", "Winner", "winner");
catalog.Register(Fixture("edge-cases"), "edge", "date", "Date", "date");
Check(warnings.Count == 1 && !catalog.TryGet("bad", out _) && !catalog.TryGet("plain", out _),
    "A malformed entry warns once; a plain first definition is not overridden by a duplicate");
Check(catalog.TryGet("winner", out var winner) && winner.Description == "First second",
    "Trimmed display name disambiguates duplicate IDs and multiline text is normalized");
Check(catalog.TryGet("date", out var date) && date.Description == "2026-01-02T10:00:00Z",
    "ISO date strings remain authored text");
catalog.Register(Fixture("missing"), "missing", "x", "X", "x");
Check(warnings.Count == 2 && catalog.Count == 4, "An unreadable source is isolated from registered settings");

const string plainDetail = "Shows their heel through a hole";
Check(ReferenceEquals(plainDetail, PromptText.Normalize(plainDetail)) &&
    ReferenceEquals(plainDetail, PromptText.Expand(plainDetail, "Alex", "he", "him", "his")),
    "Clean text without variables needs no string copy");
Check(PromptText.Normalize(" \n\t A\u00a0 \r\nB  C  ") == "A B C" && PromptText.Normalize("\n ") == "",
    "Whitespace cannot split a prompt record or suppress generic fallback");
Check(PromptText.Expand("%HE% walks! %HIS% hat fits %HIM%. %NAME%? %HE% nods.", "Mira", "she", "her", "her") ==
    "She walks! Her hat fits her. Mira? She nods.", "All four tokens expand with sentence capitalization");
Check(PromptText.Expand("50% %UNKNOWN% %NAME%%HIM% %", "A%HE%", "he", "him", "his") ==
    "50% %UNKNOWN% A%HE%him %", "Adjacent tokens, literal percent signs and token-like names are safe");
StringBuilder? rows = null;
PromptText.AddRow(ref rows, "Mira", "Under\ntop", "Blue   lining", "Striped!");
PromptText.AddRow(ref rows, "Mira", "Legs", "Pants", "Knee visible");
const string expected = "Visible clothing details for Mira (the player's character):\n" +
    "- Wearer: Mira | Slot: Under top | Item: Blue lining | Visible detail: Striped!\n" +
    "- Wearer: Mira | Slot: Legs | Item: Pants | Visible detail: Knee visible.";
Check(rows!.ToString() == expected, "Multiple items share a heading and each line identifies the wearer");
Check(PromptText.Insert("Mira (wears a hat (blue). ) (other mod)", "Mira", rows) ==
    "Mira (wears a hat (blue).\n" + expected + "\n) (other mod)", "Nested parentheses and other mods' suffixes survive");
Check(PromptText.Insert(null, "Mira", rows) == expected &&
    PromptText.Insert("Changed format", "Mira", rows) == "Changed format\n" + expected,
    "Unexpected prompt formats retain the entire original description");

Console.WriteLine($"All {passed} Revealing regression checks passed against Custom Item Loader {loader.GetName().Version}.");
