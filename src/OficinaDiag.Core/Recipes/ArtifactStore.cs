using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace OficinaDiag.Recipes;

public sealed class ArtifactStoreException : Exception
{
    public ArtifactStoreException(string reason, string message) : base(message) => Reason = reason;
    public string Reason { get; }
}

/// <summary>
/// Cache local de artefactos autorizados. Descarrega sempre para `.tmp`, verifica
/// o ficheiro completo e só depois o torna visível ao motor com um rename.
/// </summary>
public sealed class ArtifactStore : IRecipeArtifactResolver, IDisposable
{
    private static readonly Regex ArtifactIdPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z", RegexOptions.Compiled);
    private static readonly Regex Hex64Pattern = new(@"\A[0-9a-f]{64}\z", RegexOptions.Compiled);
    private static readonly HttpClient SharedHttp = new();

    private readonly string _root;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public ArtifactStore(string? root = null, HttpMessageHandler? httpHandler = null)
    {
        _root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OficinaDiag", "artifacts");
        if (httpHandler is null)
        {
            _http = SharedHttp;
        }
        else
        {
            _http = new HttpClient(httpHandler);
            _ownsHttp = true;
        }
    }

    public string Root => _root;

    public async Task<string> ResolveAsync(RecipeArtifactEntry entry, CancellationToken ct = default)
    {
        ValidateEntry(entry);
        Directory.CreateDirectory(_root);
        var finalPath = Path.Combine(_root, entry.Id + "-" + entry.Sha256 + ".apk");
        if (File.Exists(finalPath))
        {
            try
            {
                if (await VerifyFileAsync(finalPath, entry, ct).ConfigureAwait(false))
                    return finalPath;
            }
            catch (Exception ex) when (ex is ArtifactStoreException or IOException)
            {
                // Ficheiro em cache corrompido ou adulterado — remove e volta a
                // descarregar em vez de envenenar a cache permanentemente.
                try { File.Delete(finalPath); } catch { }
            }
        }

        var tmpPath = Path.Combine(_root, entry.Id + "-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var response = await _http.GetAsync(entry.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var destination = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(destination, ct).ConfigureAwait(false);
            }

            if (!await VerifyFileAsync(tmpPath, entry, ct).ConfigureAwait(false))
                throw new ArtifactStoreException("artifact-invalid", "artefacto falhou a verificação");
            File.Move(tmpPath, finalPath, overwrite: true);
            return finalPath;
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    private static async Task<bool> VerifyFileAsync(string path, RecipeArtifactEntry entry, CancellationToken ct)
    {
        string fileHash;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            fileHash = Convert.ToHexString(hash).ToLowerInvariant();
        }
        if (!string.Equals(fileHash, entry.Sha256, StringComparison.Ordinal))
            throw new ArtifactStoreException("hash-mismatch", "SHA-256 do artefacto diferente do catálogo");

        var certificate = ApkSigningBlockReader.TryReadFirstSignerCertificate(path);
        if (certificate is null)
            throw new ArtifactStoreException("signing-block-missing", "APK sem APK Signing Block v2/v3");
        var certHash = Convert.ToHexString(SHA256.HashData(certificate)).ToLowerInvariant();
        if (!string.Equals(certHash, entry.ApkCertSha256, StringComparison.Ordinal))
            throw new ArtifactStoreException("certificate-mismatch", "certificado do APK diferente do catálogo");
        return true;
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host is "127.0.0.1" or "::1" or "[::1]";

    internal static void ValidateEntry(RecipeArtifactEntry entry)
    {
        if (!ArtifactIdPattern.IsMatch(entry.Id))
            throw new ArtifactStoreException("invalid-id", "artifactId inválido");
        if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var url) ||
            (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(url.Host))))
            throw new ArtifactStoreException("url-not-https", "URL de artefacto tem de ser https (http só em loopback local)");
        if (!string.IsNullOrEmpty(url.UserInfo))
            throw new ArtifactStoreException("url-userinfo", "URL de artefacto não pode ter credenciais");
        if (string.IsNullOrWhiteSpace(entry.Version) || entry.Version.Length > 64)
            throw new ArtifactStoreException("invalid-version", "versão de artefacto inválida");
        if (!Hex64Pattern.IsMatch(entry.Sha256))
            throw new ArtifactStoreException("invalid-sha256", "sha256 do catálogo inválido");
        if (!Hex64Pattern.IsMatch(entry.ApkCertSha256))
            throw new ArtifactStoreException("invalid-cert-sha256", "apkCertSha256 do catálogo inválido");
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>Leitura mínima do APK Signing Block: primeiro certificado do primeiro signatário v2/v3.</summary>
internal static class ApkSigningBlockReader
{
    private const uint ApkSignatureSchemeV2Id = 0x7109871a;
    private const uint ApkSignatureSchemeV3Id = 0xf05368c0;
    // Bloco de assinatura real ocupa KB — 16 MiB evita overflow em (int)(size + 8)
    // e bloqueia alocações abusivas vindas de ficheiros malformados.
    private const ulong MaxSigningBlockBytes = 16UL * 1024 * 1024;
    private static readonly byte[] Magic = "APK Sig Block 42"u8.ToArray();

