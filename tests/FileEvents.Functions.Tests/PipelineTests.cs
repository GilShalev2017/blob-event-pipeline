using System.Text;
using FileEvents.Functions.Model;
using FileEvents.Functions.Services;

namespace FileEvents.Functions.Tests;

public sealed class BlobCreatedEventTests
{
    private static readonly string Sample = File.ReadAllText("blob-created-event.json");

    [Fact]
    public void Parses_a_storage_BlobCreated_event()
    {
        var e = BlobCreatedEvent.Parse(Sample)!;

        Assert.Equal("uploads", e.Container);
        Assert.Equal("reports/q1-sales.csv", e.BlobName);
        Assert.Equal(2048, e.ContentLength);
        Assert.Equal("text/csv", e.ContentType);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero), e.EventTime);
    }

    [Fact]
    public void Also_accepts_a_batch_of_one() =>
        Assert.NotNull(BlobCreatedEvent.Parse($"[{Sample}]"));

    [Fact]
    public void Ignores_other_event_types() =>
        Assert.Null(BlobCreatedEvent.Parse(Sample.Replace("Microsoft.Storage.BlobCreated", "Microsoft.Storage.BlobDeleted")));

    [Theory]
    [InlineData("/blobServices/default/containers/uploads/blobs/a.txt", "uploads", "a.txt")]
    [InlineData("/blobServices/default/containers/c/blobs/x/y/z.pdf", "c", "x/y/z.pdf")]
    [InlineData("/blobServices/default/containers/uploads", null, null)]
    public void Splits_the_subject(string subject, string? container, string? name) =>
        Assert.Equal((container, name), BlobCreatedEvent.SplitSubject(subject));

    [Fact]
    public void Message_has_name_size_type_and_upload_time()
    {
        var m = FileUploadedMessage.From(BlobCreatedEvent.Parse(Sample)!);

        Assert.Equal("q1-sales.csv", m.FileName);
        Assert.Equal(2048, m.SizeBytes);
        Assert.Equal("text/csv", m.ContentType);
        Assert.Equal(2026, m.UploadedAt.Year);
        Assert.Contains("\"fileName\":\"q1-sales.csv\"", m.ToJson());
    }
}

public sealed class RulesAndSigningTests
{
    private static FileUploadedMessage File(string name, long size) =>
        new("evt-1", name, size, "text/plain", DateTimeOffset.UnixEpoch, "uploads", name, $"https://x/uploads/{name}");

    private readonly FileRules _rules = new(maxSizeMb: 1, blockedExtensions: [".exe"]);

    [Fact]
    public void Accepts_a_normal_file() => Assert.Null(_rules.Validate(File("a.txt", 10)));

    [Theory]
    [InlineData("empty.txt", 0, "Empty")]
    [InlineData("big.bin", 2 * 1024 * 1024, "larger")]
    [InlineData("tool.EXE", 10, "not allowed")]
    public void Rejects_bad_files(string name, long size, string reason) =>
        Assert.Contains(reason, _rules.Validate(File(name, size)));

    [Fact]
    public void Signature_round_trips_and_detects_tampering()
    {
        var signed = MessageSigner.Sign(File("a.txt", 10), "secret");

        Assert.True(MessageSigner.Verify(FileUploadedMessage.Parse(signed.ToJson()), "secret"));
        Assert.False(MessageSigner.Verify(signed, "other-key"));
        Assert.False(MessageSigner.Verify(signed with { SizeBytes = 11 }, "secret"));
        Assert.False(MessageSigner.Verify(signed with { Signature = null }, "secret"));
    }

    [Theory]
    [InlineData("a\nb\nc", 3)]
    [InlineData("a\nb\n", 2)]
    [InlineData("", 0)]
    public async Task Counts_lines(string text, long expected)
    {
        var (_, lines, bytes) = await FileContentAnalyzer.AnalyzeAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), isText: true, default);
        Assert.Equal(expected, lines);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), bytes);
    }
}
