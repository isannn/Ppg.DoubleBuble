using DoubleBuble.Core.Config;
using DoubleBuble.Core.Scan;

namespace DoubleBuble.Tests;

public class ClassifierTests
{
    private readonly Classifier _classifier = new(new AppConfig());

    [TestCase("a.jpg", "photo")]
    [TestCase("a.PNG", "photo")]
    [TestCase("a.heic", "photo")]
    [TestCase("a.mp4", "video")]
    [TestCase("a.mkv", "video")]
    [TestCase("book.pdf", "ebook")]
    [TestCase("book (1).epub", "ebook")]
    [TestCase("a.djvu", "ebook")]
    [TestCase("a.fb2", "ebook")]
    [TestCase("a.txt", "other")]
    [TestCase("a", "other")]
    [TestCase("a.xyz", "other")]
    public void Classify_by_extension(string name, string expected)
    {
        Assert.That(_classifier.Classify(Path.Combine("x", name)), Is.EqualTo(expected));
    }

    [Test]
    public void Custom_extension_from_config()
    {
        var cfg = new AppConfig { Extensions = new() { ["ebook"] = ["chm"] } };
        Assert.Multiple(() =>
        {
            Assert.That(new Classifier(cfg).Classify("x.chm"), Is.EqualTo("ebook"));
            Assert.That(new Classifier(cfg).Classify("x.pdf"), Is.EqualTo("other"));
        });
    }
}
