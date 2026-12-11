param(
  [string]$Source = 'D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro/Resources',
  [string]$Destination = (Join-Path $PSScriptRoot '..\Assets')
)
$ErrorActionPreference = 'Stop'
$items = @('adb.exe','AdbWinApi.dll','AdbWinUsbApi.dll','scrcpy.exe','scrcpy-server.jar','SDL2.dll','libusb-1.0.dll','ffmpeg-x64','ADBKeyboard.apk')
New-Item -ItemType Directory -Force $Destination | Out-Null
foreach ($item in $items) {
  $src = Join-Path $Source $item
  if (Test-Path $src) {
    Copy-Item $src (Join-Path $Destination $item) -Recurse -Force
  }
}
