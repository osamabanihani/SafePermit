<#
  First real-provider smoke test for SafePermit AI. PREPARED, NOT RUN.

  Without -Live it sends NOTHING: it prints the checklist and runs the smoke command without --live, which refuses.
  With -Live it makes exactly ONE real request with the built-in synthetic scenario (SMOKE-FIRE-EXTINGUISHER-LABEL), no retries,
  but only after you confirm, one by one, that credentials, the spending limit and the vendor data terms are in place,
  and type the approval phrase. The key is typed at a hidden prompt, lives only in this process's environment, is never written
  to a file or to the command line, and is removed when the script ends.

  Examples (PowerShell, from the repository root):
    ./tools/ai-smoke-first-run.ps1 -Vendor openai -Model <exact model id> -InputPerMillion <usd> -OutputPerMillion <usd>           # dry run
    ./tools/ai-smoke-first-run.ps1 -Vendor openai -Model <exact model id> -InputPerMillion <usd> -OutputPerMillion <usd> -Live     # ONE real request
#>
param(
    [ValidateSet('openai', 'anthropic', 'gemini')][string]$Vendor = 'openai',
    [Parameter(Mandatory = $true)][string]$Model,
    [Parameter(Mandatory = $true)][decimal]$InputPerMillion,
    [Parameter(Mandatory = $true)][decimal]$OutputPerMillion,
    [int]$MaxOutputTokens = 4000,
    [switch]$Live
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/SafePermit.Web'
$recordDir = Join-Path $repo 'tests/SafePermit.Web.Tests/Fixtures/ai'
$vendorKey = @{ openai = 'OpenAI'; anthropic = 'Anthropic'; gemini = 'Gemini' }[$Vendor]

if ($Model -match 'latest') { throw "Use an exact pinned model id, not a 'latest' alias." }

Write-Host "Smoke test plan: vendor=$Vendor model=$Model prices=$InputPerMillion/$OutputPerMillion USD per million tokens, output cap $MaxOutputTokens tokens."
Write-Host "Worst case for the one request is about $([math]::Round([double]$OutputPerMillion * $MaxOutputTokens / 1000000 + [double]$InputPerMillion * 3000 / 1000000, 4)) USD."

if (-not $Live) {
    Write-Host "DRY RUN: nothing will be sent. Running the smoke command without --live (it must refuse)."
    & dotnet run --project $project -c Release -- --ai-smoke --provider $Vendor
    Write-Host "Exit code above should be 3 (refused before any request). Add -Live only after you approve a real request."
    exit 0
}

Write-Host ""
Write-Host "You are about to send ONE REAL request to $Vendor. Answer each line with the word yes."
foreach ($q in @(
    "I created a NEW test-only key for this purpose (not a production key)",
    "A hard spending limit or small prepaid balance is set on that account/project",
    "I have read $Vendor's current data-handling terms and accept them for invented, non-sensitive test text",
    "I understand the request text is fixed and synthetic, and the answer is stored as a fixture only if I read it first")) {
    if ((Read-Host $q) -ne 'yes') { Write-Host "Not confirmed. Nothing was sent."; exit 3 }
}
if ((Read-Host "Type exactly: I APPROVE ONE REAL REQUEST") -ne 'I APPROVE ONE REAL REQUEST') { Write-Host "Not approved. Nothing was sent."; exit 3 }

$secure = Read-Host "Paste the $Vendor test key (hidden)" -AsSecureString
$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    Set-Item "Env:Ai__${vendorKey}__ApiKey" ([Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr))
    Set-Item "Env:Ai__${vendorKey}__Model" $Model
    Set-Item "Env:Ai__${vendorKey}__InputPerMillion" "$InputPerMillion"
    Set-Item "Env:Ai__${vendorKey}__OutputPerMillion" "$OutputPerMillion"
    $env:Ai__MaxOutputTokens = "$MaxOutputTokens"
    # Ai:Enabled and Ai:EvaluationReference are deliberately NOT set: the application itself stays off.

    # The smoke command checks its own configuration (key and model present) and refuses before any request if something is missing.
    New-Item -ItemType Directory -Force $recordDir | Out-Null
    & dotnet run --project $project -c Release -- --ai-smoke --provider $Vendor --live --record-dir $recordDir
    $code = $LASTEXITCODE
    Write-Host "Smoke exit code: $code  (0 ok, 3 refused, 4 request failed, 5 answer invalid)."
    Write-Host "READ the recorded file under $recordDir before committing it. Then revoke or delete the test key at the vendor."
    exit $code
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    foreach ($n in "Ai__${vendorKey}__ApiKey", "Ai__${vendorKey}__Model", "Ai__${vendorKey}__InputPerMillion", "Ai__${vendorKey}__OutputPerMillion", 'Ai__MaxOutputTokens') {
        Remove-Item "Env:$n" -ErrorAction SilentlyContinue
    }
}
