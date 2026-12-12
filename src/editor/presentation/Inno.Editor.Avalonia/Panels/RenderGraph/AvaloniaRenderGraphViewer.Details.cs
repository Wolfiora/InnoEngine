using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaRenderGraphViewer
{
    private void PresentDetails(
        RenderGraphSnapshot snapshot,
        GraphSelection selection
    ) {
        if (selection.resource is int index)
        {
            RenderGraphResourceSnapshot resource = snapshot.resources[index];
            if (selection.pass is { } owner)
            {
                RenderGraphResourceUseSnapshot[] accesses = owner.uses.Where(use => use.resourceIndex == index).ToArray();
                OpenDetails("Resource access", LeafName(resource.name));
                AddDetail("Pass", LeafName(owner.name));
                AddDetail(
                    "Access",
                    AccessLabel(accesses.Any(static use => use.reads), accesses.Any(static use => use.writes))
                );
                AddDetail("Usage", string.Join(", ", accesses.Select(static use => use.kind).Distinct()));
                AddAttachments(snapshot, owner, index);
            }
            else
            {
                OpenDetails("Resource", LeafName(resource.name));
            }
            AddResourceDetails(resource);
            if (selection.pass is null)
            {
                AddResourceUsers(snapshot, index);
            }
            AddQualifiedName(resource.name);
            if (selection.pass is { } qualifiedPass && LeafName(qualifiedPass.name) != qualifiedPass.name)
            {
                AddDetail("Qualified pass", qualifiedPass.name);
            }
        }
        else if (selection.pass is { } pass)
        {
            OpenDetails("Render pass", LeafName(pass.name));
            string status = pass.executionIndex is int order ? $"#{order + 1}" : snapshot.succeeded ? "Culled" : "Unscheduled";
            AddDetail("Execution", $"{status} · {pass.kind}");
            AddDetail("Phase", pass.phase.ToString());
            AddAttachments(snapshot, pass, null);
            if (pass.clearsPresentationTarget)
            {
                AddDetail("Presentation", "Clears presentation target");
            }
            foreach (IGrouping<int, RenderGraphResourceUseSnapshot> uses in pass.uses.GroupBy(static use => use.resourceIndex))
            {
                if ((uint)uses.Key < (uint)snapshot.resources.Count)
                {
                    AddDetail(
                        AccessLabel(uses.Any(static use => use.reads), uses.Any(static use => use.writes)),
                        snapshot.resources[uses.Key].name
                    );
                }
            }
            AddQualifiedName(pass.name);
        }

        if (selection.pass is not null || selection.resource is not null)
        {
            AddRelatedDiagnostics(snapshot, selection);
        }
    }

    private void OpenDetails(
        string heading,
        string name
    ) {
        DetailsHeading.Text = heading;
        Details.Children.Clear();
        DetailsPane.IsVisible = true;
        Details.Children.Add(
            new SelectableTextBlock
            {
                Text = name,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold
            }
        );
    }

    private void AddQualifiedName(string name)
    {
        if (LeafName(name) != name)
        {
            AddDetail("Qualified name", name);
        }
    }

    private void AddDetail(
        string label,
        string value
    ) {
        var name = new TextBlock { Text = label, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        name.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("EditorSecondaryTextBrush"));
        var text = new SelectableTextBlock { Text = value, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            ColumnSpacing = 8,
            Children = { name, text }
        };
        Grid.SetColumn(text, 1);
        Details.Children.Add(row);
    }

    private void AddAttachments(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot pass,
        int? resourceIndex
    ) {
        foreach (RenderGraphAttachmentSnapshot attachment in pass.attachments)
        {
            if ((uint)attachment.resourceIndex >= (uint)snapshot.resources.Count
                || (resourceIndex is int index && attachment.resourceIndex != index)
            ) {
                continue;
            }
            string slot = attachment.isDepth ? "Depth" : $"Color {attachment.slot}";
            string name = resourceIndex is null ? snapshot.resources[attachment.resourceIndex].name + "\n" : string.Empty;
            AddDetail(slot, $"{name}{attachment.loadAction} / {attachment.storeAction}");
        }
    }

    private void AddResourceDetails(RenderGraphResourceSnapshot resource)
    {
        AddDetail("Ownership", resource.imported ? "Imported" : "Transient");
        if (resource.texture is { } texture)
        {
            AddDetail("Texture", $"{texture.width} × {texture.height}");
            AddDetail("Format", texture.format.ToString());
        }
        else if (resource.buffer is { } buffer)
        {
            AddDetail("Buffer", $"{buffer.elementCount} × {buffer.elementStride} bytes");
        }
        if (resource.physicalSlot is int index)
        {
            AddDetail("Physical slot", index.ToString());
        }
    }

    private void AddResourceUsers(
        RenderGraphSnapshot snapshot,
        int resource
    ) {
        foreach (RenderGraphPassSnapshot pass in snapshot.passes)
        {
            RenderGraphResourceUseSnapshot[] accesses = pass.uses.Where(use => use.resourceIndex == resource).ToArray();
            if (accesses.Length != 0)
            {
                string order = pass.executionIndex is int index ? $"#{index + 1} " : snapshot.succeeded ? "Culled · " : "Unscheduled · ";
                AddDetail(AccessLabel(accesses.Any(static use => use.reads), accesses.Any(static use => use.writes)), order + pass.name);
            }
        }
    }

    private void AddRelatedDiagnostics(
        RenderGraphSnapshot snapshot,
        GraphSelection selection
    ) {
        string? resource = selection.resource is int index ? snapshot.resources[index].name : null;
        foreach (RenderGraphDiagnostic diagnostic in snapshot.diagnostics)
        {
            if ((selection.pass is { } pass && pass.name == diagnostic.passName)
                || (resource is not null && resource == diagnostic.resourceName)
            ) {
                AddDetail(diagnostic.severity.ToString(), $"{diagnostic.code} · {diagnostic.message}");
            }
        }
    }
}
