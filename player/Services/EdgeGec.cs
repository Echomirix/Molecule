// SPDX-License-Identifier: LGPL-3.0-only
// 上游来源与移植说明见 ThirdParty/edge-tts/NOTICE.md。
using System.Buffers.Binary;
using System.Text;

namespace Molecule.Player.Services;

/// <summary>
/// Edge read-aloud 的第二版 GEC 签名。移植自 rany2/edge-tts drm.py，
/// commit 1442a4b3ce5c1703789c7570588064126059343d：
/// https://github.com/rany2/edge-tts/blob/1442a4b3ce5c1703789c7570588064126059343d/src/edge_tts/drm.py
/// 原文件以 LGPL-3.0 授权；分发时需保留许可声明并履行相应义务。
/// </summary>
internal static class EdgeGec
{
    private const string Token = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
    private static readonly uint[] Initial = [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19
    ];
    private static readonly uint[] SaltState = [
        0xFD9FBEA2, 0x91243CE7, 0xBE499094, 0xCD2E1E0A,
        0x6C006F49, 0x04BD35AB, 0xFEB0A7E4, 0x03EFFBD2
    ];
    private static readonly uint[] SaltSchedule = [
        0xEB24BF9E, 0x1558691F, 0xA0C09EE2, 0x0CFA32BA,
        0xA622EE8C, 0xD1DD9491, 0xC0DD25A0, 0xF9E70AB6,
        0xF0C31573, 0x7058CE4E, 0x7188E606, 0x00E5AB33,
        0xD258B060, 0x72766564
    ];
    private static readonly uint[] K = [
        0x428A2F98,0x71374491,0xB5C0FBCF,0xE9B5DBA5,0x3956C25B,0x59F111F1,0x923F82A4,
        0xAB1C5ED5,0xD807AA98,0x12835B01,0x243185BE,0x550C7DC3,0x72BE5D74,0x80DEB1FE,
        0x9BDC06A7,0xC19BF174,0xE49B69C1,0xEFBE4786,0x0FC19DC6,0x240CA1CC,0x2DE92C6F,
        0x4A7484AA,0x5CB0A9DC,0x76F988DA,0x983E5152,0xA831C66D,0xB00327C8,0xBF597FC7,
        0xC6E00BF3,0xD5A79147,0x06CA6351,0x14292967,0x27B70A85,0x2E1B2138,0x4D2C6DFC,
        0x53380D13,0x650A7354,0x766A0ABB,0x81C2C92E,0x92722C85,0xA2BFE8A1,0xA81A664B,
        0xC24B8B70,0xC76C51A3,0xD192E819,0xD6990624,0xF40E3585,0x106AA070,0x19A4C116,
        0x1E376C08,0x2748774C,0x34B0BCB5,0x391C0CB3,0x4ED8AA4A,0x5B9CCA4F,0x682E6FF3,
        0x748F82EE,0x78A5636F,0x84C87814,0x8CC70208,0x90BEFFFA,0xA4506CEB,0xBEF9A3F7,
        0xC67178F2
    ];
    private static readonly (uint Coefficient, uint Offset)[] CsCoefficients = [
        (0xE82E91B1, 0xB32700D0), (0x44DE24C6, 0x88DFF51D),
        (0x3BEB65BC, 0x29514038), (0xC89C5933, 0xB328CBDF),
        (0x8D1EC211, 0xD405B4D5), (0x314EF5D5, 0x26E55F3C),
        (0xE92491B1, 0x607801C6), (0xF0A5B9D5, 0x82B2C1FB),
        (0x06064CF3, 0xFA51A3DA), (0xDA79FA60, 0x207CC464),
        (0xBED20560, 0x3C3C74F3), (0x89F9C9F8, 0xD2D14B61),
        (0x35FA38C6, 0xBB04A2C1), (0xCB49E3C6, 0xC5626167)
    ];

    internal static string Generate(DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeSeconds();
        var ticks = (seconds - seconds % 300 + 11_644_473_600L) * 10_000_000L;
        var input = Encoding.ASCII.GetBytes($"{ticks}{Token}");
        var digest = Digest(input);
        var (a, b) = Cs64(input, digest);
        Span<byte> cs = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(cs, a);
        BinaryPrimitives.WriteUInt32LittleEndian(cs[4..], b);
        return $"{Convert.ToHexString(cs)}-{Convert.ToHexString(digest)}";
    }

    private static uint Rol(uint value, int bits) => (value << bits) | (value >> (32 - bits));
    private static uint Sigma0(uint x) => Rol(x, 25) ^ Rol(x, 14) ^ (x >> 3);
    private static uint Sigma1(uint x) => Rol(x, 15) ^ Rol(x, 13) ^ (x >> 10);
    private static uint Big0(uint x) => Rol(x, 30) ^ Rol(x, 19) ^ Rol(x, 10);
    private static uint Big1(uint x) => Rol(x, 26) ^ Rol(x, 21) ^ Rol(x, 7);

    private static void Expand(uint[] words, int start)
    {
        for (var i = start; i < 64; i++)
            words[i] = unchecked(Sigma1(words[i - 2]) + words[i - 7] + Sigma0(words[i - 15]) + words[i - 16]);
    }

