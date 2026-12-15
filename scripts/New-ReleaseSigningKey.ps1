<#
.SYNOPSIS
Generates an ECDSA NIST P-256 release manifest signing keypair OUTSIDE the repository.
.DESCRIPTION
Creates an offline private PEM file (to upload ONLY to GitHub Actions secret DL_RELEASE_SIGNING_KEY)
and prints the public SubjectPublicKeyInfo (Base64) string to register in
src/DLLauncher/Services/Security/ReleaseManifestService.cs -> DefaultTrustedPublicKeysSpki.
Never commit any private key (.pem) to source control.
#>
param(
    [string]$KeyId = "dl-release-2026-p256",
    [string]$OutputDir = (Join-Path $env:USERPROFILE ".dl-release-keys")
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$resolvedOut = [System.IO.Path]::GetFullPath($OutputDir)

if ($resolvedOut.StartsWith($repoRoot.Path, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to generate private release signing key inside the Git repository directory: $resolvedOut"
}

New-Item -ItemType Directory -Path $resolvedOut -Force | Out-Null
$privPath = Join-Path $resolvedOut "$KeyId.private.pem"
$pubPath = Join-Path $resolvedOut "$KeyId.public.spki.txt"

$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $privPem = $ecdsa.ExportECPrivateKeyPem()
    $spkiBytes = $ecdsa.ExportSubjectPublicKeyInfo()
    $spkiBase64 = [Convert]::ToBase64String($spkiBytes)

    [System.IO.File]::WriteAllText($privPath, $privPem, (New-Object System.Text.UTF8Encoding($false)))
    [System.IO.File]::WriteAllText($pubPath, $spkiBase64, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host ""
    Write-Host "=== DL Launcher Release Signing Keypair Generated ===" -ForegroundColor Cyan
    Write-Host "Key ID     : $KeyId"
    Write-Host "Private PEM: $privPath  (DO NOT COMMIT TO GIT)" -ForegroundColor Yellow
    Write-Host "Public SPKI: $pubPath"
    Write-Host ""
    Write-Host "1) Embed ONLY the public key below into ReleaseManifestVerifier.DefaultTrustedPublicKeysSpki:"
    Write-Host "   [""$KeyId""] = ""$spkiBase64""" -ForegroundColor Green
    Write-Host ""
    Write-Host "2) Upload the PRIVATE PEM content ONLY to GitHub Repository Secrets:"
    Write-Host "   - Secret name : DL_RELEASE_SIGNING_KEY"
    Write-Host "   - Variable    : DL_RELEASE_KEY_ID = $KeyId"
    Write-Host ""
}
finally {
    $ecdsa.Dispose()
}