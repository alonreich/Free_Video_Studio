using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public sealed class KokoroVoice
{
    public const int StyleWidth = 256;

    public const int SampleRate = 24000;

    private readonly float[] _rows;

    public string Name { get; }

    public int RowCount => _rows.Length / StyleWidth;

    private KokoroVoice(string name, float[] rows)
    {
        Name = name;
        _rows = rows;
    }

    public static KokoroVoice FromBytes(string name, ReadOnlySpan<byte> data)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        int rowBytes = StyleWidth * sizeof(float);
        if (data.Length < rowBytes || data.Length % rowBytes != 0)
            throw new InvalidDataException($"Voice '{name}' is damaged: {data.Length} bytes is not a whole number of {StyleWidth}-value rows.");
        var rows = new float[data.Length / sizeof(float)];
        if (BitConverter.IsLittleEndian)
            MemoryMarshal.Cast<byte, float>(data).CopyTo(rows);
        else
            for (int i = 0; i < rows.Length; i++)
                rows[i] = BitConverter.Int32BitsToSingle(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.Slice(i * 4, 4)));
        foreach (float v in rows)
            if (!float.IsFinite(v)) throw new InvalidDataException($"Voice '{name}' is damaged: it holds a value that is not a number.");
        return new KokoroVoice(name, rows);
    }

    public static KokoroVoice Load(string path) => FromBytes(Path.GetFileNameWithoutExtension(path), File.ReadAllBytes(path));

    public float[] StyleFor(int phonemeTokenCount)
    {
        int row = Math.Clamp(phonemeTokenCount, 0, RowCount - 1);
        var style = new float[StyleWidth];
        Array.Copy(_rows, row * StyleWidth, style, 0, StyleWidth);
        return style;
    }
}
