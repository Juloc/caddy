using System.IO.Compression;
using System.Text;
using Base.Core;
using Base.Ocr;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Base.Tests;

// Reading text from pictures and PDFs (OCR-01): the pure parts (strips, the digital decision, the page count), the limits that refuse before anything is decoded, and two real reads.
public class OcrTests
{
    private static OcrReader Reader(Action<OcrOptions>? configure = null)
    {
        var o = new OcrOptions();
        configure?.Invoke(o);
        return new OcrReader(o);
    }

    private static string Temp(string name, byte[] bytes)
    {
        var dir = Directory.CreateTempSubdirectory("base-ocr-");
        var path = Path.Combine(dir.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void Gone(string path) => Directory.Delete(Path.GetDirectoryName(path)!, true);

    private static async Task<Result<OcrResult>> Read(OcrReader reader, string name, byte[] bytes, string mediaType)
    {
        var path = Temp(name, bytes);
        try { return await reader.ReadAsync(path, mediaType, CancellationToken.None); }
        finally { Gone(path); }
    }

    /// <summary>A minimal PDF text with <paramref name="pages"/> page objects and a page tree that claims <paramref name="claimed"/> (the cross-reference table is never read, so none is written).</summary>
    private static byte[] PdfWithPages(int pages, long claimed) =>
        Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Count " + claimed + " /Kids [] >>\nendobj\n"
            + string.Concat(Enumerable.Range(0, pages).Select(i => $"{i + 3} 0 obj\n<< /Type /Page /Parent 2 0 R >>\nendobj\n")) + "trailer\n<< /Root 1 0 R >>\n%%EOF\n");

    private static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(bytes);
        return output.ToArray();
    }

    // ---- pure parts ----

    [Fact]
    public void A_tall_picture_is_cut_into_strips_that_overlap_and_every_line_belongs_to_exactly_one()
    {
        Assert.Single(Layout.Strips(1000, 1500, 100));
        Assert.Empty(Layout.Strips(0, 1500, 100));
        var strips = Layout.Strips(4000, 1500, 100);
        Assert.Equal([0, 1400, 2800], strips.Select(s => s.Y0));
        Assert.Equal([1500, 1500, 1200], strips.Select(s => s.Height));
        Assert.All(strips, s => Assert.True(s.Y0 + s.Height <= 4000));
        Assert.Equal(4000, strips[^1].Y0 + strips[^1].Height);
        // a line whose centre lies in the overlap of two strips is seen by both of them but kept by one
        Assert.Equal(1, strips.Count(s => s.Keeps(1450f)));
        Assert.Equal(1, strips.Count(s => s.Keeps(1449.9f)));
        for (var y = 0f; y < 4000; y += 7.3f) Assert.Equal(1, strips.Count(s => s.Keeps(y)));
        // the overlap never makes a loop that does not end, whatever the numbers
        Assert.True(Layout.Strips(10_000, 100, 100).Count < 10_000);
        Assert.True(Layout.Strips(10_000, 1, 0).Count == 10_000);
    }

    [Fact]
    public void A_pdf_page_is_digital_when_it_has_enough_letters_and_no_picture_over_a_fifth_of_it()
    {
        var o = new OcrOptions();
        Assert.True(Layout.IsDigital(40, 0, o));
        Assert.True(Layout.IsDigital(500, 0.2, o));
        Assert.False(Layout.IsDigital(39, 0, o));
        Assert.False(Layout.IsDigital(500, 0.21, o));      // a scan with a text layer laid over it is read as a picture
        Assert.False(Layout.IsDigital(0, 0, o));
    }

    [Fact]
    public void The_words_of_a_digital_page_become_lines_from_top_to_bottom_and_left_to_right()
    {
        var lines = Layout.Lines([("EUR", 100, 10, 130, 20), ("Summe", 10, 11, 60, 21), ("Danke", 10, 40, 60, 50), ("12,34", 65, 10, 95, 20), (" ", 0, 0, 1, 1)], 2);
        Assert.Equal(["Summe 12,34 EUR", "Danke"], lines.Select(l => l.Text));
        Assert.All(lines, l => { Assert.Equal(2, l.Page); Assert.Equal(1f, l.Confidence); });
        Assert.Equal(10f, lines[0].X0);
        Assert.Equal(130f, lines[0].X1);
    }

