using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Xunit;
using Inno.Extensibility.Modules;

namespace Inno.Extensibility.Types.Tests;

public sealed class AssemblyClassifierTests
{
    private readonly AssemblyClassifier m_classifier = new();

    [Fact]
    public void AssemblyClassificationReadsBothMetadataDimensions()
    {
        Assembly asm = BuildDynamicAssembly("InnoPlugin", "Editor");
        Assert.Equal(AssemblyDomain.InnoPlugin, m_classifier.GetDomain(asm));
        Assert.Equal(AssemblyScope.Editor, m_classifier.GetScope(asm));
    }

    [Fact]
    public void MissingClassificationIsRejected()
    {
        Assembly asm = BuildDynamicAssembly(null, null);
        Assert.Throws<InvalidOperationException>(() => m_classifier.GetDomain(asm));
        Assert.Throws<InvalidOperationException>(() => m_classifier.GetScope(asm));
    }

    [Fact]
    public void ProcessClassificationReleasesACollectibleAssembly()
    {
        WeakReference assembly = ClassifyCollectibleAssembly();
        for (int attempt = 0; attempt < 10 && assembly.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(assembly.IsAlive);
        GC.KeepAlive(m_classifier);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference ClassifyCollectibleAssembly()
    {
        Assembly assembly = BuildDynamicAssembly("InnoPlugin", "Editor");
        var reader = new AssemblyClassifier();
        Assert.Equal(AssemblyDomain.InnoPlugin, m_classifier.GetDomain(assembly));
        Assert.Equal(AssemblyScope.Editor, reader.GetScope(assembly));
        return new WeakReference(assembly);
    }

    private static Assembly BuildDynamicAssembly(
        string? domainName,
        string? scopeName
    ) {
        var asmName = new AssemblyName("Inno.Dynamic." + Guid.NewGuid().ToString("N"));
        AssemblyBuilder asmBuilder = AssemblyBuilder.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.RunAndCollect);

        if (domainName is not null && scopeName is not null)
        {
            ConstructorInfo ctor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
            asmBuilder.SetCustomAttribute(new CustomAttributeBuilder(ctor, ["Inno.AssemblyDomain", domainName]));
            asmBuilder.SetCustomAttribute(new CustomAttributeBuilder(ctor, ["Inno.AssemblyScope", scopeName]));
        }

        ModuleBuilder module = asmBuilder.DefineDynamicModule("main");
        TypeBuilder type = module.DefineType("Inno.Dynamic.Placeholder", TypeAttributes.Public | TypeAttributes.Class);
        _ = type.CreateType();

        return asmBuilder;
    }
}
