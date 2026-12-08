function Get-GuardianEyeDatabaseConnectionString([string[]]$SecretsProjects) {
    $secretId = $env:GuardianEye__Database__ConnectionStringSecretId
    foreach ($project in $SecretsProjects) {
        if ($secretId) { break }
        if (-not $project) { continue }
        foreach ($line in (& dotnet user-secrets list --project $project 2>$null)) {
            if ($line -match '^GuardianEye:Database:ConnectionStringSecretId = (?<v>.*)$') {
                $secretId = $Matches.v
                break
            }
        }
        if ($secretId) { break }
    }
    if (-not $secretId) { throw 'No database secret id found: set the GuardianEye__Database__ConnectionStringSecretId environment variable (or GuardianEye:Database:ConnectionStringSecretId in User Secrets).' }
    if (-not (Get-Command bws -ErrorAction SilentlyContinue)) { throw 'bws was not found on PATH.' }
    if (-not $env:BWS_ACCESS_TOKEN) { throw 'BWS_ACCESS_TOKEN is not set in this session.' }

    $response = & bws secret get $secretId 2>$null | Out-String
    if ($LASTEXITCODE -ne 0) { throw "Could not retrieve database secret '$secretId' from Bitwarden Secrets Manager." }
    try { $value = ($response | ConvertFrom-Json).value } catch { throw 'Bitwarden returned an unreadable database secret response.' }
    if (-not $value) { throw "Bitwarden secret '$secretId' has no value." }
    return [string]$value
}
