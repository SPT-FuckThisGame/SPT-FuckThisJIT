using System.IO;
using System.Linq;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class MethodStoreFileTests
{
    private string _directory;
    private string _path;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "ftj-tests-" + Path.GetRandomFileName());
        _path = Path.Combine(_directory, "cache", "methods.tsv");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    [Test]
    public void Load_OfAMissingFile_IsAnEmptyStore()
    {
        var store = MethodStoreFile.Load(_path, out var malformed);

        Assert.That(store.Count, Is.EqualTo(0));
        Assert.That(malformed, Is.EqualTo(0));
        Assert.That(store.Dirty, Is.False);
    }

    [Test]
    public void Save_CreatesTheDirectoryWritesTheFileAndLeavesNoTempFile()
    {
        var store = new MethodStore();
        store.Add(TestKeys.Method(1), 0);
        store.Add(TestKeys.Method(2), 1);

        MethodStoreFile.Save(_path, store);

        Assert.That(File.Exists(_path), Is.True);
        Assert.That(File.Exists(_path + ".tmp"), Is.False);
        Assert.That(store.Dirty, Is.False);
        Assert.That(File.ReadAllBytes(_path).Take(3), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "no BOM");
        var loaded = MethodStoreFile.Load(_path, out var malformed);
        Assert.That(loaded.Count, Is.EqualTo(2));
        Assert.That(malformed, Is.EqualTo(0));
    }

    [Test]
    public void Save_ReplacesAnExistingFileCompletely()
    {
        var store = new MethodStore();
        store.Add(TestKeys.Method(1), 1);
        MethodStoreFile.Save(_path, store);
        store.TryGet(TestKeys.Method(1), out var entry);
        store.Evict(entry);
        store.Add(TestKeys.Method(2), 1);

        MethodStoreFile.Save(_path, store);

        var loaded = MethodStoreFile.Load(_path, out _);
        Assert.That(loaded.Count, Is.EqualTo(1));
        Assert.That(loaded.TryGet(TestKeys.Method(2), out _), Is.True);
        Assert.That(File.Exists(_path + ".tmp"), Is.False);
    }

    [Test]
    public void Save_IgnoresAStaleTempFileFromACrashedWrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        File.WriteAllText(_path + ".tmp", "garbage from a crashed write");
        var store = new MethodStore();
        store.Add(TestKeys.Method(1), 1);

        MethodStoreFile.Save(_path, store);

        Assert.That(MethodStoreFile.Load(_path, out _).Count, Is.EqualTo(1));
        Assert.That(File.Exists(_path + ".tmp"), Is.False);
    }

    [Test]
    public void Load_OfAFileWithAnUnsupportedVersion_Throws_AndLeavesTheFileUntouched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        const string Text = "#ftj-methods\t99\nwhatever\n";
        File.WriteAllText(_path, Text);

        Assert.Throws<InvalidDataException>(() => MethodStoreFile.Load(_path, out _));

        Assert.That(File.ReadAllText(_path), Is.EqualTo(Text));
    }

    [Test]
    public void Load_OfATruncatedFile_KeepsTheCompleteLinesAndDropsTheCutOne()
    {
        var store = new MethodStore();
        store.Add(TestKeys.Method(1), 1);
        store.Add(TestKeys.Method(2), 1);
        MethodStoreFile.Save(_path, store);
        var text = File.ReadAllText(_path);
        File.WriteAllText(_path, text.Substring(0, text.Length - 6));

        var loaded = MethodStoreFile.Load(_path, out var malformed);

        Assert.That(loaded.Count, Is.EqualTo(1));
        Assert.That(malformed, Is.EqualTo(1));
        Assert.That(loaded.Dirty, Is.True);
    }
}
