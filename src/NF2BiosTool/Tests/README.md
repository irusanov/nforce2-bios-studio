# BIOS image regression tests

From the project directory in a Visual Studio Developer Command Prompt, run the following commands. Use an unmodified NF7D_27.BIN as the input file. The tests work in memory and leave the input untouched.

```bat
csc /nologo /langversion:7.3 /r:System.Xml.Linq.dll /define:AWARD_CHECKSUM_TEST /out:"%TEMP%\AwardChecksum.exe" Core\*.cs Tests\AwardChecksum.cs
"%TEMP%\AwardChecksum.exe"
csc /nologo /langversion:7.3 /r:System.Xml.Linq.dll /define:IMAGE_REGRESSION /out:"%TEMP%\ImageRegression.exe" Core\*.cs Tests\ImageRegression.cs
"%TEMP%\ImageRegression.exe" NF7D_27.BIN "..\..\Library\BPL"
csc /nologo /langversion:7.3 /r:System.Xml.Linq.dll /define:SUBITEM_GATE_TEST /out:"%TEMP%\SubItemGateTest.exe" Core\*.cs Tests\SubItemGateTest.cs
"%TEMP%\SubItemGateTest.exe" "..\..\Library\ROM\NF2_OROM_v2.0_table.bin" NF7D_27.BIN
```

The sub-item gate test emulates the option ROM's gate routine (with and without the upper CMOS bank) and the early hook's gate checks against the reference model, reads the gates back, and checks that NF7 v27's stock parent/child links become gates and that saving gates a table ROM field. To also check an extension page, build Tests\SubItemGates.nf2tweaks with the extension lab (`"%TEMP%\AwardPageLab.exe" --validate NF7D_27.BIN Tests\SubItemGates.nf2tweaks auto gates.bin`, built below; the image starts at the file's second byte) and pass gates.bin as the third argument.

Optionally append the path to W6570NMS.B72 as the third argument to exercise Award NVMM swaps, isolated module padding and the experimental four-record setup range.
With the BPL folder it also puts a BPL built for a 256 KB board over an NVMM one and moves "CPU Multiplier" to a Setup extension.
Append the pre-modded A7N8X-E_ED55_A6.BIN as the fourth argument to check tab navigation, option indentation and preservation of the tab layout after editing. Both additional images are read only.
With NF7D_27.BIN and the BPL folder it also runs the setup program of that image (Core/AwardSetupScreen.cs): it opens the main pages, changes a value, opens a Setup extension, saves with F10 and starts again. Then it runs the startup of the image (Core/AwardStartup.cs) to the search for a system, into setup with DEL, and to the message about a wrong processor speed.
With an AMIBIOS 8 image as the only argument it runs the setup program of that image instead: it opens every page the menus lead to and checks the drawn screens. It also adds settings with register writes to a new page, saves one with F10 in that setup program, and takes them out again. Settings that change the ROMSIP tables run against a model of the flash chip: a good write, failed writes, another kind of chip, nothing to change.
`RomsipAmi.asm` (assembled by `GenerateRomsipAmi.py`) is that code.
It also shows current values on a page, with made-up registers and the ROMSIP tables of the image, and compares them with the drawn screen. `AmiCurrentValues.asm` (assembled by `GenerateAmiCurrentValues.py`) is the code for them.

`ImageRegression.exe epox "..\..\Library\BPL" <images>` checks EPoX 8RDA+/8RDA3+ images only: it adds the extra setup range in the empty F000 area, fills every record and free slot, rebuilds, looks for all labels in the board's own Setup, and builds a Setup extension, where possible also with upper CMOS. It also checks that the upper CMOS range leaves the bytes alone that these BIOSes use themselves.

`ImageRegression.exe defaults "..\..\Library\BPL" <images>` checks only the routine that stands for defaults records of a Setup extension (`Core/DefaultsRoutine.cs`; the `epox` run includes it): values after a start with a wrong CMOS checksum, opening and saving, a smaller set, removal. On MSI K7N2 Delta2 images the routine is in E000.

`ImageRegression.exe multiplier <images>` checks the CPU multiplier patch on any unpatched Award images: added, saved, read again, with the board's own Setup item where it has one, and removed. EPoX 8RPP5215 images use the protected mode variant (`PMODE` in `MultiplierSmi.asm`).

`ImageRegression.exe gigabyte <images>` checks Gigabyte 7N400 and 7NNXP images: the Setup colors are found, changed (with the coloured words of the help) and restored byte for byte, a new text leaves the BIOS's own empty text alone, an image where an older version overwrote it is repaired on opening, and "CPU Multiplier" is added, chosen and saved in the board's own setup, read by the startup, and removed.
`ImageRegression.exe gigabytesetup <Library/BPL> <images>` checks the same boards: the ROMSIP profile hook and the Setup extension page read the right amount from the flash chip, and older images that read too much are recognized and repaired. The entry of the extension has its triangle and opens the page. An item that shows only after Ctrl+F1 is left out of the preview, and shows after a move or with status Normal. In the board's own setup a *Depends on* link greys its item and two current values are printed. The mode is for stock images; with a Setup extension in the image the links are skipped.

