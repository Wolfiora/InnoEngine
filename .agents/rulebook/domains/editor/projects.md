---
paths: ["src/editor/**", "src/composition/editor/**"]
tags: [editor-projects]
---
# Editor projects

## 13. Editor projects and reference boundaries
- Business source in each project under `src/editor` uses a namespace exactly matching its csproj/assembly name. Feature directories organize files without adding namespace segments. For example, types under Inno.Editor.Inspection/PropertyDrawing still use namespace Inno.Editor.Inspection.
- UI-independent inspection metadata, editability and extension contracts belong to Inno.Editor.Inspection. The Avalonia workbench renders these contracts.
- Inno.Editor.Project owns the project write lease and project services. Inno.Editor.Application composes the presentation-independent authoring product and shared Editor render contributors. Inno.Editor.Interactive owns shared Shell and frame driving; concrete platforms own native window and device policy. Features, project services, and automation cannot reference product composition. Inno.Editor.Application cannot reference Inno.Editor.Interactive, Shell, Avalonia presentation, or concrete platform integrations.
- Inno.Editor.ScriptExecution composes the headless Editor execution role with metadata and module loading supplied by the executable entry. It does not own authoring documents, desktop presentation, or CLI sessions. Player composition does not reference Editor script execution.
- Inno.Editor.ProjectTests owns test discovery, filtering and reports. It may run a Play test only through the narrow PlayMode-owned Preview scope; PlayMode does not depend on ProjectTests.
- Organize Editor project directories by independently understandable capabilities, such as Interactions, Documents, Zoom and PropertyDrawing. Do not mechanically scatter one feature's Actions, Menus, DragDrop, Runtime and Presentation into tiny type-role directories. Ambiguous Internal directories are prohibited; C# declarations, not directory names, express accessibility.
- Group Editor csproj ProjectReferences by public API boundary: the first ItemGroup contains only implementation dependencies absent from all public/protected APIs, each with PrivateAssets="compile"; the second contains only dependencies actually exposed through public signatures, base classes or interfaces. Remove unused references.
- Determine public reference visibility from actual API signatures, not merely runtime assembly use. Recheck the groups after changing public types, base classes, parameters, returns or properties.
