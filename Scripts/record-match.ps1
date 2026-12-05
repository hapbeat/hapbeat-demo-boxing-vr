# The Scene recording of a whole Boxing round for the demo page's PV (Hapbeat Studio's Scene tab; the PV is cut from it):
# the plain round against the opponent's AI (fixed seed) with a scripted player, from the 3-2-1 countdown to a few seconds
# of the result, rendered at a fixed 30 fps, 1280x720, from the player's eye (no sound, nothing sent to Hapbeat devices;
# BoxingMatchRecord). It writes the recording log and frames under Saved\MatchRecord, then `hapbeat-helper scene session`
# (hapbeat-scene-match.json) checks the log against the cue table and builds Saved\HapticViewer (open Hapbeat Studio's
# Scene tab and pick this project folder). The recording of every cue, one take each, is record-haptic-clips.ps1.
# Needs ffmpeg with libx264 (on PATH, or -Ffmpeg <path>) and hapbeat-helper with the scene commands (on PATH, or
# HAPBEAT_HELPER). Close the Unity Editor on this project first. -EngineRoot is passed by the launcher (Unreal) and ignored.
param([string]$Unity=$(if($env:BOXING_UNITY){$env:BOXING_UNITY}else{'M:\GameEngine\Unity\Editor\6000.3.12f1\Editor\Unity.exe'}),
    [string]$Ffmpeg='ffmpeg', [switch]$KeepFrames, [string]$EngineRoot)
$ErrorActionPreference='Stop'
$projectRoot=Split-Path $PSScriptRoot
$lock=Join-Path $projectRoot 'Temp\UnityLockfile'
if(Test-Path $lock) {
    try { $s=[IO.File]::Open($lock,'Open','ReadWrite','None'); $s.Close() }
    catch { throw 'The project is open in another Unity Editor (Temp\UnityLockfile is locked). Close it first.' }
}
$log=Join-Path $projectRoot 'Saved\Logs\MatchRecord.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
# With graphics (the frames are rendered); -batchmode keeps it headless and silent.
& $Unity -batchmode -quit -projectPath $projectRoot -buildTarget Win64 -executeMethod Hapbeat.Boxing.Editor.BoxingMatchRecord.Run -logFile $log | Out-Null
Write-Output "Unity exit code: $LASTEXITCODE"
if($LASTEXITCODE -ne 0 -or !(Select-String -Path $log -Pattern 'MATCH_RECORD_COMPLETE' -Quiet)) {
    Select-String -Path $log -Pattern 'MATCH_RECORD_FAILED|error CS' | Select-Object -First 5 | ForEach-Object { $_.Line }
    throw "Recording did not complete (see $log)"
}
Select-String -Path $log -Pattern 'MATCH_RECORD_SAFETY|MATCH_RECORD_CUE|MATCH_RECORD_COMPLETE' | ForEach-Object { $_.Line }
$helper=if($env:HAPBEAT_HELPER){$env:HAPBEAT_HELPER}else{'hapbeat-helper'}
$session=@('scene','session','--config',(Join-Path $projectRoot 'hapbeat-scene-match.json'),
    '--out',(Join-Path $projectRoot 'Saved\MatchRecord\session.json'),'--build','--ffmpeg',$Ffmpeg)
if($KeepFrames) { $session+='--keep-frames' }
& $helper @session
if($LASTEXITCODE -ne 0) { throw 'Scene session failed' }
