<#
 Creates the secrets the API needs and stores them in the .NET user-secrets store
 (outside the repository, so they can never be committed).
 Usage:  .\scripts\setup-secrets.ps1            (random admin password is generated and shown once)
         .\scripts\setup-secrets.ps1 -AdminPassword "MyPass123"
#>
param([string]$AdminPassword = "")

$project = Join-Path $PSScriptRoot "..\src\AuctionApi"

function New-Secret {
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    [Convert]::ToBase64String($bytes)
}

if ([string]::IsNullOrWhiteSpace($AdminPassword)) {
    $AdminPassword = "Adm" + (Get-Random -Minimum 100000 -Maximum 999999) + "xY"
}

dotnet user-secrets set "Jwt:Key" (New-Secret) --project $project
dotnet user-secrets set "Integrity:Key" (New-Secret) --project $project
dotnet user-secrets set "Seed:AdminUsername" "admin" --project $project
dotnet user-secrets set "Seed:AdminPassword" $AdminPassword --project $project

Write-Host ""
Write-Host "Secrets saved. Administrator login:  admin / $AdminPassword"
