using System.Security.Cryptography;
using System.Text;

namespace Kairos.Api.Services;

/// <summary>
/// RFC 4122 version-5 (SHA-1 name-based) UUID generator, matching Python's
/// uuid.uuid5(uuid.NAMESPACE_URL, key) so stable point IDs are dedupe-compatible
/// with anything already ingested by the Python backend.
/// </summary>
public static class Uuid5
{
    public static readonly Guid NamespaceUrl = new("6ba7b811-9dad-11d1-80b4-00c04fd430c8");

    public static Guid Generate(Guid ns, string name)
    {
        var nsBytes = ns.ToByteArray();
        SwapByteOrder(nsBytes);

        var nameBytes = Encoding.UTF8.GetBytes(name);
        var data = new byte[nsBytes.Length + nameBytes.Length];
        Buffer.BlockCopy(nsBytes, 0, data, 0, nsBytes.Length);
        Buffer.BlockCopy(nameBytes, 0, data, nsBytes.Length, nameBytes.Length);

        var hash = SHA1.HashData(data);
        var newGuid = new byte[16];
        Array.Copy(hash, newGuid, 16);

        newGuid[6] = (byte)((newGuid[6] & 0x0F) | 0x50); // version 5
        newGuid[8] = (byte)((newGuid[8] & 0x3F) | 0x80); // variant RFC4122

        SwapByteOrder(newGuid);
        return new Guid(newGuid);
    }

    public static string Stable(params string[] parts)
    {
        var key = string.Join(":", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));
        return Generate(NamespaceUrl, key).ToString();
    }

    private static void SwapByteOrder(byte[] guid)
    {
        SwapBytes(guid, 0, 3);
        SwapBytes(guid, 1, 2);
        SwapBytes(guid, 4, 5);
        SwapBytes(guid, 6, 7);
    }

    private static void SwapBytes(byte[] guid, int left, int right)
    {
        (guid[left], guid[right]) = (guid[right], guid[left]);
    }
}
