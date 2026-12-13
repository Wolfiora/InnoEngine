using System;
using System.Security.Cryptography;
using System.Text;

namespace Inno.Editor.Avalonia;

internal readonly struct InspectorCollectionKeys
{
    internal string Fingerprint(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
