# UniversalHost

[简体中文](README.zh-CN.md) · English

A desktop application for monitoring, calibrating and updating embedded devices over XCP and a custom IAP protocol.

> UniversalHost is in early development. Features and interfaces may change.

## Overview

UniversalHost combines live monitoring, parameter calibration, fault recording retrieval and firmware updates. It uses XCP and symbols from ELF or TI COFF firmware to access device variables. The custom IAP protocol handles firmware updates during development, validation and maintenance.

## Features

- **English and Simplified Chinese** — Click the globe beside the theme icon to switch languages immediately. Open guides and shortcut tables switch with the interface.
- **UDP and serial connections** — Full-duplex serial supports XCP monitoring, calibration and IAP updates. Half-duplex serial supports IAP updates only.
- **High-rate acquisition and plotting** — In a project benchmark, UniversalHost acquired 256 bytes per sample at 10 kHz without dropped frames while plotting 32 curves with a million samples each. Ring buffers and multilevel extrema indexes preserve spikes when zoomed out and expose raw samples when zoomed in.
- **Symbol-based monitoring and calibration** — UniversalHost detects the format of .elf, .axf and .out files and reads symbols and DWARF types. It supports ARM, TI C28x COFF/EABI, structure and union members, and multidimensional array indices. Automatic mode locks the resolved type and storage width. Manual types and offsets are also available. Before writing, UniversalHost checks types, addresses, bounds and overlaps across the batch. Devices implementing the required XCP functions can use their existing communication code.
- **Multiple views** — Inspect values in tables, track individual bits or plot curves. Zoom, fit axes, find the nearest sample and measure differences between two cursors.
- **Firmware updates** — Transfer, erase, write, verify and confirm restart with timeout retries and cancellation. Targets such as STM32, Zynq and TI DSP require the matching device-side protocol.
- **Portable projects** — Save connection and variable settings, window layouts and window state. Symbol and BIN files can use paths relative to the project folder.
- **Local MCP access** — Local stdio clients on Windows, Linux and macOS can work with a running desktop instance. Manage projects and windows, inspect data and, with project permissions, write calibration values, change limits, start updates and run user commands. Open a project and select Settings > MCP > Copy setup guide. See [Use a local MCP client](docs/UserGuide.md#use-a-local-mcp-client).

## Screenshot

![UniversalHost in English showing phase-current curves, live values and a calibration table](images/main_window.en.png)

Motor control demo with simulated phase currents, live readings and calibration parameters.

## Main functions

- Connect over UDP or serial and manage XCP and IAP sessions.
- Import symbols and types, select members and array elements, and configure variable display properties.
- Monitor data in curve, table and bit views.
- Read, write and save calibration parameters.
- Retrieve device fault recordings and save them as CSV files.
- Select a BIN file and run an IAP firmware update.
- Save and restore project settings, dock layouts and window state.
- Manage projects and inspect data through MCP with project-specific permissions.
- Open File > Log viewer without a project. Filter by time, level and module, follow new entries and copy details.

## Development environment

UniversalHost uses C# and .NET 10. The .NET 10 SDK is sufficient for normal builds and publishing. The desktop application runs project conversion and firmware parsing on background threads using .NET libraries. The Agent runs in a separate process.

## Quick start

1. Clone the repository.

   ```bash
   git clone https://github.com/Rivfflot/UniversalHost.git
   cd UniversalHost
   ```

2. Build with `dotnet build UniversalHost.slnx --configuration Debug`.
3. Publish for your target platform. These examples use win-x64. The default is a multi-file distribution. Single-file mode bundles managed dependencies separately for each executable.

   ```powershell
   dotnet publish UniversalHost/UniversalHost.csproj -c Release -r win-x64 --self-contained false -o publish/multi
   dotnet publish UniversalHost/UniversalHost.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/single
   ```

4. Distribute the complete output folder. Keep the application, Agent and native DLLs together. Multi-file distributions share a single copy of each common DLL.

## Roadmap

- Script execution
- Remote control
- HDF5 export for recorded data
- Continuous recording to HDF5 during monitoring
- Target firmware validation to help prevent selecting an incorrect BIN file

The repository layout may evolve as development continues.

## Protocols and documentation

### XCP

XCP (Universal Measurement and Calibration Protocol) is a standard for measurement, calibration and control. Support is being added incrementally for the transports used by the project.

### Custom IAP

The custom IAP protocol handles firmware updates and related control operations. Refer to the implementation and protocol documents for message formats and commands.

For operating instructions, see the [user guide](docs/UserGuide.md) and [keyboard and mouse shortcuts](docs/Shortcuts.md). Technical references cover the [UDP and serial transports](docs/Transport.md), [IAP protocol](docs/IAP.md), [file transfer protocol](docs/FileTransfer.md) and [fault recording format](docs/FaultRecord.md).

## License

The project’s own code is licensed under the [MIT License](LICENSE).
