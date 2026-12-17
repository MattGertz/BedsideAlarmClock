$ErrorActionPreference = 'Stop'
$projectDirectory = Join-Path $PSScriptRoot 'src\BedsideAlarmClock'
$dotnet = (Get-Command dotnet -CommandType Application).Source
$msbuild = Join-Path (Split-Path $dotnet -Parent) 'sdk\10.0.303\MSBuild.dll'
if (-not (Test-Path -LiteralPath $msbuild)) {
    throw '.NET SDK 10.0.303 is required to publish this release.'
}

$env:ANDROID_KEYSTORE_PASSWORD = Read-Host "Keystore password"
$env:ANDROID_KEY_PASSWORD = Read-Host "Key password"
$env:ANDROID_RELEASE_DESTINATION = Read-Host "Release copy destination"

foreach ($directory in @('bin\Release', 'obj\Release')) {
    $path = Join-Path $projectDirectory $directory
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}

& $dotnet exec $msbuild (Join-Path $projectDirectory 'BedsideAlarmClock.csproj') -restore -target:Publish -property:TargetFramework=net10.0-android -property:Configuration=Release -property:RuntimeIdentifier=android-arm64 -property:_IsPublishing=true -verbosity:normal
if ($LASTEXITCODE -ne 0) {
    throw "Release publish failed with exit code $LASTEXITCODE."
}

$apk = Join-Path $projectDirectory 'bin\Release\net10.0-android\android-arm64\publish\com.matthew.bedsidealarmclock-Signed.apk'
Copy-Item -LiteralPath $apk -Destination $env:ANDROID_RELEASE_DESTINATION -Force
