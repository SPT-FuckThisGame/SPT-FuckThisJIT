using System;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class MethodKeyTests
{
    private static MethodKey Roundtrip(MethodKey key)
    {
        Assert.That(MethodKey.TryParse(key.ToString(), out var parsed), Is.True, key.ToString());
        return parsed;
    }

    [Test]
    public void PlainMethod_RoundTripsWithoutArguments()
    {
        var key = new MethodKey("Assembly-CSharp", TestKeys.Mvid, 0x06004567);

        var parsed = Roundtrip(key);

        Assert.That(parsed, Is.EqualTo(key));
        Assert.That(parsed.TypeArguments, Is.Empty);
        Assert.That(parsed.MethodArguments, Is.Empty);
        Assert.That(key.ToString(), Is.EqualTo("Assembly-CSharp;" + TestKeys.Mvid.ToString("N") + ";06004567"));
    }

    [Test]
    public void TypeArgumentsOnly_AreNotConfusedWithMethodArguments()
    {
        var key = new MethodKey("mscorlib", TestKeys.Mvid, 0x06000001, [TestKeys.Type("mscorlib", 0x02000020)]);

        var parsed = Roundtrip(key);

        Assert.That(parsed.TypeArguments, Has.Length.EqualTo(1));
        Assert.That(parsed.MethodArguments, Is.Empty);
    }

    [Test]
    public void MethodArgumentsOnly_AreNotConfusedWithTypeArguments()
    {
        var key = new MethodKey("System.Core", TestKeys.Mvid, 0x06000001, null,
            [TestKeys.Type("mscorlib", 0x02000020), TypeKey.SzArray(TestKeys.Type("mscorlib", 0x02000021))]);

        var parsed = Roundtrip(key);

        Assert.That(parsed.TypeArguments, Is.Empty);
        Assert.That(parsed.MethodArguments, Has.Length.EqualTo(2));
        Assert.That(parsed, Is.EqualTo(key));
    }

    [Test]
    public void BothArgumentLists_WithNestedGenericsAndByRef_RoundTrip()
    {
        var inner = TestKeys.Type("mscorlib", 0x02000030, TestKeys.Type("mscorlib", 0x02000020));
        var key = new MethodKey("Weird;Asm", TestKeys.Mvid, 0x06000099,
            [inner, TypeKey.MultiArray(inner, 3)],
            [TypeKey.ByRef(inner), TypeKey.Pointer(TestKeys.Type("mscorlib", 0x02000022))]);

        var parsed = Roundtrip(key);

        Assert.That(parsed.ToString(), Is.EqualTo(key.ToString()));
        Assert.That(parsed.TypeArguments[1].Rank, Is.EqualTo(3));
        Assert.That(parsed.MethodArguments[0].Kind, Is.EqualTo(TypeKeyKind.ByRef));
        Assert.That(key.ToString(), Does.Not.Contain("\t").And.Not.Contain("\n"));
    }

    [Test]
    public void KeysWithDifferentArguments_AreNotEqual()
    {
        var a = new MethodKey("mscorlib", TestKeys.Mvid, 1, [TestKeys.Type("mscorlib", 0x02000020)]);
        var b = new MethodKey("mscorlib", TestKeys.Mvid, 1, [TestKeys.Type("mscorlib", 0x02000021)]);

        Assert.That(a, Is.Not.EqualTo(b));
        Assert.That(a.GetHashCode(), Is.Not.EqualTo(b.GetHashCode()));
    }

    [TestCase("")]
    [TestCase("Asm")]
    [TestCase("Asm;")]
    [TestCase(";0f8fad5bd9cb469fa16570867728950e;06000001")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;0600001")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;060000010")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;06000001<")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;06000001<>")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;06000001!<>")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;06000001!(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;06000001<(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)>junk")]
    [TestCase("Asm;0f8fad5bd9cb469fa16570867728950e;0600000g")]
    [TestCase("A sm;0f8fad5bd9cb469fa16570867728950e;06000001")]
    public void Malformed_IsRejected(string text)
    {
        Assert.That(MethodKey.TryParse(text, out var key), Is.False);
        Assert.That(key, Is.Null);
    }

    [Test]
    public void NullText_IsRejected()
    {
        Assert.That(MethodKey.TryParse(null, out _), Is.False);
    }
}
