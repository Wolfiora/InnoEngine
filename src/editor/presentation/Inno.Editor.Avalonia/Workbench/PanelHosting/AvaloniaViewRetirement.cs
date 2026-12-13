using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Threading;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.view-retirement")]
internal sealed class AvaloniaViewRetirement : EditorModule
{
    private readonly ControlMetadata m_metadata = new();
    private bool m_running;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => m_running = true;

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => m_running = false;

    internal void TrackRetirement(Assembly assembly)
    {
        if (!m_running)
        {
            throw new InvalidOperationException("The presentation generation has retired.");
        }
        if (AssemblyLoadContext.GetLoadContext(assembly) is not { IsCollectible: true } loadContext)
        {
            return;
        }
        loadContext.Unloading -= m_metadata.RetirePresentation;
        loadContext.Unloading += m_metadata.RetirePresentation;
    }

    // Unload can follow editor shutdown. The load context owns only its metadata callback,
    // which cannot retain the module, its project, or its views.
    private sealed class ControlMetadata
    {
        internal void RetirePresentation(AssemblyLoadContext loadContext)
        {
            loadContext.Unloading -= RetirePresentation;
            List<Type> types = [];
            foreach (Assembly assembly in loadContext.Assemblies)
            {
                AssetLoader.InvalidateAssemblyCache(assembly.GetName().Name!);
                types.AddRange(GetControlTypes(assembly));
            }
            if (types.Count == 0)
            {
                return;
            }

            ClearPropertyMetadata(types, loadContext.Name);

            // Queued visual work can look up metadata again after synchronous detachment. Keep weak
            // references so the dispatcher cannot hold a collectible generation during shutdown.
            WeakReference<Type>[] retiredTypes = types.Select(static type => new WeakReference<Type>(type)).ToArray();
            string? contextName = loadContext.Name;
            Dispatcher.UIThread.Post(
                () => ClearPropertyMetadata(
                    retiredTypes.Select(static reference => reference.TryGetTarget(out Type? type) ? type : null).OfType<Type>(),
                    contextName
                ),
                DispatcherPriority.Background
            );
        }

        private void ClearPropertyMetadata(
            IEnumerable<Type> types,
            string? contextName
        ) {
            if (!AvaloniaPropertyRegistry.Instance.UnregisterByModule(types))
            {
                throw new InvalidOperationException($"Failed to retire Avalonia property metadata for '{contextName}'.");
            }
        }

        private IEnumerable<Type> GetControlTypes(Assembly assembly)
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                types = exception.Types;
            }
            return types.OfType<Type>().Where(static type => type.IsSubclassOf(typeof(AvaloniaObject)));
        }
    }
}
