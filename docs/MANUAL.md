# nForce2 BIOS Studio manual

[Back to the README](../README.md) · [User guide and Award modding workflow](../src/NF2BiosTool/UserGuide.html) · In Studio, *Guide* on the start screen or *Modding guide* in the
left menu opens it offline.

nForce2 BIOS Studio (formerly NF2BiosTool) is a Windows (.NET Framework 4.8, WPF) tool for modding nForce2 BIOS images. It handles both
**Award 6.00PG** (Abit NF7/AN7, Asus A7N8X, MSI K7N2 Delta2/Delta-L, Epox, DFI...) and
**AMIBIOS 8** (ASRock K7NF2-RAID and similar) images. It does what used to take modbin, cbrom,
MMTool, AMIBCP and a hex editor:

- **ROMSIP tables**: edit the ROMSIP tables byte by byte, or take a library set (ED, ED-55/X1, EBED, DDED, 619XT...)
  whole, per table or per byte, with the differences coloured. Export the current set, and on Award boards the raw
  MCP strap tables too.
- **BIOS info** (Award): edit the POST title and copyright lines, the BIOS message, the BIOS ID string, the BIOS date
  and the setup's fallback year.
- **[Changelog](#changelog)**: compare the open BIOS with the original or your last release and save a readable list of changes.
- **BPL memory init**: replace or export the NVIDIA memory init code (NVDAMC 3.xx / NVMM 4.xx, 1T/2T, CPC on/off), or
  convert a recognized CPC-on Award BPL to CPC off.
- **Option ROMs, legacy (ISA)**: insert or replace a custom option ROM, fixing its checksum, and set the order the ROMs run in.
  - Award: `cbrom /isa` module.
  - AMI: AMI has no ISA slot, so the ROM goes in place of the onboard LAN PXE ROM, as in digitalbath's
    K7NF2 mods. LAN and LAN boot must be enabled in setup.
- **Option ROMs, PCI**: update RAID/LAN/boot manager ROMs. A new ROM replaces the module for the same
  device, or is added as a new module/part.
  *Put on device...* binds a ROM to another device by rewriting its PCIR vendor/device id (checksum fixed): e.g. a
  ready-made Plop ROM (the *BIOS patches* page builds one; see "USB boot: Plop Boot Manager") in place of the onboard LAN boot ROM (setup's Onboard LAN Boot ROM item then switches Plop; rename it
  in the Setup editor), or, experimental, as an extra module for an nForce2 device without a ROM (USB, SMBus, IDE) so
  the LAN boot ROM stays; whether the BIOS runs a ROM for such a device is up to its POST code, so test it.
- **Modules**: extract, replace or remove modules, add to available Award slots, and export everything at once. Supported Award logos convert to editable Windows BMPs with a separate raw extraction option.
- **CMOS bit map**: read the BIOS setup items and show which CMOS bits they use and which are free,
  e.g. to pick bits for an option ROM's own setup values.
- **Setup editor** (Award): every setup page and item in one tree. Edit labels, help, options, defaults and status, move,
  hide and link items. On nForce2 Award 6.00PG BIOSes also add pages and settings of your own: label, help text, options,
  the CMOS bits they are saved in, and the chipset registers the BIOS programs for each choice. Settings can be saved as
  sets and put on another BIOS in one step. A preview window draws the setup screens as the BIOS does, and *Run real setup* runs the board's
  own setup program on this computer.
- **Setup extension**: one menu entry that opens settings pages drawn by the tool's own code, classic or tabbed, for more
  settings than the BIOS's own setup tables have room for.
- **BIOS patches** (Award; room, CPU multiplier and CLK_CTL also on AMI): room for new settings, upper CMOS, Command Rate, CPU multiplier, CLK_CTL, CPU name, splash screen, setup with tabs, Plop USB
  boot, chipset/DDR/CPU voltage ranges and the POST memory frequency display.
- **Option ROM emulator**: run a legacy option ROM (the one in the BIOS, the one you are about to insert, or a file)
  on a model of an nForce2 PC and see what it does to the chipset registers, CMOS and screen.

Every save rebuilds the image, fixes the checksums, then parses the result again and checks every
module before the file is written.

## Contents

- [Building](#building)
- [Look and feel](#look-and-feel)
- [Using it](#using-it)
- [Award 6.00PG](#award-600pg)
- [AMIBIOS 8](#amibios-8)
- [Option ROM emulator](#option-rom-emulator)
- [Setup pages and settings (nForce2 Award 6.00PG)](#setup-pages-and-settings-nforce2-award-600pg)
- [CMOS bit map](#cmos-bit-map)
- [Verification](#verification)
- [Credits](#credits)
- [License](#license)

## Building

Visual Studio 2019 16.3+ (or 2022) with the .NET desktop workload: open `NF2BiosTool.sln` and build.
Or run `build.bat`. The exe, `nForce2BiosStudio.exe`, ends up in `src\NF2BiosTool\bin\<config>\net48\` with the
`Library` folder. The solution, project, folder and code namespace keep the old `NF2BiosTool` name; only the
product, exe and window names changed.

App icon: `src/NF2BiosTool/Assets/app.ico` (16–256 px), a green Socket A CPU with an exposed die and four corner pads.
It is the exe icon (`ApplicationIcon`) and, through `App.AppIcon`, every window's icon; the themed title bar shows it at
16 px.

`package.bat` makes the release zip: it builds Release and packs the app and its Library files into `package\`:
everything in `Library\BPL`, `Library\ROMSIP` and `Library\BIOS`, the setting sets (not `an7_*`), our two option ROMs and
the Plop files the app reads. Keep private test files out of those three folders.

## Look and feel

Light and dark theme: the sun/moon button in the header switches, and the choice is kept in `settings.xml` next to the exe.
Colours are named tokens in `src/NF2BiosTool/Theme.cs`, each with a light and a dark value. The styles are in
`src/NF2BiosTool/Themes/Controls.xaml`, merged in `App.xaml`: implicit styles for the standard controls, and keyed ones such
as `PrimaryButton`, `DangerButton`, `GhostButton`, `CommandBar`, `NavItem`, `ToolTile` and the `PatchCard` template. Use
`DynamicResource` for brushes in XAML and `Theme.Brush("Token")` in code, so they follow a theme change. Fonts are Segoe UI,
and Consolas for hex. The icons come from Windows (Segoe Fluent Icons or Segoe MDL2 Assets). Windows 7 and 8 have neither, so a small font with the same
icons is built in for them: `Assets/Icons/StudioIcons.ttf`, made by `Tests/GenerateIconFont.py`. Add new icons there too.

The main window draws its own header (`ShellWindowTemplate`), and all other windows get a themed title bar (`App.ApplyChrome`).
Messages, questions and errors use `Dialogs` (`Dialogs.cs`) instead of `MessageBox`: a card with a coloured badge, selectable
text, buttons named after the action (red for removing or discarding), option cards with descriptions for choices, and
collapsible details with Copy for unexpected errors. Enter = default button, Esc = cancel, Ctrl+C copies the message.

## Using it

1. **Open BIOS...** (or drop the file on the window). The *Overview* page opens with the detected format, layout, checksums,
   BPL version, ROMSIP location, option ROMs and any warnings.
2. Pick a page in the menu on the left and make changes. Nothing touches the file until you save.
3. **Save** overwrites the open file, **Save As...** writes a new one. The activity log lists what was written and the new
   checksums. Work then continues on the saved file. **Discard changes** goes back to the last opened or saved image.

If the *ROMSIP tables* page or a Setup extension has edits that are not in the image yet, saving asks whether to apply them
first (*Apply and save*) or leave them out (*Save without them*). Closing with unsaved changes also asks.

### The window

- **Header:** the button that collapses the left menu to icons, the open file (click it for *BIOS info*), *Open BIOS...*,
  two icon buttons, *Setup preview* (eye: the [setup screens](#setup-screen) of the open BIOS, Award or AMI) and *Run real setup*
  (play: the [real setup](#real-setup), Award only), the theme button, *Save* and *Save As...*.
  Before a BIOS is open it has *Guide* and the log button instead.
- **Left menu:** the pages in the table below, *Modding guide* (the offline user guide), and at the bottom *Discard changes*,
  *Activity log*, which shows or hides the log, and *About* (version, links, credits and license). The bar above the log
  resizes it.
- **Status bar:** the app's version, *No changes* or *Modified, not saved*, and the free module space. When the image can't be saved it says why.

| Group | Page | What it does |
|---|---|---|
| | Overview | Architecture, module count, free module space and unsaved changes, the image layout, and a tile for each page. *Edit BIOS info...* and *Write changelog...* are at the top |
| Memory & tuning | ROMSIP tables | [ROMSIP editor](#romsip-editor) |
| | BPL memory init | [Replace, convert or export the BPL](#bpl-memory-init) |
| Firmware structure | Option ROMs | [Legacy (ISA) and PCI option ROMs](#option-roms) |
| | Modules | [Extract, add, replace and remove modules](#modules) |
| CMOS & Setup | CMOS bit map | [Used and free CMOS bits, and the list of setup items](#cmos-bit-map) |
| | Setup editor | [Setup pages, items, settings and the Setup extension](#setup-editor) |
| | BIOS patches | [One card per patch](#bios-patches) |

*BIOS patches* needs an Award BIOS, except the cards *Make room* and *CPU clock control*. *CMOS bit map* and most of the
*Setup editor* also work on AMI images ([AMI setup](#ami-setup)).

### BIOS info (Award)

The line under the file name on the *Overview* page shows the BIOS message, ID string and date. **Edit BIOS info...** next to it
opens a dialog with two tabs. *Texts and dates* has every field it found; each shows where it is stored and how long it may be. All edits are made in place
(no field can grow past its room):

| Field | Where | Notes |
|---|---|---|
| POST title | F000 string printed at the top of POST (NF7 v27 F000:3FB7) | "Phoenix - AwardBIOS v6.00PG" |
| Copyright | F000 string on the next line (F000:3FD4) | |
| BIOS message | F000:E0C1, up to 77 characters | The board/mod line on the POST screen. Empty on stock Abit BIOSes; "NF7-S v2 BIOS X1 by I.nfraR.ed ..." on X1 |
| BIOS ID string | F000:EC71 (length byte at EC70), 37 characters | Shown at the bottom of POST. Keep the part number (e.g. `6A61BA1BC`): flash tools compare it with the board's |
| BIOS date | F000:FFF5, MM/DD/YY | Only in the system module (compressed), so a hex search of the file doesn't find it |
| Default year | awardext setup date check | The year setup falls back to when the RTC year is invalid (stock 1999), e.g. after a CMOS clear |
| Unknown CPU name (*BIOS patches* page, *CPU name* card) | E000 CPU name table (NF7 v27 E000:9758), 16 characters | Shown for a CPU the BIOS has no name for (stock "Unknown CPU Type"), e.g. "AMD Athlon XP-M" for mobile Bartons, as on X1. *Use XP-M* sets that name in one click. Padded with spaces |

The locations are found by pattern, so they also work on AN7, older NF7 BIOSes and DFI (DFI only has ID, date and year).
Only the system and awardext modules are rebuilt, and only when something changed.

*Set dates and year to today* fills in the date fields. *Update dates and year on every BIOS save* does the same at each
save, for all Award images, and is remembered in `settings.xml`.

*Setup colors* changes the text and background colours of the BIOS setup by role (*Normal*, *Highlight*, *Selection*,
*Warning*, *Menu bar*, *Help*, *Read-only*, *Active tab*), with a sample of each. The setup preview and new extension pages use
them. An extension made before the change needs *Manage set...* > *Validate and apply* once. POST and some fixed parts of the
screen have colours of their own. *Reset to loaded colors* goes back to the colours the image had when the window was
opened, *Reset to classic* sets the stock blue colours of the classic Award setup and *Reset to tabbed* the stock grey ones of ASUS
boards with tabs. They change only the colours, not the layout. On Gigabyte boards the coloured words in the help text take the *Help* background and
keep their own text colour. *Save preset...* keeps the colours and shades shown in a `.nf2colors`
file (XML with role and colour names, can be edited by hand) and *Load preset...* fills them in from one, also in another image. The
image itself changes only with *Save*.

*Shades* below the roles sets what the 16 colours look like. Select one and enter it as `#RRGGBB` or move the red, green and blue
sliders. The graphics card has 64 steps of each, so a colour moves to the nearest one. *Standard* brings back the usual shade of the
selected colour. All 16 colours can also be a background, not only the first eight. Other shades or a background from *Dark gray* to
*White* add a routine of about 130 bytes to awardext.rom that loads them when the setup starts. When neither is used any more, *Save* takes it out again
and awardext.rom is as before. The setup preview and *Run real setup* show the result. The POST screen keeps its own colours. This works on Award images
whose setup start is known; on others the window says so and keeps eight backgrounds. So far it only ran in an emulator, not on a board, so keep a
way to reflash the chip at hand.

Presets with shades or bright backgrounds need this version or a newer one. All other presets still open in older versions.

### Changelog

**Write changelog...** on the *Overview* page lists what changed in the open BIOS, for a release post or your own notes. It asks for
the BIOS to compare with: the original from the board maker, or your previous release. On Award images the file dialog names the
original (for example `AN7_19.BIN`), because that name stays in the image. The open BIOS is compared as it is now, with changes you have not saved
yet. ROMSIP edits and Setup extension changes that are not applied are left out, and the app says so. The result is a text file (`.txt`) or a Markdown file
(`.md`) that you can edit. Neither BIOS is changed.

The changelog has these parts, each only when there is something to list:

- new settings in Setup, by page, with their choices and default
- changed settings: new names, moved to another page, new or renamed choices, renamed pages
- settings that were hidden and now show, new optimized defaults, and settings no longer in Setup
- other changes: BPL version, ROMSIP tables, [BIOS patches](#bios-patches), Setup colors and tabs, logos, option ROMs and other modules

Settings are matched by their CMOS bits, name and choices, so a setting that got another name on other bits shows up as a removed one and a
new one. Code changes the app doesn't know are not listed, and a changed table or module is named without saying what is different in it.
Read the file before you publish it. It works on Award and AMI images, but both files must be of the same kind. If they seem to be for different boards, the app
asks first.

### ROMSIP editor

- **Menu bar:** *Edit*, *Table*, *Compare*, *S2K*, *Library*, *Profiles* and *Export*, with undo, redo and *Apply to image* on the
  right. The table list, the byte grid and the set list have right-click menus with the same commands.
- **Comparison set** (left): the `Library\ROMSIP` sets with a name filter and icons for browsing for a file elsewhere, rescanning
  the folder and *Save edits as set...* (writes the tables as edited into the library). The selected set is the comparison;
  *Compare* > *No comparison* clears it. *Apply set to image* below the list, or a double-click, writes the whole set into the image.
- **Tables:** every table of the image with its offset, CPU group, FSB codes (0C-0F), when the BIOS uses it, bytes edited / different
  from the file as opened, and bytes different from the comparison set. *Table* > *All tables...* (Ctrl+Shift+A) shows all of them
  in one window, where bytes can be selected, copied and taken into the editor.
- **Byte grid:** the *Working copy* as 16 x 16 hex cells. Click a byte and type two hex digits (the cursor moves on); arrows, Tab,
  Home/End and Enter move, Shift extends the selection. The list next to it picks what the second grid shows: *Comparison set*,
  *File as opened*, *Image before edits* or *Hidden*. The colours for edited bytes, differences from the opened file, differences
  from the set and the selection are in the legend above. The line at the bottom shows the byte in hex, decimal and binary,
  with the file and set values.

| Menu | Commands |
|---|---|
| Edit | Undo (Ctrl+Z), Redo (Ctrl+Y), Copy hex, Paste hex, Fill selection, Edit byte bits (Ctrl+B), Edit FID entry bits (Ctrl+E), Restore from image (Del), Select all, Go to offset (Ctrl+G), Take selection from set (Ctrl+T), Copy FID entry to tables, Edit S2K timings (F2), Revert all edits |
| Table | Next and previous table (Ctrl+PgDn / PgUp), All tables, Copy table to (all bytes except FSB codes 0C-0F), Take table from set (Ctrl+Shift+T), Restore table from file |
| Compare | Take a selection, table or whole set, Apply set to image, Map set to tables, Next and previous difference (F8 / Shift+F8), No comparison |
| S2K | Edit S2K timings, Compare FIDs / S2K |
| Library | Apply, map or show the selected set, Browse for a set, Rescan library, Save edits as set, No comparison |
| Profiles | Setup profiles |
| Export | Export the image's set, Export MCP strap tables, Copy table as hex |

A set with another number of tables than the BIOS goes in through *Map set to tables...*: pick a set table for each image
table, or fill them *By role*, *By position*, with *Repeat set* or *One table or pair for all*. Then *Stage as edits* or
*Apply to image*.

The oldest BIOSes (NF7 v1.x and v2.0 d10, A7N8X and A7N8X Deluxe 1002 and 1003, 8RDA+ 2C10 to 3129) store only bytes 80h-FFh of
each table, 128 bytes back to back; bytes 00h-7Fh are the same for all tables and come from the raw table in flash. The editor shows them
in full and locks 00h-7Fh. A set applied there writes only its bytes 80h-FFh, and the log says so. ROMSIP profiles are not available on these images.

Edits stay in the editor until *Apply to image*, also when you go to another page. Applying checks the table signatures first,
then rebuilds the system module (Award) or the boot block (AMI). Changes made elsewhere in the tool keep the edits unless the
image's tables changed.

#### ROMSIP profiles in Setup

*Profiles* > *Setup profiles...* puts up to 15 whole tables into the BIOS (fewer when it has less room) and lets a setup item choose one. Pick the *Setup field*
(value 0 is Auto, the BIOS's own table, then one value per profile), choose tables from the image, the opened file or a set, or
use *From file...*, give each a label and press *Apply to image*. The setup item gets the profile names as its options.
*Remove profiles* takes them out again. After a change in Setup, the next boot writes the chosen table to the flash slot and
resets, as the BIOS does for a CPU Interface change. MSI K7N2 5.x, Delta-L and Delta-ILSR (7.x) do it right at *Save & Exit*, before the
reset: don't switch off then.

On 256 KB images the tables lie in the free end of the BPL area, so a large BPL such as 3.19 leaves no room for them. With the stock BPL
there is room for 15 on ASUS A7N8X and A7N8X-X, 3 on ECS N2U400-A, and 2 to 4 on MSI K7N2 5.x, Shuttle AN35N and Gigabyte 7N400-L1. Replacing the
BPL keeps them. A BPL that needs that room is refused until the profiles are removed.

Not available on EPoX 8RGA, 8RDA+ before BIOS 3827 and Jetway N2PAP: their BIOSes update the table with other code.

On MSI K7N2 Delta2 and ASUS A7N8X boards, versions of the tool up to December 2026 wrote the chosen table 7 bytes off, so the board may not start with a profile
selected (*Auto* is fine). Opening such an image shows a warning, and saving it puts the corrected code in.

On 512 KB Gigabyte boards, versions up to January 2, 2027 read four times too much from the flash chip with a profile or a ROMSIP table setting
selected, and wrote that back after the table: the board may not start again. Don't flash such an image, or keep all of them on *Auto*.
Opening it shows a warning, and saving it puts the corrected code in.

On AMI there is room for 9 tables, and the window makes the setup item itself. See [ROMSIP settings on AMI](#romsip-settings-on-ami).

### BPL memory init

The list shows the files in `Library\BPL` with their version and size. *Current* and *Selected* on the page show the BPL in the
image and the picked one, and whether it fits.

- **Apply selected BPL** puts it into the image. The icons next to it browse for a file elsewhere and rescan the folder.
  A BPL built for another address is converted to the one this image uses, see
  [BPL address](#bpl-address-experimental).
- **Convert current BPL to CPC off...** changes a recognized CPC-on (1T) Award BPL in place, so memory starts at 2T. The Command
  Rate hook needs this.
- **Export current BPL...** saves the BPL in the image as a file.

If the Command Rate hook is installed, a BPL change asks whether to upgrade or disconnect it.

#### BPL address (experimental)

BPL code only runs at the address it was built for, and that depends on the board:

| BPL runs at | Images |
|---|---|
| F000:0000 | 512 KB images |
| F000:2000 | 256 KB ASUS A7N8X |
| F000:3000 | 256 KB EPoX 8RDA+, BIOS 3305 and newer |
| F000:4000 | older 256 KB EPoX 8RDA+, ECS N2U400-A, 256 KB MSI and Gigabyte |

When the picked BPL is built for another address, *Selected* says so, and **Apply selected BPL** asks first and then changes
the addresses in the code. So the 512 KB files in `Library\BPL` also work as a source for 256 KB images. To get the converted
BPL as a file, apply it and use **Export current BPL...**. It works the other way round too: a BPL exported from a 256 KB image can go
into a 512 KB one, also when that one holds an NVMM BPL now.

- **No converted BPL has been started on a board yet.** Have a way to recover the flash chip.
- NVMM 4.xx BPLs can't be converted, nor can builds the tool doesn't know (NVDAMC 2.74 to 2.83). They are refused.
- The size limit stays: 3.09 and newer files may be too large for a F000:4000 image.

### Option ROMs

- **Legacy (ISA) option ROM:** *Choose ROM...*, then *Insert / replace*. On Award you pick a free slot or a ROM to replace. *In BIOS*
  lists the ROMs in the order they run; the arrows move the selected one and *Check conflicts...* looks for ISA ROMs that write
  the same registers as another ROM or a boot hook. *Test in emulator...* runs the ROM in the emulator, *Remove* takes it out. *ROM emulator...*
  on the right opens the [emulator](#option-rom-emulator) without a ROM. *Save late
  writes in ISA ROM* is explained under [Early and Late register writes](#early-and-late-register-writes-experimental). AMI
  images have no ISA slot, so there the ROM takes the place of a PCI ROM part. Settings on AMI setup pages don't need it.
  MSI K7N2 Delta-L 5.x, Delta-ILSR 7.x and DFI LANParty BIOSes hold the code that runs ISA ROMs but never call it. Saving an image
  with an ISA ROM turns it on there (14 bytes in the system BIOS: the option ROM scan calls it at the place other boards do, and it
  finds all three ROMs), saving without one turns it off again. Earlier versions of the tool left such a ROM in the image without
  effect: open the image and save it once. Checked in the emulator, not on a board.
  The other boards run ISA ROMs by themselves, but their loader stops after the first one. Saving an image with two or three ISA
  ROMs changes 9 bytes of the loader so that it runs them all; with one ROM or none it is the BIOS's own code again. *Overview*
  names the ROMs that don't run in an image you open, and *Save* repairs it. Checked in the emulator, not on a board.
- **PCI option ROMs:** *Choose ROM...*, then *Update / add* or *Put on device...*. *Remove selected* removes the ROM selected in the list.

Both can fix a wrong ROM checksum when inserting.

### Modules

The list shows each module's name, type, ID, packed size, size, contents and state. *Add...* (Award: pick a free module slot),
*Replace...*, *Extract...*, *Remove* and *Extract all...* are above it and in the right-click menu. *Extract all...* also saves the
BPL and the ROMSIP tables. For an Award logo *Extract...* saves a Windows BMP and *Extract raw...* the original data.

### Library files

`Library\ROMSIP` and `Library\BPL` next to the exe are scanned on start (and when you rescan). The release package has
the files from the source's folders. The app works without them. To use your own:

- Put the files in `Library\ROMSIP` or `Library\BPL` and rescan with the icon on the page, or browse for a file elsewhere with the icon next to it.
- Export them from a BIOS you have: *Export current BPL...* and, on the ROMSIP page, *Export* > *Export the image's set...*.
- To apply a ROMSIP set as it is, it must have as many tables as the BIOS: 6 on most Award boards, 10 or 16 on DFI, 4 on AMI.
  Otherwise use *Map set to tables...*.

`Library\ROM` holds `NF2_OROM_v2.0_table.bin`, the template the app needs for settings with register writes (keep it), and the older fixed ISA
option ROM v1.10. Other option ROMs can be loaded from any folder.

## Award 6.00PG

Layout of a 512 KB image (detected, not assumed):

| Range | Contents |
|---|---|
| 10000/20000-... | LZH `-lh5-` modules (level-1 headers), system BIOS (5000h) first, each followed by 00h |
| ...-6Cxxx | free space (FFh) |
| 6Cxxx-6FFFF | decompression block |
| 6FFFE | 8-bit sum of the first module .. 6FFFDh |
| 6FFFF | copy of 6FFFEh |
| 70000-74BFF | BPL, raw (19 KB, the area the .bpl files come from) |
| 74C00-74FFF | MCP boot strap ROMSIP tables, raw |
| 7E000-7FFFF | boot block |

Some 256 KB images use another layout, e.g. 8RDA4729 (detected the same way):

| Range | Contents |
|---|---|
| 00000-... | LZH modules |
| 33000-37CFF | BPL, raw, ending with AA 55; it runs at F000:3000, not F000:0000 |
| 37D00-... | MCP boot strap ROMSIP tables |
| 39400-39FFD | decompression block |
| 39FFE | 8-bit sum of the first module .. 39FFDh (includes the BPL) |
| 39FFF | 8-bit sum of 39400h .. 39FFEh: the boot block checks the decompression block on its own and goes to its recovery path when it is wrong (Award source: "Verify checksum of decompress engine", size from the *BBSS* table), so this byte is recomputed on save, never copied |
| 3E000-3FFFF | boot block |

- **BPL link address:** BPL code has absolute F000 addresses. The tool reads the address a BPL is built for (from its
  first stackless call) and converts a BPL built for another one: near addresses (return addresses, jump tables, `cs:`
  operands, table pointers; 52 to 78 of them) and five copies of the data segment. Nothing outside the BPL is used. BIOSes that carry
  the same build at two addresses (EPoX and ASUS 3.09, ASUS 3.04, Gigabyte 3.02) convert into each other byte for byte.
  The number of addresses must be that of a known build, otherwise the file is refused.
- **ROMSIP:** the set the BIOS uses is inside the decompressed system BIOS module. The tool decompresses
  it, swaps the tables, recompresses it and rebuilds the module chain.
- **Wrong checksum copy:** some modded 512 KB images (Hellfire, Merlin, Gigabyte F14/F17 betas) have the right sum at 6FFFEh but another
  byte at 6FFFFh. *Overview* warns, and Save or Save As puts the copy right. When the sum itself is wrong, saving stays disabled.
- **Modules:** modules before the first changed one are kept byte for byte; the rest are written back to
  back like cbrom does.
- **Notes and warnings** (*Overview*): a gray note states a fact about the image that needs no attention, such as the BPL
  right after the module space on 256 KB EPoX images. An orange warning is something to look at.
- **Module type ids:** 5000h system BIOS, 40A4h ISA ROM, 4086h+ PCI ROMs, 4080h VGA, 407Fh XGROUP,
  400Eh YGROUP, 4029h GROUP0, 4003h ACPI, 4002h EPA, 4000h logo, 4012h OEM0.

Award accepts both NVDAMC and NVMM BPLs. The far jump and end marker also occur in Award NVMM images.
Fitting in the image does not guarantee POST or correct memory initialization.

On images with exactly 15 FF bytes followed by a single zero and otherwise erased space before
the decompression block, the tool treats these 16 bytes as a suffix and moves them with the
module chain. A few leftover bytes of an earlier, longer last module (they repeat its last bytes, with
only erased space after them) don't limit it either. Repacking clears them. Other non-empty gap data
still limits available space.

When normal relocation cannot fit, **Make room...** (*BIOS patches* page) can offer an experimental extra range
on layouts with an empty range descriptor and blank space for at least three records:

- immediately before the Phoenix header: four records (nine on 8RDA3I Pro and 8RDA6+ Pro, which have more space there);
- in the largest empty area of the F000 segment, as on the EPoX 8RDA+/8RDA3+ boards: 9 records on the
  8RDA3+ TaiPan BIOS, 5 to 8 on the official ones. The area starts with a small tag ("NFT5").

This keeps the stock records in place. The records hold settings on existing pages, label lines, a submenu
(one record) or the entry of a Setup extension. The first setting replaces the temporary DUMMY line.
The hidden blank lines some BIOSes have can be used as well: the editor lists them as *Free slot*.
They are already empty, so there is nothing to remove, and new settings use them first.
A Setup extension gives the most settings: its items are kept in a module of their own. In F000 it needs
its entry, its code and one record per two neighbouring CMOS bytes that have defaults.
Without room for all of these records, a small routine in an empty part of F000, or at the end of E000, stands for them: the BIOS's own *Load Defaults* calls it, and it
sets the settings to their defaults, also when the BIOS loads defaults after a CMOS clear. It works for settings whose fail-safe and optimized defaults are the same;
two different defaults still take a record. The report of *Validate and apply* says when the routine is used. Settings without defaults
are left alone by *Load Defaults*, so give them 0 in *Defaults...* to have them reset. Removing the extension removes the routine. Images where the records fit are built as before.
The tool checks the image layout and code that points into the area. On the EPoX images an emulated startup
left the area alone. Runtime use of the space has not been verified on hardware.

## AMIBIOS 8

Layout of the 512 KB ASRock K7NF2-RAID 1.30 image:

| Range | Contents |
|---|---|
| 221E8-5FFE9 | parts, packed downwards from the top; each header points to the next lower part |
| 5FFEA | `AMIBIOSC0800`, then: area length in 8 byte units, a dword that zeroes the dword sum of the area, address of the top part |
| 70000-7FFFF | boot block, dword sum zero (fix-up dword at 7FF50h) |
| 72000-74B0F | BPL (NVMM 4.85): far jump to its code, ends with `FF AA AA BA 00 00 FF FF FF FF` |
| 7EC00-7EFFF | MCP boot strap ROMSIP tables (the only ROMSIP tables on AMI) |

- **Parts:** each part has a 0Ch (stored) or 14h (LH5 compressed) byte header. Parts above the first
  changed one keep their place; the rest are packed downwards below them and the chain is relinked.
  The 8 bytes before each header hold the slot size and a dword that zeroes the record's dword sum.
  The slot size counts from header offset 0Ch, so in a compressed part it includes the two size fields there,
  and so does the compressed size.
- **BPL:** only BPLs taken from AMI images (they start with the far jump) fit the AMI boot block. Their
  entry is relocated to the new position. Award-native NVDAMC 3.xx BPLs are refused.
  Export writes the AMI BPL as a 19 KB .bpl relocated to F000:0000, the format of the `nvmm*.bpl` files.
- **Setup texts and screens:** the Multilanguage (21h), ADM (18h) and ADM Font (19h) parts can be replaced but not removed.
- **Not supported:** images larger than 1 MB, and AMI images without the `AMIBOOT ROM` boot block.

### AMI setup

The *Setup editor* shows the pages, items, help texts, options, defaults and CMOS bits of an AMI image, and the *CMOS bit map* which
bits they use (00h-FFh, both banks). The format was worked out on the K7NF2-RAID 1.20 BIOS (155 items on 27 pages) and checked on
1.30 and on eleven images digitalbath modded by hand, line by line against the report of AMIBCP 3.37 for three of them. An image that does
not match it is refused with the reason instead of being shown half read.

What can be changed, with the same buttons and keys as on Award images:
- **Texts:** label, help and options of an item, labels of submenus, commands and text lines. An empty option line hides that value.
  An item shown on two pages changes on both. Lengths are limited to the longest text of that kind the image already has, because
  setup does not wrap text.
- **Defaults:** the optimal ones (setup's *Load Optimal Defaults*) and the fail-safe ones (POST loads them when the CMOS battery or
  checksum is bad).
- **Lines:** move up or down, move to another page, add blank lines, separators and label lines.
- **Hide / Show again** (Del): switches lines off in their place, also submenus and commands. It is the *Show* column of AMIBCP. Setup
  ignores the switch for pages of the menu bar; remove those instead.
- **Take off the page** (Ctrl+Del): removes the line, which makes room. The item stays under *Not on a page*, and *Add BIOS item...* brings it
  back. Submenus and commands can't be taken off.
- **Access level:** Supervisor, User, Extended User or Reserved, as AMIBCP names them.
- **Depends on:** setup hides the item while another item has one of the ticked values. It can't be set for items that BIOS code sets
  up, because that code decides it.
- **New settings:** *Add setting...* makes an item below the selected line: label, help, a list of options or a typed number, CMOS bits
  and register writes, in the same window as on Award. Enter opens it again (*Edit setting*), also for items of the BIOS that no BIOS
  code sets up. *Delete setting...* (Shift+Del) removes it with its defaults and writes. No option ROM is needed, and the LAN boot ROM stays.
- **Sets:** *Add set to page...* puts settings of a tweak set on the page and *Save as set...* writes the selected ones to a file
  (*Export page's settings as set...* in the *Page* menu takes the whole page), the
  same files as on Award. Label lines go with the set. Each setting gets free CMOS bits here. Command Rate needs the Award code:
  a question names such settings before the rest is added, and a label line with nothing left below it stays out too.
- **Settings that change the ROMSIP tables:** see [below](#romsip-settings-on-ami).
- **Current values:** *Current values...* in the *Page* menu, see [below](#current-values-on-ami).
- **Setup extension:** Award only. AMI pages can grow, so it isn't needed here: *Add submenu page...* makes a page in setup, and
  sets saved from an extension go onto it with *Add set to page...*.
- **Remove:** takes an item that is on no page out for good, which makes room.
- **Pages:** the *Page* button adds a submenu page or a page in the menu bar, renames a page and removes one. *Move to new page...* puts
  the selected lines on a page of their own. The items only a removed page showed go to *Not on a page*.

#### Current values on AMI

*Current values...* in the *Page* menu lists the settings of the page that write a register or the ROMSIP table. For the ticked ones setup
shows the value the board runs with on the same line, in front of the setting's own value: `(8) [Auto]`. A set brings its marks along, so
`EXT_Chipset_Settings` shows them as on Award, the values from the ROMSIP table too.

- The BIOS's own setup program draws the lines. The tool adds a small piece of code and a list to it (part 04h) and points one entry of its
  function table there. The part comes from the flash chip into memory of its own size, so the values take no room from the pages. Without
  current values the part is byte for byte as before.
- A register value comes from the first register the setting writes. A ROMSIP value comes from the table in the flash chip for the FSB
  strap the board started with (host bridge F0h bits 0 and 3), and from the row of the CPU's multiplier (bits 31:28).
- The value is shown as text when the setting has an option for it, otherwise as a number, in hex when the typed number is hex.
- Label and value share 27 characters. A setting with a longer label shows none, and the log says so.
- The setup screen preview shows question marks. Checked with the BIOS's own setup in the emulator, not on a board.

#### ROMSIP settings on AMI

Settings with the target *ROMSIP* or *ROMSIP, all FIDs* (S2K delays, SIP bytes, the ROMSIP part of `EXT_Chipset_Settings`) work here too.
The chipset loads its table from the flash chip at reset, before any BIOS code runs, so the code writes the tables there:

- At the end of POST (checkpoint 90h) it makes the tables for 133, 166 and 200 MHz from the BIOS's own ones and the settings in CMOS. When
  the flash holds something else, it writes the 4 KB with the tables (7E000-7EFFF), reads them back, tries again after a failure, and
  restarts the board. Otherwise nothing happens. The same settings go to all three tables.
- Auto in all settings, also after CMOS was cleared, brings the BIOS's own tables back. The tool keeps copies of them in the unused
  part of the same 4 KB. Edits on the *ROMSIP tables* page change the copies too, and deleting the last such setting removes them.
- The write uses the BIOS's own flash functions, the ones that store DMI data during POST. Chips that can only erase 64 KB at a time
  or need other commands (ST, Atmel, Intel FWH types) are left alone, and the settings then do nothing.
- **Flash the image with its boot block.** Without it the copies are missing and the code does nothing.
- **Recovery:** the table for 100 MHz never changes. If a value keeps the board from starting, clear CMOS, set the FSB jumpers to 100 MHz
  and start once: the code writes the BIOS's own tables back. If the power fails during the write (well under a second), the boot block is
  damaged and only an external programmer helps.
- **Stored tables:** one setting can choose between up to 9 whole tables, such as *ROMSIP Table* in `EXT_Chipset_Settings`. They come
  with a set, or from *Profiles* > *Setup profiles...* on the *ROMSIP tables* page. They lie in the same 4 KB. The chosen table takes the
  place of all three, except its FSB bytes (00h-0Fh) and board bytes (50h-57h), and the other settings change it from there.
- Bytes 00h-0Fh of a table can't be a target.
- Tested in an emulator with the BIOS's own startup and flash code and models of four chips, **not on a board**. Have a programmer or
  a spare chip at hand for the first try.

*Show in setup screen* (Ctrl+Enter) opens the page as the board draws it, and *Setup preview* (the eye button) in the header opens the first page: the setup program of the image runs in the tool, with your
changes in it. Its own keys work, a click selects a line, F2 goes to that line in the editor and F11 shows the screen alone. It runs on
a CMOS of its own with the optimal or the fail-safe defaults, so nothing you set there changes the image. There is no board behind it:
temperatures, voltages, memory, processor and drives are not real, and the pages that list boot drives stay hidden.

The room is small. The setup lines sit between other data, so new ones must fit in the bytes left there (13 on the K7NF2-RAID 1.20).
A new setting takes 14 bytes and 2 for each option, or 17 as a typed number. An item line takes 3 bytes, a label line 4, a blank line 2, a dependency 2 and one for each value,
a page 9 to 11 and its menu entry 8 to 10. Lines taken off, removed items (9 bytes and up) and removed pages give theirs back. The 1.20
BIOS has two pages nothing opens, *System Clock Settings* and *RAID Disk Configuration*; without them the room is 77 bytes.

*Make room* on the *BIOS patches* page adds 1,207 bytes (experimental). `SETSVR_CSEG` can't grow, because `SMBIOS_CSEG` follows it in
memory at 2F180h. That one ends at 2FB43h, and no section uses the memory from there to 30000h, which the 16-bit pointers of setup
still reach. The tool makes `SMBIOS_CSEG` longer by that gap, so POST copies the added bytes along with it. They start with `$NFS` and
their length. Pages that don't fit in the old place go there, then items that a page shows or another item depends on; the menu bar stays.
The memory tweaks with the drive strength of each DIMM (27 settings) nearly fill it. Checked by running the BIOS's own loader and
setup, not on a board: BIOS code that uses the gap without declaring it would show only there.

*Enable upper CMOS* is not needed on AMI. The BIOS saves both banks, and its checksum and defaults reach up to A6h,
or C7h once there are new settings.

How it is stored:
- **Where:** the SLAB part (1Bh) holds the BIOS segments. Setup is in its `SETSVR_CSEG`: `$MPT`, then words pointing at the item
  list and the menu bar, which the pages follow. Texts are numbered strings of the Multilanguage part (21h).
- **Item:** type (1 list, 2 date, 3 time, 4 password, 6 number), name, CMOS word (low 12 bits = index * 8 + bit, top 4 = number of
  bits, 0 = 16), flags, help, the item it depends on with the values that hide it, and the options of a list or the range of a number.
- **Moving lines:** the block of items and pages is laid out again and the pointers in it follow. No BIOS code points into it on this
  image. Freed bytes are filled with F4h, which is how the tool finds them again.
- **Changed texts:** the new strings are added at the end of part 21h and only the edited line points to them, so other items that
  shared the old text keep it. A hidden value is string FFFFh, which setup skips.
- **Part 21h:** `GNALSU`, a dword at 14h that marks the end of the texts POST copies for use after boot, then at 18h the table of word
  offsets (counted from 18h) and the strings. Added strings make the table longer, so all offsets and that dword move with it.
- **Defaults:** `$SDS` in `RUN_CSEG` (fail-safe) and `$SDSPOST` in `POST_CSEG` (optimal), a byte for each CMOS index from 10h. They
  count up to A6h on this BIOS.
- **CMOS bits of new settings:** both tables of defaults go on to C7h, and a word behind `$SDS` (`RUN_CSEG` 942h) holds the last index that
  counts, A6h. The first new setting raises it to C7h, so the BIOS itself loads defaults for these 33 bytes, saves them and counts them
  in the checksum. The first start after flashing may find a wrong checksum and load the fail-safe defaults, once. Bits below A7h are never
  picked: the BIOS uses more of them than its setup items show. The map marks those it can find in the code as reserved.
- **Register writes of new settings:** `SMI_STRUCSEG` lists the SMI handlers, each with a function POST calls at checkpoint 20h (before the
  PCI devices are set up) and one at 90h (after its own chipset code). The writes sit behind that list, marked `$NFW`, in front of the
  two functions of one handler that is always there: early settings at 20h, the others at 90h. Then the BIOS's own function runs. POST has checked CMOS at
  checkpoint 04h by then. The tool runs the code in its emulator against 300 random cases before it goes into the image. An item hidden by
  its parent writes nothing. It works together with the multiplier patch, which follows it in the same section.
- **Checksums:** 10h-2Dh in 2Eh/2Fh and 37h-A6h (or C7h) in 3Eh/3Fh. Bytes on the list behind `$SDS` are left out; BIOS code uses them, so the
  map shows them as reserved. The passwords are 6 bytes each at 37h and 58h.
- **List, set by BIOS code:** the options are chosen while setup runs, so the image has no list of them (TRAS, boot devices). Their
  defaults are shown as numbers.
- **Flags** of items, submenus and commands: bits 0-1 access level, 08h hidden, 10h depends on, 20h/40h BIOS code, 80h help; 04h on a
  submenu or command = a key does the same. Text lines and gaps have a byte with the same 08h.
- **Images edited by hand** can have zeros or items between the pages. They are read too, and the first change of the layout tidies them up.
- **AMIBCP and dates:** AMIBCP 3.37 reads the flags of date and time items at the wrong place. Don't change *Show* or *Access* of those
  there: it damages their CMOS address.

## Option ROM emulator

*ROM emulator...* on the right of the *Option ROMs* page opens the emulator window. *Test in emulator...* on the *Option ROMs*
page and on the *Settings option ROM* card of *BIOS patches* opens it with that ROM. *Load ROM file...* loads another one, *Run* starts it.
It does what the POST does with a legacy option ROM: checks the 55AAh header, copies the ROM to C000:0000 and
far-calls offset 3, then runs until the ROM returns.

What it models:
- **CPU:** a real mode x86 interpreter for the 8086 to 386 integer instruction set, with 32-bit operands and
  addresses (`66h`/`67h`), as the fixed v1 ROM uses (`pushfd`, `mov eax, ...`, `out dx, eax`). No protected mode,
  FPU or interrupts from hardware.
- **PCI:** configuration mechanism #1 (CF8h/CFCh) for the six nForce2 host bridge / memory controller functions
  (00:00.0 to 00:00.5), and the PCI BIOS (INT 1Ah, B1h). Their registers start filled with A5h, so you can see
  which bits a ROM changes and which its AND masks leave alone. The device IDs are only for display.
- **CMOS:** 128 bytes you set in the window (the fixed v1 ROM reads 75h-78h). Reads and writes are logged.
- **BIOS services:** INT 10h text/teletype, 11h, 12h, 13h (no drives), 15h (wait is skipped but counted, memory
  size), 16h (keys you supply, otherwise Esc), 1Ah (ticks, time, PCI BIOS). A ROM can hook any vector itself.
- **Reports:** the screen text, the PCI writes one by one (before, written, after, what the bits mean for the
  registers the fixed v1 ROM programs), the net PCI and CMOS changes, final registers, and whether the ROM
  preserved the registers and stack.

What it does not do: it is not a PC. There is no memory controller timing, no real video (INT 10h text only),
no hardware interrupts, no shadow RAM or SMM, and no disassembler. A ROM that waits for hardware the model
does not have stops at the instruction limit. An unsupported instruction ends the run with a message and the
last instructions' addresses and bytes. Whether the chipset *accepts* the values is a question for the board.

**Checked:** the CPU core was compared with the Unicorn emulator on thousands of random instruction sequences
(ALU, shifts, mul/div, string operations, stack, jumps, 386 bit instructions), with only undefined-flag
differences left. The fixed v1.10 ROM was run with CMOS values and the resulting registers match the values the
source code computes (tRC, tRFC, tREF table entry, slew rate and drive strength).

## Setup pages and settings (nForce2 Award 6.00PG)

Pages and settings are made on the *Setup editor* page (see [Setup editor](#setup-editor)), after *Make room...* on the *BIOS
patches* page. The activity log calls them *Setup Tweaks*.

A setting has two halves: what BIOS setup shows and saves (label, help, options, CMOS bits), and what the BIOS does with the
choice at boot (register writes). Both are edited in one dialog: *Add setting...* makes a new one, *Edit setting (CMOS, options,
register writes)...* opens an existing one. Saving writes the setup record, the strings and the register writes together into
the open image; *Save* or *Save As...* in the header writes the BIOS file.

- **Options:** the first row is value 0 (Auto), which leaves the registers alone. Option n saves n in the
  CMOS bits. *Register value* is what the writes use for that option; empty means the option number itself. Any value
  given turns the column into the ROM's lookup table. Enter `skip` for trailing options that should leave the
  registers unchanged. Typed settings can also have a table, with one row per mapped input starting at 1.
  Inputs beyond the table leave the registers unchanged.
- **Register writes:** PCI bus/device/function and dword register, a write mask and a multiplier (hex):
  `reg = (reg & ~mask) | ((value * multiplier) & mask)`. The multiplier shifts (100 = << 8) and repeats (11 = both nibbles).
- **Relative** ($NFT v2): the writes add value x multiplier to what the BIOS already put in the register instead of
  replacing the masked bits; a two's complement multiplier subtracts (E0000000 = -20000000h). For settings that adjust
  what memory init computed, such as DFI's Command Rate (D0F1 84h -= 20000000h, 98h -= 01111100h for 1T). A BIOS
  prepared with the v1 ROM gets the v2 code from the Library template the next time the ROM is written; its settings stay.
- **CMOS bits:** *Pick free bits* finds a free run in 40h-79h big enough for the options (from the CMOS bit map).
  Bits used by another setting or reserved need a confirmation.

### Setting sets
The tool and all bundled sets use XML version 2. Older version 1 files are rejected. Each setting can have
one `Lookup` element containing ordered `Entry` elements with hexadecimal `value` attributes. The first entry
maps input 1. Omitting the table uses the input number directly. Zero is a valid mapped value.

Exports include the hexadecimal `failSafe` and `optimized` defaults and the setup `status` (Normal, ShowOnly or Hidden).
For lists, `hiddenOptions` contains one flag per option starting with Auto. A 1 hides that option.
The `blankLineAbove` and `subItem` flags preserve spacing and the short line before a sub-item label.
The sub-item marker is visual only. It does not create a parent link.
Templates can omit these attributes to keep the destination's existing settings on merge when they still fit.

A set saved from a Setup extension also goes on a BIOS page. Current values that are read from the loaded ROMSIP table show only on extension pages and AMI pages, so on an Award BIOS page those settings come without them.
When a change or a save needs more flash space than the image has free, the tool asks before it packs modules tighter. Their contents stay the same.

*Export page's settings as set...* (*Page* menu of the Setup editor) saves every setting and label line you added to the page (label, help, options with their register values, CMOS slot, register
writes) to a `.nf2tweaks` file (XML, numbers in hex). Files saved as `.nf7tweaks` by older versions still open; older versions can't open the new files. The BIOS's own items stay out: the tool names them first and doesn't change the image. *Add set to page...* applies one to the open image (see [Adding pages and sets](#adding-pages-and-sets)).
Replacing a page keeps existing section headings in their display positions. Headings beyond the end of a shorter set follow the last setting.
If a standalone Command Rate hook already uses a bit without a setup entry, remove the hook before assigning that bit to a setting. Reapply it to the intended Command Rate setting afterwards.
The Command Rate hook reserves its selected CMOS bit for the timing adjustment. Early and option ROM register writes can use other bits in the same byte. Remove conflicting writes before installing the hook, or remove the hook before importing those writes.
CMOS clashes with the BIOS's own items are listed first. `Library\Tweaks\nForce2 memory tweaks.nf2tweaks` holds
the 5 X1 settings (tRC, tRFC, tREF, drive strength, slew rate, as in option ROM v1.1) and the other DRAM settings of
Nforce2TWKR, with the same register fields: tRCD read/write, tRP, tRAS (D0F1 90h), tDOE, tRRD, tWTP, tWTR, tRTP, tRTW,
tREXT (94h), Auto Precharge (84h bit 17), Super Bypass (FCh bit 0) and Data Scavenged Rate (F8h bit 2). It also has DFI's
Sync Mode Memory Bypass (F8h bit 0). Burst Mode and DRAM Drive Mode are not included: their registers (A0h-B4h) only reach
the memory modules when the BIOS sends them during memory init, so writing them later changes nothing but the reading. The CMOS bits are
68h-6Eh, free on every NF7 v2.0, X1 and AN7 image checked. CAS and Command Rate stay out of the ROM (the tweaker treats both as
read-only after memory init; Command Rate has the boot hook). The ROM grows to 1 KB. The default set's combined DIMM Drive Strength / Slew Rate items and the Library
template ROM write D0F4 60h/64h/68h/7Ch (strength bytes 1+3, slew bytes 0+2), the registers DFI and stock NF7/AN7 memory
init program (earlier versions wrote 64h/70h/7Ch/80h from the tweaker's map; 70h/80h are not what BIOSes program as drive
strength).

`nForce2 memory tweaks + Command Rate + per-DIMM drive (experimental).nf2tweaks` is the same set plus:
- **Command Rate** (CMOS 75h bit 5, Auto keeps the BIOS's 1T, 2T). No option ROM writes: 2T is applied early by the
  Command Rate boot hook below.
- **Drive strength and slew rate per DIMM**, mapped as DFI LanParty N24LDC31 does it: DIMM1 = D0F4 7Ch (strength bytes
  1+3, slew bytes 0+2), DIMM2 = 60h/64h/68h byte 3 / byte 2, DIMM3 = 60h/64h/68h byte 1 / byte 0; CMOS 71h-73h (strength
  high nibble, slew low). The two halves may be pad groups rather than DIMMs (stock tables give them different values at
  200 MHz). DFI's extra writes to 46Ch/470h/480h are not reproduced.
- **DIMMn Drive Strength B** (optional, Auto by default): Nforce2TWKR's "B" values, D0F4 80h byte 1 (DIMM1) and 70h
  byte 3 / byte 1 (DIMM2 / DIMM3), CMOS 6Fh and 74h. Stock memory init uses 70h/80h as a second pad group (likely
  address/command), so these are kept separate from the data drive strength.
It is not tested on a board and is never picked by default.


`Library\Tweaks\nForce2 S2K bus (experimental).nf2tweaks` holds Nforce2TWKR's 8 S2K fields of D0F0 E4h, all editable:
XCAARB WR/RD/PR counts (bits 22-24, 19-21, 16-18) and the WRDATA (12-14), WRTORD (10, value + 1), RDTOWR (7-8, value
+ 1), SYSDCOUT (4-5) and SYSDCIN (0-3) delays, on CMOS 4Dh/07, 4Fh, 5Bh, 5Ch/FE and 61h/1C (free on NF7 v2.0, X1 and
AN7, and clear of the memory sets, so it merges with them). Only memory init writes E4h (NF7 v27 and AN7 19, file
0x722E2): it clears the three counts and sets bit 28; the delays are never written by BIOS code, so they come from reset
(the tweaker shows them read-only). The three counts are *early* settings that the boot hook writes right after memory
init. The five delays are read-only in NVIDIA's register spec and loaded from the ROMSIP table at reset, so they are
**ROMSIP table settings** (next section). Checked by simulation only.

#### Settings that change the ROMSIP table

A setting can target the ROMSIP table instead of a PCI register: in its register writes, set **Target** to *ROMSIP* or
*ROMSIP, all FIDs*. Reg is then the table offset (dword aligned, 04-FC). *All FIDs* repeats the write in every 8-byte
multiplier row from there to the end of the table. In a set file this is `<Write romsip="84" rows="all" mask=... multiplier=... />`.

A number typed in Setup saves 0 for Auto, so it cannot reach 0 by itself. The targets ending in *(1 = 0)* write 0 for a typed 1
(`oneIsZero="1"` in a set file); 01 itself is then not available. They are for typed numbers only, not for option lists.

The hook has 1.3 KB or less for its code and all settings. A typed byte takes 6 bytes, a list 7 plus its values, and a setting
with a parent, a scattered mask or an unusual multiplier more. Images saved by earlier versions (block version 4) are read as
before and only rewritten in the smaller form (version 5) when the settings change. Earlier versions of the app cannot read a
version 5 or 6 block, so edit such an image with this version or later.

When every table setting has the same parent, the block stores that condition once (version 6), so one parent such as *Advanced*
can switch them all: on Auto the selected table is written unchanged, and Save & Exit requests the update when the parent
changes. One table setting without that parent brings the condition back into every entry, about 14 bytes each.

A value whose bits run from one table dword into the next takes two writes, such as SIP Even Clock Delay (byte 3 bit 7 and byte 4
bits 1:0). Its current value can be shown too.

- On Award they need the ROMSIP profile selector (on AMI see [ROMSIP settings on AMI](#romsip-settings-on-ami)) (*ROMSIP tables* page, *Profiles* > *Setup profiles...*). With a profile selected its table is
  patched; with the profile on Auto, the BIOS's own table is. Without the selector they do nothing, and the save log says so.
- Save & Exit compares the flash slot with the selected table plus the settings. On a difference the next boot writes the
  slot and resets, as a profile change does. Auto in a setting keeps the table's own value.
- The dwords a board keeps from the slot (08-0F and 50-57, more on MSI) cannot be targets.
- **Recovery:** the board keeps separate fail-safe tables (74E00 and 74F00 in the image), which these settings never write.
  After a CMOS clear it starts on the fail-safe table. Setup can still show the saved values, so change the bad one (or set it
  to Auto), then Save & Exit: the next boot rewrites the flash slot. Confirmed on an AN7, not on other boards.
- The S2K set uses table offset 84h, all FIDs. SYSDCIN is byte 6 bits 3:0 of a row, SYSDCOUT byte 6 bits 5:4, RDTOWR
  byte 7 bits 1:0, WRTORD byte 7 bit 2 and WRDATA byte 7 bits 5:3. The current values on the page are read from D0F0 E4h.
- `nForce2 ROMSIP rows (experimental).nf2tweaks` covers bytes 0, 1 and 5 of the rows. Bytes 0-4 are the serial init packet
  the CPU gets at reset (layout from AMD's 24081 guide, Dev0:F0:64h):

  | Setting | Bits | Values in the Library sets and stock tables |
  |---|---|---|
  | SIP Addr Mux Preload | byte 0 bits 5:3 | 3, 4, 5 (row byte 0 = D9, 21, 69) |
  | SIP Data Mux Preload | byte 0 bits 7:6 + byte 1 bit 0 | the same value as Addr in every row |
  | SIP Addr Clock Delay | byte 1 bits 5:3 | 0, 1, 4, 5 |
  | Row Byte 5 High / Low | byte 5 bits 5:3 / 2:0 | DB = 3/3, E4 = 4/4, ED = 5/5, EB = 5/3, DD = 3/5 |

  Bytes 0-1 in those tables, as Addr / Data / Clock Delay: D9 40 = 3/3/0, D9 48 = 3/3/1, D9 68 = 3/3/5, 21 41 = 4/4/0,
  21 49 = 4/4/1, 21 61 = 4/4/4, 21 69 = 4/4/5, 69 41 = 5/5/0, 69 61 = 5/5/4.

  Byte 5 is not documented. Its top two bits are always 1 and the rest reads as two 3-bit fields that mostly equal the CPU's
  preloads, so they are probably the chipset's own preloads (inferred). Some stock tables use different values per multiplier;
  a setting gives every row the same one.
- **Current values:** no documented register reports these bits. On a Setup extension page (not on a native page) the value in
  parentheses is read from the ROMSIP table in flash instead: the slot and multiplier row that D0F0 F0h says the chipset loaded
  at reset, fail-safe slots included. It is the value in the table, not a register reading. The page calls the BIOS's own flash
  read routine for it (`Core/FlashReader.cs`). EPoX passes it other arguments than the other boards: a count in dwords, and on
  256 KB images no bank number. When no known routine is found, the build names all affected settings in one message.
- The hook code (364 bytes with two profiles, 1238 with everything in `EXT_Chipset_Settings`) goes into the FFh padding at the end of the E000 half. When it doesn't fit there, as on
  the newer DFI LANParty BIOSes, it goes into the zeros below E000:8000. The BIOS clears them for option ROMs at POST step 8Bh, after both places that use the code: the update
  early in startup, and Save & Exit. Checked in the emulator on DFI, ABIT and ASUS images, not on a board.
- **EPoX 8RDA+ and 8RDA3+:** the selector and the table settings work too, with code of their own (`Core/RomsipEpox.cs`). These
  BIOSes keep the request for the update in CMOS C8h and have no free room in E000, so about 1 KB of code goes to the end of
  `awardext.rom` when the image is saved. The *Modules* page shows the module without it. Supported are 8RDA+ BIOS 3609, 3827 and
  4729 and the 8RDA3+ BIOSes with the same code. Older ones are refused with a message, and *Validate and apply* then asks once
  whether to leave these settings out of the page or keep them to show values. Differences to other boards:
  - The profiles always need a Setup item.
  - On 256 KB images the tables lie in the free end of the BPL area, at most 13. Replacing the BPL keeps them. A BPL that needs that
    room is refused until the profiles are removed.
  - 256 KB images have little module space left (about 900 bytes on 4729 with the ROMSIP rows set). The whole
    `EXT_Chipset_Settings` set does not fit there because of its early register writes.
  - Checked in the emulator only, not on a board. The BIOS rewrites its flash after each such change, so keep a programmer or a spare chip.
    *Run real setup* shows the request, but its flash chip is read-only.

The code is `Core/RomsipOverrides.cs` and `Tests/RomsipOverride.asm` (assembled by `Tests/GenerateRomsipOverride.py`),
for EPoX `Tests/RomsipEpox.asm` (`Tests/GenerateRomsipEpox.py`). Each save
that changes it runs Award's own check and update code in the emulator with random settings. WRDATA and the ROMSIP row
settings work on an AN7; other boards are not tested.

The `nForce2 ROMSIP bytes (experimental).nf2tweaks` set covers all 15 D0F3 bytes shown in Nforce2TWKR
(48h, 4Ch, 4Dh, 50h, 65h–6Dh, 6Fh and 74h). The early hook applies overrides after memory initialization.
Enter 01–FF in hex. 00 means Auto and leaves the byte unchanged, so you cannot force a zero.
Enable upper CMOS for the new assignments (A4h–ADh). Check for conflicts before combining sets, especially
with per-DIMM drive settings. An unstable override can prevent POST.

For other key-in settings, select **Hex input** to use hexadecimal on native and extension
pages. A current value is then shown in hex too. Enter the maximum in decimal (255 for FF). Existing decimal settings keep their input format.

`nForce2 chipset tweaks (experimental).nf2tweaks`: chipset items the stock setup lacks, set late in
POST: CPU Disconnect (D0F0 6Ch bit 28, the switch for HALT and STPGNT disconnect; Enabled also sets bit 31 and the 80 ns
timeout in bits 16-19 that C1 chipsets need; not needed on boards with a stock CPU Disconnect Function), HALT Disconnect (6Ch bits 14-15), AGP Side Band Addressing (48h bit 9; the AGP
driver may set it again), AGP Controller Latency (bus 0 device 1Eh, 0Ch bits 8-15), AGP Bus Latency (device 1Eh, 18h
bits 24-31) and PCI Bridge Latency (device 08h, 18h bits 24-31), latencies as lists (0, 32 ... 248 clocks). CMOS 4Dh/18,
4Eh/C0, 44h/C0, 50h/1C, 60h/1C, 76h/E0, clear of every other Library set. AGP Fast Write, PCI Latency
Timer and thermal throttling are left out: stock setup already has them.

### Adding pages and sets

*Add page here ([Press Enter] entry on this page)...* in the Setup editor adds a custom page with its own '[Press Enter]' entry on
the selected page. The first one asks only for its *Label*. For the next ones the dialog also has *Entry on* (any menu, the main
menu or another custom page) and *Settings*, to put a set on the page at once (clashing CMOS bits are offered a move to free
bits). To add a set to the first page, use *Add set to page...* afterwards. To rename an entry later edit its label (F2), to put it
on another menu move it (F3). On tabbed setups (ASUS) *Add setup tab...* adds a tab instead (experimental), and
*Remove setup tab...* on that tab takes it out again. The BIOS's own tabs can't be removed.

*Rename tab...* (*Page* menu, or right-click the tab in the page list) gives any tab another name, also the BIOS's own ones, and doesn't need
*Make room*. All tabs share one row of the screen, so the dialog says how many characters are left for this one. The name is a new
text in `_EN_CODE.BIN`; the page, its settings and the other tabs stay as they are. Checked in an emulator with the setup code of two
A7N8X images, not on a board.

*Move tab left* and *Move tab right* (same menus) change the order of the tabs. Setup starts on the first one. Only the tab table in the system BIOS
changes. A tab whose page has no lines isn't shown and keeps its place. Checked the same way as the names.

Each page has its own settings, and one table programs the registers for all pages (entries are dropped only when no page uses
them). *Remove page...* deletes the page's settings, their register writes, its label lines and its entry; stock items moved onto
it must be moved off first.
Setup pages scroll when they have more lines than fit (the arrows at the list edge). The main menu is drawn in two
fixed columns: an entry past its last slot may not show, so check it in the setup screen and on the board. A custom
page is an entry in the relocated range that the original range does not have, opening a page no other entry opens.
Checked by simulation on NF7 v27 and v20, X1 and AN7 19: a second page on the main menu with a 3-setting set (moved
to free bits), a stock item moved onto a custom page and back, settings moved between pages, label lines, status and
type changes, then the second page removed; the first page's 29 settings and option ROM read back unchanged and the
rebuilt images verify. Not tested on a board.

A custom page with no visible rows gets a `DUMMY` label line. This includes pages created without settings,
imports with all settings hidden, and pages whose last visible item was hidden, removed or moved away.
Importing a visible setting removes the placeholder or hides it when a later record cannot move.
Pages can be nested, even on a custom page that only holds its `DUMMY` line.

*Add set to page...* puts a saved set, or only some of its settings, on the selected BIOS or extension page. Pick one of the sets
in `Library\Tweaks` or *Browse for another file...*. A preview (`AddSetDialog.cs`) lists its settings with a tick box, the shared table columns and what each
one will do on the page (*added*, *updates 'tRC'*, *skipped, already there*...). Nothing changes until you confirm. Space
ticks or unticks the selected rows; the box below the table shows the selected setting's options and help. Ticking a
sub-item also ticks the parent it depends on, unless the page already has that parent: then it depends on the page's own.
A sub-item added without its parent (the parent unticked again) loses the *depends on* rule, and the preview says so. The
list above the table chooses how the settings are added:
- **Add to the page** (default): every setting is added below the page's own; CMOS bits that clash with the page's
  settings or the BIOS are moved to free bits first (all or nothing: if one setting finds no room, nothing changes).
- **Add new only**: labels already on the page and repeated labels in the set are skipped. The preview starts with this
  on an extension page that already has some of the labels, since an extension page takes each label once.
- **Update matching**: a setting with the same label or CMOS bits is updated, the others are added.
- **Replace the page**: the page's settings are deleted first.

### Voltage extensions

These are cards under *Board-specific patches* on the *BIOS patches* page.

*Extend chipset voltage...* (card *Chipset voltage*) gives the chipset voltage item (CMOS 55h bits 5-3) 8 steps instead of 4; the labels can
be changed later with *Edit labels...* and *Restore stock* undoes it. It is applied only when the item and the awardext.rom routine match the stock
code, and module sums are kept.
- **Abit NF7-S v2.0** (NF7DVDD3 port): Chipset Voltage goes up to 2.15 V (1.4v 1.5v 1.6v 1.7v 1.84 1.90 2.00 2.15).
  Three places change: the item's max (3 to 7), its option labels (a new string entry, the item's entry repointed to
  it), and the 64-byte awardext.rom routine at 351Fh that turns the setting into SMBus device 4Eh register 0Ah bits 5-3
  (same entry points). On X1 the resulting awardext.rom is byte-identical to NF7DVDD3's; its own option ROM change is
  not needed.
- **AN7** (12, 16, 19, X1): NB Core Voltage is sent to the uGuru as a step number (command 2Ch on ports E0h/E4h) through
  a 4-entry identity table; the lookup becomes `mov dl, al` (5 bytes), so steps 4-7 reach the uGuru too. The uGuru
  firmware sets the voltage for each step; the default labels continue the 50 mV steps (1.80v-1.95v).

*Extend DDR voltage...* (card *DDR voltage*, Abit NF7 v1.x/v2.0 d17 and later, X1 and the other d27 mods) gives DDR SDRAM Voltage
(CMOS 55h bits 2-0) 7 steps instead of 4. awardext.rom turns the step into bits 2-0 of the voltage register byte
(sent to register 8Dh) through the table 03 01 07 02 (2.4v-2.7v), so the codes 0, 4, 5 and 6 are never used. Read as a
3-bit weighted divider (-0.3, -0.1, +0.2 V per bit) the known points put code 0 at 2.8v, 6 at 2.9v, 4 at 3.0v and 5 at
2.7v again, so the extension adds 0, 6 and 4. **These three are predicted, not known: measure VDIMM before running memory
on them.** The 32-byte routine is rewritten in place with its own 8-entry table (entry point kept, the old table stays,
so *Restore stock* rebuilds the original bytes exactly); the item's max goes 3 to 6 with 7 labels. AN7 already has
2.50v-3.20v. Tested by simulation on NF7 d17-d27, X1, the I.nfraR.ed/trats mods and NF7 v1.x 23 (d10-d16 store their
option labels differently and are refused).

*Unlock CPU Vcore range* (card *CPU Vcore range*, ASUS A7N8X series): CPU Vcore (CMOS 59h bits 5-1) is a 5-bit index into the
AMD VID table, 1.850v down to 1.100v, sent to the voltage controller (SMBus 5Ah register 89h). On setup entry awardext
reads the CPU's own VID (register 88h) and hides the steps below it and those more than 10 steps (250 mV) above it, so
the list changes with the CPU. The patch jumps over that (2 bytes; a byte of the skipped code keeps the module sum), so
all 31 steps show for any CPU; *Restore stock* puts the bytes back. Auto still uses the CPU's VID. 1.850v is the top of
the VID table the regulator takes, so the BIOS can't go higher (that needs a hardware Vcore mod).

### POST memory frequency

*Apply fix...* on the card *POST memory frequency* corrects the memory frequency that ASUS-style BIOSes show at POST from 256 MHz FSB
up, where the stock text wraps around. It assumes an FSB of 64-319 MHz and changes only the text, not the clocks. *Remove fix...*
undoes it.

### Current values (experimental)
*Current values...* in the *Page* menu of the Setup editor lists the settings of the page. For the ticked ones it shows the live value
either *Inline, next to the option* or on *Separate lines*, a read-only line below the setting, e.g. `Current tRC : 12`, showing what the chipset register holds while setup is open (the first register field the setting
writes; byte-wide fields in hex). It is built like the PC Health lines:
- a display-only record per line (flags 0004h, CMOS FDh), its label in `_EN_CODE.BIN`;
- a new `$ml$` block in free F000 space holding the main range's handler lists (the setup engine collects the second
  list of every item range, pointer table F000:2241 on NF7 v27, and calls an item's handler while drawing it, with the
  cursor after the label); the range's two list pointers are repointed to it and restored when the lines are removed;
- per line a 4-byte F000 entry (call to one shared dispatcher, which does the BIOS guard's CS check and far-calls an
  E000 dispatcher that finds the line's 16-byte record from the entry's address: body, next handler, flags), and a
  handler in the free E000 area (stock setup handlers far-call E000 the same way) that reads the register through
  CF8h/CFCh, shifts, masks and prints with the BIOS's number routines (F000:28ACh.., 2-5 digits) or as hex through its
  string routine. Older images with 13/16-byte stubs per line are still read and get the compact form on the next change.
*Map stock item...* in the same dialog adds a reading to a stock item: pick the record, then a preset (*tRAS*, *tRCD Read*, *tRP*, *CAS
Latency*) or enter a PCI device, function, register and mask by hand.

Each page that holds settings (custom or stock) has its own current values: *Current values...* on a page changes only
that page's lines, the lines of other pages stay where they are (all pages share one block, rebuilt together). Limits: the
setup engine's handler table (127 entries for all items, about 59 used by stock items on NF7) and the free F000 space
the relocated records also use (a separate line costs a 25-byte record, an inline value none). Removing a setting or line keeps the handler list right. Ticking none removes that page's lines. Before flashing, check in DOS
that all areas the log names (`d f000:...` and `d e000:...`) are zero on the current BIOS. Checked by simulation on
NF7 v27/v20, X1 and AN7 19 (AN7 has fewer free records: about 10 lines with the full set): 50 random register values
per line through the emulator with the BIOS print routines stubbed, every printed value right, images rebuilt and
verified. On Gigabyte boards checked in their own setup, run by the emulator. Not tested on a board; a wrong line could show garbage or hang setup (power off, nothing is saved).

On a Setup extension page the value always stands beside the setting. Switch it per setting with **Show the current value** in the
setting's own window, or for the whole page with *Current values...*.

**When a native page runs out of records.** Studio can move the shared Current Values dispatcher
and its four-byte entries to zero padding after a recognized PCI routing table and length word.
It leaves the table, item offsets and dependency lists in place. The gap must pass size, boundary
and reference checks. Static checks cannot guarantee the padding stays unused on a running board.
Check the additional F000 range in the log before flashing.

For a page already containing part of a set, choose **Add set to page → Update matching**.
Existing readouts have priority when the 127-pair table fills. Studio reports any new readouts
it omitted. Those settings remain editable and their register writes still apply. The AN7 X1
test imports all 54 settings with 45 readouts and two native records left.

**Inline, next to the option**: no line of its own; the value is shown in the setting's own line, right-aligned
just left of its option, e.g. `tRFC                   (14) [Auto]`. The setup engine draws an item as label, then
value column = label column + 29 (awardext 63BEh), then calls the item's handler with AL = AAh, draws the option, and
calls it again with AL = 55h (awardext 62A4h; the same routine redraws the item after +/-). The inline handler prints
"(value)" on the AAh call at value column - width - 2 (a blank before the `[`), restores the cursor and returns with
carry clear (carry set would hide the option). It can't go after the option: the bracket routine puts `]` after the
last non-blank in the value field, which would enclose it. The label must leave room: 26 - width characters (22 for a
2-digit value); longer labels get a separate line. An item that already has a handler in the main range is chained
(ours first, then a jump to it); one with a handler in another range is refused. The Setup screen window shows
inline values as `(??)`. Command Rate: when the boot hook is applied, its item is offered too (it has no option ROM
writes); the value is D0F1 84h bit 29 + 1, shown inline as `(1T)`/`(2T)` (as a separate line just the number). Emulated on NF7 v27/v20, X1 and AN7 19 (column, cursor restore, carry, text, mixed with
separate lines, re-apply after deleting a setting); not on a board.

### Command Rate boot hook (experimental)

Card *Command Rate hook* on the *BIOS patches* page. It makes Command Rate selectable in setup. Memory is initialized at 2T, then
the hook switches to 1T unless the setting asks for 2T.

1. On the *BPL memory init* page choose a CPC-off BPL, or use *Convert current BPL to CPC off...*. *Apply hook...* stays greyed until
   the image starts at 2T.
2. In the Setup editor add a setting with a one-bit CMOS slot and the options Auto and 2T, without register writes. The
   Command Rate item of the per-DIMM drive set in `Library\Tweaks` fits.
3. On the card pick the setting in the *2T when set* box and press *Apply hook...*. *Re-apply hook...* moves the hook to another
   setting, *Remove hook* puts the original code back.

Without the hook the BPL decides: CPC on is 1T, CPC off is 2T.

The hook patches both post-memory-init boot paths of the image (512 KB, NF7 v2.0: file 6D6CDh in the E000 block, 75A47h in the F000
block, found by pattern; DFI LanParty N24LDC31 does its 1T step at the same spots). Each `mov si,ret / jmp next` becomes `jmp stub`.
The stub (6FE00h in FFh padding, 7DE00h in the zero padding below the boot block) reads the setting's CMOS bit through ports
72h/73h. When it is clear, it clears D0F1 84h bit 29 and lowers five timing fields in 98h and tDOE in 94h by one, each only when it is
above 0. When it is set, nothing changes. Then it continues as before. A wrong CMOS checksum counts as Auto (1T), and so does a setting greyed out by
its parent. The boot block itself is not touched.
- Before the patch is kept, the tool's emulator runs each spot to its original jump target 1000 times with random CMOS and
  PCI values and checks SI, the registers written and their values; any failure leaves the image unchanged.
- The E000 spot and stub lie inside the Award modules checksum, so Save As recomputes it (the earlier standalone
  `make_cr_hook_patch.py` left it stale; otherwise the tool's patch is byte-identical to it).
- The D0F1 84h base constant in memory init's tables tells 1T from 2T (030F13F2h = 1T, 230F13F2h = 2T). Stock NF7 v2.0, AN7,
  NF7-S2G and X1 all have the 1T constant, so they need the CPC-off BPL first.
- Hooks made by earlier versions work the other way round (memory starts at 1T, the hook adds the 2T values). They are still
  recognized; remove them before changing the BPL.
- Refused when the spots or stub areas look different, e.g. DFI BIOSes that already have their own code there. Applies to
  NF7 v2.0 d14-d27 and mods, AN7 and NF7-S2G.
- **BIOSes with code of their own at 6FE00h** (MSI K7N2 Delta-L and Delta-ILSR, Chaintech 7NJS, EPoX 8RGA, Gigabyte 7N400 Pro F12 and 7NNXP F15):
  both spots use one stub at 7DE00h, the E000 one through a far jump. It fits up to six parents, or five when one of them is in upper CMOS.
  Versions before January 2 2027 refused these images and can't read or remove this form.
- **256 KB images:** both copies of memory init run in the F000 block. The two stubs go into unused space behind the first copy (38000h-393FFh) or
  in the boot block (3C000h-3DFFFh), not at fixed addresses. The first copy is inside the modules checksum, so Save As recomputes that too.
  Checked in the emulator on 256 KB EPoX, ASUS, ECS, MSI and Gigabyte images. Not available on Gigabyte 7N400-L1 (no space) and Jetway N2PAP (other code).
- Not tested on a board.

### CPU clock control (CLK_CTL)

*BIOS patches* page, card *CPU clock control*. At POST every Award nForce2 BIOS writes MSR C001001Bh (CLK_CTL) from a
per-CPU table in E000 of the system BIOS (NF7 v27 at E000:3AABh). Each 14-byte entry is the CPUID (family/model; stepping
681h has its own entry) and three values:

| Column | Used when |
|---|---|
| PowerNow, boot FID 5x/6x | CPUID 8000_0007h reports FID/VID control and the start FID (C0010042h bits 12-8) is 4 or 6 |
| No PowerNow | desktop CPUs |
| PowerNow, other boot FID | FID/VID control, any other start FID |

The table is the same in all 38 Award nForce2 images checked (Abit NF7/NF7-S2G/AN7, ASUS A7N8X-E, DFI LanParty, MSI K7N2
Delta2). AMD's mobile documents ask for 6007_9263h before a multiplier (FID) change; the stock PowerNow values have bit 15
clear (Barton: 2007_1263h). *Edit CLK_CTL table...* shows the table with hex fields (amber = changed from stock) and the presets
*Set bit 15 (PowerNow columns)* (Barton 2007_9263h, the first test value) and *AMD 6007_9263h (PowerNow, 660h+)*. *Restore stock* writes the
known stock table back. Values are changed in place (12 bytes for the bit 15 preset). Experimental and untested on hardware:
whether this lets nForce2 change the multiplier on the fly is what the test is for.

**AMI** (ASRock K7NF2-RAID) has the same patch. Its table is in `RUN_CSEG` of the SLAB part (3279h, the code at 2B58h) and has one
value for each group of CPUs:

| CPUID | CPUs | Stock |
|---|---|---|
| below 660h | Thunderbird, Spitfire | FFF0_D22Fh |
| 660h to 680h | Palomino, Thoroughbred A, Morgan | 6003_1223h |
| 681h and up | Thoroughbred B, Barton (also mobile), Sempron, Applebred | 2003_1223h |
| below 681h, MP | CPUs that report multiprocessor support | 6003_D22Fh |
| 681h and up, MP | the same | 2003_D22Fh |

The BIOS also has values for CPUs with power management (Barton 2007_1263h, as in the Award table), but a byte at 733Eh switches
them off and nothing sets it, so mobile CPUs get the values above. The table and code are the same in all 14 images checked (1.20,
1.30 and digitalbath's mods). The presets set bit 15 (Barton 2003_9223h) or AMD's 6007_9263h for 660h and up without the MP rows.

### CPU multiplier change from Windows

*BIOS patches* page, card *CPU multiplier change*. *Add multiplier patch* appends a handler to the BIOS's SMM
module (awardeyt.rom) that changes the CPU multiplier (FID) when a program writes to the SMI command port, so no Windows
driver of its own is needed for the switch. The sequence follows [nf2-fidchg](https://github.com/StaAVK/nf2-fidchg). *Remove patch* puts
the original module contents back.

| Ports | Effect |
|---|---|
| `out P+1, FID` then `out P, B0h` | Switch (FID bit 7 set = also when already there). P+1 then holds the new FID, FEh = I/O lag after the switch, FDh = no usable special cycle address, FFh = bad FID, FCh = CPU without multiplier control |
| `out P+1, 40h / 41h / 42h` then `out P, B0h` | P+1 returns the current / maximum / startup FID, nothing is switched. The tweaker detects the BIOS with 41h |
| `out P, 60h + FID` | Switch with one byte |
| `out P+1, 20h + FID` then `out P, B0h` | Try the switch even if the CPU reports no multiplier control (bit 7 as above). FBh = the CPU refused, nothing was switched |
| `out P+1, 43h` then `out P, B0h` | Read bits 1-4 of the MobilDebug register. P+1 returns 60h + the bits (60h-7Eh), FBh = the CPU has no such register, FFh or FCh = older handler |
| `out P+1, C0h + bits` then `out P, B0h` | Set these bits (02h, 04h, 08h, 10h), same answer |

P is the board's own SMI command port, the power management base + 42Eh: 442Eh (data 442Fh) on Abit, ASUS, DFI, ECS, EPoX and
MSI, 142Eh (data 142Fh) on Gigabyte, 412Eh (data 412Fh) on the ASRock K7NF2-RAID (AMI). The tool reads it from the BIOS and shows it. Programs should take the base from the chipset
instead of assuming 442Eh.

- Fits Award nForce2 BIOSes: they share the same SMI command dispatcher, and the tool places the handler and the copied command
  table for each one. The entry code, dispatcher, command table, free commands and room for the SMM stack are checked first; anything
  else (Award images without ROMSIP tables, unknown layouts) is refused with the reason. For AMI see below.
- Run on real hardware only on the AN7 (BIOS 17-19 module, Windows XP and the tweaker, in the test image with ACPI switching, before
  the check for locked CPUs was added). On other boards it only passed an emulator, so keep a way to reflash the chip at hand.
- ASUS A7N8X, A7N8X-X and A7N8X-E: the module leaves too little room below the SMM stack, so the patch also moves the stack top from 6FF0h to 7DF0h, where
  MSI and the NF7-S2G have it. These are the least certain cases. *Remove patch* restores it.
- EPoX 8RPP5215 (8RDA6+ Pro): this BIOS runs its SMI code in 16-bit protected mode at the top of the RAM, where the usual handler can't run. The tool sees that by
  itself and adds a version that stays in protected mode, with the same commands and answers, for both variants. It goes into the empty end of the module, so the module keeps
  its length. Checked in an emulator with the BIOS's own SMI code, not flashed yet. The code is in `Core/MultiplierProtected.cs`.
- The patch takes about 1.1 KB compressed (1,500 unpacked). If the image is too full, the tool says how much is missing and asks before it changes anything:
  pack only the modules needed to make it fit (awardeyt.rom first, then the others from large to small, the system BIOS last), pack
  all modules tighter for more free space, or cancel. It shows how much each choice leaves free. Only the compression changes, the unpacked contents stay the same.
- A CPU without multiplier control (locked desktop parts, CPUID 8000_0007h EDX bit 1 clear) gets FCh for queries and normal switches.
  The first version of the patch read the CPU's FID registers without this check and hung the system on such a CPU. Images with that
  version show the badge *Update* and *Update multiplier patch* replaces it. Programs should make the same CPUID check before
  they use the ports, for BIOSes that still have the old version. A safe way to detect any version on such a CPU is 50h: FFh = old, FCh = new.
- The forced attempt catches the fault from the CPU's FID registers. If the CPU has the registers but ignores the change, the chipset
  has already been told to expect it, so the system can still hang. The catch was only tested in an emulator.
- MobilDebug is the undocumented MSR C0011014h (password 9C5A203Ah in EDI). AMD's HDT describes it as "debug support for override
  of mobile features". Only bits 1-4 can be written on a Barton, and a reset clears them. Bit 3 removes the CPU's maximum multiplier,
  confirmed on an AN7 with a mobile CPU that reports 14x. Bit 4 opens the FID registers on CPUs without multiplier control. On
  a locked Barton the startup and maximum multiplier can then be read. Changing it hung the system with the first versions, which
  wrote to the FID register before the chipset was ready. With that removed, a locked Sempron on an AN7 changes its multiplier from Windows.
  Bits 1 and 2 are unknown.
- Microcode update: a locked CPU answers CPUID 8000_0007h with EDX = 1, and programs like CPU-Z then show the startup multiplier. Right
  after bits 3 and 4 are set by the handler, it loads a microcode update from nf2-fidchg that makes the CPU answer 7, as a mobile CPU does.
  There is one for CPUID 0662, 0670, 0680, 0681 and 06A0. It is skipped on a CPU that already reports multiplier control, on other
  cores, if another update is active (MSR 8Bh is not 0) or if the FID registers don't open. It lasts until a reset. The 960-byte block is
  built below the SMM stack when it is needed. It works on an AN7; the other boards were only emulated. The queries and normal switches above
  then work on the locked CPU too, and 50h answers FFh. Keep bit 4 set, other programs now expect the registers to work.
- The handler sets bits 3 and 4 when the operating system turns ACPI on, and at the first command after a boot, for example when
  the tweaker starts. Windows XP installed as "Standard PC" never turns ACPI on, so there only the second one counts. After that they stay as a program sets them.
- The handler sets bit 3 by itself for a switch above the CPU's maximum, and bits 3 and 4 for a forced attempt. The CPU still reports
  its own maximum. Nothing stops a multiplier that is too high for the CPU at the current FSB.
- The ACPI tables are not changed, so Windows does not switch by itself. If the image's ACPI tables already call the handler
  (the automatic switching test image), the patch can't be removed there.

**AMI.** *Add multiplier patch* and *Remove patch* work on AMI BIOSes of nForce2 boards too, with the same commands and answers.

- The port, the command that turns ACPI on and all addresses are read from the image. If a piece is not recognized or a command is already in use, it is
  refused with the reason. The ASRock K7NF2-RAID is the only such board there were images of; the numbers below are its.
- The SMM code has no command table to extend. It calls a list of handlers until one takes the SMI. The patch puts itself in front of the first one
  (`$SMIED`, which POST always switches on), takes B0h and 60h-7Fh and passes everything else on. The ACPI on command is E1h here, not A1h.
- The handler goes into free SMM memory behind that list (ADB60h). The `SMI_STRUCSEG` section of the SLAB part gets 1,525 bytes longer, about 1.4 KB
  compressed, and one handler address changes. Nothing else does.
- Checked on 1.20, 1.30 and digitalbath's mods by running the BIOS's own SMM code in an emulator: switches, queries, locked and mobile CPUs, a CPU without the
  MobilDebug register, and the BIOS's own commands, which do the same as before. It never ran on the board.
- *Add and set from Setup* works too. The K7NF2-RAID has no multiplier setting of its own, so it adds "CPU Multiplier" (Auto, 5x to 24x) to the page with
  the BIOS's CPU settings: *CPU Configuration*, or *System Performance* in digitalbath's mods. If setup is full it offers to make room first. The item can be
  moved, renamed and changed, the patch follows it. If it is deleted, the plain patch stays.
  - POST sends command B1h twice, from two entries of its step list that only point at a return: checkpoint 2Eh, behind the SMM setup at 20h and in front of the
    startup screen, and 84h, behind the memory test and in front of setup. The 11 bytes for that go to the end of `POST_CSEG`.
  - The first command switches, the second one clears the mark, which is the top one of the item's six CMOS bits. If a start hangs in between, the next one keeps the
    startup multiplier, as in the second variant below. The CMOS checksum in 3Eh/3Fh is corrected along with the mark.
  - The CPU speed that POST measured is corrected for the startup screen. The model name was chosen before the switch and stays.
  - Checked on all 16 K7NF2 images in an emulator, with the BIOS's own SMM setup, SMI and checksum code: every option, locked and mobile CPUs, a hang after the
    switch, commands from Windows afterwards. It never ran on the board.

**Second variant: multiplier from Setup.** *Add and set from Setup* adds the same patch, and the BIOS then switches to the multiplier chosen in Setup during
startup, before Setup opens and before the OS loads, also on a locked CPU. On an image that already has the patch the button is *Set from Setup*, and
*Don't set from Setup* goes back to the plain patch.

- It uses the BIOS's own multiplier setting on Abit AN7 and NF7, ASUS A7N8X, DFI LANParty, EPoX 8RDA and MSI K7N2 Delta-L, Delta-ILSR and Delta2 boards. The BIOS normally sets the
  CPU's multiplier pins from it. A locked CPU ignores them, but an AN7 then stopped at POST code F1 (memory initialization), probably because the northbridge
  starts from the pins. The patch turns that part off: every CPU starts with its stock multiplier and is then switched. Each board family needs its
  own few bytes for that, listed in `Core/MultiplierPins.cs`.
- On "Default" or "Auto" the CPU keeps its own multiplier. ASUS boards have a separate item for it: "CPU Frequency Multiple Setting" must be on Menu.
- ASUS A7N8X boards use the same multiplier codes (FIDs) as Abit but keep only four of the five bits, because the board drives only four of the CPU's
  multiplier pins. So their list ends at 12.5x. The patch switches the CPU itself and doesn't need the pins, so the tool also makes that list longer: 30 multipliers from 5x
  to 24x. "CPU Frequency Multiple" gets the fifth bit (CMOS 55h, 1Fh), "CPU Frequency Multiple Setting" moves to the next free one (20h), and on Auto the
  item shows the CPU's startup multiplier correctly above 12.5x too. After flashing, choose the multiplier again: a setting saved by the old BIOS is read as Auto.
  If an image already has the patch with the short list, the card shows *Update available*. *Don't set from Setup* and *Remove patch* bring the short list back;
  load the Setup defaults after flashing that, because the same CMOS bits then mean something else. If the list can't be made longer, for example because no CMOS bits are free,
  it stays at 12.5x and everything else works as before. The code is in `Core/MultiplierList.cs`. Simulated on 31 A7N8X, A7N8X-X and A7N8X-E images.
  Images made with version 1.0.5 or older repeat 12.5x and then show texts such as *Disabled* when the CPU is an Athlon XP or Barton: at startup the BIOS gives the
  item its own list of 16 texts for these CPUs. The choices behind the texts are right. The card shows *Update needed*; *Update multiplier patch* corrects it,
  and the chosen multiplier stays.
- On MSI K7N2 boards "CPU Ratio" ("Adjust CPU Ratio") has four CMOS bits (55h, 0Fh): "CPU Default" or "By H/W", then 7x to 13x. The tool makes that list longer too: the same first option, then
  30 multipliers from 5x to 24x. The Delta2 uses the next bits of 55h for "Shutdown Temperature", so the item moves to five free bits in another byte. The old four bits stay reserved for going back.
  Only the boot block read them, and with the patch it no longer does. Otherwise it works as on ASUS, also for images that have the patch with the short list: choose the multiplier again after flashing,
  *Don't set from Setup* and *Remove patch* bring the short list back. The code is in `Core/MultiplierListMsi.cs`. Simulated on 22 images, on the older ones without the saving in Setup. Not flashed yet.
- Abit boards have no option that leaves the multiplier alone, so the CPU follows the setting from the first start on, x7.5 on the AN7 after loading the defaults.
- On these Abit boards the check that compares the "CPU Operating Speed" with the measured one is off, because the measured one is the startup speed.
- Other BIOSes, such as the NF7-S2G's, get an item "CPU Multiplier" (Auto, 5x to 24x) on the first Setup page with room. It can be moved or renamed. If it is
  deleted, the plain patch stays. If such a BIOS has a multiplier setting of its own, leave it at the CPU's stock multiplier or "Default".
- *Add new Setup item* adds "CPU Multiplier" to a BIOS with a known multiplier setting as well. It takes the place of the BIOS's own one, which is hidden and has no effect as long as the new item is there
  (on ASUS both items are). It has "Auto" on every board, also on Abit. If other lines would come in between (AN7), it goes to the end of the page. It also works on an image that already takes the multiplier
  from the BIOS's own setting. *Don't set from Setup* takes it out and shows the BIOS's own setting again. It needs room for one more Setup item. Where a Setup extension already fills that room, it is refused and nothing changes.
- If the CPU already started with the chosen multiplier (MSR C0010015h), or the option is Auto, it is not touched during startup.
- Two POST tasks that are empty in the stock BIOS send SMI command B1h through a 12-byte stub at E000:FFF0. The first one, 2Eh, comes after the BIOS measured the
  CPU clock and calculated the FSB from the startup multiplier. The second one is the last empty task before Setup can open: 6Ah on most boards, 74h on the AN7, EPoX 8RDA6+ and MSI Delta2. The first versions used 2Ah, but the AN7 can restart the board in task 2Dh.
  That start then counted as a hang, and the next one kept the startup multiplier.
- The handler sets a mark in one free CMOS bit before it switches, and the second command clears it. If a start hangs in between, the next one finds the mark,
  clears it and keeps the startup multiplier, so Setup can be opened. The start after that tries again. A multiplier that only fails later, in Setup or in the OS, is not caught.
  If you reset the board yourself while the startup screen is still up, the next start counts that as a hang too and keeps the startup multiplier once.
- Up to version 1.0.5 the mark was cleared right after the memory test (task 5Eh). A start that hung later, for example while the drives were detected, hung again after every reset until the CMOS
  was cleared. The card shows *Update available* for such images; *Update multiplier patch* changes it. Don't edit the multiplier patch of an updated image with an older version of Studio. Only simulated so far.
- With a wrong CMOS checksum the CPU is not touched during startup.
- After the switch the CPU speed that the BIOS measured is corrected, for the system summary and Setup. On Abit
  and EPoX boards the multiplier next to it ("2000MHz (200x10.0)") is calculated from the MHz and the FSB instead of the startup multiplier. The first line of the startup screen is printed
  before the switch and still shows the startup speed. After standby (S3) the CPU runs at its startup multiplier. The Vcore must already suit the choice, the patch does not change it.
- Not available without the usual 150 POST tasks. The Gigabyte 7N400 Pro2 has them in two tables and the patch handles both. It has no multiplier
  setting of its own and gets "CPU Multiplier". The 7N400-L1, 7N400-VL, 7N400 Pro and 7NNXP get it the same way. Simulated on images of each, not flashed yet.
- Tested on an AN7 with a multiplier-locked Barton (11x to 9x and 10x), the corrected speed too. The corrected multiplier next to it and all other boards were only simulated so far.

- Source: `Tests/MultiplierSmi.asm`. `Tests/GenerateMultiplier.py` (needs nasm) turns it into `Core/MultiplierSmi.g.cs`.

### USB boot: Plop Boot Manager

*BIOS patches* page, card *Plop USB boot*. Plop Boot Manager (www.plop.at, Elmar Hanlhofer, free, not for
sale) boots USB sticks and disks with its own USB 1.1/2.0 drivers on boards whose BIOS can't: the NF7's boot order has
no USB devices. AN7, A7N8X-E and LanParty BIOSes list USB-FDD/ZIP/CDROM/HDD themselves (Award's USB 1.1 code), so
Plop is optional there.

- The tool builds the ROM itself, a port of plpbtrom 0.6 (ROM header, ids, flags, LZARI compression, size, checksum) and
  plpcfgbt 0.11 (settings). Output is byte-identical to Plop's own tools: the X1 bootmngr.rom is plpbtrom-0.6's
  plpbtrom.bin with `plpcfgbt vm=text dbt=usb cnt=on cntval=5 stf=off fnt=bios zan=off` and
  `plpbtrom -vendorid 0x10de -deviceid 0x0066 -compress`, and the tool rebuilds it exactly (*Settings like X1*).
- The release package includes the Plop files the tool reads. With another copy, unzip Plop's downloads into `Library\Plop`: plpbtrom-0.6.zip is needed
  (plpbtrom.bin, and plpbtrom.c for the ROM header and decoder); plpbt-5.0.15.zip adds newer boot manager builds
  (plpbtrom.bin, pcmcia, usb4ksector). An existing Plop ROM in the BIOS can be edited without them only if plpbtrom.c is
  there (its decoder marks where the packed boot manager starts).
- *Add Plop... / Edit Plop...*: boot manager file, device, start mode (BIOS boot device = the PnP way X1 uses; or hook
  INT 19h before all boot devices / INT 18h after they fail), video mode, default boot (USB/CD-ROM/...), countdown,
  hidden start, font, force USB 1.1, starfield/zoom/hotkey, POST message, *Allow 'press D to disable' at POST (3 s)*, compression, and the
  presets *Settings like X1* and *Plop defaults*.
  *Save ROM...* writes the ROM to a file, *Put in BIOS* replaces the chosen PCI ROM (the LAN PXE ROM is the tested way;
  the nForce2 USB/SMBus/IDE ids are experimental adds).
- The ROM's PnP header says it is a network boot device, so on the LAN chip the BIOS boots it as "LAN": enable Onboard LAN
  and its Boot ROM item, then pick LAN in First/Second/Third Boot Device. Plop then runs only when LAN comes up in the boot
  order (put it after the hard disk and the disk boots as before); LAN Boot ROM Disabled = Plop not loaded at all. With
  "press D to disable" on, every POST waits 3 s; leave it off in this mode.
- *Labels: LAN -> Plop* (and the dialog's two checkboxes) rename, in place and only where found, the boot device entry
  'LAN' to 'USB (Plop)' and the Abit setup item 'LAN Boot ROM' to 'PlopBoot ROM' (byte-identical to X1); and back.
  ASUS/DFI/MSI BIOSes have no 'LAN Boot ROM' item, so only the boot entry is renamed there.

### Splash screen (experimental)

*BIOS patches* page, card *Splash screen*. Puts a full-screen picture in the BIOS that POST shows instead of its text, on Award BIOSes.
TAB switches to the POST text and DEL opens Setup, as on boards that come with a logo. Only run in an emulator so far, with the BIOS's own code.

- *Add* uses the generic picture (DEMO / NF2, 5 KB packed, part of the program). *Choose picture...* takes a BMP, PNG, JPG or GIF
  instead. *Replace* and *Use generic* change the picture later, *Remove* takes out the picture and the tool's Setup item.
- 640 x 480 is best. An indexed 8-bit or 4-bit BMP of 640 x 480 or 800 x 600 goes in as it is. Other pictures are scaled down to fit
  640 x 480, centered on black and get a palette of up to 256 colors. If that doesn't fit into the image, the tool goes down to 128, 64,
  32 or 16 colors and says so. Drawings with few colors pack to 5-20 KB, a photo can need 100 KB or more.
- Setup: boards that shipped with a logo have *Full Screen LOGO Show* and keep it (Abit AN7 and NF7-S2G, ASUS A7N8X Deluxe and -E, MSI Delta2, DFI,
  EPoX, Gigabyte). Where it is missing (Abit NF7, ECS N2U400-A, MSI K7N2 Delta-L, ASUS A7N8X-X) the tool adds it, on the page of
  *Small Logo(EPA) Show*, with *Enabled* and *Disabled*. It uses one free CMOS bit; 0 is Enabled, so the picture is there on the first start after flashing.
  The item can be moved, renamed or given another CMOS bit in the Setup editor. If it is removed there, the picture is always shown.
- If there is no room for a Setup item, the picture can go in without one.
- 256 KB images are often full. If tighter packing isn't enough either, a module such as the LAN boot ROM has to go first (*Modules* page).

How it works: the boot block unpacks module 4000h (AWBM format, as CBROM /logo stores it) and POST draws it in VESA mode 101h or 103h. All
Award nForce2 BIOSes checked have this code (`mov di,4 / or di,8000h / mov si,F028h / call unpack / jc no logo`). Without a switch of its own the
BIOS shows the logo whenever the module is there. For the Setup item the first two instructions become a call to a 23-byte stub in
the FFh padding at the end of the E000 half. It reads the CMOS bit and goes to the "no logo" path if it is set. ASUS A7N8X-X asks a pin
of the board (port 44ECh bit 6) first; there the stub replaces that check. The stub moves
when the ROMSIP profiles need its place.

### Setup with tabs (experimental)

*BIOS patches* page, card *Setup with tabs*. Turns the classic blue main menu of an Award setup into tabs like those of the ASUS
A7N8X, and back. Only run in an emulator so far, with the BIOS's own setup code, not on a board.

- *Convert to tabs...* makes a tab of every page the main menu opens, in the same order, with short names (*SoftMenu*, *Standard*, *BIOS*...).
  The other lines of the menu (defaults, password, save, exit) move to a last tab, *Exit*. Setup starts on the first tab.
- To have other tabs, rearrange the main menu first and convert then. If you moved all of those lines to a page of your own, no *Exit* tab
  is added and your page is the tab.
- The tabs bring the [highlight bar](#highlight-bar-experimental) along. Clear its box to go without it. Without the bar nothing marks
  the lines of the *Exit* tab, because the BIOS only marks values.
- The frame, title, tab bar and key lines are drawn like those of the ASUS setups: single lines, and the same roles of the
  [Setup colors](#bios-info-award). With the stock classic colors most of that looks as before. Values keep the *Highlight* color of the classic setup.
  Tabs made by an earlier version have the old look; *Update the look* on the card changes them and keeps names, order and settings.
  If only their highlight bar is an older one, the button is *Fix the highlight bar*.
- Left and Right switch tabs. Esc on a tab asks to quit, on a page below it goes back. The other keys work as before.
- Settings, CMOS bits, values, defaults and the pages below stay as they are. A Setup extension opens from its tab as before.
- *Back to classic menu...* takes the patch out. Without edits in between, the image has the same modules as before. Edits made while the
  tabs were on stay. The main menu can't hold settings, so settings put on the *Exit* tab have to be moved first.
- *Rename tab...* in the Setup editor (*Page* menu, or right-click the tab in the page list) changes the short names. They are only in the
  added code: going back to the classic menu drops them, and converting again starts with the automatic names. If another patch put
  code behind the tabs in awardext.rom (ROMSIP profiles on EPoX), the names can't get longer in all than they are.
- *Move tab left* and *Move tab right* change their order; Setup starts on the first one. Going back to the classic menu brings the menu back as it
  was, and converting again starts with the order of the menu.
- The Setup editor and the Setup preview show the tabs. *Add setup tab...* and removing a page that is a tab don't work on converted
  setups: go back to the classic menu, add or remove the page there and convert again.
- It needs about 600 bytes of the image. Checked with Abit NF7 and AN7, DFI LANParty and EPoX 8RDA images. BIOSes whose
  setup code is different are refused, and so are those that have tabs already.

How it works: these BIOSes have the setup engine of the tabbed ASUS ones, but their tab table has one entry (the main menu) and the routine
that switches tabs is empty. The patch adds that routine, a tab bar and a tab table at the end of awardext.rom (`Tests/ClassicTabs.asm`)
and leads eight places of the engine to them. The main menu stays in the BIOS and is not shown. The lines on *Exit* only get
another page and row in their records. The added block also holds the replaced bytes and old rows for the way back.

### Highlight bar (experimental)

*BIOS patches* page, card *Highlight bar*. Marks the whole selected line in the BIOS setup. Only run in an emulator so far.

- The bar goes from the left border to the scroll bar in front of the Item Help, 51 columns, in the *Selection* color. The BIOS itself
  marks only the value; ASUS also changes the color of the text.
- For Award BIOSes with the classic main menu, for their tabs ([Setup with tabs](#setup-with-tabs-experimental)) and for the tabbed setup
  of ASUS. AMI BIOSes have another setup program and are not supported.
- Date and time rows have several fields, so only the field is marked there. On the classic main menu, which has two
  halves, the bar fills the half of the selected line. Images that got the bar before this was added: clear the box and tick it again.
- In images made with version 1.0.5 or older the first line of a page has no bar on the board, and some lines below lose it within two seconds. While it waits for a key
  the BIOS keeps drawing the date and time, and about every 1.8 seconds the sensors of the hardware monitor, whatever page is open, and that wiped the bar on the same rows. The card shows *Update needed*: clear the box and tick it again, or use
  *Fix the highlight bar* on the *Setup with tabs* card if the setup was converted.
- The pages of a Setup extension follow the box. An extension built before the bar existed needs *Manage set...*, *Validate and apply*
  once; the card says so.
- Clearing the box takes the code out again. Converting to tabs and back keeps a bar that was there before.

How it works: one call in the setup engine in awardext.rom, the one that draws the value of a line, leads to a routine of 180 bytes at the
end of the module (`Tests/SelectionBar.asm`). It draws the value and then colors the row. Converted setups have the same routine in the
code of the tabs, so there only the call changes.

### Early and Late register writes (experimental)
Every setting with register writes is either **Early** or **Late**; neither needs an ISA option ROM. New settings are
Early when the BIOS has the early hook spots (*Write right after memory init (boot hook), not from the option ROM* in the setting
dialog, `early="1"` in a set); settings from older
sets and option ROMs load as Late.
- **Early**: written at the very end of the BIOS's memory init, on both boot paths. The value is in place before Setup and
  the rest of POST, so Setup's live values show it. Use it for what memory init programs (DRAM timings, S2K bus, ROMSIP
  bytes). At a memory clock of 200 MHz and above many BIOSes load 24 chipset registers (drive strengths, slew rates,
  D0F3 48h-50h, 74h) from a fixed table and then fix up some DIMM models; early settings are written after both, and
  after the Command Rate hook, so a tDOE picked in Setup is what the chipset gets in 1T and 2T. Images saved before
  Dec 23 2026 wrote them before the table and the Command Rate hook; opening and saving such an image moves them. If the
  end of memory init is not recognized, the old spots are used.
- **Late**: written by the system BIOS itself as its last POST task (Award task 96h "set up low stack and boot"), after
  Setup, the option ROM scan and final init, every cold boot. Use it for registers POST reprograms after memory init.
- Both follow the same rules (0 = Auto skipped, lookup values, relative fields, sub-item gates, Award's 40h-7Ah CMOS
  checksum and the upper bank's checksum). Neither runs on S3 resume (the option ROM did not either).
- Early code: one shared copy in the top flash bank's zero padding (7C000h-7DE00h), entered from each spot by a far jump
  (`EA`), field list after it ("$NFF"). Straight-line code without a stack, EAX/EDX/ESI only. Room: about 60-70 one-write settings (7.5 KB). Found on Abit NF7 v1/v2/S2G/X1/X2 and AN7, ASUS A7N8X
  Deluxe/-E, Epox 8RDA3+ TaiPan, Gigabyte 7N400 Pro2, MSI K7N2 Delta2 and DFI LANParty. DFI BIOSes from
  1/31 on (2/15, 5/05, 6/19 and mods of them) run their own Command Rate and timing code there; the early writes come after it.
- Early code on 256 KB images (8RDA+, A7N8X, A7N8X-X, N2U400-A, K7N2 Delta-L): both copies of memory init run in the F000 block and end with
  `mov ax,cs / mov ss,ax / shr esp,10h / clc / ret`. The first three instructions become a jump to one shared copy of the code in unused space of
  that block (38000h-393FFh or 3C000h-3DFFFh; 3A000h-3BFFFh stays free, the BIOS keeps ESCD and DMI data there). SP tells which copy to go back to.
  There is less room than on 512 KB images: 14 to more than 30 one-write settings. Gigabyte 7N400-L1 has space for one or two on F7
  and none on F8. Jetway N2PAP has other code and is refused.
- Late code uses the trailing FF padding in the upper half of the E000 segment, after the last
  occupied byte and with margins at both ends. The final POST task is a near pointer. Its replacement
  saves registers and flags, performs the writes and jumps to the original task. The six bytes preceding
  the code hold `$NL2` and an offset to the offline `$NFL` settings in lower E000. POST never reads these
  settings from lower E000, which Award can release for PCI ROM shadowing. Empty tables leave POST alone.
  The same test applies to 256 and 512 KB images. Code size depends on actions, gates and lookup tables.
  Hardware confirmation on Abit AN7 BIOS 19 (T2): 27 early settings plus Super Bypass in a
  134-byte late hook at E000:F686h. The board booted and the late write worked. Other layouts need
  independent hardware verification.
  Legacy lower-half hooks migrate when saved. Early writes have a separate budget in the top flash bank.
- While editing, Late settings still live in the table ROMs (NF2_OROM_TABLE.BIN, the extension's NF2SETUP.BIN), so all
  editors work as before. Save As moves them into the system BIOS and leaves the ROMs out of the flash; opening such an
  image brings them back in memory (Library\ROM\NF2_OROM_v2.0_table.bin is used for their code). Images with a real
  table ROM migrate on their next save. Select *Save late writes in ISA ROM* on the *Option ROMs* page to
  force the fallback. The tool also uses it automatically when the hook does not fit. Allow enough space
  for the ROM in the module area and keep the v2 template installed.
- Each change is emulated: early 1000 cases per spot (writes, SI, untouched EBX/ECX/EDI/EBP/ESP and segments), late 1000
  cases (writes, every register, segment, flag and the caller's stack); any failure leaves the image unchanged.
- **Typed numbers**: a setting can be a typed number 0..max (like PCI Latency Timer) instead of an option list (*Typed number,
  maximum (decimal)* in the setting dialog, or `keyin="FF"` in a set); the register writes use the number.
- Simulated on all images above; not tested on a board.

### Upper CMOS bank (experimental)
*Enable upper CMOS...* (card *Upper CMOS* on the *BIOS patches* page) opens the upper CMOS bank (ports 72h/73h) for settings, for when the
free bits of 40h-79h run out. New settings, sets and clash moves then also use **90h-EDh** (checksum in EEh/EFh), **96h-EDh** where
the BIOS keeps the network (MAC) address at 90h-95h.
- NF7 v2.0 setup only loads and saves CMOS 00h-7Fh. The tool patches the system BIOS so setup also loads and saves
  90h-EFh into its RAM copy (bp+index, 256 bytes; F0h and up hold setup's own hard disk and date fields), and its F5
  (previous values) key keeps upper settings as they are instead of reading index & 7Fh.
- The BIOS's own checksum routine checks the range right after its own ranges (10h-2Dh, 40h-7Ah): a bad sum gives the
  usual "CMOS checksum error" with defaults loaded, and saving stores it.
- The option ROM and the early boot hook use an upper setting only while that checksum is right; otherwise it counts as
  Auto. The bank is not cleared by the BIOS, so after flashing (or a CMOS clear) enter setup once and save.
- Left alone: 80h-8Fh (the BIOS keeps CPU data at 87h-8Eh and a chipset copy at 80h-84h) and F0h-FFh (FAh/FBh flag).
- AN7 (uGuru) already loads and saves 80h-F5h itself and keeps its fan and temperature items at B7h-EDh; there the range
  is 94h-B4h (checksum B5h/B6h) and only the checksum is added. Native upper-bank BIOSes reserve
  90h-93h after observed conflicts. Older patches keep their checksum span on reload. New patches also stop
  before recognized direct system BIOS accesses to ports 72h/73h. Indirect accesses and other modules may
  still use apparently free bytes. Treat these as candidates until tested on the board.
- ASUS A7N8X, MSI K7N2 Delta-L and Delta-ILSR keep the network MAC address at 90h-95h: an address typed in Setup is written there, and with the
  MAC address item enabled the BIOS writes those six bytes into the network chip at startup. The range is **96h-EDh**. Versions
  of the tool before this rule used 90h-EDh. Such an image still works as before, new settings stay off those bytes, and the card
  names them. Until it is corrected leave both MAC address items in Setup alone. To correct it, take the settings off the upper bank
  (*Save as set...*, then delete them), *Disable upper CMOS...*, *Enable upper CMOS...* and add the set again. After flashing, load defaults
  and save in Setup once: the checksum covers other bytes now, so the old values don't count until then.
- EPoX 8RDA+/8RDA3+ boards also load and save the bank themselves. The BIOS keeps the network MAC address at 90h-95h and
  changes flags at C2h-C8h while it starts, so the range is **96h-BFh** (checksum C0h/C1h), or **9Eh-BFh** with a *1394 GUID* item in Setup, whose address is kept at 96h-9Dh. Versions of the tool before
  this rule used 94h-EDh there, where the BIOS's own changes can cause a CMOS checksum error; the card then asks you to
  disable the bank and enable it again.
  8RDA4729 and 8RDA3402 have only 64 and 80 free bytes at the end of the E000 half. The checksum code (44 bytes) goes there and
  the tool's own data to E000:7FE0. The large empty area below E000:8000 can't hold this code: the BIOS overwrites it while
  it starts. 8RDA3609 has no room for the code.
- EPoX 8RDA3I Pro, 8RDA6+ Pro and 8RPP5215 keep SATA, I/O and boot order settings at 94h-98h, A5h-ACh and E7h-EFh, and flags at E0h, E4h and E5h. The
  range is the largest part between them: **ADh-DDh** (49 bytes, checksum DEh/DFh). On NF7-S2G it is **ABh-E4h**.
- MSI K7N2 Delta2 keeps RAID, drive and boot items at A0h-A4h, D0h-D2h and ECh-EFh and the network MAC address at 90h-95h. The range is
  **A6h-CDh** (40 bytes, checksum CEh/CFh), on B3x and B4x from A5h. Versions of the tool before this rule used 94h-9Dh (10 bytes),
  two of which a MAC address typed in Setup overwrites: disable the bank and enable it again to get the larger range.
- DFI and Gigabyte boards save bytes of their own there through a shared routine in the F000 block, so the range leaves them out: **A6h-EDh** on DFI
  LANParty, **97h-BDh** (checksum BEh/BFh) on Gigabyte 7N400 Pro and 7NNXP, **94h-C0h** on 7N400 Pro2 and 7N400-VL and **C4h-EDh** on 7N400-L1 (their memory init writes C3h). Versions of the tool
  before this rule offered these bytes too, which gives a CMOS checksum error after *Save & Exit*; on such an image the card asks you to
  disable the bank and enable it again.
- Newer DFI LANParty BIOSes (N24LDB24) have only 80 free bytes at the end of the E000 half. There 38 bytes of short calls go into
  them, and the loops and data (165 bytes) into the zeros below F000:8000, which stay untouched through startup and setup in the emulator.
- Code and data ("$NFC") go into the FFh padding at the end of the E000 half of the system BIOS; *Disable upper CMOS...* puts every
  patched byte back. NF7 d20 has no such padding (not available). Emulated (load, save, checksum, F5, the ROM's and the
  hook's checksum check) on NF7 v27, X1 and AN7 19; not tested on a board.

### Make room and the first page

*Make room...* (card *Make room* on the *BIOS patches* page, also *Make room for new items...* in the *Page* menu of the Setup editor)
does step 1 below. It adds no page, set or option ROM and setup looks the same. The free records are for settings, label lines,
pages and current values. Adding the first page in the Setup editor does all the steps, *Make room* included when it was not done
yet, and lists them for you to confirm.

It works on stock and modded images: the setup tables are found by structure, not by fixed addresses, and it stops without
changing anything when something is not as expected.
1. **Relocation:** the item range holding the main menu entries (NF7 v27: F000:01EB-03AD) is copied to the largest
   free zero area of the F000 segment (NF7 v27: F000:6D90-77C0, room for about 85 records). Also moved: its range table
   entry, the sub-range copy after the table (NF7: F000:223B), item pointers in `$ml$`/`$SpeCR`/`$SpeXY` lists (NF7: the
   5 at F000:01A0-01B0) and `mov bx` references to those items in `awardext.rom` (NF7: 52A3h, 52B7h). The old records
   stay in place, so a reference that was not found still reads a valid record.
2. **Submenu:** a *Label [Press Enter]* record on the chosen page opens a page ID no item uses (NF7: 19). It goes below the
   last row. Its record is copied from an existing *[Press Enter]* entry.
3. **Register writes:** the write table is made from the v2.0 template (`Library\ROM\NF2_OROM_v2.0_table.bin`). It takes no ISA slot:
   the writes are saved as Early and Late hooks (see [Early and Late register writes](#early-and-late-register-writes-experimental)).

When a set goes onto a page and its CMOS bits clash with the BIOS's own items, you choose: move the clashing settings to the
first free run of the same width in 40h-79h (their register writes move with them), keep the slots, or cancel. Register writes
no setting uses are dropped. A setting saved with an upper CMOS byte this BIOS can't give it (no upper bank, or not enabled) moves to free
bits without asking; the log names its new place.

The main menu has two columns with a fixed number of slots, so a submenu such as the overclocking page is the safer host.

### Which BIOSes work
Checked by simulation on images from the BIOS archive (make room, add a page with the X1 set, rebuild, verify, read back):
- **Abit NF7 / NF7-S v2.0:** official 10 and 17-27, and the X1, infrared and trats mods. Room for 22 (v10) to 85 settings.
- **Abit NF7 v1.x** 23 (tictac): works.
- **DFI LanParty NF2 B:** 6/19 and the 619XT mod work (host *Genie BIOS Setting*, room for 16).
- **ASUS A7N8X-E Deluxe** (1013 based mods): the tables are found and it builds, but the menus are tabbed and have no
  titles to show, and the board has its own ISA ROM (a memory tweak ROM using CMOS 75h/76h). Not recommended yet.
- **Hidden slots only** (the F000 segment has no free area big enough): NF7 v2.0 11, 12, 14, 16; DFI LanParty and Infinity
  B27, C10, C18, C31, 121, 131, OW1218, OW131 and 6A61BD4E. *Make room...* gives 3 (DFI) or 4 (NF7) settings on existing pages. A Setup
  extension works too, see [Setup extension](#setup-extension).
- **EPoX 8RDA3I Pro and 8RDA6+ Pro:** an extra range of nine records. **8RDA2C10:** room for 113 settings.
- **Abit AN7 (uGuru):** official 12, 16, 19 and the AN7 X1 mod work (host *SoftMenu Setup*, room for 62-79). Its setup
  engine uses a different layout word (6 page bits, 4 sort-key bits, 6 target bits), read from `awardext.rom`.
- **EPoX 8RDA+/8RDA3+** (official 8RDA3402, 3609, 3827, 8RDA4729, and the 8RD33A17 and TaiPan mods): the main menu
  items don't fit anywhere else, but an extra range of 5 to 9 records does (see *Make room...* above), and a Setup
  extension builds, also on the 256 KB images. 8RDA3117 has normal room.
- **MSI K7N2 Delta2** (B30 to B72 and digitalbath's mods): a Setup extension fits, with room for about 97 settings of four bits; the chipset,
  memory and advanced sets together (69 settings) build on all of them. An own page with settings on an image takes the same room, so it is one or the other.
- **MSI K7N2 Delta-ILSR:** a Setup extension without the settings that change or show the ROMSIP table. **K7N2 Delta-L** (256 KB): the flash is full;
  with the LAN boot ROM taken out a small extension fits.
- **No room** also: NF7-S2G 15 (its tables are recognised).

### Row order
The layout word's "row" is a sort key: the setup engine collects a page's items in range-table and record order and
sorts them by that key, keeping record order for equal keys. On AN7 the key has 4 bits (0-15), so *Up*/*Down* also
move the records themselves; a page holds at most 64 (AN7) or 128 items.

### How it is stored
- **Setup record** (25 bytes, on the custom page): flag pointer FFFFh, mask at +06h and +09h, min 0, max = options - 1, help
  string at +17h. New records are appended to the relocated main range; deleting one moves the later records down and renumbers the rows.
- **Strings:** a changed label, option list or help text is appended to `_EN_CODE.BIN` as an entry of its last string
  group (0Bh on NF7; stock v27 has that slot empty, so a new group table is made at the end of the file). Options are one entry, NUL-separated and padded to one width, as the stock lists are; help
  lines are separated by 0Bh. The group's pointer table moves to the end of the file once it runs out of room.
- **Stray characters such as [~`] on a Gigabyte 7N400 Pro2 or 7N400-VL:** up to January 1, 2027 the first added text (renamed item, label line, new setting) overwrote the
  BIOS's own empty text, so menu entries and lines without a value showed these characters. Opening such an image repairs it, and the tool says so. Save it and flash the new file.
- **A Setup extension page on a Gigabyte board stops after the first ROMSIP values:** up to January 2, 2027 the page read more from the flash chip than it had
  room for. Opening such an image repairs it, and the tool says so. Save it and flash the new file.
- **Option ROM:** the `$NFT` table after the generic POST routine: per setting, CMOS index and mask, the register
  writes and an optional lookup table. The code before the table is kept byte for byte; the table, size byte and
  checksum are rebuilt (the template round-trips byte-identically).

Tested by simulation on the official NF7 v27 BIOS and on NF7 X1: make room, add a page, put the X1 set on the page, rebuild the image
(all modules verify, checksum OK) and read the set back unchanged; the X1 result has the same page layout as the earlier
reference patch. Editing, adding, moving to other CMOS bits, deleting, changing the label and moving the entry to another
menu all read back correctly. **Not tested on a board:** before flashing, boot the current BIOS to DOS and check that
`debug` > the command shown in the confirmation (NF7 v27: `d f000:6d8e l a42`) shows only zeros, since a runtime
writer into that area can't be ruled out statically. The submenu page title, the Item Help text on the new page and
the growth of `_EN_CODE.BIN` are also unverified on hardware.

## CMOS bit map

The *CMOS bit map* page reads the setup item records from the system BIOS and shows, for CMOS 00h-7Fh (00h-EFh when the BIOS
loads the upper bank, also while *Enable upper CMOS* is not used or not available, see Upper CMOS bank), which bits are taken: **S** native Award item, **E** extension setting, **M** shared by
several items, **R** reserved, blank = free. Select a byte to list its items below, or tick *List all setup items*. *Only bytes with
free bits* hides the full ones. *Export map...* writes the map and the full item list as text.

The buttons above the map work on the item selected in the list: *Edit label / help...*, *Move / hide...*, *Options shown...*,
*Defaults...* and *Remove...*. *Setup screen...* opens the preview. The same commands are in the list's right-click menu. Extension
settings can only be edited in the Setup editor.

- **Item records:** 25 bytes each, in the F000 segment (10000h-1FFFFh of the decompressed system BIOS). They are found
  through the range table, (start, end) word pairs each followed by 0000h and ended by FFFFh (NF7 v27: F000:2203).

| Offset | Size | Field |
|---|---|---|
| 00h | word | flags |
| 02h | word | name: string index (low byte) and group (high byte) in `_EN_CODE.BIN`; a value no group holds is a near pointer to a string in F000 |
| 04h | word | flag byte pointer (F8xxh-FAxxh), FFFFh = none |
| 06h | word | bit in that flag byte |
| 08h | byte | CMOS index; 80h and up = no CMOS storage unless the BIOS loads the upper bank (FDh = submenu or info line; F0h-FBh = setup's hard disk and date fields) |
| 09h | word | CMOS mask; the high byte covers index + 1 |
| 0Bh | word | first option string |
| 0Dh | word | min |
| 0Fh | word | max |
| 11h | word | bits 0-4 page shown on, bits 5-10 row, bits 11-15 page opened on Enter |
| 13h | word | fail-safe default (stored in place, masked) |
| 15h | word | optimized default |
| 17h | word | help string (same encoding as the name), 0 = none |

- **Reserved:** RTC 00h-0Dh, 0Eh-0Fh, the standard AT area 10h-2Dh (checksummed), checksum 2Eh-2Fh, 30h-32h,
  and 3Ah and 7Ah-7Fh, which the NF7 v27 code uses directly.
- **Free** means no setup item and no known location uses the bit. BIOS code that reads or writes CMOS on its own is
  not detected beyond the list above, so check a bit before relying on it.
- Worked out and checked on the Abit NF7 v27 BIOS (X1 mod): 223 items, no bit used by two items. Other Award 6.00PG
  BIOSes use the same engine but were not checked.

### Setup editor
The *Setup editor* page shows every setup item of the image, stock and custom, in one place:

- **Pages** on the left as a tree: the main menu, the submenus each entry opens, custom pages, pages nothing opens,
  and *Hidden items*. The box *Search all pages* above it finds items on all pages by label, by F000 offset (`1EF3`) or by CMOS
  index (`52h`).
- **Items** of the page in the middle, in screen order, with type (list, number, [Press Enter], label line), CMOS bits,
  optimized / fail-safe defaults, status, what applies the setting at boot (BIOS, Early hook, Late hook, ISA ROM, Command
  Rate hook, ROMSIP profile, or CMOS only when nothing does), its number of register writes, the parent it depends on, and
  marks (sub-item, gap above, parent of, current value, kept visible, hidden by Shift+F2, Alt+F3, options hidden). An item with a gap above also has an empty line
  above its row. BIOS pages, extension pages and the extension's
  *Manage set* dialog share these columns and their wording (`SetupItemTable.cs`). The Page column shows only when the rows
  are on different pages. Hover over a cut-off cell to read all of it.
  Ctrl/Shift+click selects several. Double-click opens the item in the setup screen window.
- **Edit panel** on the right for the selected item: label and help, both defaults, sub-item mark, blank line above,
  status, and buttons for options, options shown, type, depends on, move, hide, remove and label lines. With several
  items selected it changes them all at once: move to one page, hide, sub-item mark on/off, blank line on/off, status.
  Batch changes are all or nothing.
- **Items that show only after Ctrl+F1 (Gigabyte):** setup leaves out the stock memory timings and some other items until Ctrl+F1 is pressed in its main menu.
  The setup preview leaves them out too, the table shows the status *Ctrl+F1* and the setup screen's *Editor view* draws them in grey. Status *Normal*, or a move to another page,
  makes an item show all the time; *Show only after Ctrl+F1* in the edit panel is ticked until then, and F9 can set it again. With converted tabs there is no main menu, so
  Ctrl+F1 does nothing there: set the items you need to *Normal*.
- **Items that show only after Shift+F2, Alt+F3 (MSI K7N2 Delta2):** on any setup page, Shift+F2 and then Alt+F3 show eleven more items (ten in version B30), such as
  DDR400 Patch, NV/ATI Speed Up and USB Park Mode, until the next start. The table shows the status *Shift+F2, Alt+F3* for them, and the setup preview leaves them out. Status *Normal* makes an
  item show all the time. The keys turn the hidden mark around, so they hide an item of that list that is set to *Normal*; the mark *hidden by Shift+F2, Alt+F3* tells which. Pressing
  them again puts everything back. They also work with converted tabs. Delta-L and Delta-ILSR don't have them.
- **Right-click** shows the same actions for the selection, with their keys. The keys are the setup screen window's: F2 texts, F3 move to page, F4 defaults, F8 options shown, F9 status/type, Ins blank line above, Ctrl+Ins label line below, Ctrl+- sub-item mark, Ctrl+D depends on, Ctrl+Up/Down reorder, Del hide, Shift+Del remove, Enter opens the item in the setup screen. Ins, Ctrl+-, Ctrl+D, Del, Shift+Del, F3 and Ctrl+Up/Down work on several selected items at once.
- **Pages and settings:** the buttons above the items and the *Page* menu next to them act on the selected page; a right-click on
  the page in the tree shows the same list. A command that does not fit the page is left out:

  | Command | |
  |---|---|
  | Add setting... | New setting, in the setting dialog |
  | Add set to page... | A set from `Library\Tweaks` or a file |
  | Setup extension... / Insert extension from file... | Make a [Setup extension](#setup-extension) on this page (one per BIOS) |
  | Preview extension... | Open the extension in the setup screen |
  | Add label line... | A text line or an empty line |
  | Add page here ([Press Enter] entry on this page)... | A new page under this one |
  | Add setup tab... | Tabbed setups only, experimental |
  | Current values... | Show live register values |
  | Export page's settings as set... | Save the page as a `.nf2tweaks` file |
  | Remove page... | Custom pages only |
  | Remove setup tab... | Tabs added with *Add setup tab...* only |
  | Make room for new items... | Shown until room is made |
  | Show in setup screen | Open the page in the preview |

  Custom settings open in a setting dialog (label, help, CMOS slot with
  *Pick free bits*, options with register values, register writes, typed number, early write, relative). *Prev* and
  *Next* (Alt+Left/Right) go through the page's settings, *Save* (Ctrl+S) keeps the dialog open and *Save & Close* ends it.
  Extension settings use the same dialog; there Save goes to the extension, which *Validate and apply* builds into the image. Ctrl+Up/Down
  (or Move up/down) moves the selected lines as a block.
- **Save as set...** (right-click on one or several selected lines, BIOS or extension page) writes only those settings to a
  `.nf2tweaks` file, with options, defaults, marks and register writes. The image does not change. The BIOS's own items
  stay out. Label lines you added go in too, with their gap and marks, and come back in the same order when the set is added to a page.
  *Update matching* keeps a label line of the same text instead of adding a second one. When a setting depends on one you did not select,
  the file keeps the parent's label: added to a page that has a setting of that label it links to it, elsewhere it loses the rule.
- **Any page takes settings:** after *Make room...*, every page except the main menu, stock ones like
  Xtreme Tweaker or Frequency/Voltage Control included, takes *Add setting* and *Add set to page*. New lines go after
  the page's last line; reorder them with Ctrl+Up/Down. The register writes are added to the image the first time a setting needs them.
  No custom page is needed. Stock items stay stock: settings can be moved between any pages, stock items moved onto a
  custom page keep their own handling.

Changes to BIOS pages go into the loaded image at once and refresh all pages; the setup screen window is the preview.

### Setup extension

An extension is one menu entry that opens pages drawn by the tool's own code instead of the BIOS's setup engine. It needs much
less room in the setup tables than separate settings. A BIOS holds one extension, with up to 255 settings and page links,
subpages and, in the tabbed layout, tabs.

1. Select the page that gets the entry and choose *Setup extension...*, or *Insert extension from file...* for a saved one.
2. In the window set the *Menu label* and the *Layout* (*Classic Award*, *Automatic* or *Tabbed Award*). Fill it with *Add set to
   page...*, *Add setting...* and *Add [Press Enter]...* (a subpage). The buttons after them move, edit, link or remove the
   selected rows. *Classic Award* puts the settings straight behind the menu entry. *Tabbed Award*, and *Automatic* on a BIOS with
   setup tabs (ASUS), always have at least one tab, called *Main* until you rename it. Going back from one tab to *Classic Award*
   takes that tab away and keeps its settings. *Remove* on a [Press Enter] page asks whether its settings move up a level or go too.
3. *Validate and apply* builds the pages, tests them in the emulator and puts them into the image after you confirm.
   The entry gets the same triangle in front of it as Award's own [Press Enter] entries. An extension made before this needs
   *Manage set...* > *Validate and apply* once. The triangle takes 7 bytes in F000 and is left out when they are not there. On Gigabyte boards
  extensions made up to January 2, 2027 have none: the same step adds it.

After that the extension's pages are in the Setup editor's tree and work like BIOS pages, with the same commands and keys. The
difference is that changes wait: a bar above the items says they are not in the image yet, with *Validate and apply* (F10) to
build them all at once and *Discard* to drop them. *Manage set...* opens the window of step 2 again, *Export whole extension...*
saves the extension as a set, and *Remove extension page...* on its menu entry removes it.

BIOSes with room for hidden slots only (see [Which BIOSes work](#which-bioses-work)) take an extension as well (experimental). Its menu entry goes into the last
free hidden slot, and its code into the empty space in front of F000:E000. The other free slots hold its default values, for two neighbouring CMOS bytes each,
so 4 bytes on DFI and up to 6 on NF7. *Load Defaults* does not touch the settings that don't fit: the report of *Validate and apply* names
their CMOS bytes. Check those settings in Setup after flashing and after every CMOS clear. The more slots you use for settings on BIOS pages, the
fewer defaults fit. An entry needs one slot, so leave at least one free. NF7 14 and 16 have no upper CMOS, so a large set may need more CMOS bits than are free.

*Move to extension...* on selected settings of a BIOS page moves them into the extension, or into a new one, and frees their
records.

### BIOS patches

One card per patch. The highlighted block *Start here: prepare the BIOS* comes first, then the general patches, then the
board-specific ones. The badge says *Available*, *Applied*, *Update* (an older version is installed), *Not ready* or *Not supported*
for the open BIOS. The info button opens the full description and state. Pages and settings are not made here but in the
Setup editor.

| Section | Card | See |
|---|---|---|
| Start here | Make room | [Make room and the first page](#make-room-and-the-first-page) |
| | Upper CMOS | [Upper CMOS bank](#upper-cmos-bank-experimental) |
| General patches | Command Rate hook | [Command Rate boot hook](#command-rate-boot-hook-experimental) |
| | CPU multiplier change | [CPU multiplier change from Windows](#cpu-multiplier-change-from-windows) |
| | CPU clock control | [CLK_CTL](#cpu-clock-control-clk_ctl) |
| | CPU name | The name shown for a CPU the BIOS does not know, 16 characters |
| | Plop USB boot | [Plop Boot Manager](#usb-boot-plop-boot-manager) |
| | Splash screen | [Splash screen](#splash-screen-experimental) |
| | Setup with tabs | [Setup with tabs](#setup-with-tabs-experimental) |
| | Highlight bar | [Highlight bar](#highlight-bar-experimental) |
| | Settings option ROM | Says what programs your settings at boot: the system BIOS, or an option ROM if the image has one. *Save ROM...* saves the late settings as an option ROM, *Test in emulator...* runs it. Both are off when there are no late settings |
| Board-specific patches | Chipset voltage, DDR voltage, CPU Vcore range | [Voltage extensions](#voltage-extensions) |
| | POST memory frequency | [POST memory frequency](#post-memory-frequency) |

### Editing labels and help
*Texts and options...* in the Setup editor (F2), or *Edit label / help...* on the *CMOS bit map* page (also a double-click on an item in
its list), changes the label, help text and option
texts of any setup item, stock ones too, on any page. The new texts are appended to the last string group of
`_EN_CODE.BIN` and only that item's record points to them, so other items that shared a string (many share
"Disabled/Enabled") keep theirs; editing the same item again reuses its entries. CMOS slot, values, defaults and the
item's position do not change. Options keep their number (one line per value) and the BIOS's hidden ones stay hidden;
labels made of control codes (the date and time fields) cannot be edited. Checked on NF7 v27, X1, AN7 19 and DFI B27/C31:
60 items each edited, rebuilt (checksums verified) and read back, with no other byte of the system BIOS changed.

### Setup screen
*Setup preview* (the eye button) in the header, *Show in setup screen* in the Setup editor (Enter or a double-click on an item), or *Setup screen...* on the *CMOS bit map* page, opens a window that draws the BIOS setup the way Award 6.00PG does:
the blue main menu with its two columns, the grey pages with Item Help and menu level, `[Press Enter]` submenus, option
pop-ups (hidden options left out), number entry, and the Y/N prompts. Keys work as in the BIOS (arrows, Enter, Esc, +/-,
PgUp/PgDn, F6/F7 defaults); lines can also be clicked. The *Page* list jumps to any page, custom pages and pages that only a submenu opens included.
Values start at the optimized defaults and live only in the window.

The sidebar on the right has the edit commands for the selected line, with their keys: *Edit label / help...*, *Move up*, *Move
down*, *Move to page...*, *Defaults...*, *Options shown...*, *Status / type...*, *Depends on...*, *Blank line above*, *Sub-item mark*,
*Add label line...*, *Mark line* and *Clear marks*, *Hide* and *Remove...*. On an extension page it shows the extension's commands
instead. *Full screen* (F11) leaves only the BIOS screen, and *Keys and notes* at the bottom lists all keys.

Tabbed setups (ASUS A7N8X-E and its mods) have no blue main menu: awardext loads a tab table from F000 (3-byte
entries: page, pointer to the tab label; FFh = empty slot), e.g. Main (page 2), Advanced (8), Security (11),
HW Monitor (12), Clk/Voltage (1), Exit (10) on the A7N8X-E ED55. The tool reads that table: the editor tree lists one
root per tab, and the setup screen draws the tab bar and switches tabs with Left/Right (Esc on a tab = quit).

*Move up / Move down* (or Ctrl+Up/Down) moves the selected line on any page, the main menu too, and saves the new
order into the loaded image right away. Only the row key bits of the records' layout words change: records stay where
they are, so nothing that points to them breaks. The engine sorts a page by that key and keeps table order for equal
keys; with 6 key bits (NF7, DFI) every item gets its own key, with 4 (AN7) equal keys are used where table order already
gives the wanted order, and an order that would need more than 16 keys is refused. A hidden record moves with the line
before it, a section's blank line moves with its first item, and the date and time lines stay where they are. Checked on
NF7 v27, X1, AN7 19, DFI C31 and a test image with added settings: over 2000 random moves, each read back in the engine's order,
no byte but row keys changed, images rebuilt and verified. It is built from the item records, so order, help and options are the
BIOS's own; lines the BIOS draws by code (date, time, CPU name, memory size, hardware monitor values) are approximated, and
items the BIOS hides at run time (by CPU or board state) are shown.

### Real setup
*Run real setup*, the play button in the header or the button at the top of the setup screen window (Award), starts the board with the open image; press DEL during the startup for its
setup. That is the setup program of the image itself: awardext.rom with the
system BIOS, the texts and the page modules run on the tool's x86 emulator, on the computer you edit on. No nForce2 board is needed. The
setup screen above is drawn by the tool and is the place to edit; this window shows what the board's code makes of the image, with your new
settings, moved pages, patches, tabs and the Setup extension in it. For AMI images *Setup preview* always works this way.

- **Use:** the BIOS's own keys, or click a line and double-click to open it. *Full screen* (F11) leaves only the BIOS screen. The window
  keeps the image as it was when you opened it: after another edit, open it again. Changes to a Setup extension that are not applied yet are
  not in it, and the window says so.
- **Values:** setup starts with the optimized defaults of the image, stored in an emulated CMOS by the BIOS's own routine. F10 saves there
  and restarts the board, as below, with the saved values; when setup opens again, the window lists the CMOS bytes that changed, checksums
  included. *Restart setup* opens it at once, with the values saved here or the optimized or fail-safe defaults. Neither the image nor the
  CMOS of your computer changes.
- **Without a key** setup goes on as on the board: the clock runs, a date or time you change is kept in the window, and the BIOS draws the date and time all the time. About every 1.8 seconds it reads the sensors again and
  draws their lines as well, whatever page is open. So what a patch gets wrong in that moment shows here too. The values themselves stay the same.
- **Startup:** opening the window, *Start up*, and F10 in setup run what the board does before setup: the full-screen logo or the POST screen with the small
  Award logo, the drives, the summary with the PCI list, and an option ROM in the image. It is the BIOS's own code, so its keys work: DEL
  enters setup, at any time and also on the number pad, TAB switches from the logo to the POST screen. After DEL the tool shows *Entering
  setup...* while the BIOS finishes its steps, at full speed; a Debug build of the tool needs longer for it than a Release build. The rest
  takes about as long as on a board, without the wait for real drives. While the board has no picture yet, the tool shows its own. The end is *DISK BOOT FAILURE*, because the drives
  are empty; any key then opens setup.
- **After F10, ABIT boards** restart once more by themselves, and then compare the processor with the speed in SoftMenu. The default there is
  not the made-up processor, so NF7 images say *CPU is unworkable or has been changed*. Choose 3200+ as *CPU Operating Speed* and the message
  goes away, or press F1.
- **What is not real:** there is no board behind it. The code sees a made-up one: Athlon XP 3200+, 512 MB, an empty floppy drive, an 80 GB disk
  and a CD-ROM, the nForce2's own devices, 35 degrees and nominal voltages. Lines the BIOS sets from what it finds (on the AN7 the CPU speed,
  multiplier and voltage lines) can differ from your board. Lines the BIOS hides during the startup are missing here as on the board; that includes the SATA lines
  of boards that look for a Silicon Image chip, because there is none here. The memory setup at the very beginning (the boot block) is not run. The emulator
  shows screens and what the menus do, not whether a register write works or the board boots with the image.
- **Known gaps in the startup:** the summary says *Unknown Flash Type*. A step of the
  startup that needs a missing chip is left out; hold the mouse over the line under the screen to see which. If the startup code isn't
  recognized or stops, setup opens without it, and then has no processor speed and memory size.
- **Checked** on more than 40 images: NF7, AN7, DFI LANParty, MSI K7N2 Delta2, Gigabyte 7N400-L1, 7N400-VL, 7N400 Pro, 7N400 Pro2 and 7NNXP, EPoX 8RDA (256 KB), 8rd34729 and 8RPP5215 (512 KB) and ASUS A7N8X-E with its tabs, stock and modified. On the pages of the
  boards without tabs the values match the drawn setup screen, except for the processor lines above, the
  memory size, greyed memory timings (the BIOS fills them in) and lines setup hides on its own. A BIOS
  whose setup code is built differently is refused with a message.

### Moving, hiding and defaults
*Move to page...* (F3 in the Setup editor and the setup screen, *Move / hide...* on the *CMOS bit map* page) moves any item to another page, or hides it. *Defaults...* (F4)
sets an item's fail-safe and optimized defaults. All of them change the loaded image at once.

- **Records stay where they are.** BIOS code finds items by record address (presets, Load Defaults, boot code), so a
  move changes only the page and row bits of the layout word and every link keeps working. Before a move or hide the
  tool lists what it found tied to the item: code that refers to the record (`mov bx/si/di`, `cmp`, `push` with its
  offset, in the system BIOS and awardext.rom), $ml$/$SpeCR/$SpeXY list entries, CMOS bits shared with other items, and
  the run-time state flag. On NF7 v27 for example, Memory Timings is in a $ml$ list and referenced from F000:1465, and the
  preset code refers to Row-active delay, RAS-to-CAS, Row-precharge and CAS directly: moving them keeps those links, but
  whether a page redraws items changed by a preset on another page is not known until it is tried on a board.
- **Several at once:** in the setup screen, Space marks lines (on any page, a red dot shows them) and F3 then moves all
  marked items to one page, or hides them, in their screen order, all or nothing. For example, Memory Timings and its
  timings go to a custom page together and keep their order and link (checked on NF7 v27, X1 and AN7 19).
- **Hide = delete, safely.** A hidden item is moved to page 0 (no page), like the BIOS's own unused records: the BIOS
  keeps its CMOS value, loads its defaults and runs any code tied to it; it is just not shown. The setup screen's page
  list has a "Hidden items" page, and hidden items can be moved back. Records are never removed.
- **Remove** (*Remove...*, Shift+Del) takes a record out for good where that is safe: only in the relocated main range
  (after *Make room...*), and only when no code or list refers to it or to any record after it, because the records after
  it move down one slot. That covers mod items added to the main range, like the X1 mod's old DIMM Drive Strength and
  Slew Rate, and custom items. Its CMOS bits become free, option ROM entries on those bits that no other item uses are
  dropped, and its texts stay in `_EN_CODE.BIN` unused. Stock records sit in ranges that BIOS code points into: for those
  the tool says why and offers to hide instead. Checked on X1 with the merged experimental set: both old items removed,
  CMOS 78h free, the custom page and its 29 settings read back unchanged, image rebuilt and verified.
- **Options shown** (*Options shown...*, F8): tick which option values setup offers. The engine skips an option whose
  string ends with 01h instead of 00h; stock NF7 v27 hides Multiplier Factor x23.0/x24.0 that way, and unticking them
  gives the same two bytes the X1 mod changed. When other items share the option strings ("Disabled/Enabled"), the item
  gets its own copy so the others don't change. Defaults cannot be hidden, and some lists (CPU speeds) are also changed
  by BIOS code at run time.
- **Blank line above** (Ins in the setup screen) toggles record flag 0010h, which is how stock pages separate their
  sections (on X1's Xtreme Tweaker it puts the gap above Voltage Control). No record is added, so it works on any page.
- **Label lines** (*Add label line...*, Ctrl+Ins in the setup screen): a text line with no value, for headings such as
  "--- DRAM timings ---", or an empty line when the text is empty. Built like stock text lines (Award "CPU Name Is", AN7
  "Press F8 to OC on the Fly"): CMOS FDh, flags 0044h, no help. The record is appended to the relocated main range (so
  *Make room...* comes first), goes below the selected line, works on any page except the main menu, and can be edited
  (F2), moved (Ctrl+arrows, F3) and removed (Shift+Del). Empty lines made with *Blank line above* go with Ins again.
- **Status / type** (F9): modbin's Enable / Show-Only / Disable. Show-only is flag 0004h (shown, greyed), hidden is
  0008h; Normal clears both, which forces a stock show-only or hidden item to show and be changeable (the BIOS may still
  switch it at run time through its state flag at +04h, which is left alone; the dialog says when an item has one).
  The setup screen's *Editor view* (on by default) lists flag-hidden items in grey and lets the cursor stop on
  show-only and label lines, so they can be selected and changed. **Type** turns an option list into a typed number
  and back: the high flag byte is the item kind (00h list, 03h two-digit number as Delay IDE Initial, 0Bh three-digit
  typed number as PCI Latency Timer and AGP Frequency, 07h two-digit hexadecimal input); a typed number has no option texts and shows the stored value
  itself, and going back writes texts min..max (at most 64). Experimental: modelled on the stock items, not tested on
  a board. For your own settings choose the input type in the setting dialog instead.
- **Items the BIOS hides at boot** (NF7 and AN7): some items look normal in every BIOS editor but never show on the board. Early in
  POST the BIOS walks a list in awardext.rom and sets flag 0008h on each of them in memory. On NF7 v27 these are System Performance,
  L1 and L2 cache, the three typematic items, Small Logo(EPA) Show, IDE HDD Block Mode, Speed Error Hold, ACPI function, Power
  Management, HDD Power Down, Video Off Method and HDD Down In Suspend. The Setup editor shows them with the status *Hidden at boot*;
  type `hidden` in its search box to list them all, or `visible` for the ones you keep visible. Tick *Keep visible on the board* in the edit panel (or right-click, also
  for several items) to take an item off the list. Its mark is then *kept visible*, and clearing the box or *Hide at boot again*
  puts it back. The word of the item moves behind the end of the list, so nothing is lost and no size changes. A visible item may use
  the value saved in CMOS where the BIOS used the fail-safe default before, so check it after the first start. The setup screen shows
  these items either way, *Run real setup* hides them as the board does. Checked by running the POST of both boards in the emulator, not on a board. DFI has a
  similar list for its sensor lines, but uses it only when the monitor chip doesn't answer. No list is known on EPoX and ASUS.
- **Sub-item mark** (Ctrl+- in the setup screen) puts Award's short line in front of a label, or takes it away, like
  "─ tRAS" under Memory Timings. It is only label text (bytes C4h 20h in `_EN_CODE.BIN`); the padded width is kept.
- **Depends on** (*Depends on...*, Ctrl+D) makes an item greyed by another setting of its page: "editable only when
  the parent is X" or "greyed when the parent is X", or independent again. With several items selected in the Setup editor (or
  marked with Space in the setup screen), Ctrl+D links them all to the same parent, value and rule in one go. Greying is BIOS code, not a flag: the
  parent's setup handler calls the engine's grey-out routine with a list of child records (NF7 v27: Memory Timings
  handler F000:151C calls F000:2774 with list 16D5h; the engine is awardext 6994h/69E4h, which sets or clears run-time
  flag 8 of each child and redraws it). The tool writes a 17-byte stub per link (guard call, pusha, mov cx,value,
  mov di,list, call the routine, popa, jmp to the next stub or to the parent's own handler) into the same F000 block as
  the current value lines, and the parent's entry in the $ml$ handler list points to it. A stock parent whose handler
  sits in another item range (Memory Timings) keeps it: its list word is pointed to the stub and restored when the
  link goes. Stock links are found by scanning the handlers (10 on NF7 v27 and X1, e.g. IDE/USB controllers, CPU Frequency,
  Typematic) and shown in the details below the screen. Ctrl+D can disconnect selected children when the stock
  handler uses a recognized, private FFFF-terminated list. The original handler still runs, including any preset
  calculations. Disconnecting alone needs no extra space. Linking to a new parent uses the usual custom link space.
  Keep the original BIOS to restore the stock rule. Children go by record, so they stay
  linked after a move, but the engine redraws a child where it is drawn, so a child must be on its parent's page (the
  tool refuses other pages and warns on a move). Needs *Make room...*. The setup screen greys children as the
  BIOS does (no brackets; in the editor view they can still be opened). Checked by emulation on NF7 v27, X1 and AN7 19 (each stub calls the right
  routine with the right value and list, keeps the registers, chains to the stock handler or the inline value;
  removing records keeps the lists right; adding and removing links gives back the same bytes). Not tested on a board.
- **Sub-items keep their value but skip their registers while the parent disables them.** A greyed child's CMOS value
  stays as it is, and the option ROM and the early boot hook do not write its registers until the parent enables it
  again. A child of a child also needs its grandparent's rule. The rules come from the setup's parent/child links (stock
  ones too) and from the extension page's *Depends on*; Save (and every Depends on edit) brings the ROM and the hook in
  line, rebuilding only what changed. In the `$NFT` ROM the field's CMOS read goes through a gate routine (after the
  table: entries `dw` first-action offset, `db` parent index, `db` rule, `dw` parent mask, `dw` value, then `"$NFG"`,
  `dw` entries, `dw` count, routine; source Tests/NftGate.asm) that returns 0 (like Auto) when a rule fails; the
  early stub compares the parent in front of the field and jumps past it (data version flag 40h). Parents are read raw
  (70h/71h, 72h/73h above 7Fh). Checked by emulation (Tests/SubItemGateTest.cs: 6000 ROM cases with and without the
  upper bank, 2000 early-hook cases, stock NF7 v27 links, an extension built from Tests/SubItemGates.nf2tweaks). Not
  tested on a board.
- **Extension pages: Depends on** (*Depends on...*, Ctrl+D, in the Setup editor, the setup screen or the extension's
  *Manage set...* window) makes a setting depend on another setting of the extension (any of its pages): editable
  only when, greyed when, greyed below or greyed above a value. The page draws it in the show-only colour and ignores
  +/-, PgUp/PgDn and Enter on it while the parent (or the parent's own parent) disables it; the cursor can still stop
  there. Stored in the descriptor (+12 parent descriptor, +14 rule, +15 value) and in sets as `dependsOn`,
  `dependsOnPage`, `dependsRule` (editableWhen, greyedWhen, greyedBelow, greyedAbove) and `dependsValue` (hex option
  number). Renamed or moved parents keep their children; removing a parent frees them.
- Items move freely into, out of and between custom pages (stock items too, e.g. Memory Timings onto your own page).
  Your own settings can go to any page except the main menu. A BIOS item that a set took over as a setting can only go to another
  custom page. The main menu takes only menu entries; a submenu entry cannot go
  into the pages it opens.
- **Defaults:** fail-safe is record word +13h, stored under the +06h mask (the CMOS mask where +06h is a single state
  bit), optimized is +15h under the CMOS mask; this matches the setup code at F000:2572/25F6 on NF7 v27 and the values
  (fail-safe turns off Quick POST, UDMA, prefetch and the like). The BIOS writes them on Load Fail-Safe / Load Optimized
  Defaults and when CMOS is cleared; the value saved in CMOS now does not change.
- Checked on NF7 v27, X1, AN7 19, DFI C31 and a test image with added settings: 150 random moves, hides, reorders and
  default changes each, every result read back after rebuilding (checksums verified), and the added settings
  (relocated range, custom page) unchanged throughout. Not tested on a board.

## Verification

**Award** (NF7 X1, AN7 X1 A6/A7, MSI Delta2 B30 stock, digitalbath's Delta-ILSR ports):
- Every module of every image decompresses with a matching CRC.
- Saving without changes gives a byte-identical file.
- Every operation was rebuilt, re-parsed and checked: same and modified ROMSIP sets, a shorter BPL,
  the new ISA ROM, PCI ROM replace/add, module removal, and all of them at once.
- Every rebuilt module also passed an independent LHA implementation (`lha t`).

**AMI** (ASRock K7NF2-RAID stock 1.30 and digitalbath's ED22, 619XT and D65 mods):
- All parts decompress, and saving without changes gives a byte-identical file for all four images.
- ROMSIP: ED22's tables applied to the stock image give a boot block byte-identical to digitalbath's ED22
  release, once his AMIBCP timestamp bytes are copied over. This confirms the boot block checksum algorithm
  and its location.
- The vR2 option ROM in place of the LAN ROM gives the same LAN part content as digitalbath's ED22.
- Transplanting all of ED22's parts into the stock image reads back identical.
- Adding and removing PCI ROMs (compressed and stored) verifies, with both checksums.
- Every compressed part produced passed `lha t`.
- BPL: export and re-import give an identical image. NVMM 4.35 fits and is relocated; NVDAMC 3.xx is refused.
- K7NF2-RAID stock 1.20 (Dec 26): saving without changes and re-importing the BPL give a byte-identical file. A ROMSIP edit,
  replacing, adding and removing parts all verify, and every part record sums to zero.
- New settings (Dec 26), stock 1.20 and 1.30 and digitalbath's mods, in the emulator: the BIOS's own setup draws, changes and saves them, its POST code loads
  their defaults and accepts the checksum, and the calls at checkpoints 20h and 90h write the chosen values and otherwise do what they did.

**Not tested on hardware.** Flash modified images only with a way to recover (hot-flash or a second chip).
AMI BPL swaps in particular have never been tried on a board. Adding large parts to an AMI image moves the
lowest part further down than any original image does; keep that in mind if a board stops booting.

## Credits

The layout and modding knowledge comes from the HWBOT thread
"A7N8X-E Deluxe as an alternative for socket 462" (Tzk, I.nfraR.ed, digitalbath, TerraRaptor,
Mr.Scott, Antinomy), the biosbude.de collection, coreboot's bios_extract (AMI part headers), and
tictac, pinczakko, polygon and Merlin's earlier work.

The Plop ROM builder is a port of plpbtrom 0.6 and plpcfgbt 0.11 by Elmar Hanlhofer (www.plop.at, GPL v2). The CPU
multiplier patch follows [nf2-fidchg](https://github.com/StaAVK/nf2-fidchg) by StaAVK (GPL-2.0-only), and its microcode update
for locked CPUs is taken from there.

## License

GPL-2.0-only. See [LICENSE](../LICENSE), and [NOTICE.txt](../NOTICE.txt) for the code this program is based on and for the files
in `Library` that have their own terms.
