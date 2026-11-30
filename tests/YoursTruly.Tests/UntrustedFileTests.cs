using UglyToad.PdfPig.Writer;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>A file of people comes from somewhere else, and is treated as such: too big,
/// too many pages, or not what it says it is, and it is refused in words a person can
/// act on — never by the app running out of memory or hanging.</summary>
public sealed class UntrustedFileTests
{
    /// <summary>A stream that says it is enormous without being so.</summary>
    private sealed class Huge : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => ContactSheetReader.LargestFile + 1;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stream that never ends and cannot say how long it is.</summary>
    private sealed class Endless : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => count;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Refuses_a_file_too_large_to_be_a_list_of_people_without_reading_it()
    {
        var error = Assert.Throws<ImportException>(() => ContactSheetReader.Read(new Huge(), "huge.pdf"));
        Assert.Contains("larger than Yours Truly can read", error.Message, StringComparison.Ordinal);
        Assert.Contains("50 MB", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Stops_reading_a_stream_that_will_not_end()
    {
        var error = Assert.Throws<ImportException>(() => ContactSheetReader.Read(new Endless(), "pipe.pdf"));
        Assert.Contains("larger than Yours Truly can read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_a_document_with_more_pages_than_it_will_read()
    {
        var builder = new PdfDocumentBuilder();
        for (var i = 0; i <= ContactSheetReader.MostPages; i++) builder.AddPage(612, 792);

        var error = Assert.Throws<ImportException>(
            () => SheetHelp.Read(builder.Build(), "phone-book.pdf"));
        Assert.Contains("1,001 pages", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_so_when_a_file_is_not_a_pdf_at_all()
    {
        var error = Assert.Throws<ImportException>(
            () => SheetHelp.Read("this is not a PDF"u8.ToArray(), "notes.pdf"));
        Assert.Contains("could not open 'notes.pdf'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Stops_when_asked()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ContactSheetReader.Read(new MemoryStream(SyntheticReport.Build()), "report.pdf", stop.Token));
    }
}
