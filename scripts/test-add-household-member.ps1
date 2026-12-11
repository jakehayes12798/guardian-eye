$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'add-household-member.ps1')

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Assertion failed: $Message" }
}

$authority = 'https://synthetic.auth0.example'
$ownerSubject = "$authority/|google-oauth2|synthetic-owner"
$newSubject = "$authority/|google-oauth2|synthetic-member"
$settings = @{
    'Gateway:Authority' = $authority
    'Gateway:Users:0:Subject' = $ownerSubject
    'Gateway:Users:0:Name' = 'Synthetic owner'
    'Gateway:Users:2:Subject' = "$authority/|google-oauth2|synthetic-existing"
    'Gateway:Users:3:Name' = 'Synthetic partial slot'
}

# The lowest genuinely free index is selected; a partially populated slot remains occupied.
$plan = Get-GatewayUserPlan $settings $authority $newSubject 'Synthetic member' 'read'
Assert-True ($plan.Index -eq 1) 'the first free Gateway user index is selected'
Assert-True ($plan.SubjectKey -eq 'Gateway:Users:1:Subject') 'the planned secret keys use the selected index'
Assert-True ((@($plan.Auth0UserIds | Sort-Object) -join '##') -eq 'google-oauth2|synthetic-existing##google-oauth2|synthetic-member##google-oauth2|synthetic-owner') 'the Auth0 list is rebuilt from existing Gateway users plus the new member'

# A retry for the same Subject reuses its slot and does not duplicate its Auth0 ID.
$settings['Gateway:Users:2:Subject'] = $newSubject
$retry = Get-GatewayUserPlan $settings $authority $newSubject 'Synthetic member' 'read'
Assert-True ($retry.Index -eq 2) 'a matching Subject reuses its existing slot'
Assert-True (@($retry.Auth0UserIds | Where-Object { $_ -eq 'google-oauth2|synthetic-member' }).Count -eq 1) 'a matching Subject appears only once in the Auth0 allow-list'
$settings['Gateway:Users:2:Name'] = 'Synthetic previous name'
$nameFailure = $null
try { Get-GatewayUserPlan $settings $authority $newSubject 'Synthetic member' 'read' }
catch { $nameFailure = $_.Exception.Message }
Assert-True ($nameFailure -like '*different Name*') 'a retry cannot accidentally create a second person by changing the existing member name'
$settings.Remove('Gateway:Users:2:Name')

# Cross-issuer Subjects fail before configuration or Auth0 changes.
$failure = $null
try { Get-GatewayUserPlan $settings 'https://synthetic.auth0.example' 'https://other.auth0.example/|google-oauth2|synthetic-member' 'Synthetic member' 'read' }
catch { $failure = $_.Exception.Message }
Assert-True ($failure -like '*configured Gateway:Authority*') 'a Subject from another issuer is rejected with a clear cause'
$failure = $null
try { Get-GatewayUserPlan $settings $authority "$authority/|google-oauth2|synthetic-member,synthetic-owner" 'Synthetic member' 'read' }
catch { $failure = $_.Exception.Message }
Assert-True ($failure -like '*without commas*') 'a Subject cannot inject additional IDs into the comma-separated Auth0 allow-list'
$failure = $null
try { Get-GatewayUserPlan $settings $authority "$authority/|" 'Synthetic member' 'read' }
catch { $failure = $_.Exception.Message }
Assert-True ($failure -like '*non-empty Auth0 user ID*') 'an empty Auth0 user ID is rejected'

# A blank or duplicate configured Subject must not replace the Auth0 source list with an incomplete set.
$badSettings = @{}
foreach ($key in $settings.Keys) { $badSettings[$key] = $settings[$key] }
$badSettings.Remove('Gateway:Users:2:Subject')
$badSettings['Gateway:Users:0:Subject'] = ' '
$failure = $null
try { Get-GatewayUserPlan $badSettings $authority $newSubject 'Synthetic member' 'read' }
catch { $failure = $_.Exception.Message }
Assert-True ($failure -like '*Subject is blank*') 'a blank configured user subject is rejected before rebuilding the Auth0 list'
$badSettings['Gateway:Users:0:Subject'] = $ownerSubject
$badSettings['Gateway:Users:1:Subject'] = $newSubject
$badSettings['Gateway:Users:4:Subject'] = $newSubject
$failure = $null
try { Get-GatewayUserPlan $badSettings $authority $newSubject 'Synthetic member' 'read' }
catch { $failure = $_.Exception.Message }
Assert-True ($failure -like '*same Subject more than once*') 'duplicate configured user subjects are rejected for operator cleanup'

# Existing Auth0 Action secrets retain their names while ALLOWED_USERS is replaced with the computed list.
$secretPlan = @(New-Auth0SecretUpdatePlan @(@{ name = 'ALLOWED_USERS' }, @{ name = 'SYNTHETIC_OTHER_SECRET' }) @('synthetic-owner', 'synthetic-member'))
$allowList = $secretPlan | Where-Object { $_.name -eq 'ALLOWED_USERS' }
$otherSecret = $secretPlan | Where-Object { $_.name -eq 'SYNTHETIC_OTHER_SECRET' }
Assert-True ($allowList.value -eq 'synthetic-owner,synthetic-member') 'the Auth0 allow-list is updated with the planned identities'
Assert-True ($null -eq $otherSecret.value) 'other Auth0 secret values are preserved by sending only their names'

Write-Host 'Household member onboarding checks passed.'
