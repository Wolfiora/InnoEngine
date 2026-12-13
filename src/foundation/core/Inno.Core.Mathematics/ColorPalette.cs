namespace Inno.Core.Mathematics;

/// <summary>
/// Provides normalized colors and converts byte channels to floating-point components.
/// </summary>
public readonly struct ColorPalette
{
    /// <summary>
    /// Gets fully transparent black.
    /// </summary>
    public Color transparent => new(0, 0, 0, 0);

    /// <summary>
    /// Gets opaque white.
    /// </summary>
    public Color white => new(1, 1, 1, 1);

    /// <summary>
    /// Gets opaque black.
    /// </summary>
    public Color black => new(0, 0, 0, 1);

    /// <summary>
    /// Gets opaque red.
    /// </summary>
    public Color red => FromBytes(255, 0, 0);

    /// <summary>
    /// Gets opaque green.
    /// </summary>
    public Color green => FromBytes(0, 255, 0);

    /// <summary>
    /// Gets opaque blue.
    /// </summary>
    public Color blue => FromBytes(0, 0, 255);

    /// <summary>
    /// Gets opaque yellow.
    /// </summary>
    public Color yellow => FromBytes(255, 255, 0);

    /// <summary>
    /// Gets opaque magenta.
    /// </summary>
    public Color magenta => FromBytes(255, 0, 255);

    /// <summary>
    /// Gets opaque cyan.
    /// </summary>
    public Color cyan => FromBytes(0, 255, 255);

    /// <summary>
    /// Gets opaque gray.
    /// </summary>
    public Color gray => FromBytes(128, 128, 128);

    /// <summary>
    /// Gets opaque light gray.
    /// </summary>
    public Color lightGray => FromBytes(211, 211, 211);

    /// <summary>
    /// Gets opaque dark gray.
    /// </summary>
    public Color darkGray => FromBytes(64, 64, 64);

    /// <summary>
    /// Gets opaque orange.
    /// </summary>
    public Color orange => FromBytes(255, 165, 0);

    /// <summary>
    /// Gets opaque pink.
    /// </summary>
    public Color pink => FromBytes(255, 192, 203);

    /// <summary>
    /// Gets opaque purple.
    /// </summary>
    public Color purple => FromBytes(128, 0, 128);

    /// <summary>
    /// Gets opaque brown.
    /// </summary>
    public Color brown => FromBytes(139, 69, 19);

    /// <summary>
    /// Gets opaque cornflower blue.
    /// </summary>
    public Color cornflowerBlue => FromBytes(100, 149, 237);

    /// <summary>
    /// Creates a normalized color from byte channel values.
    /// </summary>
    /// <param name="r">
    /// The red byte channel.
    /// </param>
    /// <param name="g">
    /// The green byte channel.
    /// </param>
    /// <param name="b">
    /// The blue byte channel.
    /// </param>
    /// <param name="a">
    /// The alpha byte channel; 255 is opaque.
    /// </param>
    /// <returns>
    /// A color with each byte channel divided by 255.
    /// </returns>
    public Color FromBytes(
        byte r,
        byte g,
        byte b,
        byte a = 255
    ) => new Color(r / 255f, g / 255f, b / 255f, a / 255f);
}
