# Replaces the RuneWave version installed in IIS on a remote server.
# Usage: .\deploy.ps1 -Server ADDRESS. Asks for the server password; nothing is stored. Keeps the server's appsettings*.json
# and web.config, backs up the old version, and restores it if the new one does not start.
#   -List        only shows what is installed in IIS; changes nothing
#   -Port N      the site to replace is the one bound to this port
#   -Yes         does not ask before replacing
#   -Ffmpeg DIR  also installs FFmpeg from this local folder (the one with ffmpeg.exe) in C:\ffmpeg on the server
# Pending database changes are applied too, after a backup of the database. Needs the dotnet-ef tool.
param([Parameter(Mandatory)][string]$Server, [string]$User = 'Administrator', [switch]$List, [int]$Port = 7072, [switch]$Yes, [string]$Ffmpeg)
$ErrorActionPreference = 'Stop'

# Every site and nested application in IIS. Runs on the server.
$findApps = {
    Import-Module WebAdministration
    foreach ($s in Get-ChildItem IIS:\Sites) {
        $bindings = @($s.bindings.Collection | ForEach-Object { "$($_.protocol) $($_.bindingInformation)" })
        $apps = @([pscustomobject]@{ Url = '/'; Path = $s.physicalPath; Pool = $s.applicationPool })
        $apps += Get-WebApplication -Site $s.Name | ForEach-Object { [pscustomobject]@{ Url = $_.path; Path = $_.PhysicalPath; Pool = $_.applicationPool } }
        foreach ($a in $apps) {
            $path = [Environment]::ExpandEnvironmentVariables($a.Path)
            [pscustomobject]@{
                Site = $s.Name; Url = $a.Url; State = $s.state; Pool = $a.Pool; Path = $path; Bindings = $bindings
                RuneWave = [bool]($path -and (Test-Path (Join-Path $path 'SpotifyClone.dll')))
            }
        }
    }
}

if ($List) {
    Invoke-Command -ComputerName $Server -Credential (Get-Credential -UserName $User -Message "Password for $Server") $findApps |
        Format-List Site, Url, RuneWave, State, Pool, Path, Bindings
    return
}

if ($Ffmpeg -and -not ((Test-Path "$Ffmpeg\ffmpeg.exe") -and (Test-Path "$Ffmpeg\ffprobe.exe"))) { throw "ffmpeg.exe and ffprobe.exe are not in $Ffmpeg." }

