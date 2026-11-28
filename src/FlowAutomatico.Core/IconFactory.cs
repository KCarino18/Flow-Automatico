namespace FlowAutomatico;

public static class IconFactory
{
    public static void Write(string path, params int[] sizes)
    {
        if (sizes.Length == 0)
            sizes = [16, 32, 48];
        var images = sizes.Select(Draw).ToArray();
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Length);
        var offset = 6 + 16 * images.Length;
        foreach (var image in images)
        {
            writer.Write((byte)(image.Size >= 256 ? 0 : image.Size));
            writer.Write((byte)(image.Size >= 256 ? 0 : image.Size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(image.Bytes.Length);
            writer.Write(offset);
            offset += image.Bytes.Length;
        }
        foreach (var image in images)
            writer.Write(image.Bytes);
    }

    static (int Size, byte[] Bytes) Draw(int size)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var nx = (x + 0.5) / size;
                var ny = (y + 0.5) / size;
                var diamond = Math.Abs(nx - 0.5) + Math.Abs(ny - 0.5);
                byte b = 0, g = 0, r = 0, a = 0;
                if (diamond <= 0.46)
                {
                    b = 0xDC; g = 0x49; r = 0x75; a = 255;
                    if (diamond <= 0.22)
                    {
                        b = 0xBF; g = 0xD4; r = 0x2D;
                    }
                }
                var row = size - 1 - y;
                var index = (row * size + x) * 4;
                pixels[index] = b;
                pixels[index + 1] = g;
                pixels[index + 2] = r;
                pixels[index + 3] = a;
            }
        }

        var maskStride = ((size + 31) / 32) * 4;
        var mask = new byte[maskStride * size];
        using var dib = new MemoryStream();
        using var writer = new BinaryWriter(dib);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixels.Length + mask.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(pixels);
        writer.Write(mask);
        return (size, dib.ToArray());
    }
}