    public static byte[]? TryReadFirstSignerCertificate(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TryFindEndOfCentralDirectory(stream, out var centralDirectoryOffset)) return null;
            if (centralDirectoryOffset < 24) return null;

            var footerStart = centralDirectoryOffset - 24;
            var footer = ReadExact(stream, footerStart, 24);
            if (!footer.AsSpan(8).SequenceEqual(Magic)) return null;
            var size = BinaryPrimitives.ReadUInt64LittleEndian(footer.AsSpan(0, 8));
            if (size < 24 || size > MaxSigningBlockBytes) return null;
            var totalSize = (long)size + 8;
            var blockStart = centralDirectoryOffset - totalSize;
            if (blockStart < 0) return null;

            var block = ReadExact(stream, blockStart, (int)totalSize);
            return FirstSignerCertificate(block);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>O mesmo a partir do bloco já lido, do tamanho inicial até à marca final. Null se não o for.</summary>
    internal static byte[]? FirstSignerCertificate(byte[] block)
    {
        try
        {
            if (block.Length < 32 || !block.AsSpan(block.Length - 16).SequenceEqual(Magic)
                || BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(0, 8)) != (ulong)block.Length - 8) return null;
            var entriesEnd = block.Length - 24;
            var pos = 8;
            while (pos + 12 <= entriesEnd)
            {
                var entryLength = BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(pos, 8));
                if (entryLength < 4 || entryLength > (ulong)(entriesEnd - pos - 8)) return null;
                var valueLength = (int)entryLength - 4;
                var id = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(pos + 8, 4));
                if (id is ApkSignatureSchemeV2Id or ApkSignatureSchemeV3Id)
                {
                    var value = block.AsSpan(pos + 12, valueLength).ToArray();
                    return TryReadFirstCertificateFromSigners(value);
                }
                pos += 8 + (int)entryLength;
            }
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static byte[]? TryReadFirstCertificateFromSigners(byte[] value)
    {
        var reader = new LittleEndianReader(value);
        if (!reader.TryReadLength(out var signersLength) || signersLength > reader.Remaining) return null;
        var signersEnd = reader.Position + signersLength;
        if (!reader.TryReadLength(out var signerLength) || reader.Position + signerLength > signersEnd) return null;
        var signerEnd = reader.Position + signerLength;
        if (!reader.TryReadLength(out var signedDataLength) || reader.Position + signedDataLength > signerEnd) return null;
        var signedDataEnd = reader.Position + signedDataLength;

        if (!reader.TryReadLength(out var digestsLength) || reader.Position + digestsLength > signedDataEnd) return null;
        reader.Skip(digestsLength);
        if (!reader.TryReadLength(out var certificatesLength) || reader.Position + certificatesLength > signedDataEnd) return null;
        var certificatesEnd = reader.Position + certificatesLength;
        if (!reader.TryReadLength(out var certificateLength) || certificateLength == 0 ||
            reader.Position + certificateLength > certificatesEnd) return null;
        return reader.ReadBytes(certificateLength);
    }

    private static bool TryFindEndOfCentralDirectory(FileStream stream, out long centralDirectoryOffset)
    {
        centralDirectoryOffset = 0;
        const int eocdLength = 22;
        const int maxComment = 65535;
        var tailLength = (int)Math.Min(stream.Length, eocdLength + maxComment);
        if (tailLength < eocdLength) return false;
        var tailStart = stream.Length - tailLength;
        var tail = ReadExact(stream, tailStart, tailLength);
        for (var i = tailLength - eocdLength; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != 0x06054b50) continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + eocdLength + commentLength != tailLength) continue;
            centralDirectoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16, 4));
            return true;
        }
        return false;
    }

    private static byte[] ReadExact(Stream stream, long offset, int length)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private sealed class LittleEndianReader
    {
        private readonly byte[] _bytes;
        public LittleEndianReader(byte[] bytes) => _bytes = bytes;
        public int Position { get; private set; }
        public int Remaining => _bytes.Length - Position;

        public bool TryReadLength(out int length)
        {
            length = 0;
            if (Remaining < 4) return false;
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_bytes.AsSpan(Position, 4));
            Position += 4;
            if (value > int.MaxValue) return false;
            length = (int)value;
            return true;
        }

        public void Skip(int count) => Position += count;

        public byte[] ReadBytes(int count)
        {
            var result = _bytes.AsSpan(Position, count).ToArray();
            Position += count;
            return result;
        }
    }
}
