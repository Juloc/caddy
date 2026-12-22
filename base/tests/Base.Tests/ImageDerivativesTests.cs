using System.Text;
using Base.Web.Images;
using NetVips;

namespace Base.Tests;

/// <summary>
/// The derivatives of pictures (FILE-06, decision 410), shared by the file thumbnails and the photo app: the limits of the decoder (the pixel cap, the loaders that are blocked), the EXIF orientation, the simple edits and that no metadata is kept.
/// They need no database. The pictures are made in the test; a result is read back through the WebP loader of a FILE (the loaders of a buffer are blocked, as they must be).
/// </summary>
public class ImageDerivativesTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("derivatives-");

    public void Dispose() => _dir.Delete(true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A JPEG whose pixels are <paramref name="width"/> by <paramref name="height"/> as stored, with this EXIF orientation.</summary>
    private string Jpeg(string name, int width, int height, int orientation = 1)
    {
        using var plain = Image.Black(width, height) + 100;
        using var tagged = plain.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation));
        return Write(name, tagged.WriteToBuffer(".jpg"));
    }

    /// <summary>The size of a lossy WebP, from the header of its first frame (14 bits each).</summary>
    internal static (int Width, int Height) Size(byte[] webp)
    {
        Assert.Equal("RIFF", Encoding.ASCII.GetString(webp, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(webp, 8, 4));
        Assert.Equal("VP8 ", Encoding.ASCII.GetString(webp, 12, 4));
        return ((webp[26] | webp[27] << 8) & 0x3FFF, (webp[28] | webp[29] << 8) & 0x3FFF);
    }

    /// <summary>The mean brightness (0 to 255) of a rectangle of the result, read back through the WebP loader of a file.</summary>
    private double Brightness(byte[] webp, int left, int top, int width, int height)
    {
        using var image = Image.NewFromFile(Write("back-" + Guid.NewGuid().ToString("N") + ".webp", webp));
        using var area = image.ExtractArea(left, top, width, height);
        using var one = area.Bands > 1 ? area.ExtractBand(0) : area.Copy();
        return one.Avg();
    }

    /// <summary>400 by 200 PNG: the left half black, the right half white.</summary>
    private string HalfAndHalf()
    {
        using var black = Image.Black(200, 200);
        using var white = (Image.Black(200, 200) + 255).Cast(Enums.BandFormat.Uchar);
        using var both = black.Join(white, Enums.Direction.Horizontal);
        return Write("halves.png", both.WriteToBuffer(".png"));
    }

    [Fact]
    public async Task A_picture_comes_out_in_each_size_asked_for_and_is_never_enlarged()
    {
        var path = Jpeg("big.jpg", 3000, 2000);
        var sizes = await ImageDerivatives.WebpAsync(path, [256, 1600], ct: Ct);
        Assert.Equal((256, 171), Size(sizes[256]));
        Assert.Equal((1600, 1067), Size(sizes[1600]));
        var small = await ImageDerivatives.WebpAsync(Jpeg("small.jpg", 100, 50), 256, ct: Ct);
        Assert.Equal((100, 50), Size(small));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ImageDerivatives.WebpAsync(path, 8, ct: Ct));
    }

    [Theory]
    [InlineData(1, 80, 40)]
    [InlineData(3, 80, 40)]
    [InlineData(6, 40, 80)]
    [InlineData(8, 40, 80)]
    public async Task The_exif_orientation_is_applied_so_that_an_orientation_of_6_is_portrait(int orientation, int width, int height)
    {
        var bytes = await ImageDerivatives.WebpAsync(Jpeg("o.jpg", 80, 40, orientation), 256, ct: Ct);
        Assert.Equal((width, height), Size(bytes));
        var edited = await ImageDerivatives.WebpAsync(Jpeg("o2.jpg", 80, 40, orientation), 256, new ImageEdit(Mirror: true), ct: Ct);      // the edit path turns it upright too
        Assert.Equal((width, height), Size(edited));
    }

    [Fact]
    public async Task A_crop_and_a_turn_change_the_size_as_asked_and_the_crop_is_in_pixels_of_the_upright_picture()
    {
        var path = HalfAndHalf();
        Assert.Equal((200, 100), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Crop: new ImageCrop(50, 50, 200, 100)), ct: Ct)));
        Assert.Equal((100, 200), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 90, Crop: new ImageCrop(50, 50, 200, 100)), ct: Ct)));
        Assert.Equal((200, 100), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 180, Crop: new ImageCrop(50, 50, 200, 100)), ct: Ct)));
        Assert.Equal((100, 200), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 270, Crop: new ImageCrop(50, 50, 200, 100)), ct: Ct)));
        Assert.Equal((256, 128), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Crop: new ImageCrop(0, 0, 400, 200)), ct: Ct)));       // the whole picture, shrunk
        Assert.Equal((256, 128), Size(await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(), ct: Ct)));                                              // no edit at all

        // a picture stored 80 by 40 with orientation 6 is 40 by 80 upright: that is the frame of the crop
        var phone = Jpeg("phone.jpg", 80, 40, 6);
        Assert.Equal((20, 40), Size(await ImageDerivatives.WebpAsync(phone, 256, new ImageEdit(Crop: new ImageCrop(10, 40, 20, 40)), ct: Ct)));
        var wide = await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(phone, 256, new ImageEdit(Crop: new ImageCrop(0, 0, 80, 40)), ct: Ct));
        Assert.Equal(ImageRefusal.BadEdit, wide.Reason);

        // a large JPEG is shrunk while it loads and the crop still lands on the same part of the picture
        var big = Jpeg("big.jpg", 4000, 3000);
        Assert.Equal((256, 192), Size(await ImageDerivatives.WebpAsync(big, 256, new ImageEdit(Crop: new ImageCrop(0, 0, 2000, 1500)), ct: Ct)));
    }

    [Fact]
    public async Task A_turn_goes_clockwise_a_mirror_swaps_left_and_right_and_the_crop_comes_first()
    {
        var path = HalfAndHalf();                                                                                    // left black, right white
        var plain = await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Crop: new ImageCrop(0, 0, 400, 200)), ct: Ct);
        Assert.True(Brightness(plain, 5, 5, 20, 20) < 60 && Brightness(plain, 230, 100, 20, 20) > 200);
        var mirrored = await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Mirror: true, Crop: new ImageCrop(0, 0, 400, 200)), ct: Ct);
        Assert.True(Brightness(mirrored, 5, 5, 20, 20) > 200 && Brightness(mirrored, 230, 100, 20, 20) < 60);
        var turned = await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 90), ct: Ct);                 // clockwise: the left edge becomes the top
        Assert.Equal((128, 256), Size(turned));
        Assert.True(Brightness(turned, 40, 5, 20, 20) < 60 && Brightness(turned, 40, 230, 20, 20) > 200);
        // the crop is made before the turn: it takes the black left half, whatever is done to it afterwards
        var cropped = await ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 90, Mirror: true, Crop: new ImageCrop(0, 0, 200, 200)), ct: Ct);
        Assert.True(Brightness(cropped, 20, 20, 100, 100) < 60);
    }

    [Fact]
    public async Task A_bad_edit_is_refused_before_the_picture_is_opened()
    {
        var path = HalfAndHalf();
        foreach (var edit in new[] { new ImageEdit(Rotate: 45), new ImageEdit(Rotate: -90), new ImageEdit(Crop: new ImageCrop(-1, 0, 10, 10)), new ImageEdit(Crop: new ImageCrop(0, 0, 0, 10)), new ImageEdit(Crop: new ImageCrop(390, 0, 20, 10)), new ImageEdit(Crop: new ImageCrop(0, 190, 10, 20)), new ImageEdit(Crop: new ImageCrop(400, 0, 1, 1)) })
            Assert.Equal(ImageRefusal.BadEdit, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(path, 256, edit, ct: Ct))).Reason);
        Assert.Equal(ImageRefusal.BadEdit, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(Path.Combine(_dir.FullName, "none.png"), 256, new ImageEdit(Rotate: 7), ct: Ct))).Reason);
    }

    [Fact]
    public async Task A_picture_above_the_pixel_cap_is_refused_from_its_header_with_or_without_an_edit()
    {
        var forgedPng = Write("forged.png", FileTests.ForgedPng(60000));                      // 3.6 gigapixels by its header, one pixel of data
        var justOver = Write("over.png", FileTests.ForgedPng(6400));                           // 41 megapixels, the cap of a PNG is 40
        var forgedJpeg = Write("forged.jpg", FileTests.ForgedJpeg(20000, 20000));              // 400 megapixels, the cap of a JPEG is 200
        foreach (var path in new[] { forgedPng, justOver, forgedJpeg })
        {
            Assert.Equal(ImageRefusal.TooLarge, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(path, 256, ct: Ct))).Reason);
            Assert.Equal(ImageRefusal.TooLarge, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Rotate: 90), ct: Ct))).Reason);
        }
        Assert.Equal(ImageRefusal.TooLarge, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(forgedPng, [256, 1600], ct: Ct))).Reason);
    }

    [Fact]
    public async Task A_type_that_is_blocked_garbage_and_a_missing_file_are_refused_as_unreadable()
    {
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10'/></svg>"u8.ToArray();
        var cases = new Dictionary<string, byte[]>
        {
            ["vector.png"] = svg,                                                                          // an SVG that says it is a PNG
            ["vector.svg"] = svg,
            ["scan.tif"] = Image.Black(10, 10).WriteToBuffer(".tif"),
            ["scan.png"] = Image.Black(10, 10).WriteToBuffer(".tif"),                                      // a TIFF under a PNG name
            ["garbage.png"] = [.. FileTests.ForgedPng(10)[..40], .. new byte[500]],
            ["empty.jpg"] = [],
        };
        foreach (var (name, bytes) in cases)
        {
            var path = Write(name, bytes);
            Assert.True(ImageRefusal.Unreadable == (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(path, 256, ct: Ct))).Reason, name);
            Assert.True(ImageRefusal.Unreadable == (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(path, 256, new ImageEdit(Mirror: true), ct: Ct))).Reason, name);
        }
        Assert.Equal(ImageRefusal.Unreadable, (await Assert.ThrowsAsync<ImageRefusedException>(() => ImageDerivatives.WebpAsync(Path.Combine(_dir.FullName, "missing.jpg"), 256, ct: Ct))).Reason);
    }

    [Fact]
    public async Task The_default_list_is_the_four_types_of_FILE_02_and_an_extra_loader_is_only_for_a_call_that_names_it()
    {
        foreach (var ending in new[] { ".png", ".jpg", ".gif", ".webp" })
        {
            using var picture = Image.Black(300, 100) + 90;
            var path = Write("a" + ending, picture.WriteToBuffer(ending));
            Assert.Equal((256, 85), Size(await ImageDerivatives.WebpAsync(path, 256, ct: Ct)));
        }
        Assert.Equal(["pngload", "jpegload", "gifload", "webpload"], ImageSetup.DefaultNicknames);
        Assert.False(ImageSetup.Allows("heifload", null));
        Assert.False(ImageSetup.Allows("heifload", ImageOptions.Default));
        Assert.False(ImageSetup.Allows("svgload", new ImageOptions([ImageLoader.Heif])));
        Assert.True(ImageSetup.Allows("heifload", new ImageOptions([ImageLoader.Heif])));
        Assert.True(ImageSetup.Allows("jpegload", new ImageOptions([ImageLoader.Heif])));
        Assert.False(ImageSetup.Allows(null, null));
    }

    [Fact]
    public async Task No_metadata_is_kept_neither_the_place_nor_the_camera()
    {
        using var plain = Image.Black(64, 48) + 100;
        using var tagged = plain.Mutate(m =>
        {
            m.Set(GValue.GStrType, "exif-ifd0-Make", "ExampleCam");
            m.Set(GValue.GStrType, "exif-ifd3-GPSLatitudeRef", "N");
            m.Set(GValue.GStrType, "exif-ifd3-GPSLatitude", "10/1 0/1 0/1");
            m.Set(GValue.GStrType, "exif-ifd3-GPSLongitudeRef", "E");
            m.Set(GValue.GStrType, "exif-ifd3-GPSLongitude", "20/1 0/1 0/1");
        });
        var source = Write("tagged.jpg", tagged.WriteToBuffer(".jpg"));
        using (var before = Image.NewFromFile(source)) Assert.Contains("exif-ifd3-GPSLatitude", before.GetFields());          // it was there
        foreach (var edit in new ImageEdit?[] { null, new ImageEdit(Mirror: true) })
        {
            var made = Write("made.webp", await ImageDerivatives.WebpAsync(source, 256, edit, ct: Ct));
            using var head = Image.NewFromFile(made);
            Assert.Equal((64, 48), (head.Width, head.Height));
            Assert.DoesNotContain(head.GetFields(), f => f.StartsWith("exif", StringComparison.Ordinal) || f is "exif-data" or "xmp-data" or "icc-profile-data" or "iptc-data");
        }
    }

    [Fact]
    public async Task Two_derivatives_at_once_are_made_one_after_the_other()
    {
        var path = Jpeg("many.jpg", 2000, 1000);
        var all = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => ImageDerivatives.WebpAsync(path, 64 + i * 32, ct: Ct)));
        Assert.Equal([64, 96, 128, 160, 192, 224], all.Select(b => Size(b).Width));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageDerivatives.WebpAsync(path, 64, ct: cancelled.Token));        // the caller's own cancellation is not a refusal
    }
}
