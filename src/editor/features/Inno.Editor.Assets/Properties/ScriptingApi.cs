using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Assets", "Inno.Editor.Assets", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetCreationMenuAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetCreationContext), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetCreationTemplate), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetCreationTemplate<>), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetEditor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetFileEntry), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetEditorAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetEditorContext), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetOperationValidation), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetReferenceChoice), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetImportSettingsEdits), ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(AssetActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetCreationRequest), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetDraftAssignment), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetDraftEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(DataAssetPropertyEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(InputBindingEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(DataAssetDocuments), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(DataAssetInspection), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(DataAssetProperty), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorModulePropertyEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetImportSettingsRequest), ScriptingApiScope.Editor)]
