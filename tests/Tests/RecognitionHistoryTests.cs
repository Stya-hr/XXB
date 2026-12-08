using System.IO;
using NUnit.Framework;
using XXB.Core.CreatureOcr;
using XXB.Windows.Storage;

namespace XXB.Tests;

[TestFixture]
public sealed class RecognitionHistoryTests
{
    private static readonly string[] Names =
    [
        "黑珍珠鳉", "酢漿灰蝶", "彩虹鱥", "彩虹鳟", "彩虹鲷",
        "蜣螂", "螳螂", "鳇鱼", "彩石鳑鲏", "脊尾齿指虾蛄", "电蛱蝶"
    ];

    [TestCase("黑珍珠鱂", "黑珍珠鳉")]
    [TestCase("酢浆灰蝶", "酢漿灰蝶")]
    [TestCase("彩虹鳜", "彩虹鱥")]
    [TestCase("蟑螂", "蜣螂")]
    [TestCase("黄鱼", "鳇鱼")]
    [TestCase("彩石磅皱", "彩石鳑鲏")]
    [TestCase("脊尾齿指虾姑", "脊尾齿指虾蛄")]
    [TestCase("电夹蝶", "电蛱蝶")]
    public void Corrects_missing_glyph_variants(string reading, string expected)
    {
        var history = CreateHistory();
        string? result = null;

        for (var index = 0; index < 3; index++)
            result = history.Observe(reading) ?? result;

        Assert.That(result, Is.EqualTo(expected));
        Assert.That(history.Total, Does.ContainKey(expected));
    }

    [TestCase("彩虹鳟")]
    [TestCase("彩虹鲷")]
    [TestCase("螳螂")]
    public void Preserves_valid_catalog_names_that_resemble_ocr_aliases(string reading)
    {
        var history = CreateHistory();
        string? result = null;

        for (var index = 0; index < 3; index++)
            result = history.Observe(reading) ?? result;

        Assert.That(result, Is.EqualTo(reading));
    }

    [Test]
    public void Public_beta_catalog_reads_as_four_unique_category_groups()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "assets", "creature_catalog.xlsx");
        var entries = CreatureCatalog.ReadWorkbookEntries(path);
        var locations = CreatureCatalog.Locations(entries);

        Assert.That(entries, Has.Count.EqualTo(321));
        Assert.That(locations, Has.Count.EqualTo(321));
        Assert.That(locations.Values.Count(category => category == "河鱼"), Is.EqualTo(73));
        Assert.That(locations.Values.Count(category => category == "海鱼"), Is.EqualTo(68));
        Assert.That(locations.Values.Count(category => category == "赶海生物"), Is.EqualTo(82));
        Assert.That(locations.Values.Count(category => category == "昆虫"), Is.EqualTo(98));
    }

    private static RecognitionHistory CreateHistory() =>
        new(Names.ToDictionary(name => name, _ => "图鉴"), new Dictionary<string, int>());
}
