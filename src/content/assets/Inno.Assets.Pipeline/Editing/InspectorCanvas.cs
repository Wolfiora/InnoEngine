using System;
using System.Globalization;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Draws local shapes and handles using the same input and scaling rules as document canvases.
/// </summary>
public sealed class InspectorCanvas
{
    private readonly InspectorContext m_owner;
    private readonly string m_id;
    private int m_index;

    internal InspectorCanvas(
        InspectorContext owner,
        string id
    ) {
        m_owner = owner;
        m_id = id;
    }

    /// <summary>
    /// Draws a line.
    /// </summary>
    /// <param name="x">
    /// Start X.
    /// </param>
    /// <param name="y">
    /// Start Y.
    /// </param>
    /// <param name="endX">
    /// End X.
    /// </param>
    /// <param name="endY">
    /// End Y.
    /// </param>
    /// <param name="color">
    /// Stroke color.
    /// </param>
    public void Line(
        float x,
        float y,
        float endX,
        float endY,
        string color
    ) => Draw("line", [x, y, endX, endY], color);

    /// <summary>
    /// Draws a rectangle.
    /// </summary>
    /// <param name="x">
    /// Left.
    /// </param>
    /// <param name="y">
    /// Top.
    /// </param>
    /// <param name="width">
    /// Width.
    /// </param>
    /// <param name="height">
    /// Height.
    /// </param>
    /// <param name="color">
    /// Stroke or fill color.
    /// </param>
    /// <param name="filled">
    /// Whether to fill the shape.
    /// </param>
    public void Rectangle(
        float x,
        float y,
        float width,
        float height,
        string color,
        bool filled = false
    ) => Draw(filled ? "fill" : "rect", [x, y, width, height], color);

    /// <summary>
    /// Draws a caption.
    /// </summary>
    /// <param name="text">
    /// Caption.
    /// </param>
    /// <param name="x">
    /// Left.
    /// </param>
    /// <param name="y">
    /// Top.
    /// </param>
    /// <param name="width">
    /// Width.
    /// </param>
    /// <param name="height">
    /// Height.
    /// </param>
    /// <param name="color">
    /// Text color.
    /// </param>
    public void Caption(
        string text,
        float x,
        float y,
        float width,
        float height,
        string color
    ) => Draw("caption", [x, y, width, height], color, text);

    /// <summary>
    /// Displays an image from an asset.
    /// </summary>
    /// <param name="assetID">
    /// Image asset identity.
    /// </param>
    /// <param name="x">
    /// Left.
    /// </param>
    /// <param name="y">
    /// Top.
    /// </param>
    /// <param name="width">
    /// Width.
    /// </param>
    /// <param name="height">
    /// Height.
    /// </param>
    /// <param name="output">
    /// Named image output, if applicable.
    /// </param>
    public void Image(
        Guid assetID,
        float x,
        float y,
        float width,
        float height,
        string output = ""
    ) => Draw("image", [x, y, width, height], output, assetID: assetID);

    /// <summary>
    /// Defines a draggable region. Use its total displacement with the original property value.
    /// </summary>
    /// <param name="id">
    /// Stable handle name.
    /// </param>
    /// <param name="x">
    /// Left.
    /// </param>
    /// <param name="y">
    /// Top.
    /// </param>
    /// <param name="width">
    /// Width.
    /// </param>
    /// <param name="height">
    /// Height.
    /// </param>
    /// <param name="enabled">
    /// Whether this handle accepts input.
    /// </param>
    /// <returns>
    /// Displacement for an active drag or release, otherwise null.
    /// </returns>
    public InspectorDrag? Drag(
        string id,
        float x,
        float y,
        float width,
        float height,
        bool enabled = true
    ) {
        string key = m_id + ":handle:" + id;
        m_owner.Add(new AssetEditorItem(key, "hit", id, bounds: [x, y, width, height], enabled: enabled));
        AssetEditorInput input = m_owner.input;
        return enabled && input.control == key && input.phase is "drag" or "release"
               ? new InspectorDrag(input.x, input.y, input.phase == "release")
               : null;
    }

    /// <summary>
    /// Draws a button that activates on pointer release.
    /// </summary>
    /// <param name="id">
    /// Stable control name.
    /// </param>
    /// <param name="label">
    /// Button text.
    /// </param>
    /// <param name="x">
    /// Left coordinate.
    /// </param>
    /// <param name="y">
    /// Top coordinate.
    /// </param>
    /// <param name="width">
    /// Button width.
    /// </param>
    /// <param name="height">
    /// Button height.
    /// </param>
    /// <param name="color">
    /// Text color.
    /// </param>
    /// <param name="enabled">
    /// Whether the button accepts pointer input.
    /// </param>
    /// <returns>
    /// True when the user releases the button.
    /// </returns>
    public bool Button(
        string id,
        string label,
        float x,
        float y,
        float width,
        float height,
        string color,
        bool enabled = true
    ) {
        string key = m_id + ":button:" + id;
        m_owner.Add(new AssetEditorItem(key, "button", label, color, [x, y, width, height], enabled: enabled));
        return enabled && m_owner.input.control == key && m_owner.input.phase == "release";
    }

    private void Draw(
        string kind,
        float[] bounds,
        string value,
        string label = "",
        Guid assetID = default
    ) {
        string key = m_id + ":shape:" + (m_index++).ToString(CultureInfo.InvariantCulture);
        m_owner.Add(new AssetEditorItem(key, kind, label, value, bounds, assetID: assetID));
    }
}

/// <summary>
/// Cumulative pointer movement in canvas coordinates.
/// </summary>
/// <param name="x">
/// Horizontal displacement since press.
/// </param>
/// <param name="y">
/// Vertical displacement since press.
/// </param>
/// <param name="released">
/// Whether this sample completes the drag.
/// </param>
public readonly record struct InspectorDrag(
    float x,
    float y,
    bool released
);