    private static uint[] Rounds(uint[] state, uint[] words, int start, bool salt)
    {
        var v = (uint[])state.Clone();
        for (var i = start; i < 64; i++)
        {
            var t1 = unchecked(v[7] + Big1(v[4]) + (v[4] & v[5] ^ ~v[4] & v[6])
                + (salt && i == 14 ? 0xC9DC06A7u : K[i]) + words[i]);
            var t2 = unchecked(Big0(v[0]) + ((v[0] & v[1]) | (v[2] & (v[0] | v[1]))));
            for (var j = 7; j > 0; j--) v[j] = v[j - 1];
            v[4] = unchecked(v[4] + t1);
            v[0] = unchecked(t1 + t2);
        }
        return v;
    }

    private static byte[] Digest(byte[] data)
    {
        var words = new uint[64];
        words[14] = (uint)(data[0] << 16 | data[1] << 8 | data[2]);
        words[15] = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(3, 4));
        for (var i = 16; i < 30; i++)
        {
            var value = SaltSchedule[i - 16];
            if (i - 2 >= 14) value = unchecked(value + (i == 16 ? Sigma1(words[i - 2]) ^ 0x000B92C0u : Sigma1(words[i - 2])));
            if (i - 7 >= 14) value = unchecked(value + words[i - 7]);
            if (i - 15 >= 14) value = unchecked(value + (i == 29 ? Sigma0(words[i - 15]) ^ 0x059C0B80u : Sigma0(words[i - 15])));
            words[i] = value;
        }
        words[30] = unchecked(Sigma1(words[28]) + words[23] + Sigma0(words[15]) + words[14]
            + 0xC9DC06A7u - K[14]);
        Expand(words, 31);
        var working = Rounds(SaltState, words, 14, true);
        var state = new uint[8];
        for (var i = 0; i < 8; i++) state[i] = unchecked(Initial[i] + working[i]);

        var length = 57 + data.Length;
        var tailLength = data.Length - 7;
        var padding = (55 - length % 64 + 64) % 64;
        var padded = new byte[tailLength + 1 + padding + 8];
        data.AsSpan(7).CopyTo(padded);
        padded[tailLength] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(padded.Length - 8), (ulong)length * 8);
        for (var offset = 0; offset < padded.Length; offset += 64)
        {
            for (var i = 0; i < 16; i++) words[i] = BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(offset + i * 4, 4));
            Expand(words, 16);
            working = Rounds(state, words, 0, false);
            for (var i = 0; i < 8; i++) state[i] = unchecked(state[i] + working[i]);
        }
        var digest = new byte[32];
        for (var i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4, 4), state[i]);
        return digest;
    }

    private static uint Rol16(uint x) => (x << 16) | (x >> 16);
    private static (uint, uint) Cs64(byte[] data, byte[] digest)
    {
        var keyA = BinaryPrimitives.ReadUInt32LittleEndian(digest) | 1u;
        var keyB = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(4)) | 1u;
        var factors = new[] { unchecked(keyA * 0x82893933u), unchecked(keyB * 0x82893933u) };
        var terms = new List<uint>();
        var offsets = new List<uint>();
        for (var i = 0; i < CsCoefficients.Length; i++)
        {
            terms.Add(unchecked(CsCoefficients[i].Coefficient * factors[i % 2]));
            offsets.Add(CsCoefficients[i].Offset);
        }
        var prefixed = new byte[data.Length + 1];
        data.CopyTo(prefixed, 1);
        for (var i = 0; i < prefixed.Length; i += 4)
        {
            uint word = 0;
            for (var j = 0; j < 4 && i + j < prefixed.Length; j++) word |= (uint)prefixed[i + j] << (j * 8);
            var index = (i / 4) % 2;
            var key = index == 0 ? keyA : keyB;
            var term = unchecked(word * key);
            var offset = unchecked(Rol16(word) * (index == 0 ? 0xEF0569FBu : 0xC31713DBu));
            if (i == 0) { term = unchecked(term + 0xF2F90B1Au * factors[0]); offset = unchecked(offset + 0x0B1A0000u); }
            terms.Add(term);
            offsets.Add(offset);
        }
        if (terms.Count % 2 != 0) { terms.Add(0); offsets.Add(0); }
        uint swapAcc = 0, swapLast = 0, state = 0, acc = 0;
        for (var i = 0; i < terms.Count; i += 2)
        {
            var x = terms[i]; var y = terms[i + 1];
            var t = Rol16(unchecked(offsets[i] + x));
            var q = unchecked(t * 0x76F50F34u);
            swapAcc = unchecked(swapAcc + Rol16(q) * 0xC3EFEA97u + q);
            t = Rol16(unchecked(offsets[i + 1] + y));
            q = unchecked(t * 0x1881CE3Cu);
            swapLast = unchecked(Rol16(q) * 0x35BD1EC9u + q);
            swapAcc = unchecked(swapAcc + swapLast);
            state = unchecked(state * keyA + x);
            state = unchecked(Rol16(state) * 0xCF98B111u);
            state = unchecked(Rol16(state) * 0x87085B9Fu);
            state = unchecked(Rol16(state) * 0x12CEB96Du);
            state = unchecked(Rol16(state) * 0x257E1D83u);
            acc = unchecked(acc + state);
            t = unchecked(state * keyB + y);
            t = unchecked(Rol16(t) * 0xA27416F5u);
            t = unchecked(Rol16(t) * 0xD38396FFu);
            state = unchecked(Rol16(unchecked(Rol16(t) * 0x7C932B89u)) * 0xBFA49F69u);
            acc = unchecked(acc + state);
        }
        return (swapLast ^ state, swapAcc ^ acc);
    }
}
