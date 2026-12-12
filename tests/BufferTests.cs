using Starling.Engine.Accessibility;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class BufferTests
{
    [Test]
    public async Task PremultiplicationMatchesScalarForAllAlphaValuesAndTails()
    {
        var pixels = new byte[4 * 513];
        new Random(42).NextBytes(pixels);
        for (var i = 0; i < pixels.Length / 4; i++)
            pixels[i * 4 + 3] = i < 256 ? (byte)255 : (byte)(i - 256);

        var expected = pixels.ToArray();
        for (var offset = 0; offset < expected.Length; offset += 4)
            for (var channel = offset; channel < offset + 3; channel++)
                expected[channel] = (byte)((expected[channel] * expected[offset + 3] + 127) / 255);

        for (var tail = 0; tail < 16; tail++)
        {
            var length = pixels.Length - tail * 4;
            var actual = pixels[..length];
            BrowserPage.Premultiply(actual);
            await Assert.That(actual.AsSpan().SequenceEqual(expected.AsSpan(0, length))).IsTrue();
        }
    }

    [Test]
    public async Task OnlyReceivedBytesAreReturnedRegardlessOfReportedLength()
    {
        var data = new byte[70_001];
        new Random(42).NextBytes(data);
        foreach (var length in new int?[] { null, 0, 1, data.Length, data.Length + 100 })
        {
            using var content = new ByteArrayContent(data);
            content.Headers.ContentLength = length;
            var result = await BonBonDocument.ReadBytesAsync(content, data.Length + 100, default);
            await Assert.That(result.AsSpan().SequenceEqual(data)).IsTrue();
        }
    }

    [Test]
    public async Task DocumentLimitAppliesEvenIfLengthIsUnderstated()
    {
        using var content = new ByteArrayContent(new byte[32_769]);
        content.Headers.ContentLength = 1;
        await Assert.That(() => BonBonDocument.ReadBytesAsync(content, 32_768, default)).Throws<IOException>();
    }

    [Test]
    public async Task TextDecodingPreservesUnicodeAndHonorsByteOrderMarks()
    {
        const string text = "Halawa · حلاوة";
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32 })
        {
            using var content = new ByteArrayContent([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
            await Assert.That(await BonBonDocument.ReadTextAsync(content, 1024, default)).IsEqualTo(text);
        }
        using var plain = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        await Assert.That(await BonBonDocument.ReadTextAsync(plain, 1024, default)).IsEqualTo(text);
    }

    [Test]
    public async Task FindVisitsSiblingsInOrderAndSkipsChildrenOfMatches()
    {
        static AccessibilityNode Node(string name, params AccessibilityNode[] children) => new()
        {
            Element = null!, // Traversal only uses the accessibility snapshot.
            Role = AccessibilityRole.Paragraph, Name = name, Children = children
        };
        var root = Node("root", Node("First hit", Node("Nested hit")), Node("branch", Node("Last HIT")));
        var names = BrowserWindow.AccessibilityNodes(root).Select(node => node.Name);
        await Assert.That(string.Join(",", names)).IsEqualTo("root,First hit,Nested hit,branch,Last HIT");
        var matches = BrowserWindow.AccessibilityNodes(root, "hit").Select(node => node.Name);
        await Assert.That(string.Join(",", matches)).IsEqualTo("First hit,Last HIT");
    }

    [Test]
    public async Task SpanParsingPreservesSeparatorsAndEscapes()
    {
        await Assert.That(BonBonDocument.HeadingSlug("  Café\t&  Data_1!  ")).IsEqualTo("café--data_1");
        await Assert.That(BonBonDocument.IsMarkdown(BonBonDocument.MediaType(" Text/X-Markdown ; charset=UTF-8"), "")).IsTrue();
        await Assert.That(BonBonEditor.HasReturnToken(new Uri("https://example.org/?a=b=c&&return%54oken=x+y"))).IsTrue();
        await Assert.That(BonBonEditor.HasReturnToken(new Uri("https://example.org/?v=returnToken%3D1"))).IsFalse();
    }
}
