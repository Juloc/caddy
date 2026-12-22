using Base.Ocr;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Base.Tests;

// Drawing one page of a PDF as a picture (OCR-01): the PDF is made in the test, no fixture file.
public class PdfRenderTests
{
    private static byte[] Pdf(int pages)
    {
        var b = new PdfDocumentBuilder();
        for (var i = 0; i < pages; i++) b.AddPage(PageSize.A4).AddText("page " + (i + 1), 24, new PdfPoint(60, 700), b.AddStandard14Font(Standard14Font.Helvetica));
        return b.Build();
    }

    private static async Task<Base.Core.Result<byte[]>> Render(byte[] bytes, int page, int width)
    {
        var dir = Directory.CreateTempSubdirectory("base-pdfrender-");
        try
        {
            var path = Path.Combine(dir.FullName, "a.pdf");
            File.WriteAllBytes(path, bytes);
            return await new PdfRender().RenderPageAsync(path, page, width, CancellationToken.None);
        }
        finally { dir.Delete(true); }
    }

    private static SKImageInfo Info(byte[] picture) => SKCodec.Create(new SKMemoryStream(picture))!.Info;

    [Fact]
    public async Task Page_one_of_a_two_page_PDF_is_drawn_at_the_asked_width_and_page_three_is_refused()
    {
        var pdf = Pdf(2);
        var one = await Render(pdf, 0, 300);
        Assert.True(one.Ok, one.Error?.Code);
        var info = Info(one.Value);
        Assert.Equal(300, info.Width);
        Assert.Equal(SKEncodedImageFormat.Webp, SKCodec.Create(new SKMemoryStream(one.Value))!.EncodedFormat);
        Assert.InRange(info.Height, 380, 460);                       // A4 on 300 pixels
        Assert.True((await Render(pdf, 1, 300)).Ok);
        Assert.Equal("ocr_no_such_page", (await Render(pdf, 2, 300)).Error!.Code);
        Assert.Equal("ocr_no_such_page", (await Render(pdf, -1, 300)).Error!.Code);
    }

    [Fact]
    public async Task Garbage_and_a_missing_file_are_unreadable_and_never_throw()
    {
        Assert.Equal("ocr_unreadable", (await Render("this is no pdf"u8.ToArray(), 0, 300)).Error!.Code);
        Assert.Equal("ocr_unreadable", (await Render(Pdf(1)[..200], 0, 300)).Error!.Code);
        var gone = await new PdfRender().RenderPageAsync(Path.Combine(Path.GetTempPath(), "base-pdfrender-none.pdf"), 0, 300, CancellationToken.None);
        Assert.Equal("ocr_unreadable", gone.Error!.Code);
    }

    [Fact]
    public async Task The_width_is_clamped_to_64_and_1600()
    {
        var pdf = Pdf(1);
        Assert.Equal(1600, Info((await Render(pdf, 0, 100_000)).Value).Width);
        Assert.Equal(64, Info((await Render(pdf, 0, 1)).Value).Width);
    }

