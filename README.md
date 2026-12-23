# Pulse-Wave (PulseRig)

PulseRig is a compact, all-in-one Windows 11 desktop application for hardware monitoring, fan curves, RGB lighting, and game performance monitoring. It uses C# with .NET 8 and Windows Forms. WebView2 displays the dashboard and mini monitor.

## Features

- Live CPU, GPU, motherboard, RAM, storage, and fan readings.
- Custom PWM fan curves with temperature triggers, hysteresis, and ramp smoothing.
- RGB control through Windows Dynamic Lighting and OpenRGB, including temperature-reactive effects and per-device profiles.
- Resizable mini monitor with drag-to-reorder tiles, custom labels, trend charts, and optional always-on-top mode.
- Click-through game overlay with live FPS, independent sensor selections, and adjustable placement.
- System tray controls, themes, and optional Windows startup.

The original hardware configuration uses a Sapphire PURE B850A WIFI 7 motherboard, Ryzen 7 9800X3D, GeForce RTX 4080, and Corsair Vengeance RGB DDR5. Other hardware support depends on the sensors and controls exposed by LibreHardwareMonitor, Windows Dynamic Lighting, and OpenRGB.

## Build from source

### Prerequisites

- Windows 11 on a 64-bit (x64) PC.
- [Git for Windows](https://git-scm.com/download/win).
- The [Microsoft .NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0). Select the Windows x64 SDK. The SDK includes the desktop runtime and the command-line build tools.
- The [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/), if it is missing from Windows.
- Internet access for the first NuGet package restore.

For hardware control, install [PawnIO](https://pawnio.eu/) to provide low-level CPU, motherboard, and fan access. For RGB devices that use OpenRGB, install [OpenRGB](https://openrgb.org/) and start its SDK server on port `6742`. Windows Dynamic Lighting must be enabled for devices controlled through that Windows feature.

### 1. Clone the repository

Open PowerShell in the folder where you want to keep the source.

```powershell
git clone https://github.com/Thermophage/Pulse-Wave.git
cd Pulse-Wave
```

### 2. Check the .NET SDK

```powershell
dotnet --list-sdks
```

Confirm that an `8.0.x` SDK is listed.

### 3. Restore the packages and build the executable

```powershell
dotnet restore .\PulseRig.csproj
dotnet build .\PulseRig.csproj -c Release --no-restore
```

The build should report success with zero errors. The resulting executable is in this folder.

```text
bin\Release\net8.0-windows10.0.22621.0\PulseRig.exe
```

The same output folder contains the .NET assemblies, the `wwwroot` interface files, and the PresentMon console helper.

### 4. Run the application

```powershell
.\bin\Release\net8.0-windows10.0.22621.0\PulseRig.exe
```

Approve the Windows administrator prompt to allow hardware access and FPS capture.

To install the app in another folder, copy the entire `bin\Release\net8.0-windows10.0.22621.0` directory and launch `PulseRig.exe` from the copy. A machine that runs this build needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) and WebView2.

## Use the mini monitor and game overlay

- Open **Settings**, then **Widget setup**, to choose the desktop readings, rows, and columns. Use **Show mini monitor** in Settings or the system tray.
- In **Settings**, under **Game overlay**, choose the readings and on-screen position.
- With a windowed or borderless fullscreen game focused, press **Ctrl + Shift + F11** to toggle the game overlay and FPS capture.

PulseRig saves preferences and profiles in `%APPDATA%\PulseRig\config.json`.

## Dependencies

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) for hardware monitoring and fan access.
- [WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) for the dashboard.
- [Intel PresentMon 2.6.1](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) for FPS capture. The console helper is included in the repository with its [license](tools/PresentMon/LICENSE.txt).

If you currently use Sapphire TriXX, Corsair iCUE, or HWiNFO64, verify PulseRig's fan and lighting controls on your hardware before disabling those applications.
