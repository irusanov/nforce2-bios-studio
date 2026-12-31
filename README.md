# nForce2 BIOS Studio

A Windows tool for modding nForce2 BIOS images. It does what used to take modbin, cbrom, MMTool, AMIBCP and a hex editor.

**Documentation:** [Manual](docs/MANUAL.md) (every page and feature in detail) ·
[User guide](src/NF2BiosTool/UserGuide.html) (modding workflow, also in the app under *Modding guide*)

## Supported BIOSes

- **Award 6.00PG:** Abit NF7/AN7, Asus A7N8X, MSI K7N2 Delta2, Epox, DFI and others
- **AMIBIOS 8:** ASRock K7NF2-RAID and similar

Some features depend on the BIOS. The app says when one is not available, and the manual lists
[which Award BIOSes were checked for custom settings](docs/MANUAL.md#which-bioses-work).

## Features

- **[ROMSIP tables](docs/MANUAL.md#romsip-editor):** edit them byte by byte or load a set from the library.
- **[Memory init code (BPL)](docs/MANUAL.md#bpl-memory-init):** replace, export, convert CPC on to CPC off, or convert to another board's BPL address (experimental).
- **[Option ROMs](docs/MANUAL.md#option-roms) and [modules](docs/MANUAL.md#modules):** add, replace, extract and remove them.
- **[Setup editor](docs/MANUAL.md#setup-editor):** change setup pages, items and defaults, and add your own settings that write chipset registers.
- **[CMOS bit map](docs/MANUAL.md#cmos-bit-map):** see which CMOS bits are used and which are free.
- **[BIOS patches](docs/MANUAL.md#bios-patches):** Command Rate, CPU multiplier, CLK_CTL, voltage ranges, Plop USB boot and more.
- **[Changelog](docs/MANUAL.md#changelog):** compare your BIOS with the original or your last release and get a readable list of changes.
- **[Option ROM emulator](docs/MANUAL.md#option-rom-emulator):** see what a ROM does before you flash it.

## Quick start

1. Click **Open BIOS...** or drop a BIOS file on the window.
2. Pick a page in the left menu and make your changes. The file stays untouched until you save.
3. Click **Save As...** to write a new file. The app fixes the checksums and checks every module before it writes.

> [!WARNING]
> Many features have only been checked in an emulator, not on a real board. Flash a modified BIOS only if you can recover
> from a bad one, with an external programmer, a hot flash or a second chip.
> See [what was tested](docs/MANUAL.md#verification).

## Building

You need Windows, .NET Framework 4.8 and Visual Studio 2019 16.3 or newer with the .NET desktop workload. Open `NF2BiosTool.sln`
and build, or run `build.bat`. `package.bat` makes the release zip. [More about building](docs/MANUAL.md#building)

## Credits

Based on the work of the HWBOT nForce2 community (Tzk, I.nfraR.ed, digitalbath, TerraRaptor, Mr.Scott, Antinomy and others),
Plop by Elmar Hanlhofer, and [nf2-fidchg](https://github.com/StaAVK/nf2-fidchg) by StaAVK. [Full credits](docs/MANUAL.md#credits)

## License

GPL-2.0-only, see [LICENSE](LICENSE). [NOTICE.txt](NOTICE.txt) covers the bundled files that have their own terms.