`ImageRegression.exe setupkeys <images>` checks the items that MSI's K7N2 Delta2 setup shows after Shift+F2 and then Alt+F3: the list is read from the image, the preview leaves the hidden ones out, and the keys show the hidden ones and hide the visible ones in the board's own setup, also with converted tabs. Images of other boards must have no such list.

`ImageRegression.exe msimultiplier <images>` checks the longer multiplier list on MSI K7N2 images (`Core/MultiplierListMsi.cs`): made longer, chosen and saved in the board's own setup, read by the patch, restored. The older ones (Delta-L, Delta-ILSR) don't get through their save in the emulator, with or without the change, so the saved CMOS is not checked there.

`ImageRegression.exe newmultiplier <images>` does the same for "CPU Multiplier" on boards with a multiplier setting of their own: that one is hidden, the new one shows in its place, and both changes can be taken back. Both modes take an installed patch out first.

`ImageRegression.exe recovery <images>` checks the startup hook of the multiplier patch: the second call must come in the last empty step before Setup opens (6Ah or 74h), and the hook of version 1.0.5 must be recognized and replaced.

`ImageRegression.exe epoxromsip "..\..\Library\BPL" <images>` checks only the ROMSIP profile hook of EPoX images (`Core/RomsipEpox.cs`; the `epox` run includes it).
`RomsipEpox.asm` (assembled by `GenerateRomsipEpox.py`) is that code.

`ImageRegression.exe tabs <images>` renames every setup tab, on images that came with tabs and on classic ones converted first, and looks for the names in the board's own Setup. It also checks that nothing else changes, that added tabs can still be removed, and that the classic menu comes back byte for byte. Then it puts the tabs in reverse order and goes through them in that Setup: it must start on the new first tab and show the same lines on each.

`ImageRegression.exe hidden <images>` keeps items visible that the BIOS hides at boot (`Core/BootHiddenItems.cs`): one, all, some again and none, and runs the POST of each rebuilt image to see which ones it hides. Images without such a list are named.

`ImageRegression.exe bpl "..\..\Library\BPL" <images>` checks the BPL address conversion only. Pass at least two images with the same BPL build at different addresses, such as 8RD33A17.BIN and 8rda4729.bin (3.09 at F000:0000 and F000:3000): they must convert into each other byte for byte. It also puts every BPL of the folder into each 256 KB image and reopens it.

`ImageRegression.exe boards "..\..\Library\BPL" <images>` checks what differs between boards, on any Award images: saving with a wrong copy of the modules checksum, half ROMSIP tables, the ISA ROM loader (turned on where nothing calls it, and running all ROMs instead of the first), the upper CMOS bytes the BIOS itself writes, the early register writes, the Command Rate hook and the ROMSIP profiles on 256 KB images, the one Command Rate stub for both spots where the BIOS has code of its own at 6FE00h, early writes after a DFI BIOS's own timing code, the ROMSIP profile hook in the space below E000:8000, and a Setup extension with one setting. Parts an image doesn't have are skipped and named.

`ImageRegression.exe setslots "..\..\Library\BPL" <images>` imports a setting saved with an upper CMOS byte the board can't give it, on any Award images with a free page: it must land on free bits, leave the other settings alone and be in the saved image.

`ImageRegression.exe changelog <original> <edited images>` checks the changelog (`Core/Changelog.cs`), Award or AMI: differences are found both ways, an image against itself has none, an edit that is not saved yet is listed, and the images and the setup state stay as they were.

The `Sets` folder holds the tweak sets these tests were written for. The tests don't use the Library's copies, because those change and get other names. Only the chipset set comes from the Library.

The first suite creates synthetic Award images. The second checks LH5 decoding, module export names and a synthetic AMI chain before testing the supplied NF7 image, including POST text and BIOS ID round trips. Pass the bundled Library\BPL folder as the second argument to also test the CPC files and the setup editing workflow. Those checks use the adjacent ROM and Tweaks folders to prepare a copy of the stock image and test hook ownership, partial merges, defaults and visibility after rebuilding. Run ImageRegression.exe without arguments to run only its synthetic checks. Neither suite flashes firmware.

For a Windows UI check, open NF7D_27.BIN, edit a ROMSIP byte without applying it, then open a second copy with identical tables. Cancel the discard prompt and check that the edit remains. Open the copy again and accept the prompt. The pending edit should be gone. Repeat with the ROMSIP tab hidden.

The NF7 tests check truncated LAN and SATA option ROMs, the stock 4250.bin checksum regions, reversible PCI ID changes and SATA reimport. They alter the PCIR signature, structure length, image length and code type in both stock ROMs while preserving the original sums. They also verify that the legacy slot still accepts a signed ROM without PCIR.

With the library argument they install Plop on USB, move it onto the LAN slot and back, and verify module counts and setup labels after each rebuild. They also rebuild Plop three times in each compression mode and check inline and separate current values, neighbouring displays and parent/child links after reopening the image.

