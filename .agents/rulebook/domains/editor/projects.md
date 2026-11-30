---
paths: ["src/editor/**", "src/composition/editor/**"]
tags: [editor-projects]
---
# Editor projects

## 13. Editor projects and reference boundaries
- Business source in each project under `src/editor` uses a namespace exactly matching its csproj/assembly name. Feature directories organize files without adding namespace segments. For example, types under Inno.Editor.Inspection/PropertyDrawing still use namespace Inno.Editor.Inspection.
- UI-independent inspection metadata and editability belong to Inno.Editor.Inspection. ImGui InspectionDrawers, PropertyDrawers, their presentation registries and serialized-property renderers belong to Inno.Editor.Inspection.ImGui. Business Panels implement specific Drawers in their own projects and must not reference Inno.Editor.Panel.Inspector merely to extend inspection presentation.
- Inno.Editor.Project owns the project write lease and project services. Inno.Editor.Application composes the presentation-independent authoring product, including the headless loop and shared Editor render contributors. Inno.Editor.Interactive owns shared Shell and ImGui wiring; concrete platforms own native window and device policy. Features, project services, and automation cannot reference product composition. Inno.Editor.Application cannot reference Inno.Editor.Interactive, Shell, Panels, Workbench, ImGui, or concrete platform integrations.
- Inno.Editor.ProjectTests owns test discovery, filtering and reports. It may run a Play test only through the narrow PlayMode-owned Preview scope; PlayMode does not depend on ProjectTests.
- The sole namespace exception is Inno.Editor.ImGui/Widgets: all its types use namespace Inno.Editor.ImGui.ImGuiWidget.
- Inno.Editor.ImGui/Widgets contains only ImGuiWidget.*.cs files. Each widget's presentation, options, results and private state belong together in ImGuiWidget.<Feature>.cs. Do not create separate Widget helper files.
- Organize Editor project directories by independently understandable capabilities, such as Interactions, Documents, Zoom and PropertyDrawing. Do not mechanically scatter one feature's Actions, Menus, DragDrop, Runtime and Presentation into tiny type-role directories. Ambiguous Internal directories are prohibited; C# declarations, not directory names, express accessibility.
- Group Editor csproj ProjectReferences by public API boundary: the first ItemGroup contains only implementation dependencies absent from all public/protected APIs, each with PrivateAssets="compile"; the second contains only dependencies actually exposed through public signatures, base classes or interfaces. Remove unused references.
- Determine public reference visibility from actual API signatures, not merely runtime assembly use. Recheck the groups after changing public types, base classes, parameters, returns or properties.
