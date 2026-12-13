using Inno.Assets.Pipeline;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Assets", "Inno.Assets.Pipeline", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(IAuthoringAssetImporter), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringAssetProduct), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetImportExtensionUnavailableException), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetSerializationServices), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(NativeAssetSourceSerialization), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetDeploymentScope), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetChildPresentation), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetChildInfo), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetImportSettingsSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetSourceSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetArtifactWriter), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetBuildContext<>), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetBuildProcessor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetBuildProcessor<>), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AssetBuildProcessorAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorAssets), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IAuthoringChildContributor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringContributor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringChild), ScriptingApiScope.Editor)]