    [Fact]
    public void The_limits_of_a_picture_are_two_hundred_megapixels_for_jpeg_and_forty_for_the_rest_and_nothing_else_is_read()
    {
        Assert.Null(Layout.PictureRefusal("jpeg", 14_000, 14_000));
        Assert.Equal("ocr_too_large", Layout.PictureRefusal("jpeg", 15_000, 14_000));
        Assert.Null(Layout.PictureRefusal("png", 6_000, 6_000));
        Assert.Equal("ocr_too_large", Layout.PictureRefusal("png", 7_000, 6_000));
        Assert.Equal("ocr_too_large", Layout.PictureRefusal("webp", 40_001, 1_000));
        Assert.Equal("ocr_too_large", Layout.PictureRefusal("gif", 100_000, 100_000));
        Assert.Equal("ocr_unreadable", Layout.PictureRefusal("other", 10, 10));
        Assert.Equal("ocr_unreadable", Layout.PictureRefusal("png", 0, 10));
    }

    [Fact]
    public void The_pages_of_a_pdf_are_counted_from_the_bytes_whatever_the_page_tree_claims_and_whatever_the_table_looks_like()
    {
        int? Count(byte[] pdf) => PdfPages.CountObjects(new MemoryStream(pdf), CancellationToken.None);
        Assert.Equal(3, Count(PdfWithPages(3, 3)));
        Assert.Equal(1, Count(PdfWithPages(1, 1)));
        Assert.Equal(2, Count(PdfWithPages(2, 9_999_999_999)));                 // a page tree that claims billions of pages
        Assert.Equal(12, Count(PdfWithPages(12, 1)));                           // or one page while it holds twelve
        Assert.Equal(2, Count(Encoding.ASCII.GetBytes("%PDF-1.7\nstartxref\n99999999999\n/Type\n\t/Page\r\n<< /Type/Page >>\nxref\n0 -1\ngarbage\n%%EOF")));   // a broken table, odd white space
        Assert.Null(Count([]));
        Assert.Null(Count(Encoding.ASCII.GetBytes("this is no pdf")));
        Assert.Null(Count(Encoding.ASCII.GetBytes("<< /Type /Pages /Count 5 >>")));       // /Pages is no page
        // pages inside a compressed object stream are found by inflating it
        var inside = Deflate(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("<< /Type /Page >> ", 4))));
        var packed = Encoding.ASCII.GetBytes("%PDF-1.5\n5 0 obj\n<< /Type /ObjStm /Length " + inside.Length + " >>\nstream\n").Concat(inside).Concat(Encoding.ASCII.GetBytes("\nendstream\nendobj\n%%EOF")).ToArray();
        Assert.Equal(4, Count(packed));
    }

    [Fact]
    public void The_public_count_gives_the_pages_PdfPig_reads_and_refuses_a_broken_a_too_long_or_a_missing_file_with_the_codes_of_the_reader()
    {
        static byte[] Pdf(int pages)
        {
            var b = new PdfDocumentBuilder();
            for (var i = 0; i < pages; i++) b.AddPage(PageSize.A4).AddText("page " + (i + 1), 12, new PdfPoint(25, 700), b.AddStandard14Font(Standard14Font.Helvetica));
            return b.Build();
        }
        var ct = CancellationToken.None;
        Assert.Equal(1, PdfPages.Count(new MemoryStream(Pdf(1)), ct).Value);
        Assert.Equal(3, PdfPages.Count(new MemoryStream(Pdf(3)), ct).Value);
        var path = Temp("three.pdf", Pdf(3));
        try
        {
            Assert.Equal(3, PdfPages.Count(path, ct).Value);
            Assert.Equal(3, PdfPages.Count(path, ct, maxPages: 3).Value);
            Assert.Equal("ocr_too_many_pages", PdfPages.Count(path, ct, maxPages: 2).Error!.Code);
        }
        finally { Gone(path); }
        // broken: no pages at all, a file of nothing, a start of a PDF that PdfPig cannot follow, and a page tree that lies (the bytes show two pages, the library cannot open it)
        Assert.Equal("ocr_unreadable", PdfPages.Count(new MemoryStream(Encoding.ASCII.GetBytes("this is no pdf")), ct).Error!.Code);
        Assert.Equal("ocr_unreadable", PdfPages.Count(new MemoryStream([]), ct).Error!.Code);
        Assert.Equal("ocr_unreadable", PdfPages.Count(new MemoryStream(Pdf(2)[..200]), ct).Error!.Code);
        Assert.Equal("ocr_unreadable", PdfPages.Count(new MemoryStream(PdfWithPages(2, 9_999_999_999)), ct).Error!.Code);
        Assert.Equal("ocr_too_many_pages", PdfPages.Count(new MemoryStream(PdfWithPages(12, 12)), ct, maxPages: 10).Error!.Code);           // found in the bytes, before the library opens it
        Assert.Equal("ocr_unreadable", PdfPages.Count(Path.Combine(Path.GetTempPath(), "base-ocr-no-such-file.pdf"), ct).Error!.Code);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPages.Count(new MemoryStream(Pdf(1)), cancelled.Token));
    }

    [Fact]
    public void A_compressed_stream_that_swells_is_not_inflated_beyond_its_cap_and_a_cancelled_count_stops()
    {
        // 40 MB of zeros deflate to a few kilobytes; the count stops at 16 MiB per stream instead of filling the memory
        var bomb = Deflate(new byte[40 * 1024 * 1024]);
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.5\n1 0 obj\n<< /Length " + bomb.Length + " >>\nstream\n").Concat(bomb).Concat(Encoding.ASCII.GetBytes("\nendstream\nendobj\n%%EOF")).ToArray();
        Assert.Null(PdfPages.CountObjects(new MemoryStream(pdf), CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPages.CountObjects(new MemoryStream(PdfWithPages(2, 2)), cancelled.Token));
    }

    // ---- limits: refused before anything is decoded (no model is loaded for any of these) ----

    [Fact]
    public async Task A_file_over_the_byte_limit_a_pdf_over_the_page_limit_and_a_picture_over_the_pixel_limit_are_refused_before_they_are_read()
    {
        using var reader = Reader(o => o.MaxBytes = 1000);
        Assert.Equal("ocr_too_large", (await Read(reader, "big.png", new byte[1001], "image/png")).Error?.Code);

        using var pages = Reader();
        var many = await Read(pages, "many.pdf", PdfWithPages(11, 11), "application/pdf");
        Assert.Equal("ocr_too_many_pages", many.Error?.Code);
        var lying = await Read(pages, "lying.pdf", PdfWithPages(11, 1), "application/pdf");          // the page tree says one page, the bytes hold eleven
        Assert.Equal("ocr_too_many_pages", lying.Error?.Code);

        using var pixels = Reader();
        var huge = await Read(pixels, "huge.png", ForgedPng(7000, 6000), "image/png");               // 42 megapixels, over the 40 of a png
        Assert.Equal("ocr_too_large", huge.Error?.Code);
        var thin = await Read(pixels, "thin.png", ForgedPng(1, 30_000), "image/png");               // few pixels, but it would scale to 36 million rows
        Assert.Equal("ocr_too_large", thin.Error?.Code);
    }

    [Fact]
    public async Task What_is_no_picture_no_pdf_or_not_there_is_unreadable_and_a_cancelled_read_throws()
    {
        using var reader = Reader();
        Assert.Equal("ocr_unreadable", (await Read(reader, "x.png", Encoding.ASCII.GetBytes("not a picture at all"), "image/png")).Error?.Code);
        Assert.Equal("ocr_unreadable", (await Read(reader, "x.pdf", Encoding.ASCII.GetBytes("not a pdf either"), "application/pdf")).Error?.Code);
        Assert.Equal("ocr_unreadable", (await Read(reader, "x.txt", PdfWithPages(1, 1), "text/plain")).Error?.Code);
        Assert.Equal("ocr_unreadable", (await reader.ReadAsync(Path.Combine(Path.GetTempPath(), "base-ocr-none-" + Guid.NewGuid().ToString("N") + ".png"), "image/png", CancellationToken.None)).Error?.Code);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var path = Temp("a.pdf", PdfWithPages(1, 1));
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(path, "application/pdf", cancelled.Token)); }
        finally { Gone(path); }
    }

    [Fact]
    public void An_app_opts_in_with_one_call_and_gets_one_reader()
    {
        using var provider = new ServiceCollection().AddBaseOcr(o => o.MaxPdfPages = 3).BuildServiceProvider();
        Assert.Same(provider.GetRequiredService<IOcr>(), provider.GetRequiredService<IOcr>());
        Assert.Equal(3, provider.GetRequiredService<OcrOptions>().MaxPdfPages);
        Assert.Equal(1200, new OcrOptions().Width);
    }

    [Fact]
    public void Every_turn_of_the_exif_origin_puts_the_corners_of_the_picture_inside_the_turned_picture()
    {
        // 300 wide, 200 high: the origins 5 to 8 swap the sides
        foreach (var origin in Enum.GetValues<SKEncodedOrigin>().Where(o => o != SKEncodedOrigin.Default))
        {
            var swapped = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            float w = swapped ? 200 : 300, h = swapped ? 300 : 200;
            var m = Base.Ocr.Picture.Turn(origin, 300, 200);
            var corners = new[] { new SKPoint(0, 0), new SKPoint(300, 0), new SKPoint(0, 200), new SKPoint(300, 200) }.Select(m.MapPoint).ToArray();
            Assert.All(corners, c => { Assert.InRange(c.X, -0.01f, w + 0.01f); Assert.InRange(c.Y, -0.01f, h + 0.01f); });
            Assert.Equal(4, corners.Select(c => (Math.Round(c.X), Math.Round(c.Y))).Distinct().Count());
        }
        // the common phone photo: a turn of 90 degrees clockwise (RightTop) puts the top left corner of the sensor at the top right
        var turned = Base.Ocr.Picture.Turn(SKEncodedOrigin.RightTop, 300, 200).MapPoint(0, 0);
        Assert.Equal((200f, 0f), (turned.X, turned.Y));
    }

    // ---- the engine is released when it has been idle (decision 613); a blank picture is enough: the engine is made before it looks for text ----

    private static byte[] BlankPicture()
    {
        using var bitmap = new SKBitmap(200, 100, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public async Task The_engine_is_released_after_the_idle_time_by_the_clock_and_the_next_read_makes_it_again()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var options = new OcrOptions { IdleRelease = TimeSpan.FromMinutes(2) };
        using var reader = new OcrReader(options, clock);
        Assert.False(reader.EngineLoaded);
        Assert.False(reader.ReleaseIfIdle());                                            // nothing to release before the first read
        Assert.True((await Read(reader, "a.png", BlankPicture(), "image/png")).Ok);
        Assert.True(reader.EngineLoaded);
        clock.Advance(TimeSpan.FromSeconds(119));
        Assert.False(reader.ReleaseIfIdle());                                            // not idle long enough
        Assert.True(reader.EngineLoaded);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(reader.ReleaseIfIdle());
        Assert.False(reader.EngineLoaded);
        Assert.False(reader.ReleaseIfIdle());
        Assert.True((await Read(reader, "b.png", BlankPicture(), "image/png")).Ok);      // the next call loads it again
        Assert.True(reader.EngineLoaded);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True((await Read(reader, "c.png", BlankPicture(), "image/png")).Ok);      // a read renews the idle time
        clock.Advance(TimeSpan.FromSeconds(100));
        Assert.False(reader.ReleaseIfIdle());
    }

    [Fact]
    public async Task The_timer_releases_an_idle_engine_by_itself_and_zero_keeps_it()
    {
        using var reader = Reader(o => o.IdleRelease = TimeSpan.FromMilliseconds(200));
        Assert.True((await Read(reader, "a.png", BlankPicture(), "image/png")).Ok);
        Assert.True(reader.EngineLoaded);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (reader.EngineLoaded && DateTime.UtcNow < until) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(reader.EngineLoaded);
        Assert.True((await Read(reader, "b.png", BlankPicture(), "image/png")).Ok);      // and it works again
        Assert.True(reader.EngineLoaded);

        var clock = new ManualTime(DateTimeOffset.UtcNow);
        using var keep = new OcrReader(new OcrOptions { IdleRelease = TimeSpan.Zero }, clock);
        Assert.True((await Read(keep, "c.png", BlankPicture(), "image/png")).Ok);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.False(keep.ReleaseIfIdle());
        Assert.True(keep.EngineLoaded);
        Assert.Equal(TimeSpan.FromMinutes(2), new OcrOptions().IdleRelease);              // the default
    }

    // ---- real reads (they need the models of the package, and a font of the system to draw the text: without one they are skipped) ----

    /// <summary>A white picture of 1200 x <paramref name="height"/> pixels with each text in black (about 60 px high) at its y.</summary>
    private static byte[] TextPicture(int height, params (string Text, int Y)[] texts)
    {
        using var bitmap = new SKBitmap(1200, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var font = new SKFont(SKTypeface.Default, 60);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            foreach (var (text, y) in texts) canvas.DrawText(text, 60, y, font, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static void NeedAFont() => Assert.SkipWhen(SKTypeface.Default is null || !SKFontManager.Default.FontFamilies.Any(), "no font on this machine to draw text with");

    private static string Squash(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    [Fact]
    public async Task A_picture_of_text_is_read_in_strips_with_boxes_in_page_coordinates_and_a_line_on_the_cut_is_found_once()
    {
        NeedAFont();
        using var reader = Reader();
        // 3200 rows scale to 3200 (it is 1200 wide): strips start at 0, 1400 and 2800; the middle line sits in the overlap of the first two strips
        var result = await Read(reader, "receipt.png", TextPicture(3200, ("Summe 12,34 EUR", 200), ("Kaffee und Kuchen", 1450), ("Danke fuer den Einkauf", 2600)), "image/png");
        Assert.True(result.Ok, result.Error?.Message);
        Assert.Equal("ocr", result.Value.Engine);
        Assert.Equal(1, result.Value.Pages);
        var lines = result.Value.Lines;
        Assert.Contains(lines, l => Squash(l.Text).Contains("summe") && Squash(l.Text).Contains("1234"));
        var cut = lines.Where(l => Squash(l.Text).Contains("kaffee")).ToList();
        Assert.Single(cut);
        var late = lines.Single(l => Squash(l.Text).Contains("danke"));
        Assert.InRange(late.Y0, 2450, 2650);                               // mapped back from the strip to the whole picture
        Assert.All(lines, l => { Assert.Equal(1, l.Page); Assert.InRange(l.Confidence, 0.3f, 1f); Assert.True(l.X1 > l.X0 && l.Y1 > l.Y0); });
        Assert.True(lines.Zip(lines.Skip(1)).All(p => p.First.Y0 <= p.Second.Y0 + 1000));
    }

    [Fact]
    public async Task A_digital_pdf_gives_its_text_without_a_model_and_a_scanned_one_is_read_from_its_picture()
    {
        using var reader = Reader();
        var digital = new PdfDocumentBuilder();
        digital.AddPage(PageSize.A4).AddText("Summe 12,34 EUR danke fuer Ihren Einkauf bei uns heute", 12, new PdfPoint(25, 700), digital.AddStandard14Font(Standard14Font.Helvetica));
        var text = await Read(reader, "digital.pdf", digital.Build(), "application/pdf");
        Assert.True(text.Ok, text.Error?.Message);
        Assert.Equal("pdf_text", text.Value.Engine);
        Assert.Equal(1, text.Value.Pages);
        var line = Assert.Single(text.Value.Lines);
        Assert.Equal("Summe 12,34 EUR danke fuer Ihren Einkauf bei uns heute", line.Text);
        Assert.Equal(1, line.Page);
        Assert.InRange(line.Y0, 125, 145);                                 // y runs down from the top of the page (PDF counts up from the bottom): 842 - 700 less the height of the letters

        NeedAFont();
        var scan = new PdfDocumentBuilder();
        scan.AddPage(PageSize.A4).AddPng(TextPicture(1600, ("Summe 12,34 EUR", 300)), new PdfRectangle(0, 0, 595, 842));
        var picture = await Read(reader, "scan.pdf", scan.Build(), "application/pdf");
        Assert.True(picture.Ok, picture.Error?.Message);
        Assert.Equal("ocr", picture.Value.Engine);
        Assert.Contains(picture.Value.Lines, l => Squash(l.Text).Contains("summe") && l.Page == 1);
    }

    /// <summary>A PNG of one pixel whose header says <paramref name="width"/> by <paramref name="height"/> (the checksum is made again, so the decoder accepts the header): the limits are checked on the header, so no pixel of it is ever made.</summary>
    private static byte[] ForgedPng(uint width, uint height)
    {
        using var bitmap = new SKBitmap(1, 1);
        using var image = SKImage.FromBitmap(bitmap);
        var png = image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        foreach (var (at, value) in new[] { (16, width), (20, height) })
        {
            png[at] = (byte)(value >> 24); png[at + 1] = (byte)(value >> 16); png[at + 2] = (byte)(value >> 8); png[at + 3] = (byte)value;
        }
        var crc = 0xFFFFFFFFu;                       // CRC-32 of the chunk type and the 13 bytes of IHDR (bytes 12 to 28)
        for (var i = 12; i < 29; i++)
        {
            crc ^= png[i];
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        crc = ~crc;
        png[29] = (byte)(crc >> 24); png[30] = (byte)(crc >> 16); png[31] = (byte)(crc >> 8); png[32] = (byte)crc;
        return png;
    }
}
