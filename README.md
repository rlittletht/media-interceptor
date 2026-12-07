# LocalMediaController

A local Windows utility for controlling volume and media playback while a full-screen Remote Desktop client owns keyboard focus. The initial experiment uses existing keyboard/media hardware and Windows Raw Input, not synthetic keystrokes.

## Getting started
Use Windows 11, the .NET 10 SDK and WPF. Run the diagnostic application on the local computer, not the remote host. See SPECIFICATION.md for requirements and test gates. Keep STATUS.md and DECISIONS.md current.

## Phase 1 diagnostic application

From a Developer or regular PowerShell prompt:

```powershell
cd D:\dev\active\media-interceptor
dotnet restore LocalMediaController.slnx
dotnet build LocalMediaController.slnx -c Debug --no-restore
dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug --no-build
dotnet run --project src\LocalMediaController\LocalMediaController.csproj -c Debug --no-build
```

### Visual Studio

Open `LocalMediaController.slnx`, right-click the `LocalMediaController` WPF project under `src`, and select **Set as Startup Project**. The startup target should be `LocalMediaController`, not `LocalMediaController.Core` or `LocalMediaController.Tests`. Press **F5** to run with the debugger or **Ctrl+F5** to run without it. Breakpoints in the WPF and Core projects are supported.

The window observes keyboard and consumer-control Raw Input in the background. It does not send input, change media state, suppress input, install hooks or enable startup.
