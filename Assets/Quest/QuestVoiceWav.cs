using System;
using System.IO;
using UnityEngine;

internal static class QuestVoiceWav
{
    public static byte[] Encode(float[] interleaved, int channels, int frequency, out float peak)
    {
        int frames = interleaved.Length / channels;
        peak = 0f;
        using var stream = new MemoryStream(44 + frames * 2);
        using var writer = new BinaryWriter(stream);
        writer.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
        writer.Write(36 + frames * 2);
        writer.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(frequency);
        writer.Write(frequency * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
        writer.Write(frames * 2);
        for (int i = 0; i < interleaved.Length; i += channels)
        {
            float sample = Mathf.Clamp(interleaved[i], -1f, 1f);
            peak = Math.Max(peak, Math.Abs(sample));
            writer.Write((short)Mathf.RoundToInt(sample * short.MaxValue));
        }
        return stream.ToArray();
    }
}
