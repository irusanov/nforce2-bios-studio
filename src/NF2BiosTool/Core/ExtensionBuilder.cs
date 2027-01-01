using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Builds a Setup extension (launcher record, callback stub, page data with the pre-assembled renderer, defaults
    /// records) into a copy of an Award image, and installs and checks its register writes. ExtensionLab runs the result
    /// in the x86 emulator before the app accepts it. The Python lab in Tests calls the same code through AwardPageLab.exe.
    /// </summary>
    public static class ExtensionBuilder
    {
        public sealed class BuildOutput
        {
            public int Launcher, Callback, Data, Host;
            public byte[] System, Ext, Language, PageModule;
            public bool Tabbed;
            public int PaletteAt = -1, ValueRole = 1;
            public byte[] Palette;
            /// <summary>Settings moved to free CMOS bits because their slots clash with the BIOS.</summary>
            public List<string> Messages = new List<string>();
        }

        public sealed class BootOutput
        {
            public byte[] Image;
            /// <summary>The option ROM replaced an existing ISA ROM.</summary>
            public bool Replaced;
            /// <summary>SHA-256 of the system BIOS, awardext and _EN_CODE.BIN in the final image (3 x 32 bytes).</summary>
            public byte[] Hashes;
            public string Report;
        }

        /// <summary>Builds the extension of set (or a text page) on host (-1 = choose) into a copy of image.</summary>
        public static BuildOutput Build(byte[] image, TweakSet set, string[] textPage, int host)
        {
            BootOutput unused;
            var source = TweaksMenu.PageModuleSource;   // Run points it at its own copy of the image
            var layout = LayoutFormat.Current;
            try { return Run(image, set, textPage, host, null, null, 0, out unused); }
            finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = layout; }
        }

        /// <summary>Builds the extension, installs its register writes (option ROM from template, Command Rate and early
        /// hooks) and checks them with the saved CMOS. isaTarget 0 = the previous extension ROM's slot or a free one.</summary>
        public static BootOutput Boot(byte[] image, TweakSet set, int host, byte[] cmos, byte[] template, ushort isaTarget)
        {
            if (set == null || cmos == null || template == null) throw new ArgumentNullException();
            BootOutput boot;
            var source = TweaksMenu.PageModuleSource;
            var layout = LayoutFormat.Current;
            try { Run(image, set, null, host, cmos, template, isaTarget, out boot); }
            finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = layout; }
            return boot;
        }

        internal const int F = 65536;
        internal static void Word(byte[] b, int p, int v)
        {
            b[p] = (byte)v;
            b[p + 1] = (byte)(v >> 8);
        }

        internal static byte[] Import(string[] lines, out string title)
        {
            if (lines.Length < 2 || lines.Length > 20 || lines[0].Trim().Length == 0 ||
                lines[0].Length > 30 || lines.Any(l => l.Length > 74 || l.Any(c => c < 32 || c > 126)))
                throw new InvalidDataException("Expected a 1-30 character title and 1-19 lines of up to 74 printable ASCII characters.");
            title = lines[0].Trim();
            var screen = new byte[4000];
            for (int row = 0; row < 25; ++row)
            {
                string s = row == 0 ? new string(' ', (80 - title.Length) / 2) + title :
                    row == 24 ? "   Esc  Return to Setup" :
                    row >= 3 && row - 2 < lines.Length ? "   " + lines[row - 2] : "";
                for (int col = 0; col < 80; ++col)
                    Word(screen, 160 * row + 2 * col, (row == 0 || row == 24 ? 0x7000 : 0x1F00) |
                        (col < s.Length ? s[col] : ' '));
            }
            return screen;
        }

        // Near callback. Save flags, DS, ES and registers. Check mode 3 (bit 7, no clear, ignored), 80 columns, page 0.
        // Swap 2000 words between the loaded page and B800:0, wait for Esc, then undo the swap.
        // STC tells Award the key was consumed. The caller supplies the far return bridge.
        internal static byte[] Renderer(int screen)
        {
            byte[] code = {
                0x9c,0x1e,0x06,0x60, 0xb4,0x0f,0xcd,0x10,0xd0,0xe0,0x08,0xfc,0x3d,0x06,0x50,0x75,0x2d,
                0x68,0x00,0x20,0x1f, 0x68,0x00,0xb8,0x07, 0xba,0x02,0x00,
                0xfc,0xbe,0,0, 0x31,0xff,0xb9,0xd0,0x07,
                0xad,0x26,0x87,0x05,0x89,0x44,0xfe,0xaf,0xe2,0xf6,
                0x4a,0x74,0x0c,0x60,0x30,0xe4,0xcd,0x16,0x3c,0x1b,0x75,0xf8,0x61,0xeb,0xde,
                0x61,0x07,0x1f,0x9d,0xf9,0xc3
            };
            Word(code, 30, screen);
            return code;
        }


        // paletteAt: the BIOS's setup colour table (F000 offset, or -1); palette: its colours; valueRole: the value colour role.
        /// <summary>Whether the page shows a running value that comes from the ROMSIP table in the flash chip.</summary>
        private static bool CurrentFromRomsip(TweakSetting x)
        {
            var live = x.ShowsCurrent ? LiveValues.ExtensionField(x) : null;
            return live != null && NftAction.IsRomsipAddress(live.PciAddress);
        }

        // flashRead: the BIOS's flash read routine (null = not found), needed for values shown from the ROMSIP table.
        internal static byte[] Controls(TweakSet set, string title, int data, bool tabbed, int paletteAt, int valueRole, byte[] palette, FlashReader flashRead, out byte[] stub)
        {
            if (tabbed) set.PrepareTabs();
            var pages = new List<string> { "" };
            foreach (string declared in set.ExtensionPages.Concat(set.Settings.Select(x => x.ExtensionPage)).Where(x => x.Length > 0))
            {
                string path = "";
                foreach (string part in declared.Split('/'))
                {
                    if (string.IsNullOrWhiteSpace(part) || part.Length > 41 || part.Any(c => c < 32 || c > 126))
                        throw new InvalidDataException("Invalid extension subpage name.");
                    path = path.Length == 0 ? part : path + "/" + part;
                    if (!pages.Contains(path)) pages.Add(path);
                    if (pages.Count > 255) throw new InvalidDataException("Too many subpages.");
                }
            }
            var empty = pages.Where(path => !set.Settings.Any(x => x.ExtensionPage == path) &&
                !pages.Any(other => other != path && (path == "" || other.StartsWith(path + "/", StringComparison.Ordinal)))).ToList();
            int n = set.Settings.Count + pages.Count - 1 + empty.Count;
            if (n > 255) throw new InvalidDataException("An extension holds up to 255 settings and subpage links combined.");
            var buffer = new byte[65535];
            var maps = new Dictionary<string, int>();
            // Header: count, signature, runtime top pointer. Each page is a contiguous
            // run. Link rows use a zero mask and never participate in CMOS writes.
            // The 4000 bytes before the table stay zero: the renderer keeps the host page there while it runs.
            // The fixed strings follow the descriptors: the title row (80), then the help and pop-up texts.
            int table = 4000, strings = table + 6 + 16 * n, next = strings + 80 + SetupScreen.ExtensionStrings.Length + 240;
            Encoding.ASCII.GetBytes(SetupScreen.ExtensionStrings + SetupScreen.ExtensionFooter(tabbed)).CopyTo(buffer, strings + 80);
            Word(buffer, table, n);
            Word(buffer, table + 2, 0x584e);
            // Initial value of the runtime scroll pointer is available on disk.
            Word(buffer, table + 4, (int)set.Layout | (tabbed ? 4 : 0) | SetupScreen.ExtensionAwardStyle);
            var rows = new List<TweakSetting>();
            var links = new Dictionary<string, int>();
            foreach (var path in pages)
            {
                int first = table + 6 + 16 * rows.Count;
                int parent = path == "" ? 0 : links[path];
                if (parent != 0) Word(buffer, parent + 12, data + first);
                rows.AddRange(set.Settings.Where(x => x.ExtensionPage == path));
                if (empty.Contains(path))
                {
                    buffer[table + 6 + 16 * rows.Count + 7] |= 4;
                    var dummy = new TweakSetting();
                    dummy.Item.Name = TweaksMenu.PlaceholderLabel;
                    rows.Add(dummy);
                }
                string prefix = path == "" ? "" : path + "/";
                foreach (var child in pages.Where(x => x.Length > prefix.Length && x.StartsWith(prefix, StringComparison.Ordinal) && x.IndexOf('/', prefix.Length) < 0))
                {
                    links[child] = table + 6 + 16 * rows.Count;
                    var link = new TweakSetting();
                    link.Item.Name = child.Substring(prefix.Length);
                    rows.Add(link);
                }
                int last = table + 6 + 16 * (rows.Count - 1);
                buffer[first + 7] |= 1;
                buffer[last + 7] |= 2;
                for (int p = first; p <= last; p += 16) Word(buffer, p + 10, parent == 0 ? 0 : data + parent);
            }
            Action<string> titleRow = text =>
            {
                for (int j = 0; j < 80; j++) buffer[strings + j] = (byte)(j < text.Length ? text[j] : ' ');
            };
            // Row 1 as Award draws it: the page title centred, or the tab bar (tabs one column apart).
            string name = new string(title.Select(c => c >= 32 && c <= 126 ? c : '?').Take(78).ToArray());
            titleRow(new string(' ', (80 - name.Length) / 2) + name);
            if (tabbed)
            {
                string bar = " ";
                foreach (var tab in pages.Where(x => x.Length > 0 && !x.Contains("/")))
                {
                    int p = links[tab];
                    if (bar.Length + tab.Length + 2 > 79)
                        throw new InvalidDataException("The tab bar is full. Shorten the tab labels or use a subpage.");
                    buffer[p] = (byte)bar.Length;
                    buffer[p + 2] = (byte)(tab.Length + 2);
                    bar += " " + tab + "  ";
                }
                titleRow(bar);
            }
            for (int i = 0; i < n; i++)
            {
                var setting = rows[i];
                var item = setting.Item;
                int p = table + 6 + 16 * i, mask = item.CmosMask, shift = 0;
                // Tab labels already live in the VGA template. Their links need
                // only the descriptor, with no second label or option string.
                if (tabbed && buffer[p + 10] == 0 && buffer[p + 11] == 0) continue;
                if (item.Name.Length > 41 || item.Name.Any(c => c < 32 || c > 126))
                    throw new InvalidDataException("Use printable labels of up to 41 characters.");
                var help = Encoding.UTF8.GetBytes(item.Help ?? "");
                var lengths = SetupScreen.HelpLengths(help).ToArray();
                var live = setting.ShowsCurrent ? LiveValues.ExtensionField(setting) : null;
                if (setting.ExtensionCurrent && live == null) throw new InvalidDataException("No register field for " + item.Name);
                byte[] map = null;
                byte format = live == null ? (byte)0 : LiveValues.CurrentFormat(setting, live, out map);
                int mapAddress = 0;
                if (map != null)
                {
                    string key = Convert.ToBase64String(map);
                    if (!maps.TryGetValue(key, out mapAddress))
                    {
                        if (data + next + map.Length > 65535) throw new InvalidDataException("Current values exceed available language space.");
                        maps[key] = mapAddress = data + next;
                        map.CopyTo(buffer, next);
                        next += map.Length;
                    }
                }
                if (data + next + 71 + (live == null ? 0 : map == null ? 8 : 10) + (help.Length == 0 ? 0 : help.Length + 3 + lengths.Length) > 65535)
                    throw new InvalidDataException("Extension exceeds available language space.");
                // a label line (no CMOS field) is drawn like a show-only line and never holds the cursor
                bool labelLine = setting.IsLabelLine && set.Settings.Contains(setting);   // links and DUMMY rows are not in the set
                if (labelLine) buffer[p + 7] |= 4;
                if (labelLine && setting.Status == TweaksMenu.ItemStatus.Hidden) buffer[p + 2] |= 0x10;
                if (item.KeyInMax > 0) buffer[p + 7] |= 8;
                if (setting.BlankLineAbove == true) buffer[p + 7] |= 32;
                if (setting.SubItem == true) buffer[p + 7] |= 64;
                if (help.Length > 0)
                {
                    buffer[p + 7] |= 16;
                    help.CopyTo(buffer, next);
                    next += help.Length;
                    Word(buffer, next, help.Length);
                    next += 2;
                }
                Word(buffer, p + 8, data + next);
                Encoding.ASCII.GetBytes(item.Name.PadRight(41)).CopyTo(buffer, next);
                next += 41;
                if (live != null)
                {
                    buffer[p + 7] |= 128;
                    BitConverter.GetBytes(live.PciAddress).CopyTo(buffer, next);
                    Word(buffer, next + 4, live.Mask);
                    buffer[next + 6] = (byte)live.Shift;
                    buffer[next + 7] = format;
                    next += 8;
                    if (map != null) { Word(buffer, next, mapAddress); next += 2; }
                }
                if (help.Length > 0)
                {
                    foreach (int length in lengths) buffer[next++] = (byte)length;
                    buffer[next++] = 0;
                }
                Word(buffer, p + 4, data + next);
                if ((buffer[p + 7] & 4) != 0)
                {
                    Encoding.ASCII.GetBytes(new string(' ', 30)).CopyTo(buffer, next);
                    next += 30;
                    continue;
                }
                if (buffer[p + 12] != 0 || buffer[p + 13] != 0)
                {
                    Encoding.ASCII.GetBytes("[Press Enter]".PadRight(30)).CopyTo(buffer, next);
                    next += 30;
                    continue;
                }
                // 80h and up: the upper CMOS bank (checked against the BIOS in Run); the page addresses SS:[BP+index].
                if (mask <= 0 || mask > 255 || item.CmosIndex < 0x40 || (item.CmosIndex > 0x79 && item.CmosIndex < 0x80) || item.CmosIndex > 0xEF)
                    throw new InvalidDataException("Expected a single CMOS field in 40h-79h or the upper CMOS bank.");
                while ((mask & 1) == 0) { shift++; mask >>= 1; }
                int max = item.KeyInMax > 0 ? item.KeyInMax : item.Options.Count - 1;
                // Removing the last ROMSIP profile leaves a reusable Auto-only selector.
                if ((mask & (mask + 1)) != 0 || max < 0 || (max == 0 && item.Options[0] != "Auto") || max > mask)
                    throw new InvalidDataException("Unsupported range or field mask for " + item.Name);
                // +2: bits 0-2 shift, 08h show-only, 10h hidden, 20h visible-option list after the option texts
                var status = setting.Status.GetValueOrDefault();
                var visible = item.KeyInMax == 0 && setting.HiddenOptions != null && setting.HiddenOptions.Any(h => h)
                    ? Enumerable.Range(0, max + 1).Where(k => k >= setting.HiddenOptions.Count || !setting.HiddenOptions[k]).ToList() : null;
                if (visible != null && visible.Count == 0) throw new InvalidDataException("Every option of " + item.Name + " is hidden.");
                buffer[p] = (byte)item.CmosIndex;
                buffer[p + 1] = (byte)item.CmosMask;
                buffer[p + 2] = (byte)(shift | (status == TweaksMenu.ItemStatus.ShowOnly ? 8 : 0) | (status == TweaksMenu.ItemStatus.Hidden ? 0x10 : 0) |
                    (visible != null ? 0x20 : 0));
                if (item.KeyInMax > 0 && item.KeyInHex) buffer[p + 2] |= 0x40;
                buffer[p + 3] = (byte)max;
                if (item.KeyInMax > 0)
                {
                    Word(buffer, p + 4, 0);
                    continue;
                }
                Word(buffer, p + 4, data + next);
                for (int k = 0; k <= max + 1; k++)
                {
                    string text = k > max ? "(unassigned)" : item.Options[k];
                    if (text.Length > 30 || text.Any(c => c < 32 || c > 126) || data + next + 30 > 65535)
                        throw new InvalidDataException("Option text or total page size exceeds available space.");
                    Encoding.ASCII.GetBytes(text.PadRight(30)).CopyTo(buffer, next);
                    next += 30;
                }
                if (visible != null)
                {
                    if (data + next + 1 + visible.Count > 65535) throw new InvalidDataException("Total page size exceeds available space.");
                    buffer[next++] = (byte)visible.Count;
                    foreach (int k in visible) buffer[next++] = (byte)k;
                }
            }
            // Sub-items that depend on a parent setting: +12 parent descriptor, +14 rule (LinkKind), +15 value.
            // The renderer greys them (shown, not editable) while the parent disables them.
            var settings = new HashSet<TweakSetting>(set.Settings);
            for (int i = 0; i < n; i++)
            {
                var setting = rows[i];
                if (!settings.Contains(setting) || string.IsNullOrEmpty(setting.DependsOn)) continue;
                if (settings.Count(x => x.ExtensionPage == (setting.DependsOnPage ?? "") && x.Item.Name == setting.DependsOn) > 1)
                    throw new InvalidDataException("Ambiguous dependency on " + setting.DependsOn);
                int j = rows.FindIndex(x => x != setting && settings.Contains(x) && x.ExtensionPage == (setting.DependsOnPage ?? "") &&
                    string.Equals(x.Item.Name, setting.DependsOn, StringComparison.Ordinal));
                if (j < 0) throw new InvalidDataException("'" + setting.Item.Name + "' depends on a setting that is not in the extension: " + setting.DependsOn);
                if (setting.DependsValue < 0 || setting.DependsValue > 255 || (int)setting.DependsKind < 0 || (int)setting.DependsKind > 3)
                    throw new InvalidDataException("Bad parent rule for " + setting.Item.Name);
                int p = table + 6 + 16 * i;
                Word(buffer, p + SubItemGates.ExtensionParentAt, data + table + 6 + 16 * j);
                buffer[p + SubItemGates.ExtensionKindAt] = (byte)setting.DependsKind;
                buffer[p + SubItemGates.ExtensionValueAt] = (byte)setting.DependsValue;
            }
            for (int i = 0; i < n; i++)
            {
                // a loop of parents would grey nothing reliably
                int p = table + 6 + 16 * i, steps = 0;
                while (buffer[p + 1] != 0 && (buffer[p + 12] | buffer[p + 13] << 8) != 0)
                {
                    p = (buffer[p + 12] | buffer[p + 13] << 8) - data;
                    if (++steps > 8) throw new InvalidDataException("Settings depend on each other in a loop, or more than 8 levels deep: " + rows[i].Item.Name);
                }
            }
            // The pre-assembled renderer reads its colours from the BIOS's F000 table, or from a copy just before it.
            {
                if (paletteAt < 0)
                {
                    if (data + next + 8 > 65535) throw new InvalidDataException("Insufficient space for the page data.");
                    palette.Take(8).ToArray().CopyTo(buffer, next);
                }
                int palette0 = data + next;
                if (paletteAt < 0) next += 8;
                var body = ExtensionRenderer.Build(tabbed, paletteAt >= 0 ? 0xF000 : 0x2000, paletteAt >= 0 ? paletteAt : palette0, valueRole, flashRead);
                if (body.Length > TweaksMenu.ExtensionRendererLimit || data + next + body.Length > 65535)
                    throw new InvalidDataException("Insufficient space for the page data.");
                body.CopyTo(buffer, next);
                stub = new byte[] {
                    0x9c,0x1e,0x06,0x60,0xb4,0x0f,0xcd,0x10,0xd0,0xe0,0x08,0xfc,0x3d,6,0x50,0x75,0x10,
                    0x68,0,0x20,0x1f,0x68,0,0xb8,7,0xbe,0,0,0x9a,0,0,0,0x20,
                    0x61,7,0x1f,0x9d,0x90,0xc3 };
                Word(stub, 26, data + table);
                Word(stub, 29, data + next);
                return buffer.Take(next + body.Length).ToArray();
            }
        }

        internal static BootOutput VerifyBoot(AwardBios bios, TweakSet set, byte[] cmos, byte[] template, ushort previousSlot, ushort isaTarget, bool restoreCommandRate = false)
        {
            var native = bios.EarlyHookInfo;
            var originalCr = bios.CommandRateHookInfo;
            bool keepCr = originalCr.State == CommandRateHook.HookState.Applied;
            foreach (var row in set.Settings.Where(x => !x.IsLabelLine))
            {
                var item = row.Item;
                if ((keepCr && originalCr.CmosIndex == item.CmosIndex && (originalCr.CmosBit & item.CmosMask) != 0) ||
                    (native.State == EarlyHook.HookState.Applied && native.Fields.Any(f =>
                        f.CmosIndex == item.CmosIndex && (f.CmosMask & item.CmosMask) != 0)))
                    throw new InvalidDataException(item.Name + " overlaps an existing boot hook. Choose other CMOS bits.");
            }
            var log = new List<string>();
            var table = NftRom.Parse(template);
            table.Fields.Clear();
            var bank = UpperCmos.Detect(bios.SystemModule.GetData());
            table.UpperFirst = bank.Applied ? bank.First : -1;
            table.UpperCheck = bank.Applied ? bank.Check : -1;
            // Moving a menu item between pages must not reorder register writes.
            foreach (var setting in set.Settings.Where(x => !x.IsLabelLine).OrderBy(x => x.ExtensionWriteOrder))
            {
                var item = setting.Item;
                table.SetField(-1, -1, item.CmosIndex, item.CmosMask, setting.Writes, setting.Lut, setting.Relative, setting.Early);
            }
            var cr = set.Settings.SingleOrDefault(t => t.IsCommandRate);
            // Sub-items keep their CMOS value, but their registers are skipped while the parent disables them.
            SubItemGates.Read(bios.SystemModule.GetData(), bios.Modules.Single(m => m.TypeId == 0x4029).GetData(),
                bios.Modules.Single(m => m.TypeId == 0x407F).GetData()).Assign(table.Fields);
            // Native fields already carry their conditions. Preserve their order and
            // append extension writes after them, without copying early fields to ISA.
            if (native.State == EarlyHook.HookState.Applied)
                table.Fields.InsertRange(0, native.Fields.Select(f => { var copy = f.Clone(); copy.Early = true; return copy; }));
            var errors = table.Validate().Where(NftRom.IsError).ToList();
            if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));
            AwardModule replaced = null;
            if (table.RomFields.Any())
            {
                if (isaTarget == 0 && bios.UsesLateHook)
                {
                    bios.AddWriteTable(table.Build(), "NF2SETUP.BIN", previousSlot);
                    log.Add("Extension register writes staged without reserving an ISA slot.");
                }
                else
                {
                ushort slot = previousSlot;
                if (slot == 0) slot = isaTarget;
                if (slot == 0) slot = bios.FreeIsaSlot;
                if (slot == 0) throw new InvalidOperationException("No free ISA slot. Select a ROM to replace.");
                replaced = bios.IsaModules.SingleOrDefault(m => m.TypeId == slot);
                if (replaced != null)
                    log.Add("This build replaces the existing ISA ROM (" + replaced.Name.TrimEnd('\0') + "). Its original functions will be lost.");
                bios.InstallIsa(slot, table.Build(), "NF2SETUP.BIN", replaced != null);
                log.Add($"Extension ROM in slot {slot:X4}h.");
                }
            }
            if (restoreCommandRate && cr != null) bios.SetCommandRateHook(true, cr.Item.CmosIndex, cr.Item.CmosMask);
            if (table.EarlyFields.Count > 0) bios.SyncEarlyWrites(table, bios.SystemModule.GetData(), false);
            set.RestoreProfiles(bios, log);
            var image = bios.Build(null);
            var reopened = AwardBios.Load(image);
            if (keepCr || (restoreCommandRate && cr != null))
            {
                var hook = reopened.CommandRateHookInfo;
                if (hook.State != CommandRateHook.HookState.Applied || hook.Sites.Count != 2 ||
                    hook.CmosIndex != (keepCr ? originalCr.CmosIndex : cr.Item.CmosIndex) ||
                    hook.CmosBit != (keepCr ? originalCr.CmosBit : cr.Item.CmosMask) ||
                    (keepCr && (hook.TwoTFirst != originalCr.TwoTFirst || !hook.Sites.Zip(originalCr.Sites,
                        (a,b) => NftGate.SameList(a.Conditions.Gates, b.Conditions.Gates)).All(same => same))))
                    throw new InvalidDataException("Command Rate binding changed on rebuild.");
                var baseline = EarlyHook.Strip(bios.OriginalImage);
                if (keepCr) CommandRateHook.Remove(baseline);
                var error = CommandRateHook.Check(baseline, EarlyHook.Strip(image), hook.Sites,
                    hook.CmosIndex, hook.CmosBit, log, cmos);
                if (error != null) throw new InvalidDataException(error);
            }
            if (table.EarlyFields.Count > 0)
            {
                var hook = reopened.EarlyHookInfo;
                if (hook.State != EarlyHook.HookState.Applied || hook.Sites.Count == 0)
                    throw new InvalidDataException("Missing early hook after rebuild.");
                if (!EarlyHook.Serialize(hook.Fields, true).SequenceEqual(EarlyHook.Serialize(table.EarlyFields, true)))
                    throw new InvalidDataException("Early register writes or dependencies changed on rebuild.");
                var error = EarlyHook.Check(image, hook.Sites, table.EarlyFields, log, hook.GuardFirst, hook.GuardCheck, cmos);
                if (error != null) throw new InvalidDataException(error);
            }
            var late = reopened.LateHookInfo;
            if (table.RomFields.Any() && late.State == LateHook.HookState.Applied)
            {
                // Saved into the system BIOS (no ISA ROM): the extension's group must hold exactly these settings
                var mine = late.Groups.SingleOrDefault(g => string.Equals(g.Name, "NF2SETUP.BIN", StringComparison.OrdinalIgnoreCase));
                var want = NftRom.Parse(table.Build()).RomFields.ToList();
                if (mine == null || !EarlyHook.Serialize(mine.Fields, true).SequenceEqual(EarlyHook.Serialize(want, true)))
                    throw new InvalidDataException("Changed late register writes after rebuild.");
                var error = LateHook.Check(reopened.SystemModule.GetData(), late, log, cmos);
                if (error != null) throw new InvalidDataException(error);
                log.Add("Late hook verified with " + want.Sum(f => f.Actions.Count) + " register writes (no ISA ROM).");
            }
            else if (table.RomFields.Any())
            {
                var rom = reopened.ExtensionRom.GetData();
                if (!rom.SequenceEqual(table.Build())) throw new InvalidDataException("Changed option ROM after rebuild.");
                var emu = new OptionRomEmulator(new EmuOptions { Cmos = cmos, LogPortIo = false });
                // the emulator has the memory controller only; settings can write to the bridges too (latency timers)
                foreach (uint address in table.RomFields.SelectMany(f => f.Actions).Where(x => !x.IsRomsip).Select(x => x.PciAddress & 0xFFFF00).Distinct())
                {
                    int bus = (int)(address >> 16), dev = (int)(address >> 11) & 0x1F, fn = (int)(address >> 8) & 7;
                    if (!emu.PciDevices.Any(d => d.Bus == bus && d.Dev == dev && d.Fn == fn))
                        emu.PciDevices.Add(new PciDevice { Bus = bus, Dev = dev, Fn = fn, Vendor = 0x10DE, Name = "device" });
                }
                var expected = new Dictionary<uint, uint>();
                foreach (var device in emu.PciDevices)
                    for (int reg = 0; reg < 256; reg += 4)
                        expected[NftAction.MakeAddress(device.Bus, device.Dev, device.Fn, reg)] = device.ReadDword(reg);
                var addresses = new List<uint>();
                var values = new List<uint>();
                foreach (var f in table.RomFields)
                {
                    var single = f.Clone();
                    foreach (var action in f.Actions)
                    {
                        single.Actions.Clear();
                        single.Actions.Add(action);
                        EarlyHook.Model(new[] { single }, i => cmos[i], expected, addresses, table.UpperFirst, table.UpperCheck);
                        if (addresses.Count > values.Count) values.Add(expected[action.PciAddress]);
                    }
                }
                emu.Run(rom);
                if (emu.Status != EmuStatus.Returned || emu.PciWrites.Count != addresses.Count)
                    throw new InvalidDataException("Unexpected option ROM result " + emu.Status + " or PCI write count " + emu.PciWrites.Count + " (expected " + addresses.Count + ").");
                for (int i = 0; i < addresses.Count; i++)
                {
                    var access = emu.PciWrites[i];
                    var device = access.Device;
                    if (device == null || access.Size != 32 || access.Written != values[i] ||
                        NftAction.MakeAddress(device.Bus, device.Dev, device.Fn, access.Reg) != addresses[i] ||
                        device.ReadDword(access.Reg) != expected[addresses[i]])
                        throw new InvalidDataException("PCI address or final value mismatch at write " + i);
                }
                log.Add("Option ROM returned with " + addresses.Count + " verified PCI writes.");
            }
            log.AddRange(reopened.IsaWarnings());
            if ((image.Length != 524288 && image.Length != 262144) || !reopened.Build(null).SequenceEqual(image))
                throw new InvalidDataException("Final BIOS did not survive a second rebuild.");
            var result = new BootOutput
            {
                Image = image,
                Replaced = replaced != null,
                Report = log.Count == 0 ? "Controls only. No register actions declared." : string.Join(" ", log)
            };
            // Match the lab's pre-hook baseline on installs and edits. The
            // serialized result above must retain the actual flash-copy hooks.
            if (reopened.RomsipProfilesInfo.State == RomsipProfiles.HookState.Applied)
                reopened.RemoveRomsipProfiles();
            using (var hash = System.Security.Cryptography.SHA256.Create())
                result.Hashes = new[] { 0x5000, 0x407F, 0x4029 }.SelectMany(type => hash.ComputeHash(SetupBytes(reopened, (ushort)type))).ToArray();
            return result;
        }

        /// <summary>
        /// A Setup module's bytes for comparing builds: the system BIOS without the late hook (it only adds POST code) and with the
        /// splash screen switch reduced to its CMOS bit, because it can move to make room for the ROMSIP profiles.
        /// </summary>
        internal static byte[] SetupBytes(byte[] data, ushort type)
        {
            if (type != 0x5000) return data;
            data = LateHook.Strip(data);
            var splash = SplashLogo.Detect(data);
            if (!splash.HasGate) return data;
            SplashLogo.RemoveGate(data);
            return data.Concat(new[] { (byte)splash.Index, (byte)splash.Mask }).ToArray();
        }

        private static byte[] SetupBytes(AwardBios bios, ushort type) => SetupBytes(bios.Modules.Single(m => m.TypeId == type).GetData(), type);

        /// <summary>The setup colours the pre-assembled renderer uses: F000 table offset (-1 = none), value colour role, the 8 colours.</summary>
        public static Tuple<int, int, byte[]> Palette(byte[] image)
        {
            var bios = AwardBios.Load(image);
            var system = bios.SystemModule.GetData();
            var extension = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
            var language = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(extension);
            var model = SetupScreen.Load(system, language, extension);
            int address = BiosInfo.SetupColorsAt(system, extension);
            return Tuple.Create(address < 0 ? -1 : address - F, model.StockTabs ? 0 : 1, model.Palette.Take(8).ToArray());
        }

        /// <summary>Builds the extension into a copy of the image. With cmos and template, also installs its register writes
        /// (option ROM, Command Rate and early hooks) and checks them against that CMOS (boot != null).</summary>
        internal static BuildOutput Run(byte[] image, TweakSet set, string[] textPage, int host, byte[] cmos, byte[] template, ushort isaTarget, out BootOutput boot)
        {
            boot = null;
            var output = new BuildOutput();
            string title = "Advanced Tweaks";
            if (set != null) set = TweakSet.FromXml(set.ToXml());   // never change the caller's set
            else if (textPage == null) throw new ArgumentNullException("set");
            var screen = set == null ? Import(textPage, out title) : null;
            var bios = AwardBios.Load(image);
            TweaksMenu.PageModuleSource = () => bios.Modules.FirstOrDefault(m => m.TypeId == TweaksMenu.PageModuleId)?.GetData();
            var lm = bios.Modules.Single(m => m.TypeId == 0x4029);
            var xm = bios.Modules.Single(m => m.TypeId == 0x407F);
            var lang = lm.GetData().ToArray();
            var ext = xm.GetData().ToArray();
            var sys = bios.SystemModule.GetData().ToArray();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            TweaksMenu.ReleaseEmptyRange(sys);
            var initial = TweaksMenu.Detect(sys, lang);
            int paletteAt, valueRole;
            byte[] palette;
            {
                var colours = SetupScreen.Load(sys, lang, ext);
                int at = BiosInfo.SetupColorsAt(sys, ext);
                paletteAt = at < 0 ? -1 : at - F;
                valueRole = colours.StockTabs ? 0 : 1;
                palette = colours.Palette;
            }
            output.PaletteAt = paletteAt;
            output.ValueRole = valueRole;
            output.Palette = palette.Take(8).ToArray();
            bool updating = initial.ExtensionOffset >= 0;
            bool restoreCommandRate = false;
            ushort previousSlot = updating ? bios.ExtensionRom?.TypeId ?? (ushort)0 : (ushort)0;
            if (updating)
            {
                if (set == null) throw new InvalidDataException("A settings set is required to edit this extension.");
                var launch = SetupScreen.Load(sys, lang, ext).Items.Single(i => i.Offset == initial.ExtensionOffset);
                if (launch.Extension == null || (host != -1 && host != launch.Page))
                    throw new InvalidDataException("The selected page does not match the installed extension.");
                host = launch.Page;
                restoreCommandRate = TweaksMenu.DetachExtension(bios, launch, sys, ref lang);
                // Repacking removes the old extension's late group. Carry the
                // cleared launcher stub through that rebuild as well.
                bios.SystemModule.SetData(sys);
                // The page is written before its boot writes: keep the installed ROMSIP table settings until VerifyBoot sets the new ones.
                bios.KeepRomsipOverrides = true;
                bios = AwardBios.Load(bios.Build(null));
                bios.KeepRomsipOverrides = true;
                sys = bios.SystemModule.GetData().ToArray();
                lm = bios.Modules.Single(m => m.TypeId == 0x4029);
                xm = bios.Modules.Single(m => m.TypeId == 0x407F);


            }
            if (set != null)
            {
                var map = AwardSetup.Parse(sys, lang);
                if (set.Settings.Count > 255)
                    throw new InvalidDataException("An extension allows up to 255 settings.");
                foreach (var entry in set.Settings)
                    if (entry.IsLabelLine ? entry.Writes.Count > 0 || entry.DependsOn != null || entry.Early || entry.ExtensionCurrent :
                        entry.Item.CmosMask <= 0 || entry.Item.CmosIndex > 0xEF)
                        throw new InvalidDataException(entry.IsLabelLine ? "A label line has no value, register writes or parent: " + entry.Item.Name : "Invalid CMOS field.");
                // Keep old AN7 extension edits usable when the selector bit
                // becomes reserved. Never take another setting's destination.
                var selector = set.Settings.SingleOrDefault(row => row.Profiles.Count != 0);
                if (selector != null && selector.Item.CmosMask == 0x80 &&
                    AwardSetup.An7SelectorConflict(sys, selector.Item.CmosIndex, selector.Item.CmosMask) &&
                    map.Upper.CanAllocate(0xB4) && map.Bits[0xB4,0].State == CmosBitState.Free &&
                    !set.Settings.Any(row => row.Item.CmosIndex == 0xB4 && (row.Item.CmosMask & 1) != 0))
                {
                    selector.Item.CmosIndex = 0xB4;
                    selector.Item.CmosMask = 1;
                    output.Messages.Add("Moved the AN7 ROMSIP selector from 47h/80h to B4h/01h.");
                }
                output.Messages.AddRange(set.MoveClashing(map, i => false, extension: true));
                set = TweakSet.FromXml(set.ToXml());
                foreach (var entry in set.Settings.Where(t => !t.IsLabelLine && t.Item.CmosIndex >= 0x80))
                    if (map.Upper == null || !map.Upper.CanAllocate(entry.Item.CmosIndex))
                        throw new InvalidDataException(string.Format("{0}: CMOS {1:X2}h is outside the enabled upper CMOS bank.", entry.Item.Name, entry.Item.CmosIndex));
                if (!string.IsNullOrWhiteSpace(set.Name) && set.Name.Length <= 30 && set.Name.All(c => c >= 32 && c <= 126))
                    title = set.Name.Trim();
            }
            // Without room for records of its own, the entry goes into a hidden blank line and the callback in front of E000h.
            bool slots = updating ? initial.ExtensionInSlots : initial.NoRoom && !initial.Relocated;
            if (!updating && initial.Unsupported != null && !slots) throw new InvalidOperationException(initial.Unsupported);
            if (!updating && slots)
            {
                string why = set == null ? "it has no settings" : TweaksMenu.SlotExtensionBlocker(sys, lang, ext);
                if (why != null) throw new InvalidOperationException((initial.Unsupported ?? "No verified setup area available.") + " The Setup extension can't use the hidden slots either: " + why + ".");
                if (!initial.BlanksOnly) TweaksMenu.EnableBlankSlots(sys, ref lang, ext);
            }
            else if (!slots && !initial.Relocated) TweaksMenu.Relocate(sys, ext, initial.CanPackExtra && initial.ExtraRange);
            var st = TweaksMenu.Detect(sys, lang);
            if (host == -1)
            {
                var setup = AwardSetup.Parse(sys, lang);
                host = setup.Items.Where(i => i.Page > 0 && !st.IsMenu(i.Page))
                    .GroupBy(i => i.Page)
                    .Where(g => (g.Max(i => i.Row) < st.Format.MaxRow || g.Count() <= st.Format.MaxRow) && g.Any(i => i.UsesCmos))
                    .OrderByDescending(g => setup.Items.Any(i => i.SubPage == g.Key && i.Page != g.Key))
                    .ThenBy(g => g.Key)
                    .Select(g => g.Key).FirstOrDefault();
                if (host == 0) throw new InvalidOperationException("No suitable host page.");
            }
            // A newly created empty page already owns a record. Reuse its final
            // placeholder without shifting other records or relaxing the F000 limit.
            if (!updating && st.CustomPages.Any(c => c.Page == host))
            {
                var rows = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == host).ToList();
                if (rows.Count == 1 && rows[0].Offset == st.RangeEnd - 25 &&
                    rows[0].Name.Trim() == TweaksMenu.PlaceholderLabel &&
                    TweaksMenu.IsLabelLine(sys, rows[0].Offset) &&
                    TweaksMenu.CanRemove(sys, lang, ext, rows[0].Offset) == null)
                {
                    TweaksMenu.RemoveItem(sys, lang, ext, rows[0].Offset);
                    st = TweaksMenu.Detect(sys, lang);
                }
            }
            int item = updating ? initial.ExtensionOffset : st.RangeEnd;
            int list = initial.ExtensionList;
            if (!updating && slots) item = TweaksMenu.AddSlotEntry(sys, ref lang, ext, host, title, out list);
            else if (!updating) TweaksMenu.AddSubmenu(sys, ref lang, host, title);
            else if (AwardSetup.Parse(sys, lang).Items.Single(i => i.Offset == item).Name.Trim() != title)
                TweaksMenu.SetItemText(sys, ref lang, item, title, null, null);
            var layout = BitConverter.ToUInt16(sys, F + item + 17);
            Word(sys, F + item + 17, st.Format.Make(host, st.Format.Row(layout), 0));
            // Award's Load Defaults walks the range records: hidden records in front of the launcher carry the defaults.
            item = TweaksMenu.SetExtensionDefaults(sys, lang, item, DefaultsOf(set), output.Messages, ext);
            if (!slots) list = item + 25;
            int callback = list + 12;
            // Page data in its own module (NF2PAGE.BIN, loaded into segment 2000h in place of _EN_CODE.BIN while the page is
            // open) when the BIOS's module loader is found; otherwise appended to _EN_CODE.BIN.
            bool pageModule = set != null && TweaksMenu.FindModuleLoader(ext, out _, out _, out _, out _);
            if (slots && !pageModule) throw new InvalidOperationException("Award's module loader was not found in this BIOS, so the Setup extension can't use the hidden slots.");
            // The old layout (page data appended to _EN_CODE.BIN) is kept as a fallback but switched off until the module
            // layout is tested on hardware (Ivan, Dec 19 2026). Images built with it still open, update and convert.
            if (set != null && !pageModule && !TweaksMenu.LanguagePageFallback)
                throw new InvalidOperationException("Award's module loader was not found in this BIOS (awardext: mov di,80A8h / mov si,2000h). The Setup extension's page module cannot be loaded.");
            int data = pageModule ? 0 : lang.Length;
            bool verify = cmos != null && template != null && set != null;
            if (verify && cmos.Length < 128) throw new InvalidDataException("Missing saved CMOS.");
            if (verify && cmos.Length < 256) cmos = cmos.Concat(new byte[256 - cmos.Length]).ToArray();
            var code = Renderer(data);
            bool tabbed = set != null && set.UsesTabs(initial.Tabbed && initial.Format.ClassicTabs == null);
            output.Tabbed = tabbed;
            var reader = FlashReader.Detect(sys, image);
            if (set != null && reader == null)
            {
                // one message for the whole set
                var names = set.Settings.Where(CurrentFromRomsip).Select(row => row.Item.Name).ToList();
                if (names.Count > 0)
                    throw new InvalidDataException("The current value of these settings is read from the ROMSIP table, but no known flash read routine was found in this BIOS:\n\n" +
                        string.Join("\n", names) + "\n\nTurn their current value off: \"Current values...\" in the page's menu lists them all.");
            }
            if (set != null) screen = Controls(set, title, data, tabbed, paletteAt, valueRole, palette, reader, out code);
            if (data + screen.Length > 65535)
                throw new InvalidOperationException(pageModule ? "The extension's page data exceeds 64 KB. Reduce the number or length of options."
                    : "The extension exceeds the language module capacity. Reduce the number or length of options.");
            if (pageModule) code = TweaksMenu.ModuleStub(ext, BitConverter.ToUInt16(code, 26), BitConverter.ToUInt16(code, 29));
            int begin = slots ? list : item;
            int available = slots ? TweaksMenu.SlotListEnd - list : Math.Min(st.Limit, 0xff00) - item;
            if (!slots && callback + code.Length - item > available && LiveValues.TrySplit(sys, ref lang, ext))
            {
                st = TweaksMenu.Detect(sys, lang);
                available = Math.Min(st.Limit, 0xff00) - item;
            }
            // Still too long: the routine for defaults of 0 instead of records leaves more of the area to the callback.
            if (!slots && callback + code.Length - item > available && !DefaultsRoutine.Installed(sys))
            {
                item = begin = TweaksMenu.SetExtensionDefaults(sys, lang, item, DefaultsOf(set), output.Messages, ext, true);
                list = item + 25;
                callback = list + 12;
                available = Math.Min(st.Limit, 0xff00) - item;
            }
            if (callback + code.Length - begin > available)
                throw new InvalidOperationException(string.Format("The extension needs {0} bytes in F000. Only {1} verified bytes remain. Reduce native Current Values or free setup records and try again.", callback + code.Length - begin, available));
            // The triangle in front of the entry, when there is room for it.
            var mark = pageModule ? TweaksMenu.EntryMarkCode(sys) : null;
            if (mark != null && callback + code.Length + mark.Length - begin > available) mark = null;
            TweaksMenu.SetEntryMark(sys, ref lang, item, mark != null ? callback + code.Length : 0);
            if (mark != null) code = code.Concat(mark).ToArray();
            if (sys.Skip(F + list).Take(12 + code.Length).Any(b => b != 0))
                throw new InvalidOperationException("The extension callback would overwrite existing F000 data.");
            Encoding.ASCII.GetBytes("$SpeCR").CopyTo(sys, F + list);
            Word(sys, F + list + 6, 1);
            Word(sys, F + list + 8, item);
            Word(sys, F + list + 10, callback);
            code.CopyTo(sys, F + callback);
            var pm = bios.Modules.FirstOrDefault(m => m.TypeId == TweaksMenu.PageModuleId);
            if (pageModule)
            {
                if (pm != null) throw new InvalidOperationException("Module 40B6h is already occupied. The Setup extension cannot replace an unrelated module.");
                bios.AddModule(TweaksMenu.PageModuleName, TweaksMenu.PageModuleId, screen);
            }
            else
            {
                lang = lang.Concat(screen).ToArray();
            }
            var pageData = pageModule ? screen : new byte[0];
            lm.SetData(lang);
            xm.SetData(ext);
            bios.SystemModule.SetData(sys);
            var saved = AwardBios.Load(bios.Build(null));
            var s = saved.SystemModule.GetData();
            var x = saved.Modules.Single(m => m.TypeId == 0x407F).GetData();
            var l = saved.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var pg = saved.Modules.FirstOrDefault(m => m.TypeId == TweaksMenu.PageModuleId)?.GetData() ?? new byte[0];
            if (!s.SequenceEqual(sys) || !x.SequenceEqual(ext) || !l.SequenceEqual(lang) || !pg.SequenceEqual(pageData) ||
                !AwardSetup.Parse(s, l).Items.Any(i => i.Offset == item && i.Page == host && i.SubPage == 0 &&
                    i.Name.Trim() == title && !i.UsesCmos))
                throw new InvalidDataException("Launcher or module data changed on rebuild.");
            output.Launcher = item; output.Callback = callback; output.Data = data; output.Host = host;
            output.System = s; output.Ext = x; output.Language = l; output.PageModule = pg;
            bios.KeepRomsipOverrides = false;
            if (verify) boot = VerifyBoot(bios, set, cmos, template, previousSlot, isaTarget, restoreCommandRate);
            return output;
        }

        /// <summary>Per CMOS byte: the bits of the settings that have defaults, with fail-safe and optimized values in place.</summary>
        internal static List<TweaksMenu.ExtensionDefault> DefaultsOf(TweakSet set)
        {
            var byCmos = new SortedDictionary<int, TweaksMenu.ExtensionDefault>();
            if (set == null) return new List<TweaksMenu.ExtensionDefault>();
            foreach (var s in set.Settings)
            {
                if (s.IsLabelLine || (!s.Optimized.HasValue && !s.FailSafe.HasValue)) continue;
                int mask = s.Item.CmosMask, shift = 0;
                while (((mask >> shift) & 1) == 0) shift++;
                int top = mask >> shift;
                foreach (var v in new[] { s.Optimized, s.FailSafe })
                    if (v.HasValue && (v.Value < 0 || v.Value > top))
                        throw new InvalidDataException("Default value " + v.Value + " does not fit " + s.Item.Name + ".");
                TweaksMenu.ExtensionDefault d;
                byCmos.TryGetValue(s.Item.CmosIndex, out d);
                if ((d.Mask & mask) != 0) throw new InvalidDataException("Two settings with defaults share CMOS bits: " + s.Item.Name + ".");
                d.Cmos = s.Item.CmosIndex;
                d.Mask |= mask;
                d.Optimized |= (s.Optimized ?? 0) << shift;
                d.FailSafe |= (s.FailSafe ?? 0) << shift;
                byCmos[s.Item.CmosIndex] = d;
            }
            return byCmos.Values.ToList();
        }
    }
}
