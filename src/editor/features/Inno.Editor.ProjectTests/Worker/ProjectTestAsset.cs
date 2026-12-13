using System;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestAsset(
    Guid id,
    Guid typeID,
    string path,
    byte[] properties,
    byte[] payload,
    long version
);
