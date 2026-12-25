# Award setup record reuse

Use **Make room** on the unprepared image. Prefer ordinary relocation when there is space. On constrained layouts the editor can offer experimental reuse of hidden lines. An extra range can hold menu entries and settings. Reused slots can hold settings on existing pages only. A submenu needs one general record.

## What the evidence supports

The [November 2019 HWBOT discussion](https://community.hwbot.org/topic/187148-a7n8x-e-deluxe-as-an-alternative-for-socket-462/page/8/) describes assigning new strings, options and CMOS fields to five unused items. The register programming is separate. The supplied Delta2 B72 ED55 mod uses F000 offsets 05E3h, 05FCh, 0615h, 062Eh and 0647h for tRC, tRFC, tREF, DIMM Drive Strength and DIMM Slew Rate. The start and end words still identify the same subrange. The image also contains an ISA ROM and other firmware edits. This comparison does not establish hardware safety.

The older Award source in bios_src/BIOS/via580/bsetup.inc defines a 25-byte MENUITEM. Use the actual field definitions and consumers in setup.asm when reading it. Some adjacent comments disagree with the constants. The high byte includes numeric format and digit-count bits. For example, 03h and 0Bh correspond to two- and three-digit input in the observed images. A field at +04h containing FFFFh alone is insufficient evidence of an unused item. The old source describes X/Y at +11h, where these images encode page and row. Do not transplant the entire older flag map into 6.00PG.

BIOS Disassembly Ninjutsu Uncovered (PDF pages 209–223 and 508–509) provides context on Award tools, POST changes and version-specific repacking. It does not validate a general operation to detach arbitrary stock settings.

## Can an existing setting be disconnected?

In the older Award source, CT_TABLE.ASM checks CtReg against -1 before programming a register (around lines 280 and 455). The decompressed Award extensions also contain two checks for FFFFh at record offset +04h (`8B 4F 04 83 F9 FF 74`). The offsets below are module offsets, not flash addresses.

| Image | First check | Second check | Items with FFFFh and real CMOS storage |
| --- | --- | --- | --- |
| NF7 D27 | C471h | C547h | 71 |
| MSI B72 | B6D1h | B7A7h | 67 |
| MSI B72c | B6D1h | B7A7h | 76 |
| ASUS ED55 A6 | AFB1h | B087h | 50 |

Setting +04h to FFFFh can bypass that programming path while leaving POST code, shared CMOS bits, defaults and option ROM consumers intact. The [HWBOT discussion about rearranging items](https://community.hwbot.org/topic/187148-a7n8x-e-deluxe-as-an-alternative-for-socket-462/page/10/) does not establish that the old storage is free. Before repurposing a named item, trace its original register writes and all readers of its CMOS bits, including boot paths outside Setup. Preserve the old defaults and storage for any remaining consumers. The editor keeps these records out of automatic allocation.

## ROMSIP interpretation

The [HWBOT multiplier table](https://community.hwbot.org/topic/187148-a7n8x-e-deluxe-as-an-alternative-for-socket-462/page/2/) gives a nominal low-FID order for the sixteen eight-byte entries at 80h–FFh. High multiplier aliases depend on the CPU. The four FSB bytes at 0Ch–0Fh vary even within a single table on some images. Do not infer the CPU Interface mode or a fixed frequency from table number. Copying an entry leaves the rest of the table untouched. A full table copy preserves the destination signature and all four FSB bytes.

## Regression checks

ImageRegression.cs accepts the original B72 as argument five, the populated Delta2 B72 as argument six and optional constrained layouts after that. The tests exercise reference exclusion, saving, reopening, editing, removing and restoring original bytes. Keep the matching setup language module with the system BIOS. It carries the original slot records and their CRC. Replacing it independently can lose the restoration data.

Static reference checks cannot rule out indirect firmware access. A successful image rebuild does not verify POST, persistence or hardware register behavior.
