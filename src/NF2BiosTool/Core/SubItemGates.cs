using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Sub-items that depend on a parent: while the parent disables them (setup greys them), their CMOS value is kept,
    /// but the option ROM and the early boot hook do not write their registers. The conditions come from the setup's
    /// parent/child links (stock and the tool's own, LiveValues.AllLinks) and from the extension page's "depends on"
    /// descriptors; a child of a child also needs its grandparent's condition. Each register field gets the gates of the
    /// setting that owns its CMOS bits (NftField.Gates); a field also set by an ungated control stays ungated.
    /// </summary>
    public static class SubItemGates
    {
        private const int F = 0x10000;

        /// <summary>Extension descriptor dependency (settings rows only): +12 dw parent descriptor, +14 db kind, +15 db value.</summary>
        internal const int ExtensionParentAt = 12, ExtensionKindAt = 14, ExtensionValueAt = 15;

        internal sealed class Node
        {
            public string Name;
            public int Index;
            public int Mask;          // 16 bits over Index and Index + 1
            public bool Real;         // a value the boot code can read (real CMOS, drawn from its bits)
            public readonly List<Tuple<Node, LinkKind, int>> Parents = new List<Tuple<Node, LinkKind, int>>();
            public List<NftGate> Effective;
            public bool Visiting;

            public IEnumerable<KeyValuePair<int, int>> Bytes()
            {
                if ((Mask & 0xFF) != 0) yield return new KeyValuePair<int, int>(Index, Mask & 0xFF);
                if ((Mask >> 8) != 0) yield return new KeyValuePair<int, int>(Index + 1, Mask >> 8);
            }
        }

        /// <summary>The gates every field should carry, by CMOS byte and mask of the field.</summary>
        public sealed class Plan
        {
            internal readonly List<Node> Nodes = new List<Node>();
            public readonly List<string> Notes = new List<string>();

            /// <summary>Gates for a field on these CMOS bits (empty = always written).</summary>
            public List<NftGate> For(int index, int mask)
            {
                var owners = Nodes.Where(n => n.Bytes().Any(b => b.Key == index && (b.Value & mask) != 0)).ToList();
                if (owners.Count == 0) return new List<NftGate>();
                var lists = owners.Select(Effective).ToList();
                if (lists.Any(l => l.Count == 0)) return new List<NftGate>();
                return lists[0].Select(g => g.Clone()).ToList();
            }

            /// <summary>Sets the gates of every field; returns how many fields changed.</summary>
            public int Assign(IEnumerable<NftField> fields)
            {
                int changed = 0;
                foreach (var f in fields)
                {
                    var g = For(f.CmosIndex, f.CmosMask);
                    if (NftGate.SameList(g, f.Gates)) continue;
                    f.Gates.Clear();
                    f.Gates.AddRange(g);
                    changed++;
                }
                return changed;
            }

            private List<NftGate> Effective(Node n)
            {
                if (n.Effective != null) return n.Effective;
                var list = new List<NftGate>();
                if (n.Visiting) return list;          // a loop of links: stop here
                n.Visiting = true;
                foreach (var p in n.Parents)
                {
                    var parent = p.Item1;
                    if (!parent.Real || parent.Mask == 0) continue;
                    var g = new NftGate { ParentIndex = (byte)parent.Index, ParentMask = (ushort)parent.Mask, Kind = p.Item2, Value = (ushort)p.Item3 };
                    if (!list.Any(x => x.SameAs(g))) list.Add(g);
                    foreach (var up in Effective(parent)) if (!list.Any(x => x.SameAs(up))) list.Add(up);
                }
                n.Visiting = false;
                n.Effective = list;
                return list;
            }
        }

        /// <summary>Reads the setup's links and the extension's dependencies from the BIOS modules.</summary>
        public static Plan Read(byte[] sys, byte[] lang, byte[] ext)
        {
            var plan = new Plan();
            if (sys == null || sys.Length < 0x20000) return plan;
            List<SetupItem> items;
            try { items = AwardSetup.Parse(sys, lang).Items; }
            catch (Exception) { return plan; }
            var byOffset = new Dictionary<int, Node>();
            foreach (var it in items)
            {
                if (byOffset.ContainsKey(it.Offset)) continue;
                var n = new Node
                {
                    Name = (it.Name ?? "").Trim(),
                    Index = it.CmosIndex,
                    Mask = it.UsesCmos ? it.CmosMask : 0,
                    // show-only and code-drawn parents get their value at run time: nothing to compare at boot
                    Real = it.UsesCmos && (it.Flags & 0x0004) == 0 && (it.CmosIndex < 0x80 || it.UpperBank),
                };
                byOffset[it.Offset] = n;
                plan.Nodes.Add(n);
            }
            if (ext != null)
            {
                List<ItemLink> links;
                try { links = LiveValues.AllLinks(sys, ext); }
                catch (Exception) { links = new List<ItemLink>(); }
                foreach (var k in links)
                {
                    Node parent;
                    if (!byOffset.TryGetValue(k.Parent, out parent)) continue;
                    foreach (int c in k.Children)
                    {
                        Node child;
                        if (!byOffset.TryGetValue(c, out child) || child == parent) continue;
                        child.Parents.Add(Tuple.Create(parent, k.Kind, k.Value));
                    }
                }
            }
            ReadExtension(sys, lang, plan);
            return plan;
        }

        // The extension page's descriptors (SetupScreen.ReadExtension has the layout): settings with a parent descriptor.
        private static void ReadExtension(byte[] sys, byte[] lang, Plan plan)
        {
            if (lang == null) return;
            TweaksMenu.State st;
            try { st = TweaksMenu.Detect(sys, lang); }
            catch (Exception) { return; }
            if (st.ExtensionOffset < 0) return;
            int stub = F + st.RangeEnd + 12;
            if (stub + 39 > sys.Length || sys[stub + 25] != 0xBE) return;
            lang = TweaksMenu.ExtensionBytes(sys, lang, stub);
            if (lang == null) return;
            int table = BitConverter.ToUInt16(sys, stub + 26);
            if (table < 4000 || table + 6 > lang.Length || BitConverter.ToUInt16(lang, table + 2) != 0x584E) return;
            int count = BitConverter.ToUInt16(lang, table);
            if (count < 1 || count > 255 || table + 6 + 16 * count > lang.Length) return;
            var nodes = new Dictionary<int, Node>();
            for (int i = 0; i < count; i++)
            {
                int p = table + 6 + 16 * i;
                if (lang[p + 1] == 0) continue;          // links, tabs and placeholders
                int label = BitConverter.ToUInt16(lang, p + 8);
                var n = new Node
                {
                    Name = label + 41 <= lang.Length ? System.Text.Encoding.ASCII.GetString(lang, label, 41).Trim() : "?",
                    Index = lang[p], Mask = lang[p + 1], Real = lang[p] < 0xF0,   // extension fields: lower or upper bank
                };
                nodes[p] = n;
                plan.Nodes.Add(n);
            }
            foreach (var kv in nodes)
            {
                int p = kv.Key;
                int parent = BitConverter.ToUInt16(lang, p + ExtensionParentAt);
                Node pn;
                if (parent == 0 || !nodes.TryGetValue(parent, out pn) || pn == kv.Value) continue;
                kv.Value.Parents.Add(Tuple.Create(pn, (LinkKind)(lang[p + ExtensionKindAt] & 3), (int)lang[p + ExtensionValueAt]));
            }
        }
    }
}
