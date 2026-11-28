# Flow Automatico

Describe a workflow. Run it on your own PC.

Flow Automatico is a Windows 11 desktop app. You buy version 1 once, connect your own AI account or a local model, and keep the workflow on your PC.

## Build

The project targets .NET 10 LTS and does not use NuGet packages.

```powershell
dotnet run --project src/FlowAutomatico.Tests/FlowAutomatico.Tests.csproj -c Release
dotnet publish src/FlowAutomatico.App/FlowAutomatico.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/app
```

`build/Publish.ps1` produces `Setup.exe`, the update zip, the pictured PDF, and the signed manifest. The private update key stays in `.secrets/` and is not shipped.

## Run

`Setup.exe` installs per user under `%LocalAppData%\Flow Automatico`. The first launch asks for the license key from the Gumroad receipt.
