$env:DOTNET_ROOT = "C:\Program Files\dotnet"
$env:PATH = "C:\Program Files\dotnet;" + $env:PATH
Start-Process -FilePath "C:\Program Files (x86)\Flax\Flax_1.13\Binaries\Editor\Win64\Development\FlaxEditor.exe" `
  -ArgumentList "-project", "C:\Works\GitHubProjects\HundunWorld\HundunWorld\HundunWorld.flaxproj" `
  -WorkingDirectory "C:\Works\GitHubProjects\HundunWorld\HundunWorld"
