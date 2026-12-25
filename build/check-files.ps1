# Stops the build when the files for the setup hold anything but the program: a .env file, an API key, a database,
# a log, a cache or personal settings. It never prints a key.
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$files = Get-ChildItem $Folder -Recurse -File -Force
if (-not ($files | Where-Object Name -eq 'MoLiM.exe')) { throw "MoLiM.exe is not in $Folder" }

# Only what a published program consists of. Everything else has to be allowed here first.
$allowed = 'MoLiM.deps.json', 'MoLiM.runtimeconfig.json'
$strange = $files | Where-Object { $_.Extension -notin '.dll', '.exe' -and $_.Name -notin $allowed }
if ($strange) { throw "These files do not belong in the setup: $($strange.Name -join ', ')" }

# The keys of whoever builds, from the places where MoLiM looks for them.
$names = 'OMDB_API_KEY', 'TMDB_API_KEY'
$keys = @($names | ForEach-Object { [Environment]::GetEnvironmentVariable($_) })
$envFile = Join-Path $root '.env'
if (Test-Path $envFile) {
  $keys += Get-Content $envFile | Where-Object { $_ -match "^\s*(export\s+)?($($names -join '|'))\s*=\s*(.+)$" } | ForEach-Object { $Matches[3].Trim().Trim('"', "'") }
}
$keys = @($keys | Where-Object { $_ -and $_.Length -ge 6 } | Select-Object -Unique)
$latin = [Text.Encoding]::Latin1
foreach ($file in $files) {
  $text = $latin.GetString([IO.File]::ReadAllBytes($file.FullName))
  foreach ($key in $keys) {
    foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
      if ($text.Contains($latin.GetString($encoding.GetBytes($key)), [StringComparison]::Ordinal)) { throw "An API key is in $($file.Name)" }
    }
  }
  if ($file.Name -like 'Molim*' -and $text.Contains($env:USERPROFILE, [StringComparison]::OrdinalIgnoreCase)) { throw "The path of a user folder is in $($file.Name)" }
}
"Checked $($files.Count) files: only the program, and none of $($keys.Count) known keys"
