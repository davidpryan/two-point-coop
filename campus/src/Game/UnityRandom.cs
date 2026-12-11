extern alias unitycore;
using System;

namespace TpcCoop.Game
{
    /// <summary>UnityEngine.Random.state (int s0..s3) as 16 bytes, for seeded replay. This is Unity's API, not a game name,
    /// so it does not wait for the metadata. Museum also had to carry TPS.Core.Utils.RandomUtils.GlobalInstance (a
    /// System.Random); if Campus has it too, add it here once the names are read [guess: likely, same engine family].</summary>
    public sealed class UnityRandom : IRandomState
    {
        public byte[] Capture()
        {
            var s = unitycore::UnityEngine.Random.state;
            var b = new byte[16];
            Buffer.BlockCopy(new[] { s.s0, s.s1, s.s2, s.s3 }, 0, b, 0, 16);
            return b;
        }

        public void Set(byte[] state)
        {
            if (state == null || state.Length != 16) return;
            var v = new int[4];
            Buffer.BlockCopy(state, 0, v, 0, 16);
            unitycore::UnityEngine.Random.state = new unitycore::UnityEngine.Random.State { s0 = v[0], s1 = v[1], s2 = v[2], s3 = v[3] };
        }
    }
}
