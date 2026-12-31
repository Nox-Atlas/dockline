using System.Security.Cryptography;
using System.Text;

namespace Dockline.Core;

public static class Crypto
{
    public static byte[] Derive(byte[] secret, byte[] salt, string info, int length) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, length, salt, Encoding.UTF8.GetBytes(info));

    public static string RoomId(byte[] secret) => Convert.ToHexString(Derive(secret, [], "dockline room", 16)).ToLowerInvariant();

    public static string RelayToken(byte[] secret) => Convert.ToHexString(Derive(secret, [], "dockline relay", 32)).ToLowerInvariant();
}
