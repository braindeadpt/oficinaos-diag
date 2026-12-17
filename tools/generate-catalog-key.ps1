# One-time setup for the OWNER only: generate the EC P-256 keypair that signs
# paid recipe catalog manifests.
#
#   .\tools\generate-catalog-key.ps1
#
# The PRIVATE key is written outside the repository (default:
# %USERPROFILE%\oficinaos-catalog-key.pem) with an owner-only ACL. Move it to an
# encrypted vault/USB. It must never live in CI, in this repository, or on the
# Cloud server. The script never prints the private key; it prints only the
# PUBLIC key to paste into SignedRecipeLoader.CatalogSigningPublicKey.
param(
    [string]$OutPath = (Join-Path $env:USERPROFILE 'oficinaos-catalog-key.pem')
)
$ErrorActionPreference = 'Stop'

if (Test-Path $OutPath) {
    Write-Error "$OutPath already exists — refusing to overwrite an existing catalog key. Delete it manually only if you really want to rotate."
}

$repo = Split-Path -Parent $PSScriptRoot
$resolvedOut = [System.IO.Path]::GetFullPath($OutPath)
$resolvedRepo = [System.IO.Path]::GetFullPath($repo)
if ($resolvedOut.StartsWith($resolvedRepo, [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Error "the catalog private key must be written outside the repository"
}

$parent = Split-Path -Parent $resolvedOut
if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }

$ec = [System.Security.Cryptography.ECDsa]::Create(
    [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $privPem = $ec.ExportPkcs8PrivateKeyPem()
    $pubB64 = [Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo())
} finally {
    $ec.Dispose()
}

[System.IO.File]::WriteAllText($resolvedOut, $privPem)
$acl = Get-Acl $resolvedOut
$acl.SetAccessRuleProtection($true, $false)
$rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
    [System.Security.Principal.WindowsIdentity]::GetCurrent().Name,
    'FullControl', 'Allow')
$acl.AddAccessRule($rule)
Set-Acl $resolvedOut $acl

Write-Host ""
Write-Host "=== CATALOG PUBLIC key — paste into SignedRecipeLoader.CatalogSigningPublicKey ==="
Write-Host $pubB64
Write-Host ""
Write-Host "=== CATALOG PRIVATE key — written outside the repo to $resolvedOut (owner-only ACL) ==="
Write-Host "1) Move it OFF this machine to an encrypted vault/USB."
Write-Host "2) The Cloud stores and serves signed envelopes, but must never have this key."
Write-Host "3) Never commit or copy the .pem into this repository."
