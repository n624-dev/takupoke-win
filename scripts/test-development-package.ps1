param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$taskRoot = $env:TAKUPOKE_CI_TEMP
if (-not $taskRoot -or $Version -notmatch '^\d+\.\d+\.\d+-dev\.\d+$') { throw 'Invalid test parameters.' }
$setup = Join-Path $taskRoot "release-assets/takupoke-$Version-x64-Setup.exe"
$installDir = Join-Path $taskRoot 'installed-app with spaces'
$exe = Join-Path $installDir 'takupoke.exe'
$previousInstallDir = $null
$ownedInstallDirs = [System.Collections.Generic.List[string]]::new()
$ownedInstallDirs.Add($installDir)
$ownedStartupCommands = [System.Collections.Generic.List[string]]::new()
$runKey = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Run'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'たくポケ.lnk'
$legacyShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'たくポケ Win.lnk'
$legacyShortcutOwned = $false
$uninstallKey = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/{00C9D0A0-362C-4F7A-93E7-C25D5160C279}_is1'
$env:TAKUPOKE_OFFLINE_TEST_MODE = '1'
$env:TAKUPOKE_DATA_ROOT = Join-Path $taskRoot 'installed-app-test-data'
# The app must use its included .NET runtime rather than an installed development runtime.
$env:DOTNET_ROOT = Join-Path $taskRoot 'not-an-installed-runtime'
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$testStarted = Get-Date
$env:DOTNET_HOST_TRACE = '1'
$env:DOTNET_HOST_TRACEFILE = Join-Path $taskRoot 'installed-app-host.log'
function Run-Installer([string]$Path, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru -Wait
    try { if ($process.ExitCode -ne 0) { throw "Installer operation failed: $($process.ExitCode)" } }
    finally { $process.Dispose() }
}
function Update-WhileInUse([string]$FileName, [string[]]$Arguments, [string]$Log, [bool]$Graceful) {
    # Setup must end whatever uses the app, and never leave the update to the user.
    $running = Start-Process -FilePath $FileName -ArgumentList $Arguments -PassThru
    try {
        $null = $running.Handle # Keeps the exit code readable after the process ended.
        $deadline = (Get-Date).AddSeconds(60)
        while ($running.MainWindowHandle -eq 0 -and -not $running.HasExited -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250; $running.Refresh() }
        if ($running.HasExited -or $running.MainWindowHandle -eq 0) { throw 'The app to be closed by the installer did not start.' }
        Start-Sleep -Seconds 5
        $clock = [Diagnostics.Stopwatch]::StartNew()
        Run-Installer $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$installDir`"", "/LOG=`"$Log`"")
        if (-not $running.WaitForExit(1000)) { throw 'The installer finished while the previous app was still running.' }
        Write-Output "Updated while in use in $([int]$clock.Elapsed.TotalSeconds) seconds; the previous process ended with $($running.ExitCode)."
        if ($Graceful -and $running.ExitCode -ne 0) { throw 'The app was ended by force instead of closing itself.' }
    } catch {
        if (Test-Path -LiteralPath $Log) { Select-String -LiteralPath $Log -Pattern 'RestartManager|Restart Manager|clos|in use|shut' | Select-Object -Last 30 -ExpandProperty Line | Write-Output }
        throw
    } finally {
        if (-not $running.HasExited) { $running.Kill($true); $null = $running.WaitForExit(5000) }
        $running.Dispose()
    }
    if (-not (Test-Path -LiteralPath $exe)) { throw 'The app is missing after an update while in use.' }
}
function Get-StartupValue([string]$Name) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    if ($null -eq $key) { return $null }
    try { return $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
}
function Uninstall-RegisteredApp([string]$Directory) {
    $registration = Get-ItemProperty -LiteralPath $uninstallKey
    $path = $registration.UninstallString.Trim('"')
    $expectedDirectory = [IO.Path]::GetFullPath($Directory).TrimEnd([char]92)
    if (-not [string]::Equals($registration.InstallLocation.TrimEnd([char]92), $expectedDirectory, [StringComparison]::OrdinalIgnoreCase) -or
        -not [string]::Equals([IO.Path]::GetDirectoryName($path), $expectedDirectory, [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'The registered uninstaller is outside the owned installation or missing.' }
    # During a same-folder legacy replacement, Inno Setup may select unins001.exe
    # while the previous uninstaller is still completing its self-removal.
    Run-Installer $path @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    if (Test-Path -LiteralPath $uninstallKey) { throw 'The app uninstall registration remains after uninstall.' }
}
function Get-LegacyInstaller {
    # Exercise the actual released installer, rather than relabeling a new app.
    $directory = Join-Path $taskRoot 'legacy-dev5-release'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $name = 'TakupokeWin-0.1.0-dev.5-win-x64-Setup.exe'
    $base = 'https://github.com/n624-dev/takupoke-win/releases/download/v0.1.0-dev.5'
    $checksums = Join-Path $directory 'SHA256SUMS.txt'
    $installer = Join-Path $directory $name
    python "$PSScriptRoot/download.py" "$base/SHA256SUMS.txt" $checksums
    if ($LASTEXITCODE -ne 0) { throw 'Package download failed.' }
    $checksumEntries = @(Get-Content -LiteralPath $checksums | Where-Object { $_ -cmatch ('^[0-9a-f]{64}  ' + [regex]::Escape($name) + '$') })
    if ($checksumEntries.Count -ne 1) { throw 'The historical installer checksum is missing or ambiguous.' }
    $hash = $checksumEntries[0].Substring(0, 64)
    # Pin the original release checksum as well as checking its published file.
    if ($hash -cne '70e3c8be8a18c04ec40d88f1753e7727fcf2d594d638436f10bc210a295c2d03') { throw 'The historical release checksum changed.' }
    python "$PSScriptRoot/download.py" "$base/$name" $installer
    if ($LASTEXITCODE -ne 0) { throw 'Package download failed.' }
    if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant() -cne $hash) { throw 'The historical installer failed checksum verification.' }
    return $installer
}
function Check-InstalledBranding {
    if (-not (Test-Path -LiteralPath $shortcut)) { throw 'Start menu shortcut was not created.' }
    if (Test-Path -LiteralPath $legacyShortcut) { throw 'The previous product-name shortcut remains.' }
    $registration = Get-ItemProperty -LiteralPath $uninstallKey
    if ($registration.DisplayName -ne 'たくポケ') { throw 'Installed app display name is incorrect.' }
    if ($registration.InstallLocation.TrimEnd([char]92) -ne $installDir.TrimEnd([char]92)) { throw 'The installer did not use the selected app directory.' }
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductName -ne 'たくポケ') { throw 'The executable product name is incorrect.' }
    $description = (Get-ItemProperty -LiteralPath 'HKCU:/Software/Classes/jp.n624.takupoke.win').'(default)'
    if ($description -ne 'たくポケ') { throw 'Protocol display name is incorrect.' }
    $command = (Get-ItemProperty -LiteralPath 'HKCU:/Software/Classes/jp.n624.takupoke.win/shell/open/command').'(default)'
    if ($command -ne "`"$exe`" `"----ms-protocol:%1`"") { throw 'Protocol callback command is incompatible with App SDK activation.' }
    $icon = Join-Path $installDir 'Assets/takupoke.ico'
    if (-not (Test-Path -LiteralPath $icon)) { throw 'The published app icon is missing.' }
    $iconLicense = Join-Path $installDir 'Licenses/FluentSystemIcons.txt'
    if (-not (Test-Path -LiteralPath $iconLicense)) { throw 'The original icon license is missing.' }
    if ((Get-FileHash -LiteralPath $iconLicense).Hash -ne (Get-FileHash -LiteralPath 'src/Takupoke.Win/Assets/FluentIcons/LICENSE.txt').Hash) { throw 'The published icon license was changed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $installDir 'Licenses/FluentSystemIcons-source.json'))) { throw 'The pinned icon source provenance is missing.' }
    dotnet exec tests/Takupoke.Win.UITests/bin/Release/net10.0-windows/Takupoke.Win.UITests.dll --shortcut $shortcut $exe $installDir $icon
    if ($LASTEXITCODE -ne 0) { throw 'Installed native shortcut validation failed.' }
}
function Run-UiChecks {
    dotnet build tests/Takupoke.Win.UITests/Takupoke.Win.UITests.csproj --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'UI test helper did not build.' }
    dotnet exec tests/Takupoke.Win.UITests/bin/Release/net10.0-windows/Takupoke.Win.UITests.dll $exe $env:TAKUPOKE_DATA_ROOT
    if ($LASTEXITCODE -ne 0) { throw 'Installed app UI tests failed.' }
}
dotnet build tests/Takupoke.Win.UITests/Takupoke.Win.UITests.csproj --configuration Release
if ($LASTEXITCODE -ne 0) { throw 'UI test helper did not build.' }
try {
    if ($null -ne (Get-StartupValue 'takupoke') -or $null -ne (Get-StartupValue 'TakupokeWin')) { throw 'Refusing to modify pre-existing startup registration in this test runner.' }
    Run-Installer $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$installDir`"", "/LOG=`"$(Join-Path $taskRoot 'setup-first.log')`"")
    if (-not (Test-Path -LiteralPath $exe)) { throw 'Installer did not create the app executable.' }
    Check-InstalledBranding
    Run-UiChecks
    $installedVersion = (Get-ItemProperty -LiteralPath $uninstallKey).DisplayVersion
    dotnet exec tests/Takupoke.Win.UITests/bin/Release/net10.0-windows/Takupoke.Win.UITests.dll --check-installer $setup '再インストール'
    if ($LASTEXITCODE -ne 0) { throw 'Reinstall wizard display was not verified.' }
    try {
        # Simulate an older installed version only in this runner-owned installation.
        Set-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion -Value '0.0.0-dev.0'
        dotnet exec tests/Takupoke.Win.UITests/bin/Release/net10.0-windows/Takupoke.Win.UITests.dll --check-installer $setup '更新'
        if ($LASTEXITCODE -ne 0) { throw 'Upgrade wizard display was not verified.' }
    } finally { Set-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion -Value $installedVersion }
    $preferences = Join-Path $env:TAKUPOKE_DATA_ROOT 'preferences.json'
    $savedPreferences = Get-Content -LiteralPath $preferences -Raw | ConvertFrom-Json
    $savedPreferences | Add-Member -NotePropertyName autoStart -NotePropertyValue $true -Force
    $savedPreferences | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $preferences -Encoding utf8
    $currentStartup = "`"$exe`" --background"
    $ownedStartupCommands.Add($currentStartup)
    if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey | Out-Null }
    New-ItemProperty -LiteralPath $runKey -Name takupoke -Value $currentStartup -PropertyType String -Force | Out-Null
    $before = (Get-FileHash -LiteralPath $preferences).Hash
    # Exercise a registered installation moving to the new folder. The old
    # uninstaller owns its payload, but must leave unrelated files and app data.
    $previousInstallDir = $installDir
    $unrelated = Join-Path $previousInstallDir 'unrelated-file.txt'
    Set-Content -LiteralPath $unrelated -Value 'Fictional file outside the installer payload.' -Encoding utf8
    $unrelatedHash = (Get-FileHash -LiteralPath $unrelated).Hash
    Copy-Item -LiteralPath $shortcut -Destination $legacyShortcut
    $legacyShortcutOwned = $true
    $installDir = Join-Path $taskRoot 'takupoke installed with spaces'
    $exe = Join-Path $installDir 'takupoke.exe'
    $ownedInstallDirs.Add($installDir)
    Run-Installer $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$installDir`"", "/LOG=`"$(Join-Path $taskRoot 'setup-move.log')`"")
    $currentStartup = "`"$exe`" --background"
    $ownedStartupCommands.Add($currentStartup)
    if ((Get-StartupValue 'takupoke') -cne $currentStartup) { throw 'Silent folder migration lost startup before the app was launched.' }
    if (Test-Path -LiteralPath (Join-Path $previousInstallDir 'takupoke.exe')) { throw 'The previous executable remains after moving the installation.' }
    if (-not (Test-Path -LiteralPath $unrelated)) { throw 'Moving the installation deleted an unrelated file.' }
    if ((Get-FileHash -LiteralPath $unrelated).Hash -ne $unrelatedHash) { throw 'Moving the installation changed an unrelated file.' }
    Check-InstalledBranding
    if ((Get-FileHash -LiteralPath $preferences).Hash -ne $before) { throw 'Moving the installation changed personal settings.' }
    Run-UiChecks
    $before = (Get-FileHash -LiteralPath $preferences).Hash
    Run-Installer $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$installDir`"", "/LOG=`"$(Join-Path $taskRoot 'setup-update.log')`"")
    if ((Get-StartupValue 'takupoke') -cne $currentStartup) { throw 'Same-folder reinstall lost startup before the app was launched.' }
    if ((Get-FileHash -LiteralPath $preferences).Hash -ne $before) { throw 'Reinstallation changed personal settings.' }
    Check-InstalledBranding
    Run-UiChecks
    Update-WhileInUse $exe @('--background') (Join-Path $taskRoot 'setup-app-open.log') $true
    # Earlier versions answer the request by hiding their window.
    $helper = (Resolve-Path -LiteralPath 'tests/Takupoke.Win.UITests/bin/Release/net10.0-windows/Takupoke.Win.UITests.dll').Path
    Update-WhileInUse 'dotnet' @('exec', "`"$helper`"", '--refuse-to-close', "`"$exe`"") (Join-Path $taskRoot 'setup-app-refuses.log') $false
    Uninstall-RegisteredApp $installDir
    if ($null -ne (Get-StartupValue 'takupoke')) { throw 'App startup registration remains after uninstall.' }
    if (Test-Path -LiteralPath $exe) { throw 'App executable remains after uninstall.' }
    if (Test-Path -LiteralPath $shortcut) { throw 'App shortcut remains after uninstall.' }
    if (Test-Path -LiteralPath 'HKCU:/Software/Classes/jp.n624.takupoke.win') { throw 'Protocol registration remains after uninstall.' }
    if (-not (Test-Path -LiteralPath $preferences)) { throw 'Uninstall unexpectedly deleted personal settings.' }
    $legacySetup = Get-LegacyInstaller
    # Synthetic saved settings model an existing user with startup enabled.
    $savedPreferences = Get-Content -LiteralPath $preferences -Raw | ConvertFrom-Json
    $savedPreferences | Add-Member -NotePropertyName autoStart -NotePropertyValue $true -Force
    $savedPreferences | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $preferences -Encoding utf8
    $before = (Get-FileHash -LiteralPath $preferences).Hash
    foreach ($scenario in @('same-folder', 'different-folder', 'unrelated-startup')) {
        $legacyDir = Join-Path $taskRoot "legacy dev5 $scenario with spaces"
        $ownedInstallDirs.Add($legacyDir)
        # /VERYSILENT skips the historical setup's post-install app launch.
        Run-Installer $legacySetup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$legacyDir`"", "/LOG=`"$(Join-Path $taskRoot "setup-dev5-$scenario.log")`"")
        $legacyExe = Join-Path $legacyDir 'Takupoke.Win.exe'
        if (-not (Test-Path -LiteralPath $legacyExe)) { throw 'The historical installer did not install its original executable.' }
        $legacyPayloadNames = @(Get-ChildItem -LiteralPath $legacyDir -File | Where-Object { $_.Name.StartsWith('Takupoke.Win.', [StringComparison]::OrdinalIgnoreCase) } | Select-Object -ExpandProperty Name)
        if ($legacyPayloadNames.Count -lt 5) { throw 'The historical executable, DLL, and runtime metadata were not installed.' }
        if (-not (Test-Path -LiteralPath $legacyShortcut)) { throw 'The historical installer did not create its original shortcut.' }
        $legacyShortcutOwned = $true
        $unrelated = Join-Path $legacyDir 'unrelated-file.txt'
        Set-Content -LiteralPath $unrelated -Value "Synthetic unrelated file for $scenario." -Encoding utf8
        $unrelatedHash = (Get-FileHash -LiteralPath $unrelated).Hash
        $legacyCommand = "`"$legacyExe`" --background"
        $ownedStartupCommands.Add($legacyCommand)
        if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey | Out-Null }
        New-ItemProperty -LiteralPath $runKey -Name TakupokeWin -Value $legacyCommand -PropertyType String -Force | Out-Null
        $installDir = if ($scenario -eq 'same-folder') { $legacyDir } else { Join-Path $taskRoot "takupoke upgraded $scenario with spaces" }
        $ownedInstallDirs.Add($installDir)
        $exe = Join-Path $installDir 'takupoke.exe'
        $newCommand = "`"$exe`" --background"
        $ownedStartupCommands.Add($newCommand)
        $unrelatedStartup = "`"$(Join-Path $taskRoot 'fictional unrelated app.exe')`" --fixture"
        if ($scenario -eq 'unrelated-startup') {
            $ownedStartupCommands.Add($unrelatedStartup)
            New-ItemProperty -LiteralPath $runKey -Name takupoke -Value $unrelatedStartup -PropertyType String -Force | Out-Null
        }
        Run-Installer $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=`"$installDir`"", "/LOG=`"$(Join-Path $taskRoot "setup-legacy-upgrade-$scenario.log")`"")
        # Check immediately, before launching the new app can repair startup.
        $expectedStartup = if ($scenario -eq 'unrelated-startup') { $unrelatedStartup } else { $newCommand }
        if ((Get-StartupValue 'takupoke') -cne $expectedStartup) { throw "Silent $scenario upgrade lost startup or overwrote an unrelated command." }
        if ($null -ne (Get-StartupValue 'TakupokeWin')) { throw 'The old startup registration remains after upgrade.' }
        foreach ($name in $legacyPayloadNames) {
            if (Test-Path -LiteralPath (Join-Path $legacyDir $name)) { throw "Legacy app payload remains after $scenario upgrade: $name" }
        }
        if (-not (Test-Path -LiteralPath $unrelated) -or (Get-FileHash -LiteralPath $unrelated).Hash -ne $unrelatedHash) { throw 'Legacy upgrade changed an unrelated file.' }
        if ((Get-FileHash -LiteralPath $preferences).Hash -ne $before) { throw 'Legacy upgrade changed saved settings.' }
        Check-InstalledBranding
        Run-UiChecks
        $before = (Get-FileHash -LiteralPath $preferences).Hash
        Uninstall-RegisteredApp $installDir
        if ($scenario -eq 'unrelated-startup') {
            if ((Get-StartupValue 'takupoke') -cne $unrelatedStartup) { throw 'Uninstall removed an unrelated startup command.' }
            Remove-ItemProperty -LiteralPath $runKey -Name takupoke
        } elseif ($null -ne (Get-StartupValue 'takupoke')) { throw 'Uninstall left the migrated startup registration.' }
        if ((Get-FileHash -LiteralPath $preferences).Hash -ne $before) { throw 'Uninstall changed saved settings.' }
    }
    Write-Output 'Verified installed UI and branding, new/same-folder reinstall, actual dev.5 upgrades in both folders, silent startup migration, unrelated file/startup and settings preservation, updates while the app is open or refuses to close, and uninstall cleanup.'
} catch {
    # This job uses exclusively synthetic data. Capture runtime diagnostics only
    # for this app, never machine-wide event logs or school files.
    if (Test-Path -LiteralPath $env:DOTNET_HOST_TRACEFILE) {
        Get-Content -LiteralPath $env:DOTNET_HOST_TRACEFILE -Tail 35 | Write-Output
    }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $testStarted } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in @('.NET Runtime', 'Application Error') -and ($_.Message.Contains('takupoke.exe') -or $_.Message.Contains('Takupoke.Win')) } |
        Select-Object -First 4 -ExpandProperty Message | Write-Output
    throw
} finally {
    if (Test-Path -LiteralPath $uninstallKey) {
        $registeredDirectory = (Get-ItemProperty -LiteralPath $uninstallKey).InstallLocation.TrimEnd([char]92)
        foreach ($directory in ($ownedInstallDirs | Select-Object -Unique)) {
            if ([string]::Equals($directory.TrimEnd([char]92), $registeredDirectory, [StringComparison]::OrdinalIgnoreCase)) {
                Uninstall-RegisteredApp $directory
                break
            }
        }
    }
    foreach ($name in @('takupoke', 'TakupokeWin')) {
        $command = Get-StartupValue $name
        if ($null -ne $command -and $ownedStartupCommands.Contains([string]$command)) { Remove-ItemProperty -LiteralPath $runKey -Name $name }
    }
    if ($legacyShortcutOwned -and (Test-Path -LiteralPath $legacyShortcut)) { Remove-Item -LiteralPath $legacyShortcut }
    Remove-Item Env:/DOTNET_ROOT, Env:/DOTNET_ROOT_X64, Env:/DOTNET_MULTILEVEL_LOOKUP -ErrorAction SilentlyContinue
    Remove-Item Env:/DOTNET_HOST_TRACE, Env:/DOTNET_HOST_TRACEFILE -ErrorAction SilentlyContinue
}
