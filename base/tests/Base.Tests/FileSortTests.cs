using Base.Ui;
using Base.Web.Files;

namespace Base.Tests;

/// <summary>The ordering of the page of the files (decision 413): by day, name or size, equal ones in a fixed order, a word that is no key is the day; and which types get a thumbnail (FILE-06: the thumb door answers 404 for every other).</summary>
public class FileSortTests
{
    private static AttachmentEntry File(int n, string name, long size, int day) =>
        new(new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), name, size, "text/plain", new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Files_are_ordered_by_day_name_or_size_with_ties_in_a_fixed_order()
    {
        AttachmentEntry[] files = [File(1, "b.txt", 10, 3), File(2, "A.txt", 30, 5), File(3, "c.txt", 30, 1), File(4, "a.txt", 20, 5)];
        Assert.Equal([2, 4, 1, 3], Ids(FileSort.Apply(files, FileSortKey.Date)));
        Assert.Equal([2, 4, 1, 3], Ids(FileSort.Apply(files, FileSortKey.Name)));      // A.txt and a.txt are the same name to a person; the id tells them apart
        Assert.Equal([2, 3, 4, 1], Ids(FileSort.Apply(files, FileSortKey.Size)));
    }

    [Theory]
    [InlineData("name", FileSortKey.Name)]
    [InlineData("size", FileSortKey.Size)]
    [InlineData("date", FileSortKey.Date)]
    [InlineData("'; drop table files; --", FileSortKey.Date)]
    [InlineData(null, FileSortKey.Date)]
    public void A_sort_word_of_the_address_is_a_key_or_the_day(string? word, FileSortKey expected) => Assert.Equal(expected, FileSort.Parse(word));

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/webp", true)]
    [InlineData("application/pdf", false)]
    [InlineData("text/plain", false)]
    [InlineData("application/octet-stream", false)]
    public void Only_the_picture_types_are_asked_for_a_thumbnail(string type, bool thumb) => Assert.Equal(thumb, FileMenu.HasThumb(type));

    private static int[] Ids(IReadOnlyList<AttachmentEntry> files) => [.. files.Select(f => BitConverter.ToInt32(f.Id.ToByteArray(), 0))];
}
