namespace Inno.Rendering.Shaders.Native.Tests;

internal sealed class RegistryObservations
{
    internal int created;
    internal int disposed;
    internal bool conflict;

    internal void Bind(object extension)
    {
        if (extension is NodeRegistryProbe node) node.Bind(this);
        if (extension is RegistryFrontendProbe frontend) frontend.Bind(this);
    }
}
