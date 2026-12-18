using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OficinaDiag.Recipes;

static int Usage()
{
    Console.Error.WriteLine("uso: dotnet run --project tools/SignRecipe -- <manifest.json> --key <catalogo.pem> --out <envelope.json> [--print-public]");
    return 2;
}

if (args.Length < 5)
    return Usage();

var manifestPath = args[0];
string? keyPath = null;
string? outPath = null;
var printPublic = args.Contains("--print-public", StringComparer.Ordinal);
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--key" && i + 1 < args.Length) keyPath = args[++i];
    else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
}
if (keyPath is null || outPath is null)
    return Usage();

try
{
    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
    var fullKey = Path.GetFullPath(keyPath);
    if (fullKey.StartsWith(repoRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fullKey, repoRoot, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("a chave privada do catálogo não pode estar dentro do repositório");

    var manifestBytes = await File.ReadAllBytesAsync(manifestPath);
    var manifestJson = new UTF8Encoding(false, true).GetString(manifestBytes);
    var recipe = RecipeLoader.Load(manifestJson);
    if (recipe.Product is null)
        throw new InvalidOperationException("só se assinam manifestos pagos com product");

    var pem = await File.ReadAllTextAsync(fullKey);
    using var ec = ECDsa.Create();
    ec.ImportFromPem(pem);
    var signature = ec.SignData(manifestBytes, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    var envelope = new
    {
        keyId = "catalog-1",
        manifest = Convert.ToBase64String(manifestBytes),
        sig = Convert.ToBase64String(signature),
    };
    var json = JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    var outFull = Path.GetFullPath(outPath);
    Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
    await File.WriteAllTextAsync(outFull, json, new UTF8Encoding(false));
    Console.WriteLine("sign-recipe: envelope escrito: " + outFull);
    Console.WriteLine("sign-recipe: receita: " + recipe.Id + " " + recipe.Version + " produto " + recipe.Product);
    if (printPublic)
        Console.WriteLine("sign-recipe: public=" + Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or RecipeValidationException or InvalidOperationException or DecoderFallbackException)
{
    Console.Error.WriteLine("sign-recipe: " + ex.Message);
    return 1;
}
