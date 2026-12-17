using System;

namespace Inno.Core.Serialization.Tests;

internal readonly record struct CaptureConvertedValue(
    int number,
    Action? onWrite = null
);
