using System.Text;

namespace FlowAutomatico;

public sealed class PdfDocument
{
    readonly List<PdfPage> _pages = [];

    public void AddPage(string title, IReadOnlyList<string> paragraphs, byte[]? jpeg = null, int imageWidth = 0, int imageHeight = 0)
    {
        _pages.Add(new PdfPage(title, paragraphs, jpeg, imageWidth, imageHeight));
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Build());
    }

    byte[] Build()
    {
        var objects = new List<byte[]>();
        var pageIds = new List<int>();
        var fontId = 3;
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add([]);
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        var next = 4;
        foreach (var page in _pages)
        {
            int? imageId = null;
            if (page.Jpeg != null)
            {
                imageId = next++;
                objects.Add(ImageObject(page.Jpeg, page.ImageWidth, page.ImageHeight));
            }
            var contentId = next++;
            var content = PageContent(page, imageId);
            objects.Add(StreamObject(content));
            var pageId = next++;
            pageIds.Add(pageId);
            var imageRef = imageId == null ? "" : " /XObject << /Im" + imageId + " " + imageId + " 0 R >>";
            objects.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 " + fontId + " 0 R >>" + imageRef + " >> /Contents " + contentId + " 0 R >>"));
        }
        var kids = string.Join(" ", pageIds.Select(id => id + " 0 R"));
        objects[1] = Encoding.ASCII.GetBytes("<< /Type /Pages /Count " + _pages.Count + " /Kids [" + kids + "] >>");

        using var output = new MemoryStream();
        void Ascii(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes);
        }
        Ascii("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Ascii((i + 1) + " 0 obj\n");
            output.Write(objects[i]);
            Ascii("\nendobj\n");
        }
        var xref = output.Position;
        Ascii("xref\n0 " + (objects.Count + 1) + "\n");
        Ascii("0000000000 65535 f \n");
        foreach (var offset in offsets)
            Ascii(offset.ToString("D10") + " 00000 n \n");
        Ascii("trailer << /Size " + (objects.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF");
        return output.ToArray();
    }

    static byte[] ImageObject(byte[] jpeg, int width, int height)
    {
        var header = Encoding.ASCII.GetBytes("<< /Type /XObject /Subtype /Image /Width " + width + " /Height " + height + " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpeg.Length + " >>\nstream\n");
        var footer = Encoding.ASCII.GetBytes("\nendstream");
        var all = new byte[header.Length + jpeg.Length + footer.Length];
        Buffer.BlockCopy(header, 0, all, 0, header.Length);
        Buffer.BlockCopy(jpeg, 0, all, header.Length, jpeg.Length);
        Buffer.BlockCopy(footer, 0, all, header.Length + jpeg.Length, footer.Length);
        return all;
    }

    static byte[] StreamObject(string content)
    {
        var body = Encoding.ASCII.GetBytes(content);
        var header = Encoding.ASCII.GetBytes("<< /Length " + body.Length + " >>\nstream\n");
        var footer = Encoding.ASCII.GetBytes("\nendstream");
        var all = new byte[header.Length + body.Length + footer.Length];
        Buffer.BlockCopy(header, 0, all, 0, header.Length);
        Buffer.BlockCopy(body, 0, all, header.Length, body.Length);
        Buffer.BlockCopy(footer, 0, all, header.Length + body.Length, footer.Length);
        return all;
    }

    static string PageContent(PdfPage page, int? imageId)
    {
        var builder = new StringBuilder();
        var y = 750;
        builder.Append("BT /F1 20 Tf 48 ").Append(y).Append(" Td (").Append(Escape(page.Title)).Append(") Tj ET\n");
        y -= 28;
        foreach (var paragraph in page.Paragraphs)
        {
            foreach (var line in Wrap(paragraph, 85))
            {
                builder.Append("BT /F1 11 Tf 48 ").Append(y).Append(" Td (").Append(Escape(line)).Append(") Tj ET\n");
                y -= 15;
                if (y < (page.Jpeg == null ? 48 : 360))
                    break;
            }
            y -= 8;
        }
        if (page.Jpeg != null && imageId != null && page.ImageWidth > 0 && page.ImageHeight > 0)
        {
            var maxWidth = 516.0;
            var maxHeight = Math.Max(120, y - 48);
            var scale = Math.Min(maxWidth / page.ImageWidth, maxHeight / page.ImageHeight);
            var width = page.ImageWidth * scale;
            var height = page.ImageHeight * scale;
            var imageY = 40;
            builder.Append("q ").Append(width.ToString("0.##")).Append(" 0 0 ").Append(height.ToString("0.##")).Append(" 48 ").Append(imageY).Append(" cm /Im").Append(imageId).Append(" Do Q\n");
        }
        return builder.ToString();
    }

    static IEnumerable<string> Wrap(string text, int width)
    {
        var words = text.Split(' ');
        var line = "";
        foreach (var word in words)
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (next.Length > width)
            {
                if (line.Length > 0)
                    yield return line;
                line = word;
            }
            else
            {
                line = next;
            }
        }
        if (line.Length > 0)
            yield return line;
    }

    static string Escape(string text)
    {
        var builder = new StringBuilder();
        foreach (var character in text)
        {
            var value = character > 255 ? '?' : character;
            if (value is '\\' or '(' or ')')
                builder.Append('\\');
            builder.Append(value);
        }
        return builder.ToString();
    }

    sealed record PdfPage(string Title, IReadOnlyList<string> Paragraphs, byte[]? Jpeg, int ImageWidth, int ImageHeight);
}
