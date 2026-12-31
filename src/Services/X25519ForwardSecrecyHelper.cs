using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace UltimateControlCenter.Services;

/// <summary>
/// Ephemeral + session-scoped X25519 Diffie-Hellman Perfect Forward Secrecy helper powered by
/// .NET 11 native <see cref="X25519DiffieHellman"/> + HKDF-SHA256 + AES-256-GCM.
/// Envelope layout: <c>"UCCX25519V1"u8 (11B) | ushort senderSpkiLen (2B LE) | senderSpki | nonce (12B) | tag (16B) | ciphertext</c>.
/// </summary>
public static class X25519ForwardSecrecyHelper
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int MagicLength = 11; // "UCCX25519V1"
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int DerivedAesKeySize = 32;
    private const int MaxSpkiLength = 256;

    private static ReadOnlySpan<byte> EnvelopeMagic => "UCCX25519V1"u8;
    private static ReadOnlySpan<byte> HkdfDomainInfo => "ucc-x25519-pfs-v1"u8;

    public static bool IsSupported => X25519DiffieHellman.IsSupported;

    public static (byte[] PublicKeySpki, X25519DiffieHellman PrivateKey) GenerateKeyPair()
    {
        X25519DiffieHellman key = X25519DiffieHellman.GenerateKey();
        try
        {
            byte[] spki = key.ExportSubjectPublicKeyInfo();
            return (spki, key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static byte[] SealForPeer(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> recipientPublicKeySpki,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (recipientPublicKeySpki.IsEmpty)
            throw new ArgumentException("Recipient X25519 SubjectPublicKeyInfo must not be empty.", nameof(recipientPublicKeySpki));

        using X25519DiffieHellman recipientPublic = X25519DiffieHellman.ImportSubjectPublicKeyInfo(recipientPublicKeySpki);
        using X25519DiffieHellman ephemeralSender = X25519DiffieHellman.GenerateKey();

        byte[] senderSpki = ephemeralSender.ExportSubjectPublicKeyInfo();
        if (senderSpki.Length is <= 0 or > MaxSpkiLength)
            throw new CryptographicException("Unexpected X25519 SubjectPublicKeyInfo length.");

        int headerAndMacLen = MagicLength + sizeof(ushort) + senderSpki.Length + NonceSize + TagSize;
        byte[] envelope = new byte[headerAndMacLen + plaintext.Length];

        Span<byte> cursor = envelope;
        EnvelopeMagic.CopyTo(cursor);
        BinaryPrimitives.WriteUInt16LittleEndian(cursor.Slice(MagicLength, sizeof(ushort)), (ushort)senderSpki.Length);
        senderSpki.CopyTo(cursor.Slice(MagicLength + sizeof(ushort), senderSpki.Length));

        int nonceOffset = MagicLength + sizeof(ushort) + senderSpki.Length;
        Span<byte> nonce = cursor.Slice(nonceOffset, NonceSize);
        Span<byte> tag = cursor.Slice(nonceOffset + NonceSize, TagSize);
        Span<byte> ciphertext = cursor.Slice(headerAndMacLen, plaintext.Length);

        RandomNumberGenerator.Fill(nonce);

        Span<byte> rawSecret = stackalloc byte[X25519DiffieHellman.SecretAgreementSizeInBytes];
        Span<byte> aesKey = stackalloc byte[DerivedAesKeySize];
        Span<byte> zeroCheck = stackalloc byte[X25519DiffieHellman.SecretAgreementSizeInBytes];
        zeroCheck.Clear();

        try
        {
            ephemeralSender.DeriveRawSecretAgreement(recipientPublic, rawSecret);
            if (CryptographicOperations.FixedTimeEquals(rawSecret, zeroCheck))
                throw new CryptographicException("Rejected degenerate all-zero X25519 shared secret.");

            HKDF.DeriveKey(HashAlgorithmName.SHA256, rawSecret, aesKey, salt: nonce, info: HkdfDomainInfo);

            using var aes = new AesGcm(aesKey, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawSecret);
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    public static byte[] OpenFromPeer(
        ReadOnlySpan<byte> envelope,
        X25519DiffieHellman recipientPrivateKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        ArgumentNullException.ThrowIfNull(recipientPrivateKey);

        int minHeaderLen = MagicLength + sizeof(ushort) + 1 + NonceSize + TagSize;
        if (envelope.Length < minHeaderLen || !envelope[..MagicLength].SequenceEqual(EnvelopeMagic))
            throw new CryptographicException("Invalid UCCX25519V1 envelope header.");

        ushort senderSpkiLen = BinaryPrimitives.ReadUInt16LittleEndian(envelope.Slice(MagicLength, sizeof(ushort)));
        if (senderSpkiLen == 0 || senderSpkiLen > MaxSpkiLength)
            throw new CryptographicException("Invalid sender X25519 SPKI length in envelope.");

        int headerAndMacLen = MagicLength + sizeof(ushort) + senderSpkiLen + NonceSize + TagSize;
        if (envelope.Length < headerAndMacLen)
            throw new CryptographicException("Truncated UCCX25519V1 envelope.");

        ReadOnlySpan<byte> senderSpki = envelope.Slice(MagicLength + sizeof(ushort), senderSpkiLen);
        int nonceOffset = MagicLength + sizeof(ushort) + senderSpkiLen;
        ReadOnlySpan<byte> nonce = envelope.Slice(nonceOffset, NonceSize);
        ReadOnlySpan<byte> tag = envelope.Slice(nonceOffset + NonceSize, TagSize);
        ReadOnlySpan<byte> ciphertext = envelope[headerAndMacLen..];

        using X25519DiffieHellman senderPublic = X25519DiffieHellman.ImportSubjectPublicKeyInfo(senderSpki);

        Span<byte> rawSecret = stackalloc byte[X25519DiffieHellman.SecretAgreementSizeInBytes];
        Span<byte> aesKey = stackalloc byte[DerivedAesKeySize];
        Span<byte> zeroCheck = stackalloc byte[X25519DiffieHellman.SecretAgreementSizeInBytes];
        zeroCheck.Clear();

        byte[] plaintext = new byte[ciphertext.Length];
        try
        {
            recipientPrivateKey.DeriveRawSecretAgreement(senderPublic, rawSecret);
            if (CryptographicOperations.FixedTimeEquals(rawSecret, zeroCheck))
                throw new CryptographicException("Rejected degenerate all-zero X25519 shared secret.");

            HKDF.DeriveKey(HashAlgorithmName.SHA256, rawSecret, aesKey, salt: nonce, info: HkdfDomainInfo);

            using var aes = new AesGcm(aesKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawSecret);
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    public static string SealUtf8ToBase64Url(
        string plaintext,
        ReadOnlySpan<byte> recipientPublicKeySpki,
        ReadOnlySpan<byte> associatedData = default)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        byte[] utf8 = Utf8NoBom.GetBytes(plaintext);
        try
        {
            byte[] envelope = SealForPeer(utf8, recipientPublicKeySpki, associatedData);
            return Base64Url.EncodeToString(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }

    public static string SealUtf8ToBase64Url(
        string plaintext,
        string recipientPublicKeyBase64OrUrl,
        ReadOnlySpan<byte> associatedData = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientPublicKeyBase64OrUrl);
        byte[] spki = DecodeBase64OrBase64Url(recipientPublicKeyBase64OrUrl.AsSpan().Trim());
        return SealUtf8ToBase64Url(plaintext, spki, associatedData);
    }

    public static string OpenBase64UrlToUtf8(
        string envelopeBase64Url,
        X25519DiffieHellman recipientPrivateKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(envelopeBase64Url);
        ArgumentNullException.ThrowIfNull(recipientPrivateKey);

        byte[] envelope = DecodeBase64OrBase64Url(envelopeBase64Url.AsSpan().Trim());
        byte[] plainBytes = OpenFromPeer(envelope, recipientPrivateKey, associatedData);
        try
        {
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public static byte[] DecodeBase64OrBase64Url(ReadOnlySpan<char> encoded)
    {
        if (encoded.IsEmpty)
            throw new FormatException("Encoded Base64/Base64Url value cannot be empty.");

        if (encoded.Contains('+') || encoded.Contains('/'))
            return Convert.FromBase64String(encoded.ToString());

        ReadOnlySpan<char> unpadded = encoded.TrimEnd('=');
        if (Base64Url.IsValid(unpadded))
            return Base64Url.DecodeFromChars(unpadded);

        return Convert.FromBase64String(encoded.ToString());
    }
}