    [Fact]
    public async Task Two_renders_at_once_run_one_after_another()
    {
        var dir = Directory.CreateTempSubdirectory("base-pdfrender-");
        try
        {
            var path = Path.Combine(dir.FullName, "a.pdf");
            File.WriteAllBytes(path, Pdf(2));
            var render = new PdfRender();
            using var cancelled = new CancellationTokenSource();
            var first = render.RenderPageAsync(path, 0, 1600, CancellationToken.None);
            var second = render.RenderPageAsync(path, 1, 1600, CancellationToken.None);
            var both = await Task.WhenAll(first, second);
            Assert.All(both, r => Assert.True(r.Ok, r.Error?.Code));
            // the gate is shared by every instance: a render waiting behind another is cancelled while it waits, without a picture
            var held = render.RenderPageAsync(path, 0, 1600, CancellationToken.None);
            var waiting = new PdfRender().RenderPageAsync(path, 0, 1600, cancelled.Token);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.True((await held).Ok);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task A_very_tall_page_is_drawn_narrower_inside_the_box_never_as_a_huge_picture()
    {
        var b = new PdfDocumentBuilder();
        b.AddPage(100, 4000).AddText("tall", 12, new PdfPoint(10, 3900), b.AddStandard14Font(Standard14Font.Helvetica));
        var r = await Render(b.Build(), 0, 300);
        Assert.True(r.Ok);
        var info = Info(r.Value!);
        Assert.True(info.Height <= 1200, $"height {info.Height}");
        Assert.True(info.Width <= 300, $"width {info.Width}");
    }

    // ---- hostile files (the owner's yes of 14 Dec came with "test it with a broken and a hostile PDF first"): written by hand, so nothing repairs them on the way in ----

    /// <summary>A PDF from raw objects (numbered from 1, the catalogue first) with a correct cross-reference table: what PDFium reads is exactly what the test wrote.</summary>
    private static byte[] Raw(params byte[][] objects)
    {
        var o = new MemoryStream();
        void W(string t) { var b = System.Text.Encoding.Latin1.GetBytes(t); o.Write(b); }
        W("%PDF-1.7\n");
        var at = new List<long>();
        for (var i = 0; i < objects.Length; i++) { at.Add(o.Position); W($"{i + 1} 0 obj\n"); o.Write(objects[i]); W("\nendobj\n"); }
        var xref = o.Position;
        W($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var a in at) W($"{a:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return o.ToArray();
    }

    private static byte[] T(string text) => System.Text.Encoding.Latin1.GetBytes(text);

    private static async Task Harmless(byte[] pdf, int width = 300)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var r = await Render(pdf, 0, width);                                     // never throws
        Assert.True(started.Elapsed < PdfRender.Timeout + TimeSpan.FromSeconds(5), $"took {started.Elapsed}");
        if (!r.Ok) { Assert.StartsWith("ocr_", r.Error!.Code); return; }
        var info = Info(r.Value);
        Assert.True(info.Width <= width && info.Height <= width * 4, $"{info.Width} x {info.Height}");
    }

    [Fact]
    public async Task A_page_of_absurd_size_or_with_no_size_is_drawn_inside_the_box_or_refused()
    {
        foreach (var box in new[] { "[0 0 14400 14400]", "[0 0 1e9 1e9]", "[0 0 1000000 1]", "[0 0 1 1000000]", "[0 0 0 0]", "[0 0 -500 -800]", "[0 0 nan 5]" })
            await Harmless(Raw(T("<< /Type /Catalog /Pages 2 0 R >>"), T("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"), T($"<< /Type /Page /Parent 2 0 R /MediaBox {box} >>")), 1600);
    }

    [Fact]
    public async Task A_page_tree_that_points_at_itself_and_a_page_count_that_lies_end_without_a_hang()
    {
        await Harmless(Raw(T("<< /Type /Catalog /Pages 2 0 R >>"), T("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"), T("<< /Type /Pages /Parent 2 0 R /Kids [2 0 R 3 0 R] /Count 1 >>")));
        await Harmless(Raw(T("<< /Type /Catalog /Pages 2 0 R >>"), T("<< /Type /Pages /Kids [3 0 R 3 0 R 3 0 R] /Count 2000000000 >>"), T("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>")));
        await Harmless(Raw(T("<< /Type /Catalog /Pages 1 0 R >>")));
    }

    [Fact]
    public async Task A_content_stream_that_inflates_to_64_MB_and_a_cut_file_are_answered_in_time()
    {
        var zeros = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(zeros, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var block = new byte[1 << 20];
            Array.Fill(block, (byte)' ');
            for (var i = 0; i < 64; i++) z.Write(block);
        }
        var packed = zeros.ToArray();
        var stream = T($"<< /Length {packed.Length} /Filter /FlateDecode >>\nstream\n").Concat(packed).Concat(T("\nendstream")).ToArray();
        var bomb = Raw(T("<< /Type /Catalog /Pages 2 0 R >>"), T("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"), T("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>"), stream);
        Assert.True(bomb.Length < 1 << 20, $"{bomb.Length} bytes");
        await Harmless(bomb);
        await Harmless(bomb[..(bomb.Length / 2)]);
        await Harmless(Pdf(3)[..^40]);
    }
}
