$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $refs = 'WindowsBase','WindowsFormsIntegration','PresentationCore','PresentationFramework','System.Xaml','Microsoft.VisualBasic' |
        ForEach-Object { "/reference:$framework\$_.dll" }
    & $compiler /nologo /target:winexe /main:Studio /out:IoTDBViewer.exe /win32icon:assets/IoTDBViewer.ico /resource:assets/IoTDBViewer.ico,IoTDBViewer.ico /resource:src/Desktop/Shell/Studio.xaml,Studio.xaml /resource:src/Desktop/Connections/ConnectionManager.xaml,ConnectionManager.xaml /reference:System.Security.dll /reference:System.Web.Extensions.dll $refs (Get-ChildItem src/Desktop -Recurse -Filter *.cs).FullName
    if ($LASTEXITCODE) { throw "Compiler exited with code $LASTEXITCODE" }
} finally {
    Pop-Location
}
