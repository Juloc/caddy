using Base.Web.Images;
using NetVips;

namespace Base.Tests;

/// <summary>
/// What a picture says about itself (<see cref="ImageFacts"/>): day, offset, place, camera, lens and orientation read from the header of a JPEG the test writes with EXIF, nothing for a PNG without EXIF, and a null (never an exception)
/// for every field that is missing or wrong, and for a file that is no picture of the four types. No database.
/// </summary>
public class ImageFactsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("facts-");

    public void Dispose() => _dir.Delete(true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A JPEG of 80 by 40 pixels with these EXIF fields (names as libvips has them, <c>exif-ifd2-DateTimeOriginal</c>), and this orientation.</summary>
    private string Jpeg(Dictionary<string, string> exif, int? orientation = null, string name = "a.jpg")
    {
        using var plain = Image.Black(80, 40) + 100;
        using var tagged = plain.Mutate(m =>
        {
            if (orientation is { } o) m.Set(GValue.GIntType, "orientation", o);
            foreach (var (field, value) in exif) m.Set(GValue.GStrType, field, value);
        });
        return Write(name, tagged.WriteToBuffer(".jpg"));
    }

    private static Dictionary<string, string> Full() => new()
    {
        ["exif-ifd2-DateTimeOriginal"] = "2024:06:01 12:34:56",
        ["exif-ifd2-OffsetTimeOriginal"] = "+02:00",
        ["exif-ifd0-Make"] = "ExampleCam",
        ["exif-ifd0-Model"] = "X100 Mark II",
        ["exif-ifd2-LensModel"] = "Lens 23mm f/2",
        ["exif-ifd3-GPSLatitudeRef"] = "S",
        ["exif-ifd3-GPSLatitude"] = "33/1 51/1 3600/100",
        ["exif-ifd3-GPSLongitudeRef"] = "W",
        ["exif-ifd3-GPSLongitude"] = "18/1 25/1 30/1",
    };

    [Fact]
    public void The_day_the_offset_the_place_the_camera_and_the_lens_are_read_from_the_header()
    {
        var facts = ImageFacts.Read(Jpeg(Full(), orientation: 6));
        Assert.Equal(80, facts.Width);
        Assert.Equal(40, facts.Height);
        Assert.Equal((40, 80), facts.Upright);                                                     // orientation 6: portrait
        Assert.Equal(6, facts.Orientation);
        Assert.Equal(new DateTime(2024, 6, 1, 12, 34, 56), facts.TakenLocal);
        Assert.Equal(new DateOnly(2024, 6, 1), facts.Day);
        Assert.Equal(TimeSpan.FromHours(2), facts.Offset);
        Assert.Equal(new DateTimeOffset(2024, 6, 1, 10, 34, 56, TimeSpan.Zero), facts.TakenAt);
        Assert.Equal(-(33 + 51 / 60.0 + 36 / 3600.0), facts.Latitude!.Value, 6);                   // south is negative
        Assert.Equal(-(18 + 25 / 60.0 + 30 / 3600.0), facts.Longitude!.Value, 6);                  // so is west
        Assert.Equal("ExampleCam", facts.Make);
        Assert.Equal("X100 Mark II", facts.Model);                                               
        Assert.Equal("Lens 23mm f/2", facts.Lens);
    }

    [Fact]
    public void North_and_east_are_positive_a_negative_offset_is_read_and_without_an_offset_there_is_a_day_but_no_instant()
    {
        var exif = Full();
        exif["exif-ifd3-GPSLatitudeRef"] = "N";
        exif["exif-ifd3-GPSLongitudeRef"] = "E";
        exif["exif-ifd2-OffsetTimeOriginal"] = "-05:30";
        var facts = ImageFacts.Read(Jpeg(exif));
        Assert.True(facts.Latitude > 33 && facts.Longitude > 18);
        Assert.Equal(-new TimeSpan(5, 30, 0), facts.Offset);
        Assert.Equal(1, facts.Orientation);                                                        // libvips writes a 1 when none was set

        exif.Remove("exif-ifd2-OffsetTimeOriginal");
        var none = ImageFacts.Read(Jpeg(exif, name: "b.jpg"));
        Assert.Null(none.Offset);
        Assert.Equal(new DateOnly(2024, 6, 1), none.Day);
        Assert.Null(none.TakenAt);
    }

    [Fact]
    public void A_png_without_exif_has_its_size_and_nothing_else()
    {
        using var black = Image.Black(30, 20);
        var facts = ImageFacts.Read(Write("a.png", black.PngsaveBuffer(keep: Enums.ForeignKeep.None)));
        Assert.Equal(new ImageFacts(30, 20, null, null, null, null, null, null, null, null), facts);
        Assert.Null(facts.Day);
        Assert.Null(facts.TakenAt);
        Assert.Equal((30, 20), facts.Upright);
    }

    [Fact]
    public void A_missing_or_wrong_field_is_null_and_the_rest_is_kept()
    {
        var exif = Full();
        exif["exif-ifd2-DateTimeOriginal"] = "2024:13:45 99:00:00";
        exif["exif-ifd3-GPSLatitude"] = "33/0 51/1 0/1";                                           // a fraction of zero
        exif["exif-ifd0-Make"] = "   ";
        var facts = ImageFacts.Read(Jpeg(exif));
        Assert.Null(facts.TakenLocal);
        Assert.Null(facts.Day);
        Assert.Equal(TimeSpan.FromHours(2), facts.Offset);                                         // the offset alone is no day, but it is still said
        Assert.Null(facts.TakenAt);
        Assert.Null(facts.Latitude);                                                               // one half of a place is no place
        Assert.Null(facts.Longitude);
        Assert.Null(facts.Make);
        Assert.Equal("X100 Mark II", facts.Model);
        Assert.Equal(80, facts.Width);
    }

    [Fact]
    public void The_small_readers_take_only_what_is_right()
    {
        // the field text of libvips: the value as stored, then its readable form; a text may hold a bracket itself
        Assert.Equal("Canon (JP)", ImageFacts.RawOf("Canon (JP) (Canon (JP), ASCII, 11 components, 11 bytes)"));
        Assert.Equal("ExampleCam", ImageFacts.RawOf("ExampleCam (ExampleCam, ASCII, 11 components, 11 bytes)"));
        Assert.Equal("33/1 51/1 3600/100", ImageFacts.RawOf("33/1 51/1 3600/100 (33, 51, 36.00, Rational, 3 components, 24 bytes)"));
        Assert.Equal("6", ImageFacts.RawOf("6 (Internal error (unknown value 6), Short, 1 components, 2 bytes)"));
        Assert.Equal("2024:06:01 12:34:56", ImageFacts.RawOf("2024:06:01 12:34:56 (2024:06:01 12:34:56, ASCII, 20 components, 20 bytes)"));
        Assert.Equal("", ImageFacts.RawOf("   "));
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 59), ImageFacts.TakenOf("2024:02:29 23:59:59"));
        Assert.Null(ImageFacts.TakenOf("2023:02:29 23:59:59"));
        Assert.Null(ImageFacts.TakenOf("0000:00:00 00:00:00"));
        Assert.Null(ImageFacts.TakenOf("    :  :     :  :  "));
        Assert.Null(ImageFacts.TakenOf("2024-06-01 12:00:00"));
        Assert.Null(ImageFacts.TakenOf(null));
        Assert.Equal(TimeSpan.Zero, ImageFacts.OffsetOf("Z"));
        Assert.Equal(new TimeSpan(5, 45, 0), ImageFacts.OffsetOf("+05:45"));
        Assert.Null(ImageFacts.OffsetOf("+25:00"));
        Assert.Null(ImageFacts.OffsetOf("+02:75"));
        Assert.Null(ImageFacts.OffsetOf("2:00"));
        Assert.Null(ImageFacts.OffsetOf("+0200"));
        Assert.Equal(8, ImageFacts.OrientationOf("8"));
        Assert.Null(ImageFacts.OrientationOf("9"));
        Assert.Null(ImageFacts.OrientationOf("0"));
        Assert.Null(ImageFacts.OrientationOf("-1"));
        Assert.Equal((50.5, 10.25), ImageFacts.Gps("50/1 30/1 0/1", "N", "10/1 15/1 0/1", "E"));
        Assert.Equal((-50.5, -10.25), ImageFacts.Gps("50/1 30/1 0/1", "S", "10/1 15/1 0/1", "W"));
        Assert.Equal((null, null), ImageFacts.Gps("50/1 30/1 0/1", "X", "10/1 15/1 0/1", "E"));        // no hemisphere: no place
        Assert.Equal((null, null), ImageFacts.Gps("50/1 30/1 0/1", null, "10/1 15/1 0/1", "E"));
        Assert.Equal((null, null), ImageFacts.Gps("50/1 30/1", "N", "10/1 15/1 0/1", "E"));
        Assert.Equal((null, null), ImageFacts.Gps("91/1 0/1 0/1", "N", "10/1 15/1 0/1", "E"));          // beyond the pole
        Assert.Equal((null, null), ImageFacts.Gps("50/1 30/1 0/1", "N", "181/1 0/1 0/1", "E"));
        Assert.Equal((null, null), ImageFacts.Gps("0/1 0/1 0/1", "N", "0/1 0/1 0/1", "E"));            // a camera without a fix
        Assert.Equal((null, null), ImageFacts.Gps("a/b c/d e/f", "N", "10/1 15/1 0/1", "E"));
    }

    [Fact]
    public void A_file_that_is_no_picture_of_the_four_types_or_is_broken_gives_an_empty_result_and_never_throws()
    {
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'/>"u8.ToArray();
        using var black = Image.Black(10, 10);
        var paths = new[]
        {
            Write("vector.png", svg),
            Write("scan.tif", black.WriteToBuffer(".tif")),
            Write("garbage.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]),
            Write("empty.png", []),
            Path.Combine(_dir.FullName, "missing.jpg"),
            _dir.FullName,                                                                          // a folder
            "",
        };
        foreach (var path in paths) Assert.Equal(ImageFacts.Empty, ImageFacts.Read(path));
        Assert.Null(ImageFacts.Empty.Day);
        Assert.Null(ImageFacts.Empty.Upright);
    }

    [Fact]
    public async Task A_derivative_made_from_a_picture_with_a_place_and_a_camera_says_none_of_it()
    {
        var source = Jpeg(Full());
        Assert.NotNull(ImageFacts.Read(source).Latitude);
        var made = Write("made.webp", await ImageDerivatives.WebpAsync(source, 256, ct: TestContext.Current.CancellationToken));
        var facts = ImageFacts.Read(made);
        Assert.Equal((80, 40), (facts.Width, facts.Height));
        Assert.Equal(ImageFacts.Empty with { Width = 80, Height = 40 }, facts);
    }
}
