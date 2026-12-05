using System.Security.Cryptography;

namespace Vise.Workspace;

public static class ContentHash
{
    public static string Of(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
