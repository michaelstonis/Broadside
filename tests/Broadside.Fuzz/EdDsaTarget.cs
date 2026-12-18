using Broadside.Security.Cryptography;
using Broadside.Signatures.Validation;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>eddsa-verify</c> target (issue #525): reads the input as an EdDSA verification, a first byte choosing the curve (even:
/// Ed25519, odd: Ed448), then the public key, the signature and the rest as the message, and verifies it with the managed verifier;
/// shorter inputs are padded with zeros so every input reaches point decoding. Invariants: verification never throws, and it is
/// deterministic. The message is also hashed with the managed SHAKE256 in one call and in two pieces split at the second byte's
/// value, which must agree.
/// </summary>
/// <remarks>RFC 8032 §5.1.3, §5.1.7, §5.2.3, §5.2.7; FIPS 202 §6.2; ISO/TS 32002 §5.1.3, Table 4; ISO/TS 32001 §5.1.4.</remarks>
internal static class EdDsaTarget
{
    public static void Target(ReadOnlySpan<byte> data)
    {
        bool ed448 = !data.IsEmpty && (data[0] & 1) == 1;
        int keyLength = ed448 ? ManagedEdDsa.Ed448KeyLength : ManagedEdDsa.Ed25519KeyLength;
        int signatureLength = ed448 ? ManagedEdDsa.Ed448SignatureLength : ManagedEdDsa.Ed25519SignatureLength;
        byte[] padded = new byte[Math.Max(data.Length, 1 + keyLength + signatureLength)];
        data.CopyTo(padded);
        ReadOnlySpan<byte> key = padded.AsSpan(1, keyLength);
        ReadOnlySpan<byte> signature = padded.AsSpan(1 + keyLength, signatureLength);
        ReadOnlySpan<byte> message = padded.AsSpan(1 + keyLength + signatureLength);

        bool first = Verify(ed448, key, message, signature);
        if (first != Verify(ed448, key, message, signature))
        {
            throw new InvalidOperationException("The same verification gave two answers.");
        }

        int split = data.Length > 1 ? Math.Min(data[1], message.Length) : 0;
        if (!Shake(message).AsSpan().SequenceEqual(Shake(message[..split], message[split..])))
        {
            throw new InvalidOperationException("SHAKE256 of a message in two pieces is not SHAKE256 of the message.");
        }
    }

    private static bool Verify(bool ed448, ReadOnlySpan<byte> key, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) =>
        ed448 ? ManagedEdDsa.VerifyEd448(key, message, [], signature) : ManagedEdDsa.VerifyEd25519(key, message, signature);

    private static byte[] Shake(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second = default)
    {
        ManagedSha3 shake = ManagedSha3.CreateShake256(200);
        shake.AppendData(first);
        shake.AppendData(second);
        byte[] output = new byte[200];
        shake.GetHashAndReset(output);
        return output;
    }
}
