# X670E-E Board Map

## Easy setup (from the source code)

Download the source (**Code**, then **Download ZIP**) and unzip it. Then:

- **Windows:** double-click `setup.bat`.

A small window offers **Start app**, **Build single program** and **Add shortcuts**. It installs what is needed, and asks before installing Python or other tools.
The menu itself runs on Python; if you only want to build, you can run the build script directly instead.

**2026 Jeff Molofee (NeHe)**

A Windows desktop tool that overlays live hardware info onto a diagram of the
**ASUS ROG STRIX X670E-E Gaming WiFi** motherboard — so you can see at a glance
which M.2 slots, DIMMs, and PCIe devices are populated, how lanes are shared,
and whether your memory layout looks healthy.

<p align="center">
  <img src="app_image.jpg" alt="X670E-E Board Map screenshot" width="480">
</p>

## What it tries to do

Motherboard manuals bury slot rules in footnotes. This app reads your running
system and paints the answers onto the board:

- **M.2 slots** — which of M.2_1–M.2_4 have NVMe drives, their model/size, and
  live PCIe link width/speed (including CPU-direct vs chipset-attached lanes)
- **Memory** — maps installed sticks to silkscreen slots A1/A2/B1/B2, shows
  size/speed/EXPO, and grades the layout (preferred dual-channel slots, mixed
  kits, etc.)
- **GPU / PCIe** — highlights PCIEX16_1 and notes when M.2 population may have
  cut the GPU from x16 to x8
- **CPU** — badges the socket with the installed processor model

It only runs on the **ROG STRIX X670E-E**. Slot geometry and lane-sharing rules
are board-specific; other X670E variants will be refused at launch.

## What's new

### v1.2.1

- Updated from .NET 9 to .NET 10 LTS. .NET 9 support ended on 2026-11-10; the `.exe` is still self-contained, so there is nothing new to install.

## Requirements

- Windows 10/11 x64
- ASUS ROG STRIX X670E-E Gaming WiFi
- No .NET install needed for the release `.exe` (self-contained)

## Download

Grab the latest release zip from
[Releases](https://github.com/NeHeGL/X670E-E/releases). Extract and run
`X670E-E.exe` — no installer.

## Building from source

Run **`build_windows.bat`** (double-click it, or run it from a command prompt in this folder). It needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and publishes a self-contained single-file `X670E-E.exe` next to the project files (publish settings live in `X670E-E.csproj`).

Releases are made the same way: the GitHub **Release** workflow (`.github/workflows/release.yml`, run from the Actions tab with a version such as `v1.2.3`) runs `build_windows.bat`, then publishes `X670E-E-vX.Y.Z-windows-x64.zip` holding the program, `README.md`, `LICENSE` and `app_image.jpg`.

## Notes

- Slot positions were measured against the board diagram in the official ASUS
  user manual.
- Memory advice follows ASUS’s preferred DIMM population (A2/B2 for two sticks).
- PCIe/NVMe link info comes from the live PCI topology + SMBIOS; run as a normal
  user (no admin required for the usual WMI/SMBIOS reads).

## License

Licensed under the **GNU General Public License v3.0** (GPL-3.0). Free to use and change; if you share a modified version, you must share its source under the same license. See [LICENSE](LICENSE).

© 2026 Jeff Molofee

## Support

If you find this project useful, you can support my work on [Ko-fi](https://ko-fi.com/nehegl).

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/nehegl)
