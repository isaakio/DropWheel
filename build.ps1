# Builds DropWheel.exe with the C# compiler that ships with Windows.
param([string]$Out = "$PSScriptRoot\DropWheel.exe")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$meta = "$env:WINDIR\System32\WinMetadata"
$runtime = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime" -Recurse -Filter System.Runtime.dll | Select-Object -First 1).FullName

$refs = @(
    "$fw\WPF\WindowsBase.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\PresentationFramework.dll",
    "$fw\System.Xaml.dll", "$fw\System.Core.dll", "$fw\System.Drawing.dll", "$fw\System.Windows.Forms.dll",
    "$fw\Microsoft.CSharp.dll", "$fw\System.Runtime.WindowsRuntime.dll", $runtime,
    "$meta\Windows.Foundation.winmd", "$meta\Windows.Data.winmd", "$meta\Windows.Storage.winmd"
) | ForEach-Object { "/reference:$_" }

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:"$Out" `
    /win32manifest:"$root\src\app.manifest" $refs "$root\src\*.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
"Built $Out"
