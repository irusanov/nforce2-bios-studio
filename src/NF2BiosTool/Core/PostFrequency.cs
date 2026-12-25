using System;
using System.Text;

namespace NF2BiosTool.Core
{
    // ASUS-style POST stores AL at F000:FF33. Only the frequency message's
    // synchronous and divider paths use this reader. Don't overwrite FF34.
    public static class PostFrequency
    {
        public enum State { Unsupported, Ready, Applied }
        private static readonly byte[] Original = { 0x56,0x1E,0xB8,0,0xF0,0x8E,0xD8,0xBE,0x33,0xFF,0x8B,4,0x1F,0x5E,0xC3 };
        // pushf / mov al,cs:[FF33] / cmp al,64 / mov ah,0 / jae done / inc ah / popf / ret
        private static readonly byte[] Fixed = { 0x9C,0x2E,0xA0,0x33,0xFF,0x3C,0x40,0xB4,0,0x73,2,0xFE,0xC4,0x9D,0xC3 };
        private static readonly byte[] Writer = { 0x68,0,0xF0,0x1F,0xBE,0x33,0xFF,0x58,0x88,4,0x0E };
        private static readonly byte[] Calls = { 0xE8,0x97,0,0xEB,0x34,0x50,0x53,0xE8,0x90,0,0xBB,10,0,0xF7,0xE3 };
        private static readonly byte[] Message = Encoding.ASCII.GetBytes("Memory Frequency is at \u0006\0\b MHz\0");

        private static bool Matches(byte[] sys, int at, byte[] pattern)
        {
            for (int i = 0; i < pattern.Length; i++)
                if (sys[at+i] != pattern[i]) return false;
            return true;
        }

        public static State Detect(byte[] sys) => Find(sys, out _);

        private static State Find(byte[] sys, out int reader)
        {
            reader = -1;
            if (sys == null || sys.Length < 65536) return State.Unsupported;
            int writers = 0;
            for (int i = 0; i <= 65536 - Writer.Length; i++)
            {
                if (sys[i] == Writer[0] && Matches(sys, i, Writer)) writers++;
                if (i < 0x9A || i > 65536 - Original.Length || sys[i] != Original[0] && sys[i] != Fixed[0]) continue;
                if (!Matches(sys, i - Message.Length, Message) || !Matches(sys, i - 0x9A, Calls)) continue;
                if (reader >= 0) return State.Unsupported;
                reader = i;
            }
            if (writers != 1 || reader < 0) return State.Unsupported;
            if (Matches(sys, reader, Original)) return State.Ready;
            return Matches(sys, reader, Fixed) ? State.Applied : State.Unsupported;
        }

        public static byte[] Change(byte[] sys, bool apply)
        {
            var state = Find(sys, out int reader);
            if (state != (apply ? State.Ready : State.Applied))
                throw new InvalidOperationException("Unexpected POST frequency routine.");
            var result = (byte[])sys.Clone();
            (apply ? Fixed : Original).CopyTo(result, reader);
            return result;
        }
    }
}
