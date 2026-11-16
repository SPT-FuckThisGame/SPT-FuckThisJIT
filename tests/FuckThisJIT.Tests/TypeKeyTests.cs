using System;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class TypeKeyTests
{
    private static TypeKey Roundtrip(TypeKey key)
    {
        Assert.That(TypeKey.TryParse(key.ToString(), out var parsed), Is.True, key.ToString());
        return parsed;
    }

    [Test]
    public void Definition_RoundTripsThroughText()
    {
        var key = TestKeys.Type("Assembly-CSharp", 0x02001234);

        var parsed = Roundtrip(key);

        Assert.That(parsed, Is.EqualTo(key));
        Assert.That(parsed.Kind, Is.EqualTo(TypeKeyKind.Definition));
        Assert.That(parsed.AssemblyName, Is.EqualTo("Assembly-CSharp"));
        Assert.That(parsed.Mvid, Is.EqualTo(TestKeys.Mvid));
        Assert.That(parsed.Token, Is.EqualTo(0x02001234));
    }

    [Test]
    public void NestedGenericArguments_RoundTrip()
    {
        // Dictionary<string, List<KeyValuePair<int, string[]>>>
        var key = TestKeys.Type("mscorlib", 0x02000010,
            TestKeys.Type("mscorlib", 0x02000020),
            TestKeys.Type("mscorlib", 0x02000030,
                TestKeys.Type("mscorlib", 0x02000040,
                    TestKeys.Type("mscorlib", 0x02000050),
                    TypeKey.SzArray(TestKeys.Type("mscorlib", 0x02000020)))));

        var parsed = Roundtrip(key);

        Assert.That(parsed.ToString(), Is.EqualTo(key.ToString()));
        Assert.That(parsed.Arguments, Has.Length.EqualTo(2));
        Assert.That(parsed.Arguments[1].Arguments[0].Arguments[1].Kind, Is.EqualTo(TypeKeyKind.SzArray));
    }

    [Test]
    public void ArraysByRefAndPointers_RoundTripAndKeepTheirShape()
    {
        var element = TestKeys.Type("mscorlib", 0x02000020);
        var szArray = TypeKey.SzArray(element);
        var matrix = TypeKey.MultiArray(element, 2);
        var rankOne = TypeKey.MultiArray(element, 1);
        var jagged = TypeKey.SzArray(TypeKey.SzArray(element));
        var byRefOfArray = TypeKey.ByRef(matrix);
        var pointer = TypeKey.Pointer(element);

        Assert.That(Roundtrip(szArray).Kind, Is.EqualTo(TypeKeyKind.SzArray));
        Assert.That(Roundtrip(matrix).Rank, Is.EqualTo(2));
        Assert.That(Roundtrip(rankOne).Kind, Is.EqualTo(TypeKeyKind.Array));
        Assert.That(Roundtrip(jagged), Is.EqualTo(jagged));
        Assert.That(Roundtrip(byRefOfArray), Is.EqualTo(byRefOfArray));
        Assert.That(Roundtrip(pointer).Kind, Is.EqualTo(TypeKeyKind.Pointer));
        Assert.That(szArray, Is.Not.EqualTo(rankOne), "an SZ array and a rank-one array are different types");
    }

    [Test]
    public void AssemblyNameWithStructuralCharacters_IsEscapedAndTsvSafe()
    {
        var key = TestKeys.Type("We;ird,<Name>(\t)\u00e9 x", 0x02000001);

        var text = key.ToString();
        var parsed = Roundtrip(key);

        Assert.That(text, Does.Not.Contain("\t").And.Not.Contain("\n").And.Not.Contain("\r"));
        Assert.That(parsed.AssemblyName, Is.EqualTo("We;ird,<Name>(\t)\u00e9 x"));
    }

    [TestCase("")]
    [TestCase("(")]
    [TestCase("()")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;0200000)")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950;02000001)")]
    [TestCase("(Asm;zz8fad5bd9cb469fa16570867728950e;02000001)")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)x")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001<>)")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001<(Asm;0f8fad5bd9cb469fa16570867728950e;02000002)>")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)[0]")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)[-1]")]
    [TestCase("(Asm;0f8fad5bd9cb469fa16570867728950e;02000001)[")]
    [TestCase("(%ZZ;0f8fad5bd9cb469fa16570867728950e;02000001)")]
    [TestCase("(A sm;0f8fad5bd9cb469fa16570867728950e;02000001)")]
    public void Malformed_IsRejected(string text)
    {
        Assert.That(TypeKey.TryParse(text, out var key), Is.False);
        Assert.That(key, Is.Null);
    }

    [Test]
    public void NullText_IsRejected()
    {
        Assert.That(TypeKey.TryParse(null, out _), Is.False);
    }

    [Test]
    public void ExcessiveNesting_IsRejectedWithoutOverflowingTheStack()
    {
        var key = TestKeys.Type("A", 1);
        for (var i = 0; i < 100; i++)
        {
            key = TestKeys.Type("A", 2, key);
        }

        Assert.That(TypeKey.TryParse(key.ToString(), out _), Is.False);
    }

    [Test]
    public void Wrappers_RejectInvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() => TypeKey.SzArray(null));
        Assert.Throws<ArgumentOutOfRangeException>(() => TypeKey.MultiArray(TestKeys.Type("A", 1), 0));
        Assert.Throws<ArgumentException>(() => TypeKey.Definition("", Guid.Empty, 1));
    }
}
