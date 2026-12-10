using System;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

internal readonly record struct AssetChildImport(
    string producerID,
    Guid localID,
    AssetObject asset,
    AssetChildPresentation presentation,
    ReadOnlyMemory<byte> runtimePayload,
    AssetDeploymentScope deploymentScope
);