The NF7 early write tests use the bundled NFT table with lower and upper CMOS fields. They check disabled and resized upper banks, incompatible legacy replacements, direct system edits and removal with and without the Command Rate hook. The rebuilt images must match their pre-install baselines byte-for-byte.

The NFT tests also check the option ROM's upper bank against the system BIOS on import, replacement and save. They move a field between the ROM and the early hook, reject exact and partial CMOS bit overlaps, and allow disjoint masks in one byte.

The lookup tests round-trip every bundled version 2 tweak set and rebuild the NF7 image twice. They verify the exact three-entry tables for a 32-option list and a typed number up to 7, including zero and FFFFh entries.

The NF7 metadata tests export tRC with distinct fail-safe and optimized defaults, hidden Auto and option 3, a blank line above, and Show Only or Hidden status. Replace and Merge both run with the Command Rate hook installed. Merge also starts with the incoming optimized default hidden on the destination. Both cases check the reopened image. A separate stock test edits six overlapping option lists and checks that changing LAN Boot ROM leaves System BIOS Cacheable unchanged.

Both metadata tests transfer the tRC sub-item marker to a separately loaded target and repeat the import to check language bytes. A separate test replaces the unchanged NF7 set four times, rebuilding and reopening the BIOS each time and comparing the entire language module with the initial bytes.

The repeated replacement test also compares the full page order with two interleaved headings. The standalone Command Rate test checks that assigning its reserved bit fails before mutation through setup preflight, module replacement and direct system data edits. It also checks that a different bit remains usable and removing the hook frees the original bit.

The Command Rate tests reject duplicate early and option ROM writes on the selected CMOS bit and verify that installing the hook after early writes also fails without mutation. The custom page tests replace and merge a fully hidden set, reopen the image, reveal a setting and hide it manually. An empty custom page must have one visible placeholder.

The shared CMOS tests reject a move onto an occupied field, exercise two controls on one slot and check that deleting only the last owner removes its register writes. The page selection test opens a second page and forces a failed set import on a tentative third page, then checks that the second page is still selected.

With a pending ROMSIP edit, switch to Modules and replace the system BIOS with a copy containing different tables. Cancel the ROMSIP prompt and check that the original module and pending edit remain. Repeat and accept to discard the edit. Replacing with identical tables should keep the edit without a ROMSIP prompt.

For the BPL prompt, export the NF7 BPL and select a copy truncated to 0x1600 bytes. Repeat with the truncated copy padded to the original length with FF bytes. Cancel the completeness warning. Export again and compare with the original BPL. Never flash the truncated test data.

The NF7 tests also convert the classic main menu to tabs and back (Core/ClassicTabs.cs). Without edits every module must come back byte for byte; the same edits made with and without tabs must end in the same modules, also with a Setup extension. `ClassicTabs.asm` (assembled by `GenerateClassicTabs.py`) is the code added to awardext.rom. The same script assembles `SelectionBar.asm`, the highlight bar without the tabs (Core/SelectionBar.cs); both include `SelectionBar.inc`.

`ImageRegression.exe bar <images>` runs only the highlight bar tests on any Award images: every screen, and whether the bar stays while the BIOS waits for a key and reads its sensors. On an image with the bar of an earlier version it replaces that bar.

`ImageRegression.exe live <images>` leaves the real setup alone for a minute on every page: no error, the same lines, and the clock runs on from a time set in setup.

`ImageRegression.exe asusmultiplier <images>` makes the multiplier list of ASUS A7N8X images longer and restores it. It also starts the image with an Athlon XP and checks that the BIOS leaves the texts of the longer list alone.

`GenerateIconFont.py` makes `Assets/Icons/StudioIcons.ttf`, the icons for Windows versions without Segoe MDL2 Assets, from the font and JSON file of Microsoft's Fluent UI System Icons. The characters are those of Segoe MDL2 Assets.

`ImageRegression.exe palette <images>` puts other shades and bright backgrounds into the setup of any Award images (Core/SetupPalette.cs). The board's own Setup must draw the same screens with them, they must go together with the tabs and the highlight bar in any order, and without them every module must be as before. `SetupPalette.asm` is the code added to awardext.rom; `nasm -f bin` assembles it, and the bytes from `start` on are in SetupPalette.cs.

## Extension Lab

The app builds and checks Setup extensions in-process: Core/ExtensionBuilder.cs builds the page, Core/ExtensionLab.cs runs Award's scanner, Enter handler and Save & Exit code in the app's x86 emulator (Core/X86Cpu.cs), checks every page screen against a reference model and boots the register writes against the saved CMOS. No Python is needed.

The older Python lab (AwardPageLab.py, unicorn) is kept for reference only. Its helper and the same in-process check from the command line:

```bat
csc /nologo /langversion:7.3 /r:System.Xml.Linq.dll /define:AWARD_PAGE_LAB /out:"%TEMP%\AwardPageLab.exe" Core\*.cs Tests\AwardPageLab.cs
set NF2_TABLE_ROM=..\..\Library\ROM\NF2_OROM_v2.0_table.bin
"%TEMP%\AwardPageLab.exe" --validate NF7D_27.BIN Tests\ExtensionParity.nf2tweaks auto result.bin
```
