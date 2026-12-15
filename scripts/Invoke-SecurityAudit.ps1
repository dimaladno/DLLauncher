<#
.SYNOPSIS
Runs static repository security checks for secrets, insecure URLs, CSP, workflow pinning, and NuGet CVEs.
#>
param(
    [switch]$SkipDotnetAudit
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $repoRoot

$failures = New-Object System.Collections.Generic.List[string]

Write-Host "[1/5] Scanning tracked files for leaked private keys or hardcoded tokens..." -ForegroundColor Cyan
$tracked = git ls-files --cached --others --exclude-standard
$secretPatterns = @(
    '-----BEGIN (RSA |EC |OPENSSH |PGP )?PRIVATE KEY-----',
    'ghp_[A-Za-z0-9]{30,}',
    'github_pat_[A-Za-z0-9_]{30,}',
    'AKIA[0-9A-Z]{16}',
    'xox[baprs]-[A-Za-z0-9\-]{10,}'
)

foreach ($file in $tracked) {
    if (-not (Test-Path $file -PathType Leaf)) { continue }
    $ext = [System.IO.Path]::GetExtension($file).ToLowerInvariant()
    if ($ext -in @('.png', '.jpg', '.jpeg', '.ico', '.ttf', '.webp', '.woff2')) { continue }
    # Skip unit test synthetic redactor string definitions by exact check ONLY on SecurityOverhaulTests if needed,
    # Wait: SecurityOverhaulTests tests redaction without triggering real key regex lengths (>=30 chars).
    $text = [System.IO.File]::ReadAllText((Join-Path $repoRoot $file))
    foreach ($pat in $secretPatterns) {
        if ([regex]::IsMatch($text, $pat)) {
            $failures.Add("Potential secret pattern '$pat' matched in tracked file: $file")
        }
    }
}

Write-Host "[2/5] Checking src/ for disallowed cleartext http:// URLs..." -ForegroundColor Cyan
$srcFiles = $tracked | Where-Object { $_ -like 'src/*.cs' }
$httpRegex = 'http://[^\s"''`)]+'
foreach ($file in $srcFiles) {
    $lines = Get-Content (Join-Path $repoRoot $file)
    for ($i = 0; $i -lt $lines.Count; $i++) {
        foreach ($m in [regex]::Matches($lines[$i], $httpRegex)) {
            $u = $m.Value
            if ($u -like 'http://127.0.0.1*' -or
                $u -like 'http://localhost*' -or
                $u -eq 'http://auth.xboxlive.com' -or
                $u -eq 'http://timestamp.digicert.com') {
                continue
            }
            $failures.Add("Disallowed http:// URL '$u' in ${file}:$($i+1)")
        }
    }
}

Write-Host "[3/5] Verifying GitHub Actions workflows pin actions to full 40-char commit SHAs..." -ForegroundColor Cyan
$wfFiles = $tracked | Where-Object { $_ -like '.github/workflows/*.yml' }
foreach ($wf in $wfFiles) {
    $lines = Get-Content (Join-Path $repoRoot $wf)
    $hasTopPerms = ($lines -match '^permissions:\s*\{\s*\}').Count -gt 0
    if (-not $hasTopPerms) {
        $failures.Add("Workflow $wf lacks top-level 'permissions: {}'")
    }
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i].Trim()
        if ($line -match 'uses:\s*([^\s#]+)') {
            $ref = $Matches[1]
            if ($ref -notmatch '@[0-9a-f]{40}$') {
                $failures.Add("Unpinned GitHub Action reference '$ref' in ${wf}:$($i+1)")
            }
        }
    }
}

Write-Host "[4/5] Verifying website CSP and URL allowlist in docs/..." -ForegroundColor Cyan
$indexHtml = [IO.File]::ReadAllText((Join-Path $repoRoot "docs/index.html"))
if (-not ($indexHtml -match 'Content-Security-Policy' -and $indexHtml -match "script-src 'self'")) {
    $failures.Add("docs/index.html missing strict Content-Security-Policy with script-src 'self'")
}
$appJs = [IO.File]::ReadAllText((Join-Path $repoRoot "docs/app.js"))
if (-not ($appJs -match 'ALLOWED_RELEASE_HOSTS')) {
    $failures.Add("docs/app.js missing strict ALLOWED_RELEASE_HOSTS URL allowlist")
}

Write-Host "[5/5] Checking NuGet package vulnerabilities..." -ForegroundColor Cyan
if (-not $SkipDotnetAudit) {
    $dnCmd = if (Test-Path "C:\Users\dimaladno\.dotnet\dotnet.exe") { "C:\Users\dimaladno\.dotnet\dotnet.exe" } else { "dotnet" }
    $pkgOut = & $dnCmd list DLLauncher.sln package --vulnerable --include-transitive 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or ($pkgOut -match 'has the following vulnerable packages')) {
        $failures.Add("NuGet vulnerability check failed or reported vulnerable packages.`n$pkgOut")
    }
}

if ($failures.Count -gt 0) {
    Write-Host "`nSECURITY AUDIT FAILED:" -ForegroundColor Red
    foreach ($f in $failures) { Write-Host " - $f" -ForegroundColor Red }
    exit 1
}

Write-Host "`nALL SECURITY AUDIT CHECKS PASSED (0 violations)." -ForegroundColor Green
exit 0