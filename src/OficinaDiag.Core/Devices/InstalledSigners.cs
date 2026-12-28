using System.Formats.Asn1;
using System.Security.Cryptography;
using OficinaDiag.Recipes;

namespace OficinaDiag.Devices;

/// <summary>Uma app e o SHA-1 dos certificados que a assinam; vazio quando não se conseguiram ler.</summary>
internal sealed record InstalledSigner(string Package, IReadOnlyList<string> Certificates);

/// <summary>
/// Lê a resposta de <see cref="Exec.AdbCommands.ReadSideloadedSigners"/>: por app, «#pacote»,
/// «v2» ou «v1» e a assinatura em base64; no fim, «#fim», que nunca é um pacote por não ter ponto.
/// </summary>
internal static class InstalledSigners
{
    /// <summary><c>Complete</c> é falso quando a resposta foi cortada: podem faltar apps.</summary>
    internal static (IReadOnlyList<InstalledSigner> Apps, bool Complete) Parse(string? output)
    {
        var apps = new List<InstalledSigner>();
        var blocks = (output ?? "").ReplaceLineEndings("\n").Split('#');
        // O que vem antes do primeiro «#» não é de nenhuma app; o último bloco é o fim, ou uma app cortada.
        foreach (var block in blocks.Skip(1).SkipLast(1))
        {
            var lines = block.Split('\n', StringSplitOptions.TrimEntries);
            apps.Add(new(lines[0], Certificates(lines.ElementAtOrDefault(1), string.Concat(lines.Skip(2)))));
        }
        return (apps, blocks[^1].Trim() == "fim");
    }

    private static IReadOnlyList<string> Certificates(string? scheme, string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            IEnumerable<byte[]> found = scheme == "v2"
                ? ApkSigningBlockReader.FirstSignerCertificate(bytes) is { } certificate ? [certificate] : []
                : Pkcs7Certificates(bytes);
            // A lista de origem identifica os certificados por SHA-1.
            return found.Select(c => Convert.ToHexString(SHA1.HashData(c))).ToList();
        }
        catch (Exception ex) when (ex is FormatException or AsnContentException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>Assinatura antiga (META-INF/*.RSA): os certificados de um SignedData PKCS#7.</summary>
    private static List<byte[]> Pkcs7Certificates(byte[] signature)
    {
        var found = new List<byte[]>();
        if (signature.Length == 0) return found;
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var content = new AsnReader(signature, AsnEncodingRules.BER).ReadSequence();
        content.ReadObjectIdentifier();
        var signedData = content.ReadSequence(tag).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadEncodedValue(); // algoritmos
        signedData.ReadEncodedValue(); // conteúdo
        if (!signedData.PeekTag().HasSameClassAndValue(tag)) return found;
        var certificates = signedData.ReadSequence(tag);
        while (certificates.HasData) found.Add(certificates.ReadEncodedValue().ToArray());
        return found;
    }
}
