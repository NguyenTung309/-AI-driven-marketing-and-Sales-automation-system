<#
.SYNOPSIS
Replays a Pancake webhook payload to the unified ClawBot endpoint.

.DESCRIPTION
POST {CLAWBOT_PUBLIC_BASE_URL}/webhooks/pancake/{PANCAKE_WEBHOOK_TOKEN}.
Pancake does not sign webhooks; the endpoint authenticates by path token and source IP.
Replaying from another machine requires Pancake__Webhook__AllowedIps to include that IP
(or be empty) on the target API.

Required environment variables:
  CLAWBOT_PUBLIC_BASE_URL   Public origin, no trailing slash
  PANCAKE_WEBHOOK_TOKEN     Same value as the API's Pancake__Webhook__Token
  PANCAKE_WEBHOOK_PAYLOAD   JSON string or path to a .json file

.EXAMPLE
  ./deploy/pancake-webhook-replay.ps1 -DryRun
#>
param([switch]$DryRun)
$ErrorActionPreference = "Stop"

function Read-RequiredEnv([string]$name) {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ([string]::IsNullOrWhiteSpace($value)) { throw "$name is required" }
    return $value
}

$baseUrl = (Read-RequiredEnv "CLAWBOT_PUBLIC_BASE_URL").TrimEnd("/")
$token = Read-RequiredEnv "PANCAKE_WEBHOOK_TOKEN"
$payload = Read-RequiredEnv "PANCAKE_WEBHOOK_PAYLOAD"
if (Test-Path -LiteralPath $payload) { $payload = Get-Content -LiteralPath $payload -Raw }
$null = $payload | ConvertFrom-Json   # fail fast on invalid JSON

$url = "$baseUrl/webhooks/pancake/$token"
$masked = "$baseUrl/webhooks/pancake/***"
if ($DryRun) {
    Write-Host "DRY RUN: POST $masked ($($payload.Length) bytes)"
    exit 0
}
$response = Invoke-WebRequest -Method Post -Uri $url -ContentType "application/json" -Body $payload -UseBasicParsing
Write-Host "POST $masked -> $($response.StatusCode)"
