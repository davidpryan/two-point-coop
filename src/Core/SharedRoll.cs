using System;

namespace TwoPointCoop.Core
{
    // A roll every copy makes the same way, for game randomness whose result is cheap to derive from state all copies share.
    // Used for the level script's random named timers (TH20 Timer, src/Mod/Bridge/Sim/SimTimers.cs): the next length is a function
    // of the timer's name and its previous length, which is in the save, so a copy that joined or resynced continues the same chain.
    // Tests: tests/SharedRollTest.cs.
    public static class SharedRoll
    {
        /// <summary>FNV-1a over the key's characters and the bits of <paramref name="prev"/>, then a 32-bit finaliser (MurmurHash3 fmix32).</summary>
        public static uint Hash(string key, float prev)
        {
            uint h = 2166136261u;
            if (key != null)
                foreach (char c in key) { h ^= c; h *= 16777619u; }
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(prev), 0);
            for (int i = 0; i < 4; i++) { h ^= (uint)(bits >> (8 * i)) & 0xFFu; h *= 16777619u; }
            h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
            return h;
        }

        /// <summary>A value in [min, max) (min when the range is empty), the same on every copy for the same key and previous value.</summary>
        public static float Next(string key, float prev, float min, float max)
        {
            if (!(max > min)) return min;
            double u = Hash(key, prev) / 4294967296.0;
            float v = (float)(min + (max - min) * u);
            return v >= max || v < min ? min : v;
        }
    }
}
