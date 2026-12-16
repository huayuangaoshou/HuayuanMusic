param(
    [string]$Dotnet = 'D:\AI\Tools\dotnet10\dotnet.exe',
    [string]$Candidate = "$PSScriptRoot/../../output/app",
    [string]$Output = "$PSScriptRoot/../../acceptance-$([guid]::NewGuid().ToString('N'))"
)
$ErrorActionPreference = 'Stop'
$Candidate = (Resolve-Path -LiteralPath $Candidate).Path
$root = (Resolve-Path "$PSScriptRoot/..").Path
$dir = (New-Item -ItemType Directory -Path $Output).FullName
$results = [Collections.Generic.List[object]]::new()
function Invoke-OfflineCheck([string]$Name,[string[]]$Arguments,[int]$Minimum) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $log = Join-Path $dir "$Name.log"
    & $Dotnet "$dir/$tool/$tool.dll" @Arguments *> $log
    $code = $LASTEXITCODE
    $passed = @(Select-String -LiteralPath $log -Pattern '^PASS (?!\d+ checks,)').Count
    $ok = $code -eq 0 -and $passed -ge $Minimum -and !(Select-String -LiteralPath $log -Pattern '^FAIL ')
    if ($Minimum -eq 0 -and $ok) {
        $metrics = Get-Content -LiteralPath $log -First 1 | ConvertFrom-Json
        $ok = if ($Name -eq 'playback') { $metrics.events -eq 1200 -and $metrics.unrelated -eq 0 }
              else { $metrics.survivors -eq 0 -and $metrics.realized -gt 0 }
    }
    $entry = [pscustomobject]@{name=$Name; exitCode=$code; ms=$watch.ElapsedMilliseconds; checks=$passed; success=$ok}
    $results.Add($entry)
    $results | ConvertTo-Json | Set-Content "$dir/results.json" -Encoding utf8
    Write-Output "$Name exit=$code checks=$passed success=$ok"
}
Write-Output $dir
foreach ($tool in 'R91Audit','R98Performance','R75Queue','R73Rescan','R83Lyrics','R77Sessions','R76Audio','R67Favorites') {
    & $Dotnet build "$root/tools/$tool/$tool.csproj" -c Release "-p:Candidate=$Candidate" "-p:RestoreSources=$dir" "-p:ArtifactsPath=$dir/obj-$tool" "-p:NuGetLockFilePath=$dir/$tool.lock.json" -p:NuGetAudit=false -o "$dir/$tool" *> "$dir/$tool-build.log"
    if ($LASTEXITCODE) { throw "$tool build failed. See $dir/$tool-build.log" }
    foreach ($dll in 'HuayuanMusic.P17.Nightflight','HuayuanMusic.P1','Provider.Contracts','Provider.Netease','Provider.Qq','Provider.Kugou','SimpleAudio') {
        $copy = "$dir/$tool/$dll.dll"
        if ((Test-Path $copy) -and (Get-FileHash $copy).Hash -ne (Get-FileHash "$Candidate/$dll.dll").Hash) { throw "$tool mismatched $dll" }
    }
    switch ($tool) {
        R91Audit {
            Invoke-OfflineCheck artwork @('--verify-artwork') 27
            Invoke-OfflineCheck cache @('--verify-cache') 26
            Invoke-OfflineCheck paging @('--verify-paging') 26
            Invoke-OfflineCheck scopes @($Candidate,'--verify-scopes') 20
            Invoke-OfflineCheck dispatch @($Candidate,'--verify-dispatch') 12
            Invoke-OfflineCheck lifecycle @($Candidate,'--verify-lifecycle') 22
        }
        R98Performance {
            Invoke-OfflineCheck playback @('--playback','--verify') 0
            Invoke-OfflineCheck selection @('--verify','--idle') 0
        }
        R75Queue { Invoke-OfflineCheck queue @($Candidate) 65 }
        R73Rescan { Invoke-OfflineCheck rescan @($Candidate) 40 }
        R83Lyrics { Invoke-OfflineCheck lyrics @($Candidate) 17 }
        R77Sessions { Invoke-OfflineCheck sessions @() 5 }
        R76Audio { Invoke-OfflineCheck audio @() 54 }
        R67Favorites { Invoke-OfflineCheck favorites @($Candidate) 136 }
    }
}
if ($results.Count -ne 14 -or $results.Where({!$_.success}).Count) { throw "Offline checks failed. See $dir/results.json" }
