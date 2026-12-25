# Award setup expansion experiments

## Multiple ISA ROMs

Open **Option ROMs** to see the loaded ISA modules. **Insert / replace** offers verified free slots first and asks before replacing an occupied slot. **Run earlier** and **Run later** exchange adjacent slot IDs, preserving the compressed payloads. Award invokes the lowest occupied ID first. The same choice is available when a new Setup extension needs an ISA ROM. Changes to an existing extension keep its current slot.

The detector looks for a called POST routine that indexes the compressed module table at 0294h, advances four bytes at a time and stops before 02A0h for three slots. This corresponds to 40A4h through 40A6h. A shorter loop ending at 029Ch yields two slots. An unrecognized implementation exposes only the original slot for insertion. Fixed-address ROMs use a different code path.

**Check conflicts** compares PCI register masks across early writes, Command Rate and ISA modules in execution order. Known NFT tables provide exact masks. For other modules the emulator samples several CMOS patterns and tracks changed PCI bits and CMOS bytes read. This can miss conditional writes and report a shared byte when different bits are used. Changing the ISA order cannot make an ISA ROM execute before the early hook. Keep backups of any ROM you replace.

## ROMSIP investigation

The [Socket 462 BIOS workshop](https://community.hwbot.org/topic/208124-socket-462-bios-workshop/) suggests comparing the 16 FID rows in the second half of a 256-byte table. Byte positions below are zero-based within each eight-byte row. Across B72, B72c, Delta2 B5, NF7 D27 and A7N8X-E A6 there are 30 tables and 480 rows.

| Bytes 3 and 4 | Rows | Byte 2 bit 7 | Byte 1 masked with 28h |
|---|---:|---|---|
| 00 00 | 418 | Clear | 00h or 08h |
| 3A 02 | 9 | Set | 20h |
| CA 02 | 53 | Set | 28h |

Byte 2 masked with 7Fh has the same sequence in every table, in FID order from 0 to F.

    24 25 25 26 23 24 25 26 20 21 21 22 22 23 23 24

Open **ROMSIP → Compare FIDs / S2K**. Selecting a CPU byte first opens the comparison at that FID. Grouping compares the complete CPU halves (80h–FFh) within each source. B72c, Delta2 B5 and A7N8X-E A6 each have two distinct CPU halves. B72 and NF7 D27 each have six. The EB 16 19 ending at B72 table 3, FID Ch occurs once across the sample. Counts include repeated tables. Rare combinations are informational. **Go to working row** selects byte 5 of the first matching table by number. A matching table number in a different set does not guarantee a matching boot profile.

### Experimental S2K estimate

Select a table in **ROMSIP** and click **Edit S2K timings**. Selecting a byte in the CPU half first targets its FID. Otherwise a dropdown lets you choose the FID by nominal multiplier. You can also edit an ungrouped working row from the comparison window.

The mapping is experimental. Incorrect values can prevent POST. Keep a recovery image. Choose decimal codes for SYSDCIN, SYSDCOUT and WRDATA, and clock counts for the two turnaround delays. **Stage edit** updates the low six bits of bytes 6 and 7 in one entry, preserving the high bits and every other table. Undo and Redo treat the five fields as one edit. Use **Apply edits to image** and **Save As** to save a separate file.

The preliminary NVIDIA C11/12 v0.40 register specification, section 1.2.7.2, pages 21–22, connects FID-selected boot timing data to S2K Control 1 at D0F0 E4h. It describes an earlier chipset. Its three-bit SYSDCIN field differs from the four-bit field in the nForce2 tweaker and the experimental S2K set. The four-bit interpretation also accommodates the observed 18h and 28h input codes.

| Delay | FID row bits | D0F0 E4h dword bits | Display |
|---|---|---|---|
| SYSDCIN | 6[3:0] | 3:0 | Raw |
| SYSDCOUT | 6[5:4] | 5:4 | Raw |
| RDTOWR | 7[1:0] | 8:7 | Code + 1 clocks |
| WRTORD | 7[2] | 10 | Code + 1 clocks |
| WRDATA | 7[5:3] | 14:12 | Raw |

The [Hardwareluxx timing comparison](https://www.hardwareluxx.de/community/threads/amd-k7-sockel-a-462.584473/page-322) fits this packing, including 151D and 1517. Some entries are test values or from other chipsets. [Earlier observations](https://www.hardwareluxx.de/community/threads/amd-k7-sockel-a-462.584473/page-226) include a 1510 setting appearing as 1518. The 514 signature-matched tables in the bundled library have 8,224 rows including repeats. Byte 7 varies only under mask 39h, so those rows alone cannot demonstrate the mapping of bits 1 and 2. BPL 3.02 and 3.04 each contain a D0F0 E4h write with change mask 19FF0000h, which preserves the five low timing fields at that point.

For comparison, enter a hexadecimal PCI configuration dword captured for the same boot FID, FSB and CPU Interface state. If reading individual bytes, E4h is the least significant byte. The view masks the value with 000075BFh and reports differing delay fields. A 16 18 ending predicts 3016h under this mask. Keep later overrides disabled when collecting evidence. Readbacks can reflect firmware adjustments. The tool does not write hardware or convert the estimates into firmware edits.

## Interactive extension builder

The extension keeps 22 scrolling rows inside an 80-column frame. The left side shows up to 27 label characters and 22 option characters. **Item Help** shows the full selected label and up to 16 wrapped lines. Enter opens the full 30-character options. The editor preserves the complete help text even when it exceeds the visible area.

Regular Award pages use the same decoding and preview rules for settings with register writes. Reapply **Current values** to upgrade an older display. Native pages share a 211-byte E000 formatter, with an 18-byte descriptor per reading and one copy of each unique label table.

Award uses F000 offsets for the item lists and near calls. The dispatcher calls the verified Award guard before entering E000. In a verified extra range the F000 block takes 50 bytes for one reading and 8 more per additional reading, before any links or inherited list entries. The allocator keeps 16 zero bytes after the records and two before the Phoenix header. In the compact five-record layout, two new settings with inline readings fit on an existing page. In the four-record layout, one fits. A submenu or separate display line costs another 25 bytes. Removing the readings restores the space.

Run the integration modes `native` and `native-standard` to test both layouts. Set `NF2_LIVE_TEST` to the absolute path of `Tests/test_award_live.py` with Keystone and Unicorn available to Python to execute the saved entry points, including the guard failure path. The tests substitute the PCI inputs and BIOS printer. Hardware behavior remains unverified.

On an extension page choose **Page → Current values** or use **Current values** in the preview. The BIOS reads the first contiguous field of the first write on each enabled visible row and restores the PCI address selector. The reading reflects the running configuration even when the pending option is Auto. Examples include `(3120) [Auto]`, `(Disabled) [Auto]` and `(2T) [Auto]`. The desktop preview reserves the expected width with question marks.

The builder reverses absolute writes using the lookup table, multiplier and mask. Auto is skipped. Direct numeric values and cycle counts display in decimal. Shared reverse maps refer to existing option text. Relative writes, unmatched or ambiguous encodings and labels longer than 18 characters fall back to the raw field (hexadecimal for 8, 12 or 16 bits). The choices survive saving, reopening and exporting a set. No extra CMOS bits or Award item records are required.

The Setup preview and newly built interactive extensions use the native VGA table shown in **BIOS info → Setup colors**. The renderer reads the colors on each entry, so subsequent palette edits need no extension rebuild. To update an older extension with fixed colors, open **Manage set** and choose **Validate and apply** once. If the table cannot be verified, the builder embeds default colors for the detected menu style. The preview displays the foreground and background without simulating VGA blink.

Select an extension setting in the editor or preview. Insert toggles a blank line above it. Ctrl+Minus toggles the Award sub-item mark (─). Both are visual only and travel with the setting in the BIOS and exported sets. Each blank line uses one of the 22 visible rows and scrolls with its setting. The two flags use existing descriptor bits and require no extra CMOS space.

In the extension grid, Ctrl+click or Shift+click selects multiple settings. Insert and Ctrl+Minus apply the opposite of the first selected setting's state in page order to the whole selection. Ctrl+Up/Down moves the selected settings one position, F3 moves them to another page and Shift+Delete removes them. Each group edit runs validation once. Edit page links separately. F2 and F8 open the single-setting editor, including its options.

Select a host page in Setup and choose **Setup extension...**. The themed editor supports one extension per image. Give it a menu label and choose **Add set to page**. Select a library set or browse for a file. Choose **Add to the page** again for each additional set. **Update matching** matches labels first, then exact CMOS fields. **Replace the page** clears only the settings on that page and preserves subpages. Use **Export set** to keep an editable copy.

Build the desktop application normally. Keep the ExtensionLab directory and Library/ROM alongside the executable. The integration uses a private Python 3 environment with Unicorn and Keystone. It falls back to Python on PATH in isolated mode. On another machine create the private environment with PowerShell.

```powershell
$envDir = Join-Path $env:LOCALAPPDATA 'NF2BiosTool/ExtensionLab'
python -m venv $envDir
& "$envDir/Scripts/python.exe" -m pip install unicorn==2.1.4 keystone-engine==0.9.2
```

Import a version 2 .nf2tweaks set or add individual choices. Export preserves the portable set, including existing write definitions. Only the generated BIOS remaps conflicting CMOS fields. The setting dialog also edits register actions and lookup values. For a numeric field, press Enter and type up to three decimal digits in the Award "Key in a DEC number" box. Backspace removes one digit. Enter with a value above the maximum clears the box. Press Enter to accept or Escape to cancel. A single control named Command Rate with Auto and 2T options and no register actions requests the experimental Command Rate hook in the generated BIOS. Preinstalled boot hooks block boot validation. If the generated actions replace an existing ISA ROM, saving requires separate confirmation. Its original functions will be lost.

**Validate and apply** exercises all-zero and first-choice settings, then connects the extension to the open image after confirmation. Choose **Add page here** on an extension page, select its parent, give the entry a label and optionally choose a set. A new [Press Enter] row opens the child page. A DUMMY label on an empty page disappears when it gains a setting or another page. Removing its last setting leaves the page and its entry intact. **Edit [Press Enter]** changes the label or moves the entire branch. These entries navigate within the extension. Native Award pages retain their own page IDs.

To edit on a different PC, open the saved BIOS with the tool and select the extension in the page tree. The tool reads the embedded menu, its NF2SETUP.BIN register table and matching boot hooks. It checks the existing launcher and language boundaries before rebuilding the extension in place. No local project file is required. Earlier images did not store help text or distinguish numeric fields from lists of numbers. Those values reopen as choices. Keep an original backup for recovery, including any ISA ROM replaced by the extension.

Select the extension under its host in the page tree and choose **Preview extension**. The page looks and works like a stock Award page. The BIOS header and the key help lines come from the host page. Row 1 shows the page title, or the tab bar in tabbed mode, and the right column shows Item Help with the Menu Level arrows. Up and Down select a setting and wrap around. +/- or PgUp/PgDn change its value. Enter opens the centred option list (Up/Down, PgUp/PgDn, Home/End, Enter to accept, Escape to cancel), the number box or a subpage. Escape goes back one level and keeps the values. At the top level it returns to the host page. F5 restores the values the page opened with. F6, F7 and F10 close the page and pass the key to Award, which asks its own question on the host page. In tabbed mode, Left and Right switch tabs on the tab level. On hardware, use Award Save & Exit to persist the values. Preview choices stay in simulated CMOS. Extensions built before the Award-style page keep their old keys until rebuilt: Left/Right change a value, F5 stages and Escape discards.

Existing CMOS bits may activate settings on the first boot. Keep a recovery method ready.

The renderer supports up to 255 settings and subpage links combined, with 18 rows visible at once. Scrolling advances one row at a time. Actual capacity depends on language space, compressed image size, CMOS availability and action tables. Labels are printable ASCII. Fields use contiguous single-byte masks in 40h–79h. Hidden options and show-only fields are rejected. The callback and launcher use 76 F000 bytes. The language tail carries a 4000-byte area that holds the host page while the extension is open, field descriptors, the title row and fixed texts, option text and the assembled 16-bit renderer. This assumes writable and executable language RAM for the whole session. The renderer uses SS:[BP+index], following the CMOS read loop in W1554AVWv10 SETUP.ASM around 4392. The lab checks the compiled loop signature and simulates its buffer. Code-only CMOS users remain undetectable.

### What the test covers

The Python harness executes the scanner, Enter handler and extension callback. It starts the save phase at the result of Award's confirmation prompt, checks Escape and No for no CMOS writes, then runs Yes through the POST guard, board callbacks and Save_All_Cmos to the cleanup boundary. It models A20, RAM, flash and CMOS ports, supplies a ready controller status and stubs other peripherals. It verifies checksums, requested fields and the difference from an Auto save. Some boards set independent bits at save time.

The helper rebuilds a private copy with the requested actions, reopens it and runs the option ROM and applicable boot sites using the virtual saved bytes. It checks ordered PCI addresses, values and resulting registers against the field model. Early writes and Command Rate are exercised at both sites as separate stages. These are isolated simulations, not continuous power-on tests. The confirmation UI, final reset, real chipset responses, physical persistence, language RAM lifetime and hardware boot remain unverified.

To reproduce the interactive regression, substitute a .nf2tweaks file for the text page in the command below. Test the X1 memory set, Tests\MemoryCommandRate.nf2tweaks and the S2K bus set separately. The packaged helper can also be used instead of compiling the standalone copy.

## Read-only page lab

Run from the application source directory with Roslyn csc on PATH and Python with Unicorn 2 installed.

```powershell
csc /langversion:7.3 /r:System.Xml.Linq.dll /define:AWARD_PAGE_LAB /out:"$env:TEMP/lab.exe" Core/*.cs Tests/AwardPageLab.cs
python Tests/AwardPageLab.py "$env:TEMP/lab.exe" Tests/ExtensionDemo.nf2page "path/to/board.bin" auto
```

Replace auto with a host page number for explicit placement. Additional BIOS and host pairs can follow. A page is plain text with a title up to 30 characters and 1–19 lines up to 74 characters each, all printable ASCII. The examples are static labels. Auto selects a candidate host from parsed rows. Actual reachability and visibility depend on firmware state.

The lab rebuilds and reopens the image in memory. A 25-byte launcher with no native page target, a 12-byte $SpeCR list and a 68-byte near routine consume 105 bytes of the relocation area. The routine temporarily exchanges 4000 bytes at the end of the loaded language data with the VGA screen. This assumes writable language RAM, an 80×25 color text screen and BIOS keyboard services. The language module carries the imported page, avoiding a separate decompressor. The prototype occupies space the production allocator does not track. Never use these intermediate modules as editor inputs.

The Python harness preloads the modules, models Setup scratch memory, supplies the selected item and emulates INT 10h mode queries and INT 16h keyboard reads. It executes the image's list scanner twice with and without the new marker, compares actions, then executes the Enter handler and callback. It checks a non-Enter key, unsupported video mode, repeated entry, ignored keys, Escape, stack balance and restoration of the parent screen and language data. It does not execute POST, navigate to the launcher, test physical VGA or verify CMOS handling. Only use trusted local firmware.

Compile Tests/AwardSpaceProbe.cs alongside Core/*.cs with AWARD_SPACE_PROBE defined and System.Xml.Linq referenced. Pass individual BIOS paths to run in-memory rebuilds or a directory to inventory its top-level *.rom files. The probe never saves a firmware image. Inventory fields are filename, editor mode, empty ranges, module headroom in bytes, SETUP0 loader matches, old text-loader matches, item segment access matches, item count, F000 Enter signatures and extension Enter signatures. Unreadable images go to stderr and produce a nonzero exit.

## What fits

Of 334 local files, 325 yielded setup records. The editor reported 284 ordinary layouts, 7 extra-range layouts, 31 limited layouts and 3 already prepared. Of the 31 limited layouts, 27 had no empty range. All 325 had the old text-load pattern, zero tested SETUP0 loader and segment-access patterns, 4–6 F000 $SpeCR signatures and one in awardext. These are byte signatures, not proof of executable paths. The sample includes related variants.

Adding a 16-byte header and 64 copied records as type 40B5h, rebuilding and reopening preserved the payload, system BIOS, language and awardext. Net space costs were 675 bytes on B72, 727 on B72c, 742 on NF7 D27 and 757 on ASUS ED55 A6. These are compression examples. The copied records are duplicates and never become active. The module ID is for the storage experiment only.

## MSI F000 audit

Both B72 variants have 253 parsed items and two empty range entries. A spare pair of pointers supplies no storage. Offsets below refer to the uncompressed system BIOS F000 segment unless otherwise stated.

| Candidate | Reason to exclude |
| --- | --- |
| 4CE7–4D26 | Address loaded at 4D27 and in the E000 half at E841h (operand). |
| 762F–764F | Overlaps the ACPI root pointer starting at 7620. ACPI.ASM 825 onward defines fields populated during POST. |
| 78C4–78FF | Indexed accesses in the E000 half at C6CE and awardext at 1A91. |
| 9644–969F | Indexed bases 9650 and 9690 in routines near 97F4 and 991A. |
| 971F–97C3 | Adjacent to the IDE port table. Code references 9720, 97A0 and 97B4, including indexed accesses. |
| DCEC–DD04 and EF0B–EF25 | Exactly one record each with no margin. Ownership unresolved. |
| DEB7–DED0 and DF81–DFFF | PCI routing header and length word. The existing packed mode already uses DF82 onward. |
| E0C0–E10F | Message and checksum area in ATORGS.ASM 1298–1319. The stock B72 checksum convention does not match B72c. |
| E476–E53E | awardext loads ES=F000 and DI=E476 at 00B2 before memory-size calculations. Treat as live workspace. |

Moving a table into flash alone cannot replace a writable RAM buffer. Reclaiming the IDE or memory-map workspaces would require tracing all readers, writers and shadow changes. Avoid a general fill-byte allocator.

## Separate page design

The W1554AVWv10 references below are source landmarks. Binary offsets must be rediscovered per image.

1. Use one normal record for a launcher. SETUP.ASM 7488–7512 and 10962–11006 identify $SpeCR and X_Special_Enter. On both MSI images F000:0418 holds six pairs, including 0534 → 06CD. These are occupied. Preserve existing actions. A new list needs space, must be inside the actual scanner boundaries and must survive subsequent relocation. Validate the callback convention and return path before inserting one.
2. Keep custom records outside the native range table. Its offsets address F000. The dispatch path in SETUP.ASM 11848–11884 uses an F000 call, so a separate payload still needs a reachable entry point. Confirm which registers and stack values must be preserved. Never treat a segment-relative callback as a far pointer.
3. Use a separate renderer and edit the same temporary settings buffer as Setup. Trace how stock settings handle defaults, Escape, save, checksums and reboot. Test that cancelling leaves persisted values unchanged and that stock settings never alias new fields. Native actions that iterate F000 ranges will miss external records.
4. Prove a safe loader and RAM lifetime first. PINT10.ASM 1546–1555 and E0POST.ASM 2985 load native items before CMOS processing. COMMON.EQU 869–876 moves language data to 2800h. The tested older images use 2000h for text, so copying the newer item destination would overwrite it. Do not assume the POST decompressor remains callable in Setup.

The first runtime experiment should be a read-only page returning to its parent under emulation with memory tracing. Check classic and tabbed layouts, cold and warm starts, and both MSI variants before enabling writes. No patched BIOS was produced.