$work = Join-Path $env:TEMP ('runewave-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$package = "$work.zip"

Write-Host 'Building...'
dotnet publish (Join-Path $PSScriptRoot 'SpotifyClone.csproj') -c Release -o $work --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The build failed. Nothing was deployed.' }
dotnet ef migrations script --idempotent --project (Join-Path $PSScriptRoot 'SpotifyClone.csproj') -o "$work.sql" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The database script failed. Nothing was deployed.' }
$sql = [IO.File]::ReadAllText("$work.sql")
$migrations = @(Get-ChildItem (Join-Path $PSScriptRoot 'Migrations') -Filter '*.Designer.cs' | ForEach-Object { $_.Name -replace '\.Designer\.cs$' })
# The server keeps its own configuration.
Remove-Item "$work\appsettings*.json", "$work\web.config"
Compress-Archive "$work\*" $package

$session = New-PSSession -ComputerName $Server -Credential (Get-Credential -UserName $User -Message "Password for $Server")
try {
    $remotePackage = Invoke-Command $session { Join-Path $env:TEMP 'runewave-deploy.zip' }
    Copy-Item $package $remotePackage -ToSession $session -Force

    $apps = @(Invoke-Command $session $findApps)
    $found = @($apps | Where-Object { $_.Url -eq '/' -and ($_.Bindings -match ":${Port}:") })
    if ($found.Count -ne 1) {
        $apps | Format-Table Site, Url, RuneWave, Path -AutoSize -Wrap | Out-Host
        throw "Found $($found.Count) sites on port $Port. Nothing was changed."
    }
    if (-not $found[0].RuneWave) { throw "The site on port $Port ($($found[0].Site), $($found[0].Path)) does not contain RuneWave. Nothing was changed." }
    $shared = @($apps | Where-Object { $_.Pool -eq $found[0].Pool -and $_.Path -ne $found[0].Path })
    if ($shared) { Write-Warning "These share its application pool and will stop for a moment: $(($shared | ForEach-Object { $_.Site + $_.Url }) -join ', ')" }
    Write-Host "Replacing site '$($found[0].Site)' at $($found[0].Path)"
    if (-not $Yes -and (Read-Host 'Continue? (y/n)') -ne 'y') { Write-Host 'Cancelled. Nothing was changed.'; return }

    if ($Ffmpeg) {
        Write-Host 'Installing FFmpeg...'
        Invoke-Command $session { New-Item -ItemType Directory 'C:\ffmpeg' -Force | Out-Null }
        Copy-Item (Join-Path $Ffmpeg '*') 'C:\ffmpeg' -ToSession $session -Recurse -Force
        Invoke-Command $session -ArgumentList $found[0] {
            param($app)
            $ErrorActionPreference = 'Stop'
            & 'C:\ffmpeg\ffmpeg.exe' -v error -version | Out-Null
            if ($LASTEXITCODE) { throw 'FFmpeg does not run on the server.' }
            New-Item -ItemType Directory 'C:\VideoCache' -Force | Out-Null
            icacls 'C:\VideoCache' /grant "IIS AppPool\$($app.Pool):(OI)(CI)M" | Out-Null
            if ($LASTEXITCODE) { throw 'Could not give the site access to C:\VideoCache.' }

            $file = Join-Path $app.Path 'appsettings.json'
            $text = [IO.File]::ReadAllText($file)
            $old = $text | ConvertFrom-Json
            $new = $text
            foreach ($setting in @(('VideoCacheFolder', 'C:\VideoCache'), ('FfmpegFolder', 'C:\ffmpeg'))) {
                if ($old.PSObject.Properties.Name -contains $setting[0]) { continue }
                $line = '  "' + $setting[0] + '": ' + (ConvertTo-Json $setting[1]) + ','
                $at = $new.IndexOf('{') + 1
                $new = $new.Insert($at, "`r`n$line")
            }
            $check = $new | ConvertFrom-Json
            if ($check.ConnectionStrings.DefaultConnection -ne $old.ConnectionStrings.DefaultConnection -or -not $check.FfmpegFolder) { throw 'The new settings are not valid. appsettings.json was not changed.' }
            [IO.File]::WriteAllText($file, $new)
            Write-Host "FFmpeg: $($check.FfmpegFolder) | converted videos: $($check.VideoCacheFolder)"
        }
    }

    Invoke-Command $session -ArgumentList $found[0], $sql, $migrations {
        param($app, $sql, $migrations)
        $ErrorActionPreference = 'Stop'
        $config = [IO.File]::ReadAllText((Join-Path $app.Path 'appsettings.json')) | ConvertFrom-Json
        $db = New-Object System.Data.SqlClient.SqlConnection $config.ConnectionStrings.DefaultConnection
        $db.Open()
        try {
            $command = $db.CreateCommand()
            $command.CommandTimeout = 600
            $command.CommandText = 'SELECT MigrationId FROM __EFMigrationsHistory'
            $reader = $command.ExecuteReader()
            $done = @(while ($reader.Read()) { $reader.GetString(0) })
            $reader.Close()
            $pending = @($migrations | Where-Object { $done -notcontains $_ })
            if (-not $pending) { Write-Host 'The database is up to date.'; return }

            $backup = "$($db.Database)-$(Get-Date -Format 'yyyyMMdd-HHmmss').bak"
            $command.CommandText = "BACKUP DATABASE [$($db.Database)] TO DISK = N'$backup' WITH COPY_ONLY, CHECKSUM"
            [void]$command.ExecuteNonQuery()
            Write-Host "Database backup: $backup, in the SQL Server backup folder"
            foreach ($batch in [regex]::Split($sql, '(?m)^GO\s*$')) {
                if ($batch.Trim()) { $command.CommandText = $batch; [void]$command.ExecuteNonQuery() }
            }
            Write-Host "Database updated: $($pending -join ', ')"
        } finally { $db.Close() }
    }

    Invoke-Command $session -ArgumentList $remotePackage, $found[0], $Port {
        param($package, $app, $port)
        $ErrorActionPreference = 'Stop'
        Import-Module WebAdministration

        $backup = Join-Path $env:SystemDrive ('RuneWave-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        New-Item -ItemType Directory $backup | Out-Null

        function Stop-App {
            if ((Get-WebAppPoolState $app.Pool).Value -ne 'Stopped') { Stop-WebAppPool $app.Pool }
            for ($i = 0; $i -lt 30 -and (Get-WebAppPoolState $app.Pool).Value -ne 'Stopped'; $i++) { Start-Sleep 1 }
            if ((Get-WebAppPoolState $app.Pool).Value -ne 'Stopped') { throw 'The application pool did not stop.' }
            Start-Sleep 2
        }
        function Copy-Tree($from, $to) {
            robocopy $from $to /E /R:5 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "Copying to $to failed (robocopy $LASTEXITCODE)." }
        }

        Copy-Tree $app.Path $backup
        Write-Host "Backup saved in $backup"

        $staging = Join-Path $env:TEMP 'runewave-deploy'
        if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
        Expand-Archive $package $staging

        try {
            Stop-App
            Copy-Tree $staging $app.Path
            # Older versions kept the station list in the public folder.
            Remove-Item (Join-Path $app.Path 'wwwroot\data\emissors.json') -Force -ErrorAction SilentlyContinue
            Start-WebAppPool $app.Pool

            # Ask the site itself, by the name in its binding, without leaving the server.
            $scheme, $address = ($app.Bindings | Where-Object { $_ -match ":${port}:" } | Select-Object -First 1) -split ' ', 2
            $name = $address.Substring($address.LastIndexOf(':') + 1)
            if (-not $name) { $name = 'localhost' }
            if (Get-Command curl.exe -ErrorAction SilentlyContinue) {
                $status = curl.exe -s -k -m 60 -o NUL -w '%{http_code}' --resolve "${name}:${port}:127.0.0.1" "${scheme}://${name}:$port/Account/Login"
                if ($status -ne '200') { throw "it answered with status $status" }
                Write-Host 'The new version answers correctly.'
            } else { Write-Warning 'curl.exe is missing on the server, so the site was not checked. Open it in a browser.' }
        } catch {
            Write-Warning "The new version failed: $($_.Exception.Message). Restoring the old one."
            Stop-App
            Copy-Tree $backup $app.Path
            Start-WebAppPool $app.Pool
            throw 'Deploy cancelled. The previous version was restored.'
        } finally {
            Remove-Item $staging, $package -Recurse -Force -ErrorAction SilentlyContinue
        }
        Write-Host 'Deployed. Addresses:'
        $app.Bindings | ForEach-Object { Write-Host "  $_" }
    }
} finally {
    Remove-PSSession $session
    Remove-Item $work, $package, "$work.sql" -Recurse -Force -ErrorAction SilentlyContinue
}
